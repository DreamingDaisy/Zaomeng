using System.Text.Json;

namespace DreamAssistant.Core;

public static class ItemDisplayNames
{
    private static readonly Lazy<Dictionary<uint, string>> Names = new(Load);

    public static string Get(uint itemId, string fallback) => Names.Value.TryGetValue(itemId, out var name) ? name : fallback;

    private static Dictionary<uint, string> Load()
    {
        using var stream = typeof(ItemDisplayNames).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.item-names.json")
            ?? throw new InvalidDataException("未找到内置物品名称表。");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("items").Deserialize<Dictionary<uint, string>>()
            ?? throw new InvalidDataException("内置物品名称表为空。");
    }
}
