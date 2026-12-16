namespace DreamAssistant.Core;

public enum LegacyEntryConfirmationStatus { Pending, Confirmed, Unknown, Invalidated, AwaitingTarget }

public enum LegacyEntryConfirmationReason
{
    AwaitingNewCompleteMarker, NewCompleteMarker,
    AccountChanged, TargetChanged, SelectionChanged, TargetRowChanged,
    OutputUnavailable, OutputTooLarge, OutputContinuityLost, RepetitiveOutput,
    MultipleNewMarkers, BaselinePartialMarker, ConnectionInterrupted, ExternalContextChanged,
    AwaitingTargetSelection
}

/// <summary>Safe to display or record: contains only fixed codes and aggregate counts.</summary>
public sealed record LegacyEntryConfirmationSnapshot(
    LegacyEntryConfirmationStatus Status,
    LegacyEntryConfirmationReason Reason,
    int BaselineMarkers,
    int NewMarkers)
{
    public bool Confirmed => Status == LegacyEntryConfirmationStatus.Confirmed;
}

/// <summary>
/// Pure, conservative tracker for a user manually entering an identified legacy save.
/// It neither reads a window nor sends input. Raw visible output remains private in RAM;
/// snapshots and exceptions never contain that text. Discard this instance after losing proof.
/// </summary>
/// <remarks>
/// Each input must be a complete, bounded output buffer from the same original control.
/// Do not pass a cropped tail. A marker is an entire, newline-terminated line equal to
/// "进入此存档成功" or "进入此存档成功  耗时:&lt;seconds&gt;秒". Seconds must contain only
/// ASCII digits with an optional decimal fraction; surrounding spaces/tabs are permitted.
/// Other prefixes/suffixes, partial lines, highlighting alone, existing markers and
/// unchanged text never confirm entry. If the target is initially unselected, its first
/// exact selection establishes a new baseline; even a success in that read is historical.
///
/// Snapshot comparison can detect observed clearing, truncation and rewriting. It cannot
/// distinguish an unobserved clear-and-rebuild of an identical prefix from actual append.
/// The caller must call Invalidate when continuity of the control/window cannot be proved,
/// including control replacement, reconnect, or a missed reset notification. This tracker
/// does not establish a server session and must not authorize real task execution by itself.
/// </remarks>
public sealed class LegacyEntryConfirmation : IDisposable
{
    public const string SuccessMarker = "进入此存档成功";
    // Audited offline static template: initial-snapshot/rdata.bin + 0x5F36A,
    // VA 0x71236A, is this prefix (two spaces and an ASCII colon). text.bin
    // VA 0x458792 concatenates it with elapsed milliseconds / 1000 converted to
    // text and rdata VA 0x6C4AE8 ("秒"). The sink at VA 0x4267FC appends
    // rdata VA 0x6C2757 (CRLF). No arbitrary contains-success fallback is used.
    public const string TimedSuccessPrefix = SuccessMarker + "  耗时:";
    public const int MaximumOutputLength = 32768;
    private static readonly string[] InterruptionMarkers =
        ["退出", "掉线", "断线", "重连", "断开", "重新连接", "未登录", "登录失效", "离线"];

    private readonly object sync = new();
    private readonly string providerId;
    private readonly string accountId;
    private readonly GameSaveKey target;
    private int baselineLength;
    private bool baselineOnlyRepeatsMarkers;
    private readonly HashSet<int> baselineMarkerStarts = [];
    private readonly HashSet<int> completedNewMarkerStarts = [];
    private string previousOutput = string.Empty;
    private LegacyEntryConfirmationSnapshot snapshot;

