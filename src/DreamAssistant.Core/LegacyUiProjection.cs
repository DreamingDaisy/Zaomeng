using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DreamAssistant.Core;

/// <summary>A zero-based visible list row. Cells contain only public ID/title/time columns.</summary>
public sealed record LegacyUiSaveRow(int RowIndex, IReadOnlyList<string> Cells);

/// <summary>
/// Public text already read from an identified original main window. SessionTag identifies
/// that window lifetime; it must change when the process/window is replaced. This DTO must
/// never contain login edit boxes, passwords, browser storage or authentication material.
/// PublicAccountLabel is the game account label only, not the old software license label.
/// </summary>
public sealed record LegacyUiProjectionInput(
    string SessionTag,
    string PublicAccountLabel,
    IReadOnlyList<string> Headers,
    IReadOnlyList<LegacyUiSaveRow> Rows);

public sealed record LegacyUiProjectionResult(
    GameAccountIdentity Account,
    IReadOnlyList<GameSaveDescriptor> Saves,
    IReadOnlyDictionary<GameSaveKey, int> RowIndices);

/// <summary>
/// Pure projection of visible legacy UI text. It performs no login, UI access or I/O.
/// Its keys address rows within a legacy window context: neither ServerId nor SaveId
/// represents a game server identifier or a server-issued record ID.
/// </summary>
public static class LegacyUiProjection
{
    public const string ProviderId = "legacy-ui-4399";
    public const string ContextNamespace = "legacy-ui-current-context:";
    public const string OpaqueSaveNamespace = "legacy-ui-opaque:";

    private static readonly Regex AccountLine = new(
        @"^(?<field>49用户名|4399用户名|当前账号|当前登录\s*4399\s*UID)\s*[：:]\s*(?<value>.*)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex Uid = new(@"^[0-9]{1,32}$", RegexOptions.CultureInvariant);
    private static readonly Regex Level = new(
        @"(?<![A-Za-z0-9])Lv\.?\s*(?<level>[0-9]{1,10})(?![0-9])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static LegacyUiProjectionResult Project(LegacyUiProjectionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!SafeText(input.SessionTag, 512) || string.IsNullOrWhiteSpace(input.SessionTag))
            throw InvalidSnapshot();

        var account = ParseAccount(input.PublicAccountLabel);
        var columns = ParseHeaders(input.Headers);
        if (input.Rows is null) throw InvalidSnapshot();

        string context = ContextNamespace + Hash(input.SessionTag);
        var candidates = new List<(GameSaveDescriptor Save, int RowIndex)>();
        foreach (var row in input.Rows)
        {
            if (row is null || row.RowIndex < 0 || row.Cells is null || row.Cells.Count != 3
                || row.Cells.Any(cell => !SafeText(cell, 1024))) continue;

            var slotText = row.Cells[columns.Id].Trim();
            var title = row.Cells[columns.Title].Trim();
            if (!int.TryParse(slotText, NumberStyles.None, CultureInfo.InvariantCulture, out int slot)
                || slot < 0 || EmptyOrPlaceholder(title)) continue;

            // The visible slot is used only to scope an opaque handle to this account/window.
            // It is never submitted to a game server as a rid.
            string handle = OpaqueSaveNamespace + Hash(string.Join('\0', input.SessionTag,
                account.AccountId, slot.ToString(CultureInfo.InvariantCulture)));
            var key = new GameSaveKey(account.ProviderId, account.AccountId, context, handle);
            candidates.Add((new(key, slot, title, ReadLevel(title)), row.RowIndex));
        }

        // Ambiguous duplicate slots/row identities cannot be safely selected. Exclude all
        // colliding rows instead of choosing one by order or by character name.
        var duplicateKeys = candidates.GroupBy(row => row.Save.Key)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        var duplicateRows = candidates.GroupBy(row => row.RowIndex)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
        var accepted = candidates.Where(row => !duplicateKeys.Contains(row.Save.Key)
            && !duplicateRows.Contains(row.RowIndex)).ToArray();
        return new(account, Array.AsReadOnly(accepted.Select(row => row.Save).ToArray()),
            new ReadOnlyDictionary<GameSaveKey, int>(accepted.ToDictionary(row => row.Save.Key, row => row.RowIndex)));
    }

    private static GameAccountIdentity ParseAccount(string text)
    {
        if (text is null || text.Length > 4096) throw InvalidSnapshot();
        string? uid = null;
        string? nickname = null;
        string? accountName = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (!SafeText(line, 1024)) throw InvalidSnapshot();
            var match = AccountLine.Match(line);
            if (!match.Success) throw InvalidSnapshot();
            string field = match.Groups["field"].Value;
            string value = match.Groups["value"].Value.Trim();
            if (field.StartsWith("当前登录", StringComparison.Ordinal))
            {
                if (uid is not null || !Uid.IsMatch(value) || value.All(character => character == '0'))
                    throw InvalidSnapshot();
                uid = value;
            }
            else if (field == "当前账号")
            {
                if (!seen.Add("account")) throw InvalidSnapshot();
                accountName = PublicDisplay(value);
            }
            else
            {
                if (!seen.Add("nickname")) throw InvalidSnapshot();
                nickname = PublicDisplay(value);
            }
        }
        if (uid is null) throw InvalidSnapshot();
        return new(ProviderId, uid, nickname ?? accountName ?? $"4399 UID {uid}");
    }

    private static (int Id, int Title) ParseHeaders(IReadOnlyList<string> headers)
    {
        if (headers is null || headers.Count != 3 || headers.Any(header => !SafeText(header, 64)))
            throw InvalidSnapshot();
        var trimmed = headers.Select(header => header.Trim()).ToArray();
        int id = Array.FindIndex(trimmed, value => value.Equals("ID", StringComparison.OrdinalIgnoreCase));
        int title = Array.FindIndex(trimmed, value => value == "存档标题");
        int time = Array.FindIndex(trimmed, value => value is "最后登陆时间" or "最后登录时间");
        if (id < 0 || title < 0 || time < 0 || new[] { id, title, time }.Distinct().Count() != 3)
            throw InvalidSnapshot();
        return (id, title);
    }

    private static string? PublicDisplay(string value) => string.IsNullOrWhiteSpace(value)
        || value is "#用户名" or "#账号" ? null : value;

    private static bool EmptyOrPlaceholder(string value) => string.IsNullOrWhiteSpace(value)
        || value.Contains("此位置无存档数据", StringComparison.Ordinal)
        || value is "无存档" or "空槽" or "空存档" or "空白" or "-" or "--" or "…" or "..."
        || value.StartsWith("正在获取", StringComparison.Ordinal)
        || value.StartsWith("等待获取", StringComparison.Ordinal)
        || value.StartsWith("加载中", StringComparison.Ordinal)
        || value.StartsWith("请选择", StringComparison.Ordinal);

    private static int? ReadLevel(string title)
    {
        var matches = Level.Matches(title);
        return matches.Count == 1 && int.TryParse(matches[0].Groups["level"].Value,
            NumberStyles.None, CultureInfo.InvariantCulture, out int level) ? level : null;
    }

    private static bool SafeText(string? text, int limit) => text is not null && text.Length <= limit
        && !text.Any(character => char.IsControl(character));
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static InvalidDataException InvalidSnapshot() => new("未能确认原程序公开账号标签或存档列表结构，请重新读取。");
}
