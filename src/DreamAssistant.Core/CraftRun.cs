namespace DreamAssistant.Core;

public sealed record CraftTicket(string Key, string[] Tokens);
public sealed record CraftOutcome(int Produced, int Removed, string Reason, bool NeedsRefresh = false);

public sealed record CraftRun(CraftingRecipe Recipe, int Variant, int Attempts,
    IReadOnlyDictionary<string, decimal> Minimums, uint[] Elements, decimal? Growth, bool Exact, bool RequireAll=false)
{
    public bool Treasure => Recipe.Kind == "treasure";
    public bool HasTarget => Treasure ? Growth.HasValue || Elements.Length > 0 : Minimums.Count > 0;
    public string Id => $"{Recipe.Id}-{Variant}";
    public CraftingRecipeVariant Formula => Recipe.Variants[Variant];

    // Budget and confirmation must agree about each individual material.
    public static GameInventoryReadback? UsableMaterials(GameInventoryReadback? bag)
    {
        if (bag?.Equipment is not {} equipment) return bag;
        var unique=equipment.Rows.Where(i=>!string.IsNullOrWhiteSpace(i.InstanceToken))
            .GroupBy(i=>i.InstanceToken!,StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Count()==1).Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows=equipment.Rows.Where(i=>i is { Locked:false, Quantity:1, Level:0, InstanceToken:not null }
            && unique.Contains(i.InstanceToken)).ToArray();
        return bag with { Equipment=new(null,rows.Length,rows) };
    }

    public IReadOnlyList<GameInventoryItem[]> Materials(GameInventoryReadback bag)
    {
        if (!Treasure || bag.Equipment == null) return [];
        var pool = UsableMaterials(bag)!.Equipment!.Rows
            .GroupBy(i => i.ItemId).ToDictionary(g => g.Key, g => new Queue<GameInventoryItem>(g));
        var sets = new List<GameInventoryItem[]>();
        while (sets.Count < Attempts)
        {
            var set = new List<GameInventoryItem>();
            foreach (var req in Formula.Requirements)
                for (int i = 0; i < req.Quantity; i++)
                {
                    if (!pool.TryGetValue(req.ItemId, out var q) || !q.TryDequeue(out var item)) return sets;
                    set.Add(item);
                }
            if (set.Count == 0) break;
            sets.Add(set.ToArray());
        }
        return sets;
    }

    public string? Blocker(GameInventoryReadback bag)
    {
        if (Attempts is < 1 or > CraftingRecipeCatalog.MaxPlannedAttempts) return "请检查计划次数。";
        if (bag.SaleProtected) return "当前存档受保护，请在游戏内处理。";
        if (bag.Items == null || bag.Equipment?.Remaining == null || bag.Souls == null) return "请刷新完整背包与灵魂余额。";
        if (!Treasure && bag.Equipment.Remaining < 1) return "装备背包已满。";
        if (!Treasure && Minimums.Count>0)
        {
            if(GearLimits.For(Recipe.ResultItemId) is not {} limits)return "缺少该装备的打造属性配置。";
            if(limits.Check(Minimums,RequireAll) is string reason)return reason;
        }
        if(Treasure && (Elements.Any(v=>v is <1 or >5) || Elements.Distinct().Count()!=Elements.Length ||
            Elements.Length>0 && Recipe.TreasureRange?.HasAllFiveElements!=true))return "请核对法宝的五行目标。";
        if (Treasure && Exact && Elements.Length == 0) return "完全匹配时请选择五行。";
        if (Treasure && Growth is decimal floor && Recipe.TreasureRange is {} range && !CraftingTargets.GrowthMeets((double)range.MaximumGrowth,floor)) return "成长率目标超过配置上限。";
        if (Formula.SoulCost == null || bag.Souls < Formula.SoulCost) return "本轮灵魂不足或消耗未读取。";
        if (bag.CraftKeys?.GetValueOrDefault(Id) is not { Tokens: not null } ticket ||
            !Guid.TryParseExact(ticket.Key, "N", out _)) return Treasure ?
                "未找到可用组合，请核对未锁定且强化等级明确为 0 的材料装备并刷新。" : "制作书或材料不足，或背包状态未核实。";
        return null;
    }

    public string ObservedStats(GameInventoryItem product)
    {
        string Value(string key)=>product.Attributes.TryGetValue(key,out var number)?number.ToString("0.########"):"未读取";
        if(Treasure)
        {
            var names=product.FiveElements is {Count:>0} elements?
                string.Join("、",elements.Order().Select(v=>v is >=1 and <=5?"金木水火土"[(int)v-1].ToString():"未知")):"未读取";
            return $"五行 {names} · 成长率 {Value("growthRate")}";
        }
        return string.Join(" · ",Minimums.Keys.Select(key=>$"{GearLimits.Label(key)} {Value(key)}"));
    }

    public async Task<CraftOutcome> ExecuteAsync(GameInventoryReadback initial, bool removeMisses,
        Func<string, Task<GameInventoryActionResult>> submit, Func<bool> stopped, Action<string> report)
    {
        var sets = Materials(initial);
        var view = initial;
        int made = 0, removed = 0;
        CraftOutcome End(string reason, bool refresh = false) => new(made, removed, reason, refresh);
        while (made < Attempts)
        {
            if (stopped()) return End("已停止");
            if (Blocker(view) is string reason) return End(reason);
            var ticket = view.CraftKeys![Id];
            if (Treasure ? made >= sets.Count || !ticket.Tokens.SequenceEqual(sets[made].Select(i => i.InstanceToken))
                         : ticket.Tokens.Length != 0)
                return End("材料与确认清单不一致，停止制作", true);
            report($"第 {made + 1}/{Attempts} 次 · 正在制作 {Recipe.Name}");
            var result = await submit(ticket.Key);
            if (result.Status != "completed" || result.Inventory is not { Equipment: not null } next ||
                next.Save != initial.Save || next.Souls != view.Souls - Formula.SoulCost)
                return End(result.Status switch { "rejected" => "游戏拒绝制作", "stale" => "背包已变化",
                    "not-sent" => "未提交制作", _ => "制作结果未确认，请刷新背包" }, true);
            var products = next.Equipment.Rows.Where(i => i.Crafted).ToArray();
            if (products.Length != 1 || products[0].ItemId != Recipe.ResultItemId)
                return End("无法确认唯一新增产物，请刷新背包", true);
            var product = products[0];
            made++;
            view = next;
            var evaluation=Treasure ? CraftingTargets.EvaluateTreasure(product,Elements,Growth,Exact) : default;
            string targetReason=Treasure && HasTarget ? " · "+evaluation.Reason : "";
            if(Treasure || HasTarget)report($"第 {made}/{Attempts} 次 · {Recipe.Name} · {ObservedStats(product)}{targetReason}");
            if (!HasTarget) continue;
            var match = Treasure ? evaluation.Match : CraftingTargets.EquipmentMatches(product, Minimums,RequireAll);
            if (match == true) return End("新产物已达标，已停止"+targetReason);
            if (match == null || (Treasure ? !evaluation.Complete : Minimums.Keys.Any(k => !product.Attributes.ContainsKey(k))))
                return End("属性缺失，已保留新产物并停止");
            if (!removeMisses || stopped()) continue;
            var key = Treasure ? product.DismantleKey : product.ActionKey;
            if (product.Locked != false || product.InstanceToken == null || key == null ||
                initial.Equipment!.Rows.Any(i => i.InstanceToken == product.InstanceToken))
                return End("无法确认新产物可处理，已保留");
            report($"第 {made}/{Attempts} 次 · 正在{(Treasure ? "分解" : "出售")}未达标产物");
            var disposal = await submit(key);
            if (disposal.Status != "completed" || disposal.Inventory is not { Equipment: not null } after ||
                after.Save != initial.Save || after.Equipment.Rows.Any(i => i.InstanceToken == product.InstanceToken))
                return End("未达标产物处理结果未确认，请刷新背包", true);
            removed++;
            view = after;
        }
        return End(HasTarget ? "已到尝试上限，未达标" : "已按计划完成");
    }
}
