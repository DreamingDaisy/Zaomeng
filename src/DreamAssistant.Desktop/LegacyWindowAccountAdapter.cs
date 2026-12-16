using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using DreamAssistant.Core;
using Microsoft.Win32.SafeHandles;

namespace DreamAssistant.Desktop;

public enum LegacyWindowDiagnosticCode
{
    Ready, Connected, Disconnected, PlatformUnsupported, WindowNotFound, WindowAmbiguous,
    OriginalDialogOpen, ProcessUnavailable, AccountLabelUnverified, AccountChanged,
    SaveListNotFound, SaveListAmbiguous, SaveListUnreadable, WindowChanged,
    ConnectionRequired, SelectionUnsupported, UiReadFailed, Cancelled, TimedOut, Disposed,
    AwaitingTargetSelection, AwaitingManualEntry, EntryConfirmed, EntryProofUnavailable
}

/// <summary>Only aggregate counts, fixed codes and native control class names; never UI text.</summary>
public sealed record LegacyWindowDiagnostics(
    DateTimeOffset ObservedAt,
    LegacyWindowDiagnosticCode Code,
    int MatchingWindows,
    int ChildControls,
    int PublicLabelControls,
    int MatchingSaveLists,
    int VisibleRows,
    int AcceptedSaves,
    IReadOnlyList<string> ControlClasses);

/// <summary>
/// Read-only bridge to the visible original program. Login means attaching to a user-login
/// already present in that window; this class never enters credentials or invokes login.
/// Selection waits for user input in the original window and confirms fresh public output.
/// No original program files, process memory, cookies, credentials or logs are read or written.
/// </summary>
public sealed class LegacyWindowAccountAdapter : IGameAccountAdapter, IDisposable
{
    public const string OriginalExecutableName = "造梦西游4一键图日常V12.5.exe";
    public const string OriginalMainWindowTitle = "造梦西游4一键刷图日常";
    private const int MaximumControls = 4096;
    private const int MaximumRows = 2048;
    private const int MaximumPublicText = 4096;
    private const uint MessageTimeoutMilliseconds = 200;
    private const uint WmGetText = 0x000D;
    private const uint WmGetTextLength = 0x000E;
    private const uint EmGetPasswordChar = 0x00D2;
    private const uint LvmGetItemCount = 0x1004;
    private const uint LvmGetNextItem = 0x100C;
    private const uint LvniSelected = 0x0002;
    private const int GwlStyle = -16;
    private const long EsMultiline = 0x0004;
    private const long EsPassword = 0x0020;
    private const long EsReadOnly = 0x0800;
    private static readonly TimeSpan ManualEntryTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ManualEntryPollInterval = TimeSpan.FromMilliseconds(500);
    private const uint AbortIfHung = 0x0002;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private static readonly Regex PublicAccountLine = new(
        @"^(49用户名|4399用户名|当前账号|当前登录\s*4399\s*UID)\s*[：:]\s*(.*)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex SignedOutStatus = new(
        @"^(游戏状态|游戏连接|游戏登录状态)\s*[：:]\s*(未登录|已退出|已断开|连接断开|已断线|登录失效|离线)\s*$",
        RegexOptions.CultureInvariant);

    private readonly object stateLock = new();
    private readonly SemaphoreSlim readerGate = new(1, 1);
    private readonly TimeSpan readTimeout;
    private Connection? connection;
    private EntryProof? confirmedEntry;
    private long latestRequest;
    private bool disposed;
    private LegacyWindowDiagnostics diagnostics = new(DateTimeOffset.UtcNow,
        OperatingSystem.IsWindows() ? LegacyWindowDiagnosticCode.Ready : LegacyWindowDiagnosticCode.PlatformUnsupported,
        0, 0, 0, 0, 0, 0, Array.Empty<string>());

    public LegacyWindowAccountAdapter(TimeSpan? readTimeout = null)
    {
        this.readTimeout = readTimeout ?? TimeSpan.FromSeconds(10);
        if (this.readTimeout <= TimeSpan.Zero || this.readTimeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(readTimeout));
    }

    public bool Available => OperatingSystem.IsWindows();
    public string DisplayName => "原程序窗口桥（连接已手动登录的账号）";
    public LegacyWindowDiagnostics DiagnosticsSnapshot { get { lock (stateLock) return diagnostics; } }
    public string Hint => HintFor(DiagnosticsSnapshot.Code);
    /// <summary>Raised on the worker/caller thread. UI subscribers must use their Dispatcher.</summary>
    public event Action<LegacyWindowDiagnostics>? DiagnosticsChanged;

    public Task<GameAccountIdentity> LoginAsync(CancellationToken cancellationToken)
        => ReadAsync((operation, counts) =>
        {
            ClearConnection(operation);
            var target = DiscoverTarget(operation, counts);
            var binding = new Connection(target, Guid.NewGuid().ToString("N"), null);
            var snapshot = ReadProjection(binding, operation, counts);
            CommitConnection(operation, binding with { Account = snapshot.Account });
            Publish(operation, LegacyWindowDiagnosticCode.Connected, counts);
            return snapshot.Account;
        }, cancellationToken);

    public Task<IReadOnlyList<GameSaveDescriptor>> GetSavesAsync(GameAccountIdentity account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        return ReadAsync<IReadOnlyList<GameSaveDescriptor>>((operation, counts) =>
        {
            var binding = RequireConnection(account, operation);
            var snapshot = ReadBoundProjection(binding, account, operation, counts);
            Publish(operation, LegacyWindowDiagnosticCode.Connected, counts);
            return snapshot.Saves;
        }, cancellationToken);
    }

