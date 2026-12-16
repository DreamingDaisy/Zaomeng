using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreamAssistant.Core;

public sealed record MaterialDrop(uint ItemId, string Name, int Quantity)
{
    [JsonIgnore]
    public string DisplayName => ItemDisplayNames.Get(ItemId, Name);
}
public sealed record MaterialTrialReply(Guid RunId, string Status, string? Error, int? RewardRows,
    IReadOnlyList<MaterialDrop>? Drops = null, long? PointsSpent = 0, string PointStatus = "free", bool PartialDropDetails = false);

public static class MaterialDropDetails
{
    public static bool Valid(IReadOnlyList<MaterialDrop>? drops) => drops is null ||
        drops.Count <= 128 && drops.All(d => d is not null && d.ItemId > 0 &&
            !string.IsNullOrWhiteSpace(d.Name) && d.Name.Length <= 96 && !d.Name.Any(char.IsControl) &&
            d.Quantity is > 0 and <= 10000) && drops.Sum(d => (long)d.Quantity) <= 10000 &&
        drops.Select(d => d.ItemId).Distinct().Count() == drops.Count;
}

// Deliberately small first live capability. Does not silently reinterpret a
// configured batch as a single run, or support currency/clear options it ignores.
public static class MaterialTrialCapability
{
    public const uint OriginalControl = 0x16276fa8;
    public static string? Blocker(TaskInstance task)
    {
        return DungeonExecutionCatalog.Blocker(task);
    }
}

// No account, token, server object identity, balance or raw payload on disk.
// A crash or exit with an unfinished run must remain uncertain after restart.
public sealed record MaterialRunRecord(Guid RunId, DateTimeOffset StartedAt, DateTimeOffset? EndedAt,
    string Status, string Stage, bool Attempted, bool Confirmed, string? Reason, int? RewardRows,
    IReadOnlyList<MaterialDrop>? Drops = null, string MapName = "幽都鬼城", Guid? BatchId = null, int Round = 1, bool DoNotClear = true, Guid? TaskId = null, int DropProjectionVersion = 0, int ExpectedPointCost = 0, long? PointsSpent = 0, string PointStatus = "free",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PartialDropDetails = false);

public sealed class MaterialRunJournal
{
    private readonly string path;
    public MaterialRunJournal(string directory) => path = Path.Combine(directory, "material-runs.json");
    public IReadOnlyList<MaterialRunRecord> Read()
    {
        if (!File.Exists(path)) return [];
        if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new InvalidDataException("运行记录过大。");
        var records = JsonSerializer.Deserialize<List<MaterialRunRecord>>(File.ReadAllText(path), JsonFormat.Options)
            ?? throw new InvalidDataException("运行记录无效。");
        if (records.Count > 100 || records.Any(r => r is null || r.RunId == Guid.Empty ||
            r.Status is not ("running" or "completed" or "rejected" or "uncertain") ||
            r.Confirmed && (r.Status != "completed" || r.EndedAt is null) ||
            r.ExpectedPointCost<0 || r.PointsSpent is <0 or >9007199254740991L || r.PointStatus is not ("free" or "pending" or "confirmed" or "unknown" or "mismatch") ||
            !MaterialDropDetails.Valid(r.Drops) || r.Drops is not null && !r.Confirmed || r.PartialDropDetails && r.Drops is not { Count: > 0 }) ||
            records.Select(r => r.RunId).Distinct().Count() != records.Count) throw new InvalidDataException("运行记录无效。");
        return records.Select(r => r.DropProjectionVersion<2 && DungeonExecutionCatalog.HadMissingBossPhase(r.MapName) ? r with {
            Drops=null, PartialDropDetails=false, Reason="旧记录只包含首关的掉落。"
        } : r.DropProjectionVersion == 0 && r.MapName.StartsWith("噩梦", StringComparison.Ordinal) && r.Drops is { Count: 0 } ? r with { Drops = null } : r).Select(r => r.EndedAt is null ? r with { Status = "uncertain", Stage = "interrupted", Confirmed = false, PointsSpent=r.PointStatus=="pending"?null:r.PointsSpent,PointStatus=r.PointStatus=="pending"?"unknown":r.PointStatus, Reason = "上次运行中断，结果未确认。" } : r).ToList();
    }
    public void Write(MaterialRunRecord record)
    {
        if (record.ExpectedPointCost<0 || record.PointsSpent is <0 or >9007199254740991L || record.PointStatus is not ("free" or "pending" or "confirmed" or "unknown" or "mismatch") ||
            !MaterialDropDetails.Valid(record.Drops) || record.Drops is not null && !record.Confirmed || record.PartialDropDetails && record.Drops is not { Count: > 0 })
            throw new InvalidDataException("掉落记录无效。");
        var records = Read().Where(r => r.RunId != record.RunId).Prepend(record).Take(100).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(records, JsonFormat.Options));
        File.Move(path + ".tmp", path, true);
    }
}
