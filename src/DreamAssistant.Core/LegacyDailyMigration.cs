using System.Globalization;
using System.Text.Json;

namespace DreamAssistant.Core;

public enum LegacySettingStatus { Ready, Duplicate, Conflict, Invalid, Unrecognized }

public sealed record LegacySettingResult(int Line, string Label, LegacySettingStatus Status, string? Value = null);
public sealed record LegacyDailyPreview(IReadOnlyList<LegacySettingResult> Rows, RoutinePlan? Plan, int MissingFields,
    IReadOnlyList<ValidationIssue> ValidationIssues);

public static class LegacyDailyMigration
{
    public const int MaxInputLength = 16_000;
    private const uint WeekendControl = 372553732;
    private sealed record Binding(uint ControlId, string[] Keys);
    private sealed record Target(string TaskId, string Label, FieldDefinition? Field);
    private sealed record Entry(int Line, Target Target, int Value, string Display);
    private static readonly Lazy<Binding[]> Bindings = new(Load);

    public static LegacyDailyPreview Preview(Catalog catalog, string input)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(input.Length, MaxInputLength);
        var targets = catalog.Tasks.SelectMany(task => task.Fields.Select(field => (field.OriginalControlId,
            Target: new Target(task.Id, field.Key == "enabled" ? task.Name : $"{task.Name} · {field.Label}", field))))
            .ToDictionary(row => row.OriginalControlId, row => row.Target);
        targets.Add(WeekendControl, new("BTN-370062323", "周末双倍", null));
        var lookup = Bindings.Value.SelectMany(binding => binding.Keys.Select(key => (Key: key, binding.ControlId)))
            .ToDictionary(entry => entry.Key, entry => targets[entry.ControlId], StringComparer.Ordinal);
        if (lookup.Values.Distinct().Count() != targets.Count)
            throw new InvalidDataException("原版字段表与当前任务目录不一致。");

        var results = new List<LegacySettingResult>();
        var entries = new List<Entry>();
        var lines = input.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            int separator = line.IndexOf('=');
            string key = separator > 0 ? line[..separator].Trim() : "";
            if (key.Length > 0 && !key.StartsWith('.')) key = "." + key;
            if (!lookup.TryGetValue(key, out var target))
            {
                results.Add(new(i + 1, "未识别的键或格式", LegacySettingStatus.Unrecognized));
                continue;
            }
            string rawValue = line[(separator + 1)..].Trim();
            if (!int.TryParse(rawValue, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ||
                !TryDisplay(target.Field, value, out string display))
            {
                results.Add(new(i + 1, target.Label, LegacySettingStatus.Invalid));
                continue;
            }
            entries.Add(new(i + 1, target, value, display));
        }

        var plan = DailyExecutionCatalog.CreateCurrentTemplate(catalog);
        var tasks = plan.Tasks.ToDictionary(task => task.DefinitionId, StringComparer.Ordinal);
        int applied = 0;
        foreach (var group in entries.GroupBy(entry => entry.Target))
        {
            var first = group.First();
            if (group.Any(entry => entry.Value != first.Value))
            {
                results.AddRange(group.Select(entry => new LegacySettingResult(entry.Line, entry.Target.Label, LegacySettingStatus.Conflict, entry.Display)));
                continue;
            }
            var task = tasks[first.Target.TaskId];
            if (first.Target.Field is null || first.Target.Field.Key == "enabled") task.Enabled = first.Value == 1;
            else task.Values[first.Target.Field.Key] = first.Value;
            applied++;
            results.Add(new(first.Line, first.Target.Label, LegacySettingStatus.Ready, first.Display));
            results.AddRange(group.Skip(1).Select(entry => new LegacySettingResult(entry.Line, entry.Target.Label, LegacySettingStatus.Duplicate, entry.Display)));
        }

        var issues = new PlanValidator(catalog).Validate(plan);
        bool canSave = applied > 0 && issues.Count == 0 && !results.Any(row => row.Status is LegacySettingStatus.Conflict or LegacySettingStatus.Invalid);
        return new(results.OrderBy(row => row.Line).ToArray(), canSave ? plan : null, targets.Count - applied, issues);
    }

    private static bool TryDisplay(FieldDefinition? field, int value, out string display)
    {
        if (field is null || field.Key == "enabled")
        {
            display = value == 1 ? "开启" : "关闭";
            return value is 0 or 1;
        }
        if (field.Type == "choice")
        {
            var option = field.Options.SingleOrDefault(option => option.Index == value && !option.IsSeparator);
            display = option is null ? "" : $"{option.Text}（编号 {value}）";
            return option is not null;
        }
        display = value.ToString(CultureInfo.InvariantCulture);
        return field.Type == "integer" && value >= 1;
    }

    private static Binding[] Load()
    {
        using var stream = typeof(LegacyDailyMigration).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.legacy-daily-keys.json")
            ?? throw new InvalidDataException("未找到原版日常配置键表。");
        return JsonSerializer.Deserialize<Binding[]>(stream, JsonFormat.Options) is { Length: 76 } bindings ? bindings :
            throw new InvalidDataException("原版日常配置键表不完整。");
    }
}