    public async Task<GameSaveDescriptor> SelectSaveAsync(GameAccountIdentity account, GameSaveKey save, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(save);
        long request = BeginRequest(cancellationToken);
        ClearEntryProofIfCurrent(request);
        using var totalTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        totalTimeout.CancelAfter(ManualEntryTimeout);
        EntryProof? pending = null;
        bool committed = false;
        try
        {
            while (true)
            {
                var observed = await ReadForRequestAsync<GameSaveDescriptor?>(request, (operation, counts) =>
                {
                    var binding = RequireConnection(account, operation);
                    var current = ReadEntryObservation(binding, account, operation, counts);
                    if (current is null)
                    {
                        // A user-owned entry confirmation dialog may disable the main
                        // window. Wait for the user to close it; never interact with it.
                        Publish(operation, LegacyWindowDiagnosticCode.AwaitingManualEntry, counts);
                        return null;
                    }
                    if (!current.Projection.RowIndices.TryGetValue(save, out int row))
                        throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
                    var descriptor = current.Projection.Saves.Single(candidate => candidate.Key == save);
                    LegacyEntryConfirmationSnapshot proof;
                    lock (stateLock)
                    {
                        EnsureCurrent(operation);
                        if (pending is null)
                            pending = new(descriptor, row, current.ListHandle, current.OutputControl,
                                new(current.Projection.Account, save, current.SelectedRow, current.Output));
                        else if (!SameEntrySource(pending, descriptor, row, current))
                        {
                            pending.Tracker.Invalidate();
                            throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
                        }
                        proof = pending.Tracker.Observe(current.Projection.Account, save, current.SelectedRow,
                            current.Output, targetRowUnchanged: true);
                    }
                    if (proof.Status is LegacyEntryConfirmationStatus.Unknown or LegacyEntryConfirmationStatus.Invalidated)
                        throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
                    Publish(operation, proof.Confirmed ? LegacyWindowDiagnosticCode.EntryConfirmed
                        : proof.Status == LegacyEntryConfirmationStatus.AwaitingTarget
                            ? LegacyWindowDiagnosticCode.AwaitingTargetSelection : LegacyWindowDiagnosticCode.AwaitingManualEntry, counts);
                    return proof.Confirmed ? descriptor : null;
                }, totalTimeout.Token).ConfigureAwait(false);
                if (observed is not null)
                {
                    lock (stateLock)
                    {
                        EnsureCurrent(new(request, totalTimeout.Token));
                        confirmedEntry = pending;
                        committed = true;
                    }
                    return observed;
                }
                await Task.Delay(ManualEntryPollInterval, totalTimeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && totalTimeout.IsCancellationRequested)
        {
            ClearEntryProofIfCurrent(request);
            PublishIfCurrent(request, LegacyWindowDiagnosticCode.TimedOut, new());
            throw new TimeoutException(HintFor(LegacyWindowDiagnosticCode.TimedOut));
        }
        catch (OperationCanceledException)
        {
            ClearEntryProofIfCurrent(request);
            PublishIfCurrent(request, LegacyWindowDiagnosticCode.Cancelled, new());
            throw;
        }
        finally { lock (stateLock) { if (!committed) pending?.Tracker.Dispose(); } }
    }

    public Task<GameAccountReadback?> RefreshAsync(GameAccountIdentity account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        return ReadAsync<GameAccountReadback?>((operation, counts) =>
        {
            try
            {
                var binding = RequireConnection(account, operation);
                EntryProof? entry;
                lock (stateLock) entry = confirmedEntry;
                if (entry is not null)
                {
                    var observed = ReadEntryObservation(binding, account, operation, counts);
                    if (observed is null)
                    {
                        ClearEntryProofIfCurrent(operation.Request);
                        throw new BridgeReadException(LegacyWindowDiagnosticCode.OriginalDialogOpen, clearConnection: false);
                    }
                    bool same = observed.Projection.RowIndices.TryGetValue(entry.Descriptor.Key, out int row)
                        && observed.Projection.Saves.FirstOrDefault(save => save.Key == entry.Descriptor.Key) is { } descriptor
                        && SameEntrySource(entry, descriptor, row, observed);
                    var proof = entry.Tracker.Observe(observed.Projection.Account, entry.Descriptor.Key,
                        observed.SelectedRow, observed.Output, same);
                    if (!proof.Confirmed) ClearEntryProofIfCurrent(operation.Request);
                    Publish(operation, proof.Confirmed ? LegacyWindowDiagnosticCode.EntryConfirmed
                        : LegacyWindowDiagnosticCode.EntryProofUnavailable, counts);
                    return new(observed.Projection.Account, proof.Confirmed ? entry.Descriptor : null);
                }
                var snapshot = ReadBoundProjection(binding, account, operation, counts);
                CommitConnection(operation, binding with { Account = snapshot.Account });
                Publish(operation, LegacyWindowDiagnosticCode.Connected, counts);
                return new(snapshot.Account, null);
            }
            catch (BridgeReadException failure) when (failure.Code is not
                (LegacyWindowDiagnosticCode.AccountChanged or LegacyWindowDiagnosticCode.WindowChanged))
            {
                // An unreadable/loading list or an open dialog does not prove a signed-out
                // account. Keep the binding so a later refresh can verify it again.
                // A failed observation does revoke entry proof; a later read may not
                // restore a confirmed selection solely from the cached old tracker.
                ClearEntryProofIfCurrent(operation.Request);
                throw new BridgeReadException(failure.Code, clearConnection: false);
            }
        }, cancellationToken);
    }

    /// <summary>Disconnects this bridge only; never exits or signs out the original program.</summary>
    public Task LogoutAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long request;
        lock (stateLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            request = ++latestRequest;
            connection = null;
            ClearEntryProofLocked();
        }
        Publish(new Operation(request, cancellationToken), LegacyWindowDiagnosticCode.Disconnected, new());
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (stateLock)
        {
            if (disposed) return;
            ++latestRequest;
            disposed = true;
            connection = null;
            ClearEntryProofLocked();
            diagnostics = MakeDiagnostics(LegacyWindowDiagnosticCode.Disposed, new());
        }
        // Do not dispose a gate that a timed-out UI Automation call may still own.
    }

    public static string HintFor(LegacyWindowDiagnosticCode code) => code switch
    {
        LegacyWindowDiagnosticCode.Ready => "请先打开原程序并手动登录游戏账号，再点击连接原程序。",
        LegacyWindowDiagnosticCode.Connected => "已连接原程序并读取公开账号存档列表。可选择存档后在原程序手动进入；真实任务执行尚未开放。",
        LegacyWindowDiagnosticCode.Disconnected => "已断开造梦行囊连接；原程序及其中的账号仍保持原状。",
        LegacyWindowDiagnosticCode.PlatformUnsupported => "原程序窗口桥只支持 Windows。",
        LegacyWindowDiagnosticCode.WindowNotFound => "未找到指定原程序的主窗口，请先打开原程序并手动登录。",
        LegacyWindowDiagnosticCode.WindowAmbiguous => "找到多个匹配的原程序主窗口，请只保留一个后重新连接。",
        LegacyWindowDiagnosticCode.OriginalDialogOpen => "请先在原程序中手动处理当前弹窗，再重新连接。",
        LegacyWindowDiagnosticCode.ProcessUnavailable => "无法确认原程序进程，请确认程序可正常使用后重新连接。",
        LegacyWindowDiagnosticCode.AccountLabelUnverified => "未能确认公开的游戏账号与 4399 UID，请在原程序完成手动登录后重新连接。",
        LegacyWindowDiagnosticCode.AccountChanged => "原程序账号已变化，造梦行囊连接已清除，请重新连接并读取存档。",
        LegacyWindowDiagnosticCode.SaveListNotFound => "未找到带有 ID、存档标题和最后登录时间的公开存档列表，请在原程序打开存档界面后重试。",
        LegacyWindowDiagnosticCode.SaveListAmbiguous => "找到多个相同结构的存档列表，无法安全确定来源，请调整原程序界面后重试。",
        LegacyWindowDiagnosticCode.SaveListUnreadable => "未能完整读取原程序存档列表，请等待列表加载完成后重新连接。",
        LegacyWindowDiagnosticCode.WindowChanged => "原程序窗口已关闭或被替换，造梦行囊连接已清除，请重新连接。",
        LegacyWindowDiagnosticCode.ConnectionRequired => "造梦行囊尚未连接原程序，请先点击连接原程序。",
        LegacyWindowDiagnosticCode.SelectionUnsupported => "请在原程序中手动双击目标存档并确认进入；窗口桥暂不支持可靠的进入确认，造梦行囊会保持未选定。",
        LegacyWindowDiagnosticCode.AwaitingTargetSelection => "请先在原程序单击目标存档；造梦行囊确认选中后，再双击该存档并手动处理进入确认弹窗。",
        LegacyWindowDiagnosticCode.AwaitingManualEntry => "请在原程序双击目标存档并手动确认进入，造梦行囊正在等待新的进入成功提示。",
        LegacyWindowDiagnosticCode.EntryConfirmed => "已通过原程序当前选中行及新的进入成功提示确认存档。资源读取和真实任务执行尚未开放。",
        LegacyWindowDiagnosticCode.EntryProofUnavailable => "未能可靠确认进入存档：选中行、存档内容或只读输出来源不可确认或已变化。请重新选择，造梦行囊保持未选定。",
        LegacyWindowDiagnosticCode.Cancelled => "窗口读取已取消，请重新连接以确认当前账号。",
        LegacyWindowDiagnosticCode.TimedOut => "原程序窗口读取超时，请确认原程序能够响应后重试。",
        LegacyWindowDiagnosticCode.Disposed => "窗口桥已关闭。",
        _ => "无法读取原程序公开界面，请确认原程序能够响应后重新连接。"
    };

    private long BeginRequest(CancellationToken callerToken)
    {
        callerToken.ThrowIfCancellationRequested();
        lock (stateLock)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return ++latestRequest;
        }
    }

