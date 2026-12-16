using DreamAssistant.Core;

public static class ShopPreviewChecks
{
    public static void Run(Action<string, Action> check)
    {
        check("shop_all_item_types_and_descriptions_match_local_catalog",()=>
        {
            var offers=ShopPreviewCatalog.Offers;
            Require(offers.Select(o=>o.ItemId).Distinct().Count()==72 &&
                offers.All(o=>o.IconId>0 && o.Category is "材料" or "制作书" or "其他道具" or "宝石" && !string.IsNullOrWhiteSpace(o.Description) &&
                    o.Description!="暂无说明" && o.Matches(o.Category)));
            Require(offers.Count(o=>o.Category=="宝石")==16 && offers.Single(o=>o.ItemId==100201201).Description=="生命 · 配置值 300");
            Require(offers.Count(o=>o.ItemId==105700004 && o.Matches("彤鹤之羽"))==6);
            Require(offers.Where(o=>o.Matches("4101")).All(o=>o.Id.ToString().Contains("4101") || o.ItemId.ToString().Contains("4101") || o.Name.Contains("4101")));
        });
        check("shop_preview_preserves_store_partitions_offer_ids_and_prices", () =>
        {
            var offers = ShopPreviewCatalog.Offers;
            Require(ShopPreviewCatalog.SourceDate == new DateOnly(2026, 11, 14));
            Require(offers.Count == 96 && offers.Count(o => o.Shop == "souls") == 39 &&
                offers.Count(o => o.Shop == "mid-autumn") == 37 && offers.Count(o => o.Shop == "theme") == 20);
            Require(offers.Single(o => o.Id == 4101) is { Shop: "mid-autumn", Price: 160, Quantity: 1 });
            Require(offers.Single(o => o.Id == 13007) is { Shop: "theme", Price: 810, PurchaseLimit: 1, YiPanFlag: true });
            Require(offers.Single(o => o.Id == 13008) is { PurchaseLimit: null, WeeklyLimit: 1 });
            Require(offers.Where(o => o.Shop == "souls" && o.Matches("至臻之火"))
                .Count(o => o.Price == 5_000_000) >= 2);
        });

        check("shop_preview_configuration_windows_keep_timezone_and_both_boundaries", () =>
        {
            var offer = ShopPreviewCatalog.Offers.Single(o => o.Id == 4101);
            var starts = offer.StartsAt ?? throw new InvalidOperationException("Missing sample start");
            var ends = offer.EndsAt ?? throw new InvalidOperationException("Missing sample end");
            Require(ends == new DateTimeOffset(2026, 10, 11, 23, 59, 59, TimeSpan.FromHours(8)) &&
                ends.Offset == TimeSpan.FromHours(8));
            Require(offer.WindowAt(starts.AddSeconds(-1)) == ShopWindowStatus.Scheduled &&
                offer.WindowAt(starts) == ShopWindowStatus.WithinWindow &&
                offer.WindowAt(ends) == ShopWindowStatus.WithinWindow &&
                offer.WindowAt(ends.AddSeconds(1)) == ShopWindowStatus.Expired);
            Require((offer with { ConfiguredClosed = true }).WindowAt(starts) == ShopWindowStatus.Closed &&
                (offer with { StartsAt = null, EndsAt = null }).WindowAt(starts) == ShopWindowStatus.Unspecified);
        });

        check("shop_preview_uses_only_the_currency_of_the_selected_shop", () =>
        {
            var souls = ShopPreviewCatalog.Categories.Single(c => c.Id == "souls");
            var mooncakes = ShopPreviewCatalog.Categories.Single(c => c.Id == "mid-autumn");
            var theme = ShopPreviewCatalog.Categories.Single(c => c.Id == "theme");
            var inventory = new GameInventoryReadback(new("fixture", "fixture", "fixture", "fixture"), DateTimeOffset.UtcNow,
                new(10, 2, [Item(143200001, 13), Item(143200001, 16)]), new(10, 1, [Item(143200009, 200)]), Souls: 0);
            Require(souls.Balance(inventory) == 0 && mooncakes.Balance(inventory) == 29 && theme.Balance(inventory) == 0);
            Require(theme.Balance(inventory with { Items = null }) is null && souls.Balance(inventory with { Souls = null }) is null);
        });

        check("shop_exchange_requires_matching_key_currency_limits_and_window", () =>
        {
            var now = DateTimeOffset.Parse("2026-12-15T00:00:00+08:00");
            var offer = ShopPreviewCatalog.Offers.Single(o => o.Id == 13008);
            var bag = new GameInventoryReadback(new("fixture", "fixture", "fixture", "fixture"), now,
                new(10, 1, [Item(143200009, 80)]), null, WeeklyShopPurchases: new Dictionary<uint, uint>(),
                ShopKeys: new Dictionary<uint,string> { [13008] = Guid.NewGuid().ToString("N") });
            Require(offer.ExchangeBlocker(bag, 1, now) == null);
            Require(offer.ExchangeBlocker(bag, 2, now) != null);
            Require(offer.ExchangeBlocker(bag with { WeeklyShopPurchases=null }, 1, now) != null);
            Require(offer.ExchangeBlocker(bag with { SaleProtected=true }, 1, now) != null);
            Require((offer with { Id=13009 }).ExchangeBlocker(bag, 1, now) != null);
            Require((offer with { Price=81 }).ExchangeBlocker(bag, 1, now) != null);
            Require((offer with { EndsAt=now.AddSeconds(-1) }).ExchangeBlocker(bag, 1, now) != null);
        });
        check("shop_weekly_remaining_uses_item_id_and_preserves_missing_state", () =>
        {
            var offer = ShopPreviewCatalog.Offers.Single(o => o.Id == 13008);
            var inventory = new GameInventoryReadback(new("fixture", "fixture", "fixture", "fixture"),
                DateTimeOffset.UtcNow, null, null);
            Require(offer.RemainingThisWeek(inventory) is null);
            var empty = inventory with { WeeklyShopPurchases = new Dictionary<uint, uint>() };
            Require(offer.RemainingThisWeek(empty) == 1);
            var bought = inventory with { WeeklyShopPurchases = new Dictionary<uint, uint> { [offer.ItemId] = 1 } };
            Require(offer.RemainingThisWeek(bought) == 0);
            Require((offer with { Id = 90000 }).RemainingThisWeek(bought) == 0);
            Require((offer with { WeeklyLimit = null }).RemainingThisWeek(bought) is null);
            var over = inventory with { WeeklyShopPurchases = new Dictionary<uint, uint> { [offer.ItemId] = uint.MaxValue } };
            Require(offer.RemainingThisWeek(over) == 0);
        });

        check("shop_budget_resolves_cost_shortfall_and_configured_limits_independently", () =>
        {
            var offer = ShopPreviewCatalog.Offers.Single(o => o.Id == 13008);
            Require(offer.Preview(3, 80) == new ShopBudget(3, 90, 10, 2, 1));
            Require(offer.Preview(1, null) == new ShopBudget(1, 30, null, null, 1));
            Require(offer.Preview(1, 0) == new ShopBudget(1, 30, 30, 0, 1));
            var larger = offer with { Quantity = 3, Price = long.MaxValue, PurchaseLimit = 5, WeeklyLimit = 9 };
            Require(larger.Preview(10_000, long.MaxValue) ==
                new ShopBudget(30_000, (decimal)long.MaxValue * 10_000, (decimal)long.MaxValue * 9_999, 1, 5));
        });
    }

    private static GameInventoryItem Item(uint id, uint quantity) =>
        new(id, "样例货币", "道具", quantity, "", null, new Dictionary<string, double>());

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Shop preview reference values differ.");
    }
}
