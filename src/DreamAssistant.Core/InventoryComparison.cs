using System.Text.Json;

namespace DreamAssistant.Core;

public sealed record InventoryQuantityChange(uint ItemId, string Name, string Bag, long Delta);
public sealed record InventoryComparisonRecord(DateTimeOffset BeforeAt, DateTimeOffset AfterAt, IReadOnlyList<InventoryQuantityChange> Changes);

public sealed class InventoryComparisonJournal(string directory, Guid profileId)
{
    private const int Capacity = 50;
    private const int MaximumBytes = 32 * 1024 * 1024;
    private string FilePath => Path.Combine(directory, $"inventory-comparisons-{profileId:N}.json");

    public IReadOnlyList<InventoryComparisonRecord> Read()
    {
        if (!File.Exists(FilePath)) return [];
        using var input = File.OpenRead(FilePath);
        if (input.Length > MaximumBytes) throw new InvalidDataException("背包对账记录过大。");
        var records = JsonSerializer.Deserialize<InventoryComparisonRecord[]>(input, JsonFormat.Options);
        if (records is null || records.Length > Capacity || records.Any(record => !Valid(record)))
            throw new InvalidDataException("背包对账记录格式无效。");
        return records.OrderByDescending(record => record.AfterAt).ToArray();
    }

    public void Write(InventoryComparisonRecord record)
    {
        if (!Valid(record)) throw new InvalidDataException("背包对账结果无效。");
        var records = Read().Where(saved => saved.BeforeAt != record.BeforeAt || saved.AfterAt != record.AfterAt)
            .Append(record).OrderByDescending(saved => saved.AfterAt).Take(Capacity).ToArray();
        Directory.CreateDirectory(directory);
        string temporary = FilePath + ".tmp";
        try
        {
            using (var output = File.Create(temporary))
            {
                JsonSerializer.Serialize(output, records, JsonFormat.Options);
                if (output.Length > MaximumBytes) throw new InvalidDataException("背包对账记录过大。");
            }
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static bool Valid(InventoryComparisonRecord? record) => record is { Changes: { Count: <= 8192 } } &&
        record.BeforeAt != default && record.AfterAt > record.BeforeAt && record.Changes.All(change =>
            change is { ItemId: > 0, Name.Length: > 0 and <= 256, Bag: "道具" or "装备", Delta: not 0 });
}

public static class InventoryComparison
{
    public static bool CanRetainBaseline(GameInventoryReadback baseline, GameSaveKey? connectedSave) =>
        connectedSave is null || baseline.Save == connectedSave;

    public static bool IsComplete(GameInventoryReadback? snapshot) =>
        snapshot is { Items: { } items, Equipment: { } gear } && items.Rows.Count == items.Used && gear.Rows.Count == gear.Used;

    public static IReadOnlyList<InventoryQuantityChange> Compare(GameInventoryReadback before, GameInventoryReadback after)
    {
        if (before.Save != after.Save || after.ObservedAt <= before.ObservedAt || !IsComplete(before) || !IsComplete(after))
            throw new ArgumentException("需使用同一存档先后读取的两份完整背包。");
        return CompareBag("道具", before.Items!, after.Items!).Concat(CompareBag("装备", before.Equipment!, after.Equipment!)).ToArray();
    }

    private static IEnumerable<InventoryQuantityChange> CompareBag(string bag, GameInventoryBag before, GameInventoryBag after)
    {
        var older = Totals(before);
        var newer = Totals(after);
        foreach (uint id in older.Keys.Union(newer.Keys).Order())
        {
            var previous = older.GetValueOrDefault(id);
            var current = newer.GetValueOrDefault(id);
            long delta = current.Quantity - previous.Quantity;
            if (delta != 0) yield return new(id, current.Name ?? previous.Name ?? id.ToString(), bag, delta);
        }
    }

    private static Dictionary<uint, (long Quantity, string Name)> Totals(GameInventoryBag bag) =>
        bag.Rows.GroupBy(item => item.ItemId).ToDictionary(group => group.Key,
            group => (group.Sum(item => (long)item.Quantity), group.First().Name));
}