    private Task<T> ReadAsync<T>(Func<Operation, Counts, T> read, CancellationToken callerToken)
        => ReadForRequestAsync(BeginRequest(callerToken), read, callerToken);

    private async Task<T> ReadForRequestAsync<T>(long request, Func<Operation, Counts, T> read, CancellationToken callerToken)
    {
        callerToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        timeout.CancelAfter(readTimeout);
        var operation = new Operation(request, timeout.Token);
        var counts = new Counts();
        var worker = Task.Run(async () =>
        {
            await readerGate.WaitAsync(operation.Token).ConfigureAwait(false);
            try
            {
                EnsureCurrent(operation);
                if (!Available) throw new BridgeReadException(LegacyWindowDiagnosticCode.PlatformUnsupported);
                return read(operation, counts);
            }
            catch (BridgeReadException failure)
            {
                if (failure.ClearConnection) ClearConnection(operation);
                Publish(operation, failure.Code, counts);
                if (failure.Code is LegacyWindowDiagnosticCode.SelectionUnsupported or LegacyWindowDiagnosticCode.EntryProofUnavailable)
                    throw new NotSupportedException(HintFor(failure.Code));
                if (failure.Code is LegacyWindowDiagnosticCode.AccountChanged or LegacyWindowDiagnosticCode.WindowChanged)
                    throw new GameAccountSessionExpiredException();
                throw new InvalidOperationException(HintFor(failure.Code));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception)
            {
                ClearConnection(operation);
                Publish(operation, LegacyWindowDiagnosticCode.UiReadFailed, counts);
                // Exception messages from external UI providers must never escape into logs.
                throw new InvalidOperationException(HintFor(LegacyWindowDiagnosticCode.UiReadFailed));
            }
            finally { readerGate.Release(); }
        }, CancellationToken.None);
        try { return await worker.WaitAsync(operation.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            lock (stateLock)
            {
                if (disposed || request != latestRequest) throw new OperationCanceledException(callerToken);
            }
            ClearConnectionIfCurrent(operation.Request);
            PublishIfCurrent(operation.Request,
                callerToken.IsCancellationRequested ? LegacyWindowDiagnosticCode.Cancelled : LegacyWindowDiagnosticCode.TimedOut,
                new());
            // The worker retains the serialization gate if an external UIA provider is stuck.
            // Future callers can still time out, and logout can always detach local state.
            _ = worker.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            if (callerToken.IsCancellationRequested) throw new OperationCanceledException(callerToken);
            throw new TimeoutException(HintFor(LegacyWindowDiagnosticCode.TimedOut));
        }
    }

    private LegacyUiProjectionResult ReadBoundProjection(Connection binding, GameAccountIdentity account, Operation operation, Counts counts)
    {
        var target = DiscoverTarget(operation, counts);
        if (target != binding.Target) throw new BridgeReadException(LegacyWindowDiagnosticCode.WindowChanged);
        var snapshot = ReadProjection(binding, operation, counts);
        if (!SameAccount(snapshot.Account, account)) throw new BridgeReadException(LegacyWindowDiagnosticCode.AccountChanged);
        return snapshot;
    }

    private LegacyUiProjectionResult ReadProjection(Connection binding, Operation operation, Counts counts)
        => ReadStableProjection(binding, operation, counts).Projection;

    private StableProjection ReadStableProjection(Connection binding, Operation operation, Counts counts)
    {
        var first = ReadPublicSnapshot(binding, operation, counts);
        var second = ReadPublicSnapshot(binding, operation, counts);
        if (first.ListHandle != second.ListHandle)
            throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
        var result = ProjectStableSnapshots(first.Input, second.Input);
        counts.AcceptedSaves = result.Saves.Count;
        EnsureCurrent(operation);
        return new(second.ListHandle, result);
    }

    private EntryObservation? ReadEntryObservation(Connection binding, GameAccountIdentity account, Operation operation, Counts counts)
    {
        var target = binding.Target;
        EnsureTarget(target, operation);
        if (!IsWindowEnabled(target.Handle)) return null;
        try
        {
            if (DiscoverTarget(operation, counts, allowDisabled: true) != target)
                throw new BridgeReadException(LegacyWindowDiagnosticCode.WindowChanged);
            if (!IsWindowEnabled(target.Handle)) return null;
            var before = ReadStableProjection(binding, operation, counts);
            if (!SameAccount(before.Projection.Account, account))
                throw new BridgeReadException(LegacyWindowDiagnosticCode.AccountChanged);
            if (!IsWindowEnabled(target.Handle)) return null;
            int selectedBefore = ReadSelectedRow(before.ListHandle, target, operation);
            var output = FindOutputControl(target, operation, counts);
            string text = ReadVisibleOutput(target, output, operation);
            var after = ReadStableProjection(binding, operation, counts);
            if (!IsWindowEnabled(target.Handle)) return null;
            if (!SameAccount(after.Projection.Account, account))
                throw new BridgeReadException(LegacyWindowDiagnosticCode.AccountChanged);
            int selectedAfter = ReadSelectedRow(after.ListHandle, target, operation);
            if (before.ListHandle != after.ListHandle || selectedBefore != selectedAfter
                || !before.Projection.Saves.SequenceEqual(after.Projection.Saves)
                || before.Projection.RowIndices.Any(pair => !after.Projection.RowIndices.TryGetValue(pair.Key, out int row) || row != pair.Value)
                || FindOutputControl(target, operation, counts) != output
                || ReadSelectedRow(after.ListHandle, target, operation) != selectedAfter)
                throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
            GameSaveKey? selected = selectedAfter < 0 ? null : after.Projection.RowIndices
                .Where(pair => pair.Value == selectedAfter).Select(pair => pair.Key).SingleOrDefault();
            EnsureTarget(target, operation);
            EnsureCurrent(operation);
            return new(after.ListHandle, after.Projection, selected, output, text);
        }
        catch (BridgeReadException failure) when (failure.Code is not
            (LegacyWindowDiagnosticCode.AccountChanged or LegacyWindowDiagnosticCode.WindowChanged))
        {
            EnsureTarget(target, operation);
            if (!IsWindowEnabled(target.Handle)) return null;
            throw new BridgeReadException(failure.Code, clearConnection: false);
        }
        catch (Exception failure) when (failure is not BridgeReadException and not OperationCanceledException)
        {
            EnsureTarget(target, operation);
            if (!IsWindowEnabled(target.Handle)) return null;
            throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
        }
    }

    private static bool SameEntrySource(EntryProof proof, GameSaveDescriptor descriptor, int row, EntryObservation observed)
        => proof.Descriptor == descriptor && proof.Row == row && proof.ListHandle == observed.ListHandle
            && proof.OutputControl == observed.OutputControl;

    private static int ReadSelectedRow(nint list, WindowTarget target, Operation operation)
    {
        EnsureListControl(list, target, operation);
        int first = ReadNextSelectedRow(list, nuint.MaxValue);
        if (first >= 0 && ReadNextSelectedRow(list, (nuint)first) >= 0)
            throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
        EnsureListControl(list, target, operation);
        return first;
    }

    private static int ReadNextSelectedRow(nint list, nuint previous)
    {
        if (SendMessageTimeout(list, LvmGetNextItem, previous, (nint)LvniSelected,
            AbortIfHung, MessageTimeoutMilliseconds, out nuint result) == 0)
            throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
        int row = unchecked((int)result);
        if (row is < -1 or >= MaximumRows)
            throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
        return row;
    }

    private static void EnsureListControl(nint list, WindowTarget target, Operation operation)
    {
        operation.Token.ThrowIfCancellationRequested();
        GetWindowThreadProcessId(list, out uint processId);
        if (!IsWindow(list) || !IsWindowVisible(list) || !IsChild(target.Handle, list)
            || processId != target.ProcessId || !ReadClassName(list).Equals("SysListView32", StringComparison.OrdinalIgnoreCase))
            throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
    }

    private static NativeControl FindOutputControl(WindowTarget target, Operation operation, Counts counts)
    {
        var candidates = EnumerateChildren(target, operation, counts)
            .Where(control => IsOutputControl(target, control)).ToArray();
        if (candidates.Length != 1)
            throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
        return candidates[0];
    }

    private static bool IsOutputControl(WindowTarget target, NativeControl control)
    {
        if (!IsOutputClass(control.ClassName) || !IsWindow(control.Handle) || !IsWindowVisible(control.Handle)
            || !IsChild(target.Handle, control.Handle)) return false;
        GetWindowThreadProcessId(control.Handle, out uint processId);
        if (processId != target.ProcessId || !ReadClassName(control.Handle).Equals(control.ClassName, StringComparison.OrdinalIgnoreCase)) return false;
        long style = (IntPtr.Size == 8 ? GetWindowLongPtr(control.Handle, GwlStyle).ToInt64() : GetWindowLong(control.Handle, GwlStyle));
        if (!HasOutputStyles(style)) return false;
        return GetWindowRect(target.Handle, out var window) && GetWindowRect(control.Handle, out var output)
            && IsRightSideOutputRegion(window, output);
    }

    private static bool IsRightSideOutputRegion(NativeRectangle window, NativeRectangle output)
        => window.Right > window.Left && window.Bottom > window.Top
            && output.Right > output.Left && output.Bottom > output.Top
            && output.Left >= window.Left + ((long)window.Right - window.Left) / 2
            && output.Right <= window.Right && output.Top >= window.Top && output.Bottom <= window.Bottom;

    private static bool HasOutputStyles(long style)
        => (style & (EsMultiline | EsReadOnly)) == (EsMultiline | EsReadOnly) && (style & EsPassword) == 0;

    private static bool IsOutputClass(string className)
        => className.Equals("Edit", StringComparison.OrdinalIgnoreCase)
            || className.Equals("RichEdit", StringComparison.OrdinalIgnoreCase)
            || className.Equals("RichEdit20W", StringComparison.OrdinalIgnoreCase)
            || className.Equals("RichEdit20A", StringComparison.OrdinalIgnoreCase)
            || className.Equals("RICHEDIT50W", StringComparison.OrdinalIgnoreCase);

    private static string ReadVisibleOutput(WindowTarget target, NativeControl control, Operation operation)
    {
        // Never query text from a candidate until its right-side geometry, native class,
        // process, multiline/read-only styles, and lack of a password mask are verified.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            EnsureOutputControl(target, control, operation);
            if (SendMessageTimeout(control.Handle, WmGetTextLength, 0, 0, AbortIfHung,
                MessageTimeoutMilliseconds, out nuint length) == 0 || length > LegacyEntryConfirmation.MaximumOutputLength)
                throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
            var text = new StringBuilder((int)length + 1);
            EnsureOutputControl(target, control, operation);
            if (SendMessageTimeoutText(control.Handle, WmGetText, (nuint)text.Capacity, text, AbortIfHung,
                MessageTimeoutMilliseconds, out nuint copied) == 0)
                throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
            EnsureOutputControl(target, control, operation);
            if (SendMessageTimeout(control.Handle, WmGetTextLength, 0, 0, AbortIfHung,
                MessageTimeoutMilliseconds, out nuint afterLength) == 0)
                throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
            if (copied == length && afterLength == length) return text.ToString();
        }
        throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
    }

