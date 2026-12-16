namespace DreamAssistant.Core;

public static class EquipmentOrganization
{
    private static readonly string[] BaseQuality =
        ["普通（白）", "优秀（绿）", "精良（蓝）", "史诗（紫）", "传说（橙）", "邪灵", "神器", "上古", "灵器", "魂器", "深渊"];
    public const string UnknownQuality = "品质未知";
    public static bool IsLegacyBulkQuality(uint? code) => QualityName(code) is
        "普通（白）" or "优秀（绿）" or "精良（蓝）" or "史诗（紫）" or "传说（橙）";
    public static IReadOnlyList<string> QualityOrder { get; } = Array.AsReadOnly(
        BaseQuality.Concat(["冥夜", "血咒", "幽冥", "欲劫", "妄魇", UnknownQuality]).ToArray());

    // PropColor.getColorType groups two-digit variants by their first digit
    // except for 10. The separate four-digit ranges have their own labels.
    public static string QualityName(uint? code) => code switch
    {
        <= 10 => BaseQuality[(int)code.Value],
        >= 11 and <= 99 => BaseQuality[(int)(code.Value / 10)],
        1101 => "冥夜", 1102 => "血咒", 2101 => "幽冥",
        1201 or 1301 => "欲劫", 1202 or 1302 => "妄魇",
        _ => UnknownQuality
    };

    public static string PartName(string? part) => part switch
    {
        "weapon" or "weaponMo" => "第一心法武器",
        "weaponTwo" or "weaponTwoMo" => "第二心法武器",
        "armor" or "armorMo" => "防具",
        "ornament" or "ornamentMo" => "饰品",
        "amulet" => "法宝",
        "armet" => "头盔", "armour" => "铠甲", "glove" => "手套", "caliga" => "战靴",
        "gear" => "护盔", "necklace" => "项圈", "saddle" => "护鞍", "shoe" => "蹄甲",
        _ => "部位未知"
    };
}
