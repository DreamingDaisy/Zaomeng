using System.Globalization;
using System.Text.Json;

namespace DreamAssistant.Core;

public sealed record GameInventoryItem(uint ItemId, string Name, string Category, uint Quantity,
    string Description, int? Level, IReadOnlyDictionary<string, double> Attributes, string? ActionKey = null,
    uint? QualityCode = null, string? EquipmentPart = null, bool? Locked = null, IReadOnlyList<uint>? FiveElements = null,
    string? InstanceToken = null, bool Crafted = false, string? DismantleKey = null,
    string? PrimaryRole = null, string? SecondRole = null, string? SecondActionKey = null,
    string? SaleKey = null,uint? SalePrice = null)
{
    public bool ValidPropSale(string bag)
    {
        if(SaleKey==null && SalePrice==null)return true;
        return bag=="items" && ItemId is >=100000000 and <200000000 && SalePrice>0 && Locked!=true &&
            Guid.TryParseExact(SaleKey,"N",out var key) && key!=Guid.Empty &&
            !string.Equals(SaleKey,ActionKey,StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(SaleKey,SecondActionKey,StringComparison.OrdinalIgnoreCase);
    }
    public bool ValidUseRoles(string bag)
    {
        static bool Valid(string? label)=>!string.IsNullOrWhiteSpace(label) &&
            label.Length<=140 && !label.Any(char.IsControl);
        if (PrimaryRole==null && SecondRole==null && SecondActionKey==null) return true;
        if (bag!="items" || !Valid(PrimaryRole) || !Guid.TryParseExact(ActionKey,"N",out var first) || first==Guid.Empty) return false;
        if (SecondRole==null && SecondActionKey==null) return true;
        return Valid(SecondRole) && Guid.TryParseExact(SecondActionKey,"N",out var second) &&
            second!=Guid.Empty && second!=first;
    }

    public static IReadOnlyDictionary<string, string> AttributeNames { get; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>
        {
            ["hpMax"] = "生命", ["mpMax"] = "魔法", ["atk"] = "攻击", ["phyDef"] = "防御",
            ["magRes"] = "魔抗", ["reduceMagDef"] = "破魔", ["hit"] = "命中", ["dodge"] = "闪避",
            ["critical"] = "暴击", ["toughness"] = "韧性", ["lucky"] = "幸运", ["guardian"] = "守护",
            ["reHP"] = "回血", ["reMP"] = "回魔", ["suckBlood"] = "吸血", ["backLash"] = "反伤",
            ["soulCritical"] = "魂击率", ["soulToughness"] = "魂御率", ["soulAtk"] = "灵魂攻击",
            ["soulPhydef"] = "灵魂防御", ["growthRate"] = "成长率", ["xMove"] = "移速",
            ["fatigueMax"] = "疲劳上限", ["reFatigue"] = "疲劳恢复"
        });
}

public sealed record GameInventoryBag(int? Capacity, int Used, IReadOnlyList<GameInventoryItem> Rows)
{
    public int? Remaining => Capacity - Used;
}

public sealed record GameInventoryReadback(GameSaveKey Save, DateTimeOffset ObservedAt,
    GameInventoryBag? Items, GameInventoryBag? Equipment, bool SaleProtected = false, long? Souls = null,
    GameCompanionBag? Pets = null, GameCompanionBag? Mounts = null, GameInventoryBag? Feathers = null,
    IReadOnlyDictionary<uint, uint>? WeeklyShopPurchases = null,
    IReadOnlyDictionary<uint, string>? ShopKeys = null,
    IReadOnlyDictionary<string, CraftTicket>? CraftKeys = null, WestReward? WestReward = null,string? AlchemyEntry=null);

public sealed record WestReward(int Price, long? Remaining, long? Used, long? Points, int? Level,
    bool? Passed, int? Empty, bool Protected, bool Valid, string? Key = null)
{
    public const int Cost = 400;
    public string? Blocker()
    {
        if (!Valid || Price != Cost) return "价格或活动配置不匹配。";
        if (Protected) return "存档受保护，请在游戏内处理。";
        if (Level is null || Passed is null) return "角色等级或通关记录未读全。";
        if (Level < 80 || Passed != true) return "需要主角色达到 80 级并通过不周山。";
        if (Remaining is null || Used is null) return "本周奖励次数未读取，暂不能购买。";
        if (Remaining > 0) return "仍有奖励次数，请先使用。";
        if (Used != 1 || Remaining != 0) return "次数记录异常，请在游戏中核对。";
        if (Empty == null || Empty < 3) return "请确保道具背包至少有 3 个空格并刷新。";
        if (Points == null) return "点券余额未读取。";
        if (Points < Cost) return "点券余额不足。";
        return Guid.TryParseExact(Key,"N",out _) ? null : "请重新读取购买条件。";
    }

    public bool ConfirmedBy(WestReward? after) => Blocker() == null && after is
        { Valid:true, Price:Cost, Remaining:1, Used:0 } && after.Points == Points - Cost;
}

public sealed record GameCompanion(uint SpeciesId, string Name, string SpeciesName, uint? Level,
    uint? HealthAptitude, uint? AttackAptitude, uint? DefenseAptitude,
    uint? Potential = null, uint? Bone = null, uint? Spirit = null, bool? IsBaby = null, string? ComparisonTag = null);

public sealed record CompanionActions(int? Player,string? First=null,string? Second=null,string? Release=null)
{
    public string? Key(int role)=>role switch {1=>First,2=>Second,0=>Release,_=>null};
}

public sealed record GameCompanionBag(int? Capacity, int Used, IReadOnlyList<GameCompanion> Rows, string? ComparisonScope=null,
    IReadOnlyDictionary<string,CompanionActions>? Actions=null)
{
    public int? Remaining => Capacity - Used;
}

public sealed record GameInventoryActionResult(string Status, GameInventoryReadback? Inventory);

public sealed partial class OfficialGameAccountAdapter
{
    public async Task<GameInventoryReadback> ReadInventoryAsync(GameAccountIdentity account, GameSaveKey save,
        CancellationToken cancellationToken)
    {
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = RequireWorker(account);
            if (ReadState().Selected?.Key != save) throw new InvalidOperationException("请先进入目标存档。");
            var result = await RequestAsync(current, "inventory", null, cancellationToken).ConfigureAwait(false);
            if (!result.TryGetProperty("session", out var session) ||
                !result.TryGetProperty("inventory", out var inventory) || inventory.ValueKind != JsonValueKind.Object)
                throw InvalidResponse();
            var observed = ParseState(session, account.AccountId);
            if (observed.Selected?.Key != save) throw InvalidResponse();
            var data = ParseInventory(save, inventory, session);
            SetState(current, observed, OfficialGameConnectionCode.SaveEntered);
            return data;
        }
        catch (JsonException) { throw InvalidResponse(); }
        catch (OperationCanceledException) { StopWorker(); throw; }
        finally { operations.Release(); }
    }

    public Task<GameInventoryActionResult> ApplyInventoryActionAsync(GameAccountIdentity account,
        GameSaveKey save, string actionKey, CancellationToken cancellationToken) =>
        SubmitInventoryAsync(account,save,actionKey,false,cancellationToken);

    public Task<GameInventoryActionResult> PurchaseWestRewardAsync(GameAccountIdentity account,
        GameSaveKey save, WestReward offer, CancellationToken cancellationToken) =>
        offer.Blocker() is string reason ? throw new InvalidOperationException(reason) :
            SubmitInventoryAsync(account,save,offer.Key!,true,cancellationToken);

    private async Task<GameInventoryActionResult> SubmitInventoryAsync(GameAccountIdentity account,
        GameSaveKey save, string actionKey, bool west, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(actionKey, "N", out _)) throw new InvalidOperationException("请刷新背包。");
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = RequireWorker(account);
            if (ReadState().Selected?.Key != save) throw new InvalidOperationException("请先进入目标存档。");
            var fields = new Dictionary<string, object?> { ["actionKey"] = actionKey };
            if (west) fields["confirmedPoints"] = WestReward.Cost;
            var result = await RequestAsync(current, west ? "west-reward" : "inventory-action", fields, cancellationToken).ConfigureAwait(false);
            if (!Text(result, "status", 20, out var status) ||
                status is not ("stale" or "not-sent" or "rejected" or "uncertain" or "accepted" or "completed") ||
                !result.TryGetProperty("inventory", out var inventory) || !result.TryGetProperty("session", out var session))
                throw InvalidResponse();
            GameInventoryReadback? data = null;
            if (session.TryGetProperty("connected", out var connected) && connected.ValueKind == JsonValueKind.True)
            {
                var observed = ParseState(session, account.AccountId);
                if (observed.Selected is { } selected && selected.Key != save) throw InvalidResponse();
                if (inventory.ValueKind != JsonValueKind.Null)
                {
                    if (observed.Selected?.Key != save || inventory.ValueKind != JsonValueKind.Object)
                        throw InvalidResponse();
                    data = ParseInventory(save, inventory, session);
                }
                SetState(current, observed, observed.Selected is null
                    ? OfficialGameConnectionCode.Connected : OfficialGameConnectionCode.SaveEntered);
            }
            else
            {
                if (inventory.ValueKind != JsonValueKind.Null) throw InvalidResponse();
                StopWorker(current);
            }
            if (status == "completed" && data is null) throw InvalidResponse();
            return new(status, data);
        }
        catch (JsonException) { throw InvalidResponse(); }
        catch (OperationCanceledException) { StopWorker(); throw; }
        finally { operations.Release(); }
    }

    private GameInventoryReadback ParseInventory(GameSaveKey save, JsonElement inventory, JsonElement session)
    {
        bool protectedSale = false;
        if (inventory.TryGetProperty("saleProtected", out var flag))
        {
            if (flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw InvalidResponse();
            protectedSale = flag.GetBoolean();
        }
        long? souls = null;
        if (session.TryGetProperty("resources", out var resources) && resources.ValueKind == JsonValueKind.Object &&
            resources.TryGetProperty("rid", out var rid) && rid.ValueKind == JsonValueKind.Number &&
            rid.TryGetInt32(out var resourceRid) && resourceRid.ToString(CultureInfo.InvariantCulture) == save.SaveId &&
            resources.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Object &&
            values.TryGetProperty("souls", out var balance) && balance.ValueKind == JsonValueKind.Number &&
            balance.TryGetInt64(out var amount) && amount is >= 0 and <= 9007199254740991L)
            souls = amount;
        return new(save, DateTimeOffset.UtcNow, ParseInventoryBag(inventory, "items"),
            ParseInventoryBag(inventory, "equipment"), protectedSale, souls,
            ParseCompanionBag(inventory, "pets"), ParseCompanionBag(inventory, "mounts"),
            inventory.TryGetProperty("feathers", out _) ? ParseInventoryBag(inventory, "feathers") : null,
            ParseWeeklyShopPurchases(inventory), ParseShopKeys(inventory),
            inventory.TryGetProperty("craftKeys", out var crafts)
                ? crafts.Deserialize<Dictionary<string, CraftTicket>>(JsonFormat.Options) : null,
            inventory.TryGetProperty("westReward", out var west) ? west.Deserialize<WestReward>(JsonFormat.Options) : null,
            inventory.TryGetProperty("alchemyEntry",out var entry) && entry.ValueKind==JsonValueKind.String &&
                entry.GetString() is "free" or "used" or "resume" ? entry.GetString() : "unknown");
    }

    private static IReadOnlyDictionary<uint, string>? ParseShopKeys(JsonElement inventory)
    {
        if (!inventory.TryGetProperty("shopHash", out var hash) || hash.ValueKind != JsonValueKind.String ||
            hash.GetString() != ShopPreviewCatalog.SourceHash ||
            !inventory.TryGetProperty("shopKeys", out var data) || data.ValueKind != JsonValueKind.Object) return null;
        var keys = new Dictionary<uint, string>();
        var unique = new HashSet<Guid>();
        foreach (var row in data.EnumerateObject())
        {
            if (!uint.TryParse(row.Name, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ||
                !ShopPreviewCatalog.Offers.Any(o => o.Id == id) || row.Value.ValueKind != JsonValueKind.String ||
                !Guid.TryParseExact(row.Value.GetString(), "N", out var key) || !unique.Add(key) ||
                !keys.TryAdd(id, key.ToString("N"))) return null;
        }
        return keys;
    }

    private static IReadOnlyDictionary<uint, uint>? ParseWeeklyShopPurchases(JsonElement inventory)
    {
        if (!inventory.TryGetProperty("weeklyShopPurchases", out var data) || data.ValueKind != JsonValueKind.Object)
            return null;

        var purchases = new Dictionary<uint, uint>();
        foreach (var row in data.EnumerateObject())
        {
            if (purchases.Count >= 2048 || !uint.TryParse(row.Name, NumberStyles.None, CultureInfo.InvariantCulture, out uint itemId) ||
                itemId == 0 || row.Value.ValueKind != JsonValueKind.Number || !row.Value.TryGetUInt32(out uint quantity) ||
                !purchases.TryAdd(itemId, quantity))
                return null;
        }
        return new System.Collections.ObjectModel.ReadOnlyDictionary<uint, uint>(purchases);
    }

    private GameCompanionBag? ParseCompanionBag(JsonElement inventory, string key)
    {
        if (!inventory.TryGetProperty(key, out var data) || data.ValueKind == JsonValueKind.Null)
            return null;
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("rows", out var rows) ||
            rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 2048)
            throw InvalidResponse();
        var bag = JsonSerializer.Deserialize<GameCompanionBag>(data, JsonFormat.Options);
        if (bag?.Rows is null || bag.Used != bag.Rows.Count || bag.Capacity is > 2048 ||
            bag.Capacity is int capacity && capacity < bag.Used ||
            bag.ComparisonScope!=null && !ValidTag(bag.ComparisonScope) ||
            bag.Rows.Any(row => row is null || row.SpeciesId == 0 || row.Level is > 10000 ||
                (bag.ComparisonScope==null ? row.ComparisonTag!=null : !ValidTag(row.ComparisonTag)) ||
                !ValidCompanionName(row.Name) || !ValidCompanionName(row.SpeciesName)))
            throw InvalidResponse();
        if(bag.Actions is {} actions)
        {
            var seen=new HashSet<Guid>();
            var tags=bag.Rows.Select(r=>r.ComparisonTag).ToHashSet();
            if(bag.ComparisonScope==null || tags.Count!=bag.Used || actions.Count!=bag.Used ||
                actions.Any(p=>!tags.Contains(p.Key) || p.Value==null || p.Value.Player is <0 or >2 ||
                    new[]{p.Value.First,p.Value.Second,p.Value.Release}.Any(k=>k!=null &&
                        (p.Value.Player!=0 || !Guid.TryParseExact(k,"N",out var id) || id==Guid.Empty || !seen.Add(id)))))
                throw InvalidResponse();
        }
        return bag;

        static bool ValidTag(string? value)=>value is {Length:64} && value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
        static bool ValidCompanionName(string name) =>
            !string.IsNullOrWhiteSpace(name) && name.Length <= 96 && !name.Any(char.IsControl);
    }

    private GameInventoryBag? ParseInventoryBag(JsonElement inventory, string key)
    {
        if (!inventory.TryGetProperty(key, out var data)) throw InvalidResponse();
        if (data.ValueKind == JsonValueKind.Null) return null;
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("rows", out var rows) ||
            rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 2048)
            throw InvalidResponse();
        var bag = JsonSerializer.Deserialize<GameInventoryBag>(data, JsonFormat.Options);
        if (bag?.Rows is null || bag.Used != bag.Rows.Count || bag.Capacity is > 2048 ||
            bag.Capacity is int capacity && capacity < bag.Used)
            throw InvalidResponse();
        foreach (var item in bag.Rows)
        {
            if (item is null || item.ItemId == 0 || item.Quantity == 0 ||
                string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 96 || item.Name.Any(char.IsControl) ||
                string.IsNullOrWhiteSpace(item.Category) || item.Category.Length > 24 || item.Category.Any(char.IsControl) ||
                item.Description is null || item.Description.Length > 220 || item.Description.Any(char.IsControl) ||
                item.Level is < 0 or > 100000 || item.Attributes is null ||
                (item.EquipmentPart is { } part && (part.Length is < 1 or > 32 || part.Any(char.IsControl))) ||
                (item.FiveElements is { } elements && (elements.Count is < 1 or > 5 || elements.Any(element => element is < 1 or > 5) ||
                    elements.Distinct().Count() != elements.Count)) ||
                (item.ActionKey is not null && !Guid.TryParseExact(item.ActionKey, "N", out _)) ||
                !item.ValidUseRoles(key) || !item.ValidPropSale(key) ||
                (item.InstanceToken is not null && !Guid.TryParseExact(item.InstanceToken, "N", out _)) ||
                (item.DismantleKey is not null && (!item.Crafted || !Guid.TryParseExact(item.DismantleKey, "N", out _))) ||
                item.Attributes.Any(field => !GameInventoryItem.AttributeNames.ContainsKey(field.Key) ||
                    !double.IsFinite(field.Value) || Math.Abs(field.Value) > 1e15))
                throw InvalidResponse();
        }
        return bag;
    }
}