    private static void EnsureOutputControl(WindowTarget target, NativeControl control, Operation operation)
    {
        operation.Token.ThrowIfCancellationRequested();
        if (!IsOutputControl(target, control)
            || SendMessageTimeout(control.Handle, EmGetPasswordChar, 0, 0, AbortIfHung,
                MessageTimeoutMilliseconds, out nuint passwordCharacter) == 0 || passwordCharacter != 0)
            throw new BridgeReadException(LegacyWindowDiagnosticCode.EntryProofUnavailable, clearConnection: false);
    }

    private PublicSnapshot ReadPublicSnapshot(Connection binding, Operation operation, Counts counts)
    {
        EnsureTarget(binding.Target, operation);
        var controls = EnumerateChildren(binding.Target, operation, counts);
        string before = ReadPublicAccountLabel(controls, operation, counts);
        var candidates = new List<(nint Handle, AutomationElement Element, string[] Headers)>();
        foreach (var control in controls.Where(control => control.ClassName.Equals("SysListView32", StringComparison.OrdinalIgnoreCase)))
        {
            EnsureCurrent(operation);
            try
            {
                var element = AutomationElement.FromHandle(control.Handle);
                if ((uint)element.Current.ProcessId != binding.Target.ProcessId)
                    throw new BridgeReadException(LegacyWindowDiagnosticCode.WindowChanged);
                var headers = ReadHeaders(element, operation);
                if (ExpectedHeaders(headers)) candidates.Add((control.Handle, element, headers));
            }
            catch (Exception failure) when (failure is ElementNotAvailableException or InvalidOperationException or COMException)
            {
                // A different list on this window may not expose a readable provider.
            }
        }
        counts.MatchingSaveLists = candidates.Count;
        if (candidates.Count != 1)
            throw new BridgeReadException(candidates.Count == 0 ? LegacyWindowDiagnosticCode.SaveListNotFound : LegacyWindowDiagnosticCode.SaveListAmbiguous);
        var list = candidates[0];
        int nativeCount = ReadItemCount(list.Handle);
        // Zero native rows can also be the list's initial/loading state. Without an
        // explicit successful-load anchor it is not evidence of an empty account.
        if (nativeCount is <= 0 or > MaximumRows) throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
        counts.VisibleRows = nativeCount;
        var rows = ReadRows(list.Element, nativeCount, operation);
        if (ReadItemCount(list.Handle) != nativeCount
            || !list.Headers.SequenceEqual(ReadHeaders(list.Element, operation), StringComparer.Ordinal))
            throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
        string after = ReadPublicAccountLabel(controls, operation, counts);
        if (!string.Equals(before, after, StringComparison.Ordinal)) throw new BridgeReadException(LegacyWindowDiagnosticCode.AccountChanged);
        EnsureTarget(binding.Target, operation);
        EnsureCurrent(operation);
        return new(list.Handle, new(binding.SessionTag, after, list.Headers, rows));
    }