    public LegacyEntryConfirmation(
        GameAccountIdentity account,
        GameSaveKey target,
        GameSaveKey? selectedRow,
        string? baselineOutput)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(target);
        providerId = account.ProviderId;
        accountId = account.AccountId;
        this.target = target;
        snapshot = new(LegacyEntryConfirmationStatus.Pending,
            LegacyEntryConfirmationReason.AwaitingNewCompleteMarker, 0, 0);
        if (string.IsNullOrWhiteSpace(providerId) || string.IsNullOrWhiteSpace(accountId)
            || target.ProviderId != providerId || target.AccountId != accountId)
        {
            End(LegacyEntryConfirmationStatus.Invalidated, LegacyEntryConfirmationReason.AccountChanged);
            return;
        }
        if (selectedRow != target)
        {
            snapshot = snapshot with
            {
                Status = LegacyEntryConfirmationStatus.AwaitingTarget,
                Reason = LegacyEntryConfirmationReason.AwaitingTargetSelection
            };
            return;
        }
        EstablishBaseline(baselineOutput);
    }

    public LegacyEntryConfirmationSnapshot Snapshot { get { lock (sync) return snapshot; } }

    /// <summary>
    /// targetRowUnchanged must compare the original descriptor and row mapping with fresh
    /// readback. Legacy slot-based opaque keys alone do not detect a renamed/reordered row.
    /// All inputs must belong to the same serialized polling read; never infer selectedRow
    /// from the assistant's requested target instead of the original program's actual row.
    /// </summary>
    public LegacyEntryConfirmationSnapshot Observe(
        GameAccountIdentity? account,
        GameSaveKey? currentTarget,
        GameSaveKey? selectedRow,
        string? visibleOutput,
        bool targetRowUnchanged)
    {
        lock (sync)
        {
            if (snapshot.Status == LegacyEntryConfirmationStatus.Invalidated) return snapshot;
            if (account is null || account.ProviderId != providerId || account.AccountId != accountId)
                return End(LegacyEntryConfirmationStatus.Invalidated, LegacyEntryConfirmationReason.AccountChanged);
            if (currentTarget != target)
                return End(LegacyEntryConfirmationStatus.Invalidated, LegacyEntryConfirmationReason.TargetChanged);
            if (!targetRowUnchanged)
                return End(LegacyEntryConfirmationStatus.Invalidated, LegacyEntryConfirmationReason.TargetRowChanged);
            if (snapshot.Status == LegacyEntryConfirmationStatus.Unknown) return snapshot;
            if (snapshot.Status == LegacyEntryConfirmationStatus.AwaitingTarget)
            {
                if (selectedRow == target) EstablishBaseline(visibleOutput);
                return snapshot;
            }
            if (selectedRow != target)
                return End(LegacyEntryConfirmationStatus.Invalidated, LegacyEntryConfirmationReason.SelectionChanged);
            if (!ValidateOutput(visibleOutput)) return snapshot;
            string output = visibleOutput!;
            if (string.Equals(output, previousOutput, StringComparison.Ordinal)) return snapshot;
            if (!output.StartsWith(previousOutput, StringComparison.Ordinal))
                return End(LegacyEntryConfirmationStatus.Unknown, LegacyEntryConfirmationReason.OutputContinuityLost);

            int previousLength = previousOutput.Length;
            int addedMarkers = 0;
            var newMarkerStarts = new List<int>();
            foreach (var line in Lines(output))
            {
                if (line.End <= previousLength) continue;
                ReadOnlySpan<char> content = Content(output, line);
                // Check both complete and unfinished changed lines so a split disconnect
                // notification cannot be followed by a success marker across a reconnect.
                if (line.ContentEnd > previousLength && ContainsInterruption(content))
                    return End(LegacyEntryConfirmationStatus.Invalidated, LegacyEntryConfirmationReason.ConnectionInterrupted);
                if (!line.Complete || !IsSuccess(output, line)) continue;
                // A CR received in one snapshot and its LF received in the next are one
                // completed line, never two successful entries.
                if (baselineMarkerStarts.Contains(line.Start) || completedNewMarkerStarts.Contains(line.Start)) continue;
                if (line.Start < baselineLength)
                    return End(LegacyEntryConfirmationStatus.Unknown, LegacyEntryConfirmationReason.BaselinePartialMarker);
                addedMarkers++;
                newMarkerStarts.Add(line.Start);
            }
            if (addedMarkers > 0 && baselineOnlyRepeatsMarkers)
                return End(LegacyEntryConfirmationStatus.Unknown, LegacyEntryConfirmationReason.RepetitiveOutput);
            if (snapshot.NewMarkers + addedMarkers > 1)
                return End(LegacyEntryConfirmationStatus.Unknown, LegacyEntryConfirmationReason.MultipleNewMarkers,
                    snapshot.NewMarkers + addedMarkers);

            previousOutput = output;
            foreach (int start in newMarkerStarts) completedNewMarkerStarts.Add(start);
            if (addedMarkers == 1)
                snapshot = snapshot with
                {
                    Status = LegacyEntryConfirmationStatus.Confirmed,
                    Reason = LegacyEntryConfirmationReason.NewCompleteMarker,
                    NewMarkers = 1
                };
            return snapshot;
        }
    }

    /// <summary>Call for window/control replacement, uncertain output continuity, or detach.</summary>
    public LegacyEntryConfirmationSnapshot Invalidate()
    {
        lock (sync)
            return End(LegacyEntryConfirmationStatus.Invalidated, LegacyEntryConfirmationReason.ExternalContextChanged);
    }

    public void Dispose() => Invalidate();

    private void EstablishBaseline(string? output)
    {
        if (!ValidateOutput(output)) return;
        previousOutput = output!;
        baselineLength = previousOutput.Length;
        baselineMarkerStarts.Clear();
        completedNewMarkerStarts.Clear();
        var baselineLines = Lines(previousOutput).ToArray();
        int markers = baselineLines.Count(line => line.Complete && IsSuccess(previousOutput, line));
        foreach (var line in baselineLines.Where(line => line.Complete && IsSuccess(previousOutput, line)))
            baselineMarkerStarts.Add(line.Start);
        baselineOnlyRepeatsMarkers = markers > 0 && baselineLines.All(line =>
            IsBlank(previousOutput, line) || line.Complete && IsSuccess(previousOutput, line));
        snapshot = new(LegacyEntryConfirmationStatus.Pending,
            LegacyEntryConfirmationReason.AwaitingNewCompleteMarker, markers, 0);
    }

    private bool ValidateOutput(string? output)
    {
        if (output is null)
        {
            End(LegacyEntryConfirmationStatus.Unknown, LegacyEntryConfirmationReason.OutputUnavailable);
            return false;
        }
        if (output.Length > MaximumOutputLength)
        {
            End(LegacyEntryConfirmationStatus.Unknown, LegacyEntryConfirmationReason.OutputTooLarge);
            return false;
        }
        if (output.Any(character => char.IsControl(character) && character is not '\r' and not '\n' and not '\t'))
        {
            End(LegacyEntryConfirmationStatus.Unknown, LegacyEntryConfirmationReason.OutputUnavailable);
            return false;
        }
        return true;
    }

    private LegacyEntryConfirmationSnapshot End(
        LegacyEntryConfirmationStatus status,
        LegacyEntryConfirmationReason reason,
        int? newMarkers = null)
    {
        previousOutput = string.Empty;
        snapshot = snapshot with { Status = status, Reason = reason, NewMarkers = newMarkers ?? snapshot.NewMarkers };
        return snapshot;
    }

    private static bool IsSuccess(string text, OutputLine line)
    {
        ReadOnlySpan<char> content = Content(text, line).Trim(" \t");
        if (content.SequenceEqual(SuccessMarker)) return true;
        if (!content.StartsWith(TimedSuccessPrefix, StringComparison.Ordinal) || !content.EndsWith("秒", StringComparison.Ordinal))
            return false;
        ReadOnlySpan<char> seconds = content[TimedSuccessPrefix.Length..^1];
        if (seconds.IsEmpty) return false;
        bool decimalPoint = false;
        for (int index = 0; index < seconds.Length; index++)
        {
            char character = seconds[index];
            if (character is >= '0' and <= '9') continue;
            if (character != '.' || decimalPoint || index == 0 || index == seconds.Length - 1) return false;
            decimalPoint = true;
        }
        return true;
    }
    private static bool IsBlank(string text, OutputLine line)
        => Content(text, line).Trim(" \t").IsEmpty;
    private static bool ContainsInterruption(ReadOnlySpan<char> content)
    {
        foreach (string marker in InterruptionMarkers)
            if (content.Contains(marker, StringComparison.Ordinal)) return true;
        return false;
    }
    private static ReadOnlySpan<char> Content(string text, OutputLine line)
        => text.AsSpan(line.Start, line.ContentEnd - line.Start);

    private static IEnumerable<OutputLine> Lines(string text)
    {
        int start = 0;
        for (int index = 0; index < text.Length; index++)
        {
            if (text[index] is not '\r' and not '\n') continue;
            int contentEnd = index;
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
            yield return new(start, contentEnd, index + 1, Complete: true);
            start = index + 1;
        }
        if (start < text.Length) yield return new(start, text.Length, text.Length, Complete: false);
    }

    private readonly record struct OutputLine(int Start, int ContentEnd, int End, bool Complete);
}
