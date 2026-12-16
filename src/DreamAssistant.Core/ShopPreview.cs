using System.Globalization;
using System.Text.Json;

namespace DreamAssistant.Core;

public sealed record ShopCategory(string Id, string Name, string Currency, uint? CurrencyItemId)
{
    public long? Balance(GameInventoryReadback? inventory) => CurrencyItemId is uint itemId
        ? inventory?.Items?.Rows.Where(row => row.ItemId == itemId).Sum(row => (long)row.Quantity)
        : inventory?.Souls;
}

public enum ShopWindowStatus { Unspecified, Scheduled, WithinWindow, Expired, Closed }

public sealed record ShopBudget(long Items, decimal Cost, decimal? Shortfall, long? AffordableBundles, int? ConfiguredLimit);

public sealed record ShopOffer(uint Id, uint ItemId, string Name, string Shop, int Quantity, long Price,
    int? PurchaseLimit, int? WeeklyLimit, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt,
    IReadOnlyList<string> VisibleAfter, IReadOnlyList<string> HiddenAfter, IReadOnlyList<string> ShopLocations,
    bool ConfiguredClosed, bool YiPanFlag)
{
    private static readonly Lazy<Dictionary<uint,string[]>> itemData=new(()=>
    {
        using var stream=typeof(ShopOffer).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.shop-items.json")!;
        using var doc=JsonDocument.Parse(stream);
        return doc.RootElement.GetProperty("items").Deserialize<Dictionary<uint,string[]>>()!;
    });
    private string[]? Info=>itemData.Value.TryGetValue(ItemId,out var info) && info.Length==3 && info[0]==Name ? info : null;
    [System.Text.Json.Serialization.JsonIgnore] public string Category=>Info?[1]??"其他道具";
    [System.Text.Json.Serialization.JsonIgnore] public string Description=>Info?[2]??"暂无说明";
    [System.Text.Json.Serialization.JsonIgnore] public uint? IconId=>ItemIconCatalog.Find(ItemId);
    public ShopWindowStatus WindowAt(DateTimeOffset now) => ConfiguredClosed ? ShopWindowStatus.Closed :
        EndsAt is { } ends && now > ends ? ShopWindowStatus.Expired :
        StartsAt is { } starts && now < starts ? ShopWindowStatus.Scheduled :
        StartsAt is not null || EndsAt is not null ? ShopWindowStatus.WithinWindow : ShopWindowStatus.Unspecified;

    public bool Matches(string query) => Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Category.Contains(query,StringComparison.OrdinalIgnoreCase) ||
        (!query.All(char.IsDigit) && Description.Contains(query,StringComparison.OrdinalIgnoreCase)) ||
        Id.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal) ||
        ItemId.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal);

    public int? RemainingThisWeek(GameInventoryReadback? inventory) =>
        WeeklyLimit is int limit && inventory?.WeeklyShopPurchases is { } purchases
            ? (int)Math.Max(0, (long)limit - purchases.GetValueOrDefault(ItemId))
            : null;

    public string? ExchangeBlocker(GameInventoryReadback? bag, int bundles, DateTimeOffset now)
    {
        if (bundles is < 1 or > ShopPreviewCatalog.MaxBudgetBundles) return "份数无效。";
        if (WindowAt(now) is ShopWindowStatus.Closed or ShopWindowStatus.Scheduled or ShopWindowStatus.Expired)
            return "商品不在配置的可兑换时段。";
        if (bag?.Items == null) return "请进入存档并刷新背包。";
        if (bag.SaleProtected) return "当前存档受保护，请在游戏内处理。";
        if (PurchaseLimit is int limit && bundles > limit) return "超过商品限购上限。";
        if (WeeklyLimit != null)
        {
            if (RemainingThisWeek(bag) is not int remaining) return "本周已购记录未读取。";
            if (bundles > remaining) return "超过本周剩余份数。";
        }
        var shop = ShopPreviewCatalog.Categories.Single(s => s.Id == Shop);
        if (shop.Balance(bag) is not long balance) return "货币余额未读取。";
        if (balance < (decimal)Price * bundles) return $"{shop.Currency}余额不足。";
        return bag.ShopKeys?.ContainsKey(Id) == true ? null : "尚未取得本次兑换凭据，请刷新背包。";
    }

    public ShopBudget Preview(int bundles, long? balance)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bundles, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bundles, ShopPreviewCatalog.MaxBudgetBundles);
        decimal cost = (decimal)Price * bundles;
        int? configuredLimit = PurchaseLimit is int purchase && WeeklyLimit is int weekly ? Math.Min(purchase, weekly) :
            PurchaseLimit ?? WeeklyLimit;
        return new((long)Quantity * bundles, cost, balance is long amount ? Math.Max(0, cost - amount) : null,
            balance / Price, configuredLimit);
    }
}

public static class ShopPreviewCatalog
{
    public const int MaxBudgetBundles = 10_000;
    public static IReadOnlyList<ShopCategory> Categories { get; } = Array.AsReadOnly<ShopCategory>([
        new("souls", "灵魂商店", "灵魂", null),
        new("mid-autumn", "中秋商店", "月饼", 143200001),
        new("theme", "主题商店", "主题币", 143200009)
    ]);

    private sealed record CatalogData(DateOnly SourceDate, string ShopSha256, IReadOnlyList<ShopOffer> Offers);
    private static readonly Lazy<CatalogData> Embedded = new(Load);
    public static DateOnly SourceDate => Embedded.Value.SourceDate;
    public static string SourceHash => Embedded.Value.ShopSha256;
    public static IReadOnlyList<ShopOffer> Offers => Embedded.Value.Offers;

    private static CatalogData Load()
    {
        using var stream = typeof(ShopPreviewCatalog).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.shop-preview.json")
            ?? throw new InvalidDataException("未找到内置商城配置。");
        var catalog = JsonSerializer.Deserialize<CatalogData>(stream, JsonFormat.Options)
            ?? throw new InvalidDataException("商城配置为空。");
        var categories = Categories.Select(category => category.Id).ToHashSet();
        if (catalog.SourceDate == default || catalog.ShopSha256 is not { Length: 64 } ||
            catalog.Offers is not { Count: > 0 } || catalog.Offers.Any(offer => offer is null ||
                offer.Id == 0 || offer.ItemId == 0 || string.IsNullOrWhiteSpace(offer.Name) ||
                !categories.Contains(offer.Shop) || offer.Quantity <= 0 || offer.Price <= 0 ||
                offer.PurchaseLimit is <= 0 || offer.WeeklyLimit is <= 0 || offer.StartsAt > offer.EndsAt ||
                offer.VisibleAfter is null || offer.HiddenAfter is null || offer.ShopLocations is null) ||
            catalog.Offers.Select(offer => offer.Id).Distinct().Count() != catalog.Offers.Count)
            throw new InvalidDataException("商城配置无效。");

        return catalog with { Offers = Array.AsReadOnly(catalog.Offers.ToArray()) };
    }
}