    // Pure validation kept separate from UI access so synthetic inputs can exercise
    // same-count reloads, reordered columns, and unsuccessful empty-list reads.
    private static LegacyUiProjectionResult ProjectStableSnapshots(LegacyUiProjectionInput first, LegacyUiProjectionInput second)
    {
        if (!string.Equals(first.PublicAccountLabel, second.PublicAccountLabel, StringComparison.Ordinal)
            || !string.Equals(first.SessionTag, second.SessionTag, StringComparison.Ordinal))
            throw new BridgeReadException(LegacyWindowDiagnosticCode.AccountChanged);
        if (!first.Headers.SequenceEqual(second.Headers, StringComparer.Ordinal)
            || first.Rows.Count != second.Rows.Count || second.Rows.Count == 0
            || first.Rows.Where((row, index) => row.RowIndex != second.Rows[index].RowIndex
                || !row.Cells.SequenceEqual(second.Rows[index].Cells, StringComparer.Ordinal)).Any())
            throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
        LegacyUiProjectionResult result;
        try
        {
            result = LegacyUiProjection.Project(second);
        }
        catch (InvalidDataException) { throw new BridgeReadException(LegacyWindowDiagnosticCode.AccountLabelUnverified); }
        int idColumn = Array.FindIndex(second.Headers.ToArray(), header => header.Trim().Equals("ID", StringComparison.OrdinalIgnoreCase));
        int titleColumn = Array.FindIndex(second.Headers.ToArray(), header => header.Trim() == "存档标题");
        var acceptedRows = result.RowIndices.Values.ToHashSet();
        var slots = new HashSet<int>();
        for (int index = 0; index < second.Rows.Count; index++)
        {
            var row = second.Rows[index];
            if (row.RowIndex != index || row.Cells.Count != 3
                || row.Cells.Any(cell => cell.Length > 1024 || cell.Any(char.IsControl))
                || !int.TryParse(row.Cells[idColumn].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int slot)
                || slot < 0 || !slots.Add(slot))
                throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
            // Filtering malformed/loading rows must not turn an incomplete read into a
            // successful empty or partial list. Only a named empty slot may be omitted.
            if (!acceptedRows.Contains(row.RowIndex) && row.Cells[titleColumn].Trim() is not
                ("此位置无存档数据" or "无存档" or "空槽" or "空存档" or "空白"))
                throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
        }
        return result;
    }

