using System.Text.Json;

namespace DreamAssistant.Core;

public static class ItemIconCatalog
{
    private static readonly Lazy<Dictionary<uint,uint>> ids=new(()=>
    {
        using var source=typeof(ItemIconCatalog).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.item-icons.json")
            ?? throw new InvalidDataException("未找到道具图片编号表。");
        return JsonSerializer.Deserialize<Dictionary<uint,uint>>(source)!;
    });
    public static uint? Find(uint itemId)=>ids.Value.TryGetValue(itemId,out uint id) ? id : null;
    private static readonly Lazy<Dictionary<uint,string>> portraits=new(()=>LocalGameTables.Read<Dictionary<uint,string>>("companion-icons"));
    public static string? PortraitName(uint id)=>portraits.Value.GetValueOrDefault(id);
    public static int PortraitCount=>portraits.Value.Count;
    private static readonly Lazy<Dictionary<uint,uint>> gear=new(()=>LocalGameTables.Read<Dictionary<uint,uint>>("gear-icons"));
    public static uint? Gear(uint id)=>gear.Value.TryGetValue(id,out var resource) ? resource : null;
    public static int GearCount=>gear.Value.Count;
    public static int Count=>ids.Value.Count;
}