    private WindowTarget DiscoverTarget(Operation operation, Counts counts, bool allowDisabled = false)
    {
        var handles = new List<nint>();
        EnumWindows((handle, _) =>
        {
            if (IsWindowVisible(handle) && string.Equals(ReadCaption(handle), OriginalMainWindowTitle, StringComparison.Ordinal))
                handles.Add(handle);
            return true;
        }, 0);
        var matches = new List<WindowTarget>();
        foreach (nint handle in handles)
        {
            EnsureCurrent(operation);
            GetWindowThreadProcessId(handle, out uint processId);
            if (TryProcessIdentity(processId, out string? fileName, out long created)
                && string.Equals(fileName, OriginalExecutableName, StringComparison.OrdinalIgnoreCase))
                matches.Add(new(handle, processId, created));
        }
        counts.MatchingWindows = matches.Count;
        if (matches.Count != 1)
            throw new BridgeReadException(matches.Count == 0 ? LegacyWindowDiagnosticCode.WindowNotFound : LegacyWindowDiagnosticCode.WindowAmbiguous);
        if (!allowDisabled && !IsWindowEnabled(matches[0].Handle)) throw new BridgeReadException(LegacyWindowDiagnosticCode.OriginalDialogOpen);
        EnsureTarget(matches[0], operation);
        return matches[0];
    }

    private static List<NativeControl> EnumerateChildren(WindowTarget target, Operation operation, Counts counts)
    {
        var controls = new List<NativeControl>();
        bool overflow = false;
        EnumChildWindows(target.Handle, (handle, _) =>
        {
            if (controls.Count >= MaximumControls) { overflow = true; return false; }
            GetWindowThreadProcessId(handle, out uint processId);
            if (processId == target.ProcessId && IsWindowVisible(handle))
            {
                string className = ReadClassName(handle);
                controls.Add(new(handle, className, processId));
                counts.Classes.Add(className);
            }
            return !operation.Token.IsCancellationRequested;
        }, 0);
        operation.Token.ThrowIfCancellationRequested();
        if (overflow) throw new BridgeReadException(LegacyWindowDiagnosticCode.UiReadFailed);
        counts.ChildControls = controls.Count;
        return controls;
    }

    private static string ReadPublicAccountLabel(IReadOnlyList<NativeControl> controls, Operation operation, Counts counts)
    {
        // Restrict WM_GETTEXT to Static/Label controls. In particular, never query Edit
        // controls, their ValuePattern, password state, or arbitrary UIA descendant names.
        var labels = new List<(NativeControl Control, string Text)>();
        foreach (var control in controls.Where(control => IsPublicLabelClass(control.ClassName)))
        {
            operation.Token.ThrowIfCancellationRequested();
            labels.Add((control, ReadLabelText(control)));
        }
        counts.PublicLabelControls = labels.Count;
        var lines = new List<string>();
        foreach (var label in labels)
        {
            foreach (string raw in label.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (SignedOutStatus.IsMatch(line)) throw new BridgeReadException(LegacyWindowDiagnosticCode.AccountLabelUnverified);
                var match = PublicAccountLine.Match(line);
                if (!match.Success) continue; // License/binding UID and expiry labels are never account identity.
                if (match.Groups[1].Value == "当前账号" && match.Groups[2].Value.Trim() is "未登录" or "已退出" or "离线")
                    throw new BridgeReadException(LegacyWindowDiagnosticCode.AccountLabelUnverified);
                // Require the public field and value in the same label. Guessing from
                // nearby numeric labels could accidentally use the software license UID.
                lines.Add(line);
            }
        }
        if (!lines.Any(line => line.StartsWith("当前登录", StringComparison.Ordinal)))
            throw new BridgeReadException(LegacyWindowDiagnosticCode.AccountLabelUnverified);
        return string.Join('\n', lines.Order(StringComparer.Ordinal));
    }

    private static string[] ReadHeaders(AutomationElement list, Operation operation)
    {
        operation.Token.ThrowIfCancellationRequested();
        if (list.TryGetCurrentPattern(TablePattern.Pattern, out object tableObject))
        {
            var headers = ((TablePattern)tableObject).Current.GetColumnHeaders();
            if (headers.Length == 3) return headers.Select(ReadPublicElementName).ToArray();
        }
        var items = list.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.HeaderItem));
        if (items.Count != 3) return [];
        return items.Cast<AutomationElement>().Select(ReadPublicElementName).ToArray();
    }

    private static IReadOnlyList<LegacyUiSaveRow> ReadRows(AutomationElement list, int count, Operation operation)
    {
        if (count == 0) return Array.Empty<LegacyUiSaveRow>();
        var rows = new List<LegacyUiSaveRow>(count);
        if (list.TryGetCurrentPattern(GridPattern.Pattern, out object gridObject))
        {
            var grid = (GridPattern)gridObject;
            if (grid.Current.ColumnCount != 3 || grid.Current.RowCount != count)
                throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
            for (int row = 0; row < count; row++)
            {
                operation.Token.ThrowIfCancellationRequested();
                rows.Add(new(row, Array.AsReadOnly(Enumerable.Range(0, 3)
                    .Select(column => ReadPublicElementName(grid.GetItem(row, column))).ToArray())));
            }
            return rows.AsReadOnly();
        }
        var items = list.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
        if (items.Count != count) throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
        for (int row = 0; row < items.Count; row++)
        {
            operation.Token.ThrowIfCancellationRequested();
            var item = items[row];
            var textItems = item.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
            string[] cells = textItems.Cast<AutomationElement>().Select(ReadPublicElementName).ToArray();
            if (cells.Length == 2) cells = [ReadPublicElementName(item), .. cells];
            if (cells.Length == 0) cells = ReadPublicElementName(item).Split('\t');
            if (cells.Length != 3) throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
            rows.Add(new(row, Array.AsReadOnly(cells)));
        }
        return rows.AsReadOnly();
    }

    private static string ReadPublicElementName(AutomationElement element)
    {
        if (element.Current.IsPassword || element.Current.ControlType == ControlType.Edit)
            throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
        string name = element.Current.Name;
        if (name.Length > MaximumPublicText) throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
        return name;
    }

    private static bool ExpectedHeaders(IReadOnlyList<string> headers)
        => headers.Count == 3 && headers.Count(value => value.Trim().Equals("ID", StringComparison.OrdinalIgnoreCase)) == 1
            && headers.Count(value => value.Trim() == "存档标题") == 1
            && headers.Count(value => value.Trim() is "最后登录时间" or "最后登陆时间") == 1;

    private Connection RequireConnection(GameAccountIdentity account, Operation operation)
    {
        EnsureCurrent(operation);
        lock (stateLock)
        {
            if (connection?.Account is null) throw new BridgeReadException(LegacyWindowDiagnosticCode.ConnectionRequired);
            if (!SameAccount(connection.Account, account)) throw new BridgeReadException(LegacyWindowDiagnosticCode.AccountChanged);
            return connection;
        }
    }

    private void CommitConnection(Operation operation, Connection binding)
    {
        lock (stateLock) { EnsureCurrent(operation); connection = binding; }
    }

    private void ClearConnection(Operation operation)
    {
        EnsureCurrent(operation);
        ClearConnectionIfCurrent(operation.Request);
    }

    private void ClearConnectionIfCurrent(long request)
    {
        lock (stateLock)
        {
            if (request != latestRequest) return;
            connection = null;
            ClearEntryProofLocked();
        }
    }

    private void ClearEntryProofIfCurrent(long request)
    {
        lock (stateLock) { if (request == latestRequest) ClearEntryProofLocked(); }
    }

    private void ClearEntryProofLocked()
    {
        confirmedEntry?.Tracker.Dispose();
        confirmedEntry = null;
    }

    private void EnsureCurrent(Operation operation)
    {
        operation.Token.ThrowIfCancellationRequested();
        lock (stateLock)
        {
            if (disposed || operation.Request != latestRequest) throw new OperationCanceledException(operation.Token);
        }
    }

    private static void EnsureTarget(WindowTarget target, Operation operation)
    {
        operation.Token.ThrowIfCancellationRequested();
        GetWindowThreadProcessId(target.Handle, out uint processId);
        if (!IsWindow(target.Handle) || !IsWindowVisible(target.Handle) || processId != target.ProcessId
            || !string.Equals(ReadCaption(target.Handle), OriginalMainWindowTitle, StringComparison.Ordinal)
            || !TryProcessIdentity(processId, out string? name, out long created)
            || created != target.Created || !string.Equals(name, OriginalExecutableName, StringComparison.OrdinalIgnoreCase))
            throw new BridgeReadException(LegacyWindowDiagnosticCode.WindowChanged);
    }

    private void Publish(Operation operation, LegacyWindowDiagnosticCode code, Counts counts)
    {
        EnsureCurrent(operation);
        PublishIfCurrent(operation.Request, code, counts);
    }

    private void PublishIfCurrent(long request, LegacyWindowDiagnosticCode code, Counts counts)
    {
        LegacyWindowDiagnostics value;
        lock (stateLock)
        {
            if (disposed || request != latestRequest) return;
            diagnostics = value = MakeDiagnostics(code, counts);
        }
        var subscribers = DiagnosticsChanged;
        if (subscribers is null) return;
        foreach (Action<LegacyWindowDiagnostics> subscriber in subscribers.GetInvocationList())
        {
            try { subscriber(value); }
            catch (Exception) { /* A UI observer cannot change the bridge result. */ }
        }
    }

    private static LegacyWindowDiagnostics MakeDiagnostics(LegacyWindowDiagnosticCode code, Counts counts)
        => new(DateTimeOffset.UtcNow, code, counts.MatchingWindows, counts.ChildControls, counts.PublicLabelControls,
            counts.MatchingSaveLists, counts.VisibleRows, counts.AcceptedSaves,
            new ReadOnlyCollection<string>(counts.Classes.Order(StringComparer.Ordinal).ToArray()));
    private static bool SameAccount(GameAccountIdentity first, GameAccountIdentity second)
        => first.ProviderId == second.ProviderId && first.AccountId == second.AccountId;
    private static bool IsPublicLabelClass(string className)
        => className.Equals("Static", StringComparison.OrdinalIgnoreCase) || className.Equals("Label", StringComparison.OrdinalIgnoreCase);

    private static string ReadLabelText(NativeControl control)
    {
        EnsureLabelControl(control);
        if (SendMessageTimeout(control.Handle, WmGetTextLength, 0, 0, AbortIfHung, MessageTimeoutMilliseconds, out nuint length) == 0
            || length > MaximumPublicText) throw new BridgeReadException(LegacyWindowDiagnosticCode.UiReadFailed);
        var text = new StringBuilder((int)length + 1);
        EnsureLabelControl(control);
        if (SendMessageTimeoutText(control.Handle, WmGetText, (nuint)text.Capacity, text, AbortIfHung, MessageTimeoutMilliseconds, out nuint copied) == 0
            || copied != length) throw new BridgeReadException(LegacyWindowDiagnosticCode.UiReadFailed);
        EnsureLabelControl(control);
        if (SendMessageTimeout(control.Handle, WmGetTextLength, 0, 0, AbortIfHung, MessageTimeoutMilliseconds, out nuint afterLength) == 0
            || afterLength != length)
            throw new BridgeReadException(LegacyWindowDiagnosticCode.UiReadFailed);
        return text.ToString();
    }

    private static void EnsureLabelControl(NativeControl control)
    {
        GetWindowThreadProcessId(control.Handle, out uint processId);
        if (!IsWindow(control.Handle) || !IsWindowVisible(control.Handle) || processId != control.ProcessId
            || !IsPublicLabelClass(ReadClassName(control.Handle)))
            throw new BridgeReadException(LegacyWindowDiagnosticCode.WindowChanged);
    }

    private static int ReadItemCount(nint handle)
    {
        if (SendMessageTimeout(handle, LvmGetItemCount, 0, 0, AbortIfHung, MessageTimeoutMilliseconds, out nuint result) == 0
            || result > MaximumRows) throw new BridgeReadException(LegacyWindowDiagnosticCode.SaveListUnreadable);
        return (int)result;
    }

    private static string ReadCaption(nint handle)
    {
        var text = new StringBuilder(513);
        int length = GetWindowText(handle, text, text.Capacity);
        return length < 512 ? text.ToString() : string.Empty;
    }

    private static string ReadClassName(nint handle)
    {
        var text = new StringBuilder(257);
        return GetClassName(handle, text, text.Capacity) > 0 ? text.ToString() : string.Empty;
    }

    private static bool TryProcessIdentity(uint processId, out string? fileName, out long created)
    {
        fileName = null;
        created = 0;
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process.IsInvalid) return false;
        var path = new StringBuilder(32768);
        uint capacity = (uint)path.Capacity;
        if (!QueryFullProcessImageName(process, 0, path, ref capacity)
            || !GetProcessTimes(process, out var creation, out _, out _, out _)) return false;
        fileName = Path.GetFileName(path.ToString());
        created = ((long)creation.High << 32) | creation.Low;
        return true;
    }

    private sealed record WindowTarget(nint Handle, uint ProcessId, long Created);
    private sealed record Connection(WindowTarget Target, string SessionTag, GameAccountIdentity? Account);
    private sealed record NativeControl(nint Handle, string ClassName, uint ProcessId);
    private sealed record PublicSnapshot(nint ListHandle, LegacyUiProjectionInput Input);
    private sealed record StableProjection(nint ListHandle, LegacyUiProjectionResult Projection);
    private sealed record EntryProof(GameSaveDescriptor Descriptor, int Row, nint ListHandle,
        NativeControl OutputControl, LegacyEntryConfirmation Tracker);
    // Avoid a record-generated ToString that could accidentally include the output buffer.
    private sealed class EntryObservation(nint listHandle, LegacyUiProjectionResult projection,
        GameSaveKey? selectedRow, NativeControl outputControl, string output)
    {
        public nint ListHandle { get; } = listHandle;
        public LegacyUiProjectionResult Projection { get; } = projection;
        public GameSaveKey? SelectedRow { get; } = selectedRow;
        public NativeControl OutputControl { get; } = outputControl;
        public string Output { get; } = output;
    }
    private sealed record Operation(long Request, CancellationToken Token);
    private sealed class Counts
    {
        public int MatchingWindows, ChildControls, PublicLabelControls, MatchingSaveLists, VisibleRows, AcceptedSaves;
        public HashSet<string> Classes { get; } = new(StringComparer.Ordinal);
    }
    private sealed class BridgeReadException(LegacyWindowDiagnosticCode code, bool clearConnection = true) : Exception
    {
        public LegacyWindowDiagnosticCode Code { get; } = code;
        public bool ClearConnection { get; } = clearConnection;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileTime { public uint Low, High; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle { public int Left, Top, Right, Bottom; }
    private delegate bool EnumWindowCallback(nint handle, nint parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowCallback callback, nint parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(nint parent, EnumWindowCallback callback, nint parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint handle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowEnabled(nint handle);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(nint handle, out NativeRectangle rectangle);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint handle, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint handle, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
    private static extern int GetWindowText(nint handle, StringBuilder text, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
    private static extern int GetClassName(nint handle, StringBuilder text, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(nint handle, uint message, nuint wParam, nint lParam, uint flags, uint timeout, out nuint result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeoutText(nint handle, uint message, nuint wParam, StringBuilder text, uint flags, uint timeout, out nuint result);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out NativeFileTime created, out NativeFileTime exited, out NativeFileTime kernel, out NativeFileTime user);
}
