using DreamAssistant.Core;

public static class CraftingRecipeChecks
{
    public static void Run(Action<string, Action> check)
    {
        check("treasure_all_224_formulas_preserve_original_materials_and_ticket_index",()=>
        {
            int count=0;
            foreach(var recipe in CraftingRecipeCatalog.Recipes.Where(r=>r.Kind=="treasure"))
            foreach(var (formula,i) in recipe.Variants.Select((v,i)=>(v,i)))
            {
                string role=formula.Label.Split(" · ")[0];
                int chosen=recipe.ResolveFormula(role,formula.Label);
                var run=new CraftRun(recipe,chosen,1,new Dictionary<string,decimal>(),[],null,false);
                Require(chosen==i && run.Formula==formula && run.Id==$"{recipe.Id}-{i}" &&
                    recipe.FormulasFor(role).Contains(i) && recipe.MatchesQuery(formula.Label,role),"wrong formula");
                count++;
            }
            Require(count==224,"formula coverage");
            var first=CraftingRecipeCatalog.Recipes.Single(r=>r.Id==419000001);
            Require(first.ResolveFormula("全部角色","唐三藏 · 第二心法")==1 &&
                !first.MatchesQuery("究天杖","孙悟空"),"same role fallback and material search");
        });
        check("treasure_estimate_and_execution_exclude_unusable_or_ambiguous_equipment",()=>
        {
            var recipe=CraftingRecipeCatalog.Recipes.Single(r=>r.Id==419000001);
            var run=new CraftRun(recipe,0,6,new Dictionary<string,decimal>(),[],null,false);
            var items=run.Formula.Requirements.SelectMany(row=>{
                var item=new GameInventoryItem(row.ItemId,row.Name,"装备",1,"",0,new Dictionary<string,double>(),
                    Locked:false,InstanceToken:Guid.NewGuid().ToString("N"));
                var duplicate=item with { InstanceToken=Guid.NewGuid().ToString("N") };
                return new[] {item,duplicate,duplicate,item with { InstanceToken=null },
                    item with { Locked=true,InstanceToken=Guid.NewGuid().ToString("N") },
                    item with { Level=1,InstanceToken=Guid.NewGuid().ToString("N") },
                    item with { Level=null,InstanceToken=Guid.NewGuid().ToString("N") }};
            }).ToArray();
            var bag=new GameInventoryReadback(new("test","test","test","1"),DateTimeOffset.UtcNow,
                new(40,0,[]),new(50,items.Length,items),Souls:5000);
            var eligible=CraftRun.UsableMaterials(bag);
            var estimate=CraftingRecipeCatalog.Estimate(run.Formula,eligible,bag.Souls,2);
            Require(run.Materials(bag).Count==1 && estimate.MaterialLimit==1 && estimate.Rows.All(r=>r.Missing==1)
                && bag.Equipment!.Rows.Count==items.Length,"disagreed on material eligibility");
        });
        check("gear_all_recipes_bounds_and_random_limits",()=>
        {
            var rows=CraftingRecipeCatalog.Recipes.Where(r=>r.Kind=="equipment").ToArray();
            Require(rows.Length==310,"coverage");
            var keys=new HashSet<string>();int random=0;
            foreach(var row in rows)
            {
                var ranges=GearLimits.For(row.ResultItemId)!;
                foreach(var (key,bounds) in ranges.Stats)
                {
                    keys.Add(key);
                    Require(GameInventoryItem.AttributeNames.ContainsKey(key) && bounds.Min>0 && bounds.Max>=bounds.Min,"attribute");
                    Require(ranges.Check(new Dictionary<string,decimal>{{key,bounds.Max}})==null &&
                        ranges.Check(new Dictionary<string,decimal>{{key,bounds.Max+.0001m}})!=null,"threshold");
                }
                if(ranges.Rolls==0)continue;
                random++;
                var choices=ranges.Stats.Where(p=>p.Value.Random).ToArray();
                Require(ranges.Rolls==1 && choices.Length>1 &&
                    ranges.Check(choices.Take(2).ToDictionary(p=>p.Key,p=>p.Value.Min))==null &&
                    ranges.Check(choices.Take(2).ToDictionary(p=>p.Key,p=>p.Value.Min),true)!=null,"random alternatives vs conflict");
            }
            Require(keys.Count==20 && random==23,"keys and limits");
            var robe=GearLimits.For(212011041)!;
            Require(robe.Check(new Dictionary<string,decimal>{{"soulToughness",.05m},{"critical",.05m}})==null &&
                robe.Check(new Dictionary<string,decimal>{{"soulToughness",.05m},{"soulCritical",.05m}})!=null,"fixed vs unavailable");
        });
        check("craft_run_uses_only_new_output_and_stops_at_goal", () =>
        {
            var recipe = CraftingRecipeCatalog.Recipes.Single(r => r.Id == 119310001);
            var run = new CraftRun(recipe, 0, 3, new Dictionary<string, decimal> { ["phyDef"] = 45 }, [], null, false);
            var old = new GameInventoryItem(231001002,"风廉麟甲","装备",1,"",0,
                new Dictionary<string,double>{{"phyDef",47}}, Locked:false, InstanceToken:"old");
            string Key() => Guid.NewGuid().ToString("N");
            GameInventoryReadback Snapshot(long souls, params GameInventoryItem[] rows) =>
                new(new("fixture","fixture","fixture","1"),DateTimeOffset.UtcNow,new(40,0,[]),
                    new(20,rows.Length,rows),Souls:souls,CraftKeys:new Dictionary<string,CraftTicket>{{run.Id,new(Key(),[])}});
            var initial = Snapshot(6000,old);
            foreach(var invalid in new[]{new Dictionary<string,decimal>{{"atk",1}},new Dictionary<string,decimal>{{"phyDef",48}}})
            {
                var invalidRun=run with { Minimums=invalid };
                var blocked=invalidRun.ExecuteAsync(initial,true,_=>throw new Exception("invalid target submitted"),()=>false,_=>{}).GetAwaiter().GetResult();
                Require(blocked.Produced==0 && blocked.Removed==0,"blocked without any action");
            }
            var miss = old with { Crafted=true, ActionKey=Key(), InstanceToken="new1", Attributes=new Dictionary<string,double>{{"phyDef",44}} };
            var hit = old with { Crafted=true, ActionKey=Key(), InstanceToken="new2", Attributes=new Dictionary<string,double>{{"phyDef",45}} };
            var partial=run with { Minimums=new Dictionary<string,decimal>{{"phyDef",45},{"hpMax",1350}} };
            var oneMatch=hit with {Attributes=new Dictionary<string,double>{{"phyDef",45},{"hpMax",1170}}};
            int submits=0;
            var output=new List<string>();
            var kept=partial.ExecuteAsync(initial,true,_=>{
                if(++submits>1)throw new Exception("one qualifying stat must keep item");
                return Task.FromResult(new GameInventoryActionResult("completed",Snapshot(4000,old,oneMatch)));
            },()=>false,output.Add).GetAwaiter().GetResult();
            Require(kept.Produced==1 && kept.Removed==0 && kept.Reason.Contains("达标") &&
                output.Any(line=>line.Contains("防御 45") && line.Contains("生命 1170")),"any target with disposal enabled");
            Require(CraftingTargets.EquipmentMatches(oneMatch,partial.Minimums,true)==false &&
                CraftingTargets.EquipmentMatches(hit,partial.Minimums)==true &&
                CraftingTargets.EquipmentMatches(miss,partial.Minimums)==null,"missing cannot confirm a miss");
            var afterFirst = Snapshot(4000,old,miss);
            var sold = Snapshot(4100,old);
            var steps = new Queue<(string Key,GameInventoryReadback View)>([
                (initial.CraftKeys![run.Id].Key,afterFirst),(miss.ActionKey!,sold),(sold.CraftKeys![run.Id].Key,Snapshot(2100,old,hit))]);
            var result = run.ExecuteAsync(initial,true,k => {
                var step = steps.Dequeue();
                Require(step.Key == k,"wrong action key");
                return Task.FromResult(new GameInventoryActionResult("completed",step.View));
            },()=>false,_=>{}).GetAwaiter().GetResult();
            Require(steps.Count == 0 && result.Produced == 2 && result.Removed == 1 && result.Reason.Contains("达标"),"target stop");
            foreach (var view in new[]{Snapshot(4000,old,miss with { Attributes = new Dictionary<string,double>() }),
                Snapshot(4000,old,miss,hit),Snapshot(4000,old),Snapshot(3999,old,miss)})
            {
                int calls = 0;
                var stop = run.ExecuteAsync(initial,true,_ => {
                    if (++calls > 1) throw new Exception("unexpected follow-up");
                    return Task.FromResult(new GameInventoryActionResult("completed",view));
                },()=>false,_=>{}).GetAwaiter().GetResult();
                Require(stop.Removed==0 && calls==1,"uncertain or missing fields must stop");
            }
        });
        check("treasure_legacy_any_and_exact_truth_table",()=>
        {
            foreach(bool exact in new[]{true,false})
            foreach(bool? element in new bool?[]{true,false,null})
            foreach(bool? growth in new bool?[]{true,false,null})
            {
                var stats=new Dictionary<string,double>();
                if(growth!=null)stats["growthRate"]=growth==true ? 1.3 : 1.2;
                var item=new GameInventoryItem(419000001,"究天古剑","法宝",1,"",0,stats,
                    FiveElements:element==null?null:element==true?[2u]:[3u]);
                bool? expected=exact ? element & growth : element | growth;
                Require(CraftingTargets.TreasureMatches(item,[2],1.3m,exact)==expected,"combination");
                Require(CraftingTargets.TreasureMatches(item,[2],null,exact)==element,"elements only");
                Require(CraftingTargets.TreasureMatches(item,[],1.3m,exact)==growth,"growth only");
            }
            Require(GearLimits.Label("soulCritical")=="魂击率" && GearLimits.Label("soulToughness")=="魂御率" &&
                GearLimits.Label("reduceMagDef")=="破魔","gear labels");
        });
        check("treasure_reports_matching_terms_and_growth_threshold",()=>
        {
            var item=new GameInventoryItem(419000001,"样例","法宝",1,"",0,
                new Dictionary<string,double>{{"growthRate",1.29999995}},FiveElements:[5,1]);
            var exact=CraftingTargets.EvaluateTreasure(item,[1,2],1.3m,true);
            Require(exact.Match==false && exact.Complete && exact.Reason.Contains("多出土") &&
                exact.Reason.Contains("缺少木") && exact.Reason.Contains("成长率达标"),exact.Reason);
            var any=CraftingTargets.EvaluateTreasure(item,[5],1.31m,false);
            Require(any.Match==true && any.Reason.Contains("命中五行土") && any.Reason.Contains("成长率低于"),any.Reason);
            foreach(var invalid in new[]{item with {FiveElements=[]},item with {FiveElements=[2,2]},
                item with {FiveElements=[6]},item with {Attributes=new Dictionary<string,double>{{"growthRate",double.NaN}}}})
                Require(!CraftingTargets.EvaluateTreasure(invalid,[2],1.4m,true).Complete,"incomplete readback");
            Require(CraftingTargets.GrowthMeets(1.3,1.3m) && !CraftingTargets.GrowthMeets(1.29999989,1.3m) &&
                !CraftingTargets.GrowthMeets(double.PositiveInfinity,1.3m),"growth boundary");
        });
        check("craft_treasure_matches_confirmed_materials_and_exact_elements", () =>
        {
            var recipe = CraftingRecipeCatalog.Recipes.Single(r => r.Id == 419000001);
            var run = new CraftRun(recipe,0,2,new Dictionary<string,decimal>(),[1,3],1.0m,true);
            var parts = run.Formula.Requirements.Select((r,i) => new GameInventoryItem(r.ItemId,r.Name,"装备",1,"",0,
                new Dictionary<string,double>(), Locked:false, InstanceToken:$"item{i}")).ToArray();
            var key=Guid.NewGuid().ToString("N");
            var ticket = new CraftTicket(key,parts.Select(i=>i.InstanceToken!).ToArray());
            var initial=new GameInventoryReadback(new("fixture","fixture","fixture","1"),DateTimeOffset.UtcNow,new(20,0,[]),
                new(10,3,parts),Souls:500,CraftKeys:new Dictionary<string,CraftTicket>{{run.Id,ticket}});
            var product = new GameInventoryItem(recipe.Id,recipe.Name,"法宝",1,"",0,
                new Dictionary<string,double>{{"growthRate",1.3}},Locked:false,FiveElements:[3,1],Crafted:true);
            var maximum=recipe.TreasureRange!.MaximumGrowth;
            Require((run with {Growth=maximum+0.00000005m}).Blocker(initial)==null &&
                (run with {Growth=maximum+0.00000011m}).Blocker(initial)!=null,"preview and execution tolerance");
            Require(run.ObservedStats(product).Contains("五行 金、水") && run.ObservedStats(product).Contains("成长率"),"artifact output");
            Require(CraftingTargets.TreasureMatches(product,[3],1.3m,false)==true &&
                CraftingTargets.TreasureMatches(product,[3],1.3m,true)==false &&
                CraftingTargets.TreasureMatches(product,[3,1],1.31m,true)==false,"exact, any and growth");
            Require((run with {Elements=[3,3]}).Blocker(initial)!=null &&
                (run with {Elements=[6]}).Blocker(initial)!=null,"bad element selections");
            var next=initial with {Equipment=new(10,1,[product]),Souls=400};
            var result=run.ExecuteAsync(initial,true,k=>Task.FromResult(new GameInventoryActionResult("completed",next)),
                ()=>false,_=>{}).GetAwaiter().GetResult();
            Require(result.Produced==1 && result.Removed==0 && result.Reason.Contains("五行完全匹配") &&
                result.Reason.Contains("成长率达标"),result.Reason);
            var any=run with {Exact=false,Growth=1.3m};
            foreach(var candidate in new[]{
                product with {FiveElements=[5]},
                product with {FiveElements=[3],Attributes=new Dictionary<string,double>{{"growthRate",1.1}}},
                product with {FiveElements=null},
                product with {Attributes=new Dictionary<string,double>()},
                product with {FiveElements=[5],Attributes=new Dictionary<string,double>()}})
            {
                var item=candidate with {DismantleKey=Guid.NewGuid().ToString("N"),InstanceToken="new-product"};
                int calls=0;
                var outcome=any.ExecuteAsync(initial,true,k=>{
                    Require(k==key && ++calls==1,"unexpected decomposition or repeat");
                    return Task.FromResult(new GameInventoryActionResult("completed",next with {Equipment=new(10,1,[item])}));
                },()=>false,_=>{}).GetAwaiter().GetResult();
                bool uncertain=item.FiveElements?.Contains(5u)==true && item.Attributes.Count==0;
                Require(calls==1 && outcome.Removed==0 && outcome.Reason.Contains(uncertain?"属性缺失":"达标"),outcome.Reason);
            }
            ticket.Tokens[0]="changed";
            var rejected=run.ExecuteAsync(initial,true,_=>throw new Exception("material changed"),()=>false,_=>{}).GetAwaiter().GetResult();
            Require(rejected.NeedsRefresh && rejected.Produced==0,"expected stale material rejection");
        });
        check("crafting_and_drops_share_official_names_without_rewriting_saved_names", () =>
        {
            var recipes = CraftingRecipeCatalog.Recipes;
            Require(recipes.All(recipe => recipe.ResultItemId is uint id && ItemDisplayNames.Get(id, "") == recipe.Name &&
                recipe.Variants.SelectMany(variant => variant.Requirements)
                    .All(row => ItemDisplayNames.Get(row.ItemId, "") == row.Name)), "Recipe results or ingredients diverged from the shared name table.");
            var drop = new MaterialDrop(439000007, "未识别物品（439000007）", 2);
            Require(drop.DisplayName == "二阶罗悲净瓶" && drop.Name == "未识别物品（439000007）" &&
                ItemDisplayNames.Get(uint.MaxValue, "未知") == "未知", "Known and unknown entries did not preserve their display and stored names.");
        });
        check("crafting_catalog_preserves_scroll_cost_and_alternative_equipment_formulas", () =>
        {
            var recipes = CraftingRecipeCatalog.Recipes;
            var make = recipes.Single(recipe => recipe.Kind == "equipment" && recipe.Id == 119310001);
            var standard = make.Variants.Single();
            Require(make.ResultItemId == 231001002 && make.Role == "孙悟空" && make.Slot == "armor" && standard.SoulCost == 2_000 &&
                standard.Requirements.All(row => row.Bag == "items") &&
                standard.Requirements.Any(row => row.ItemId == 119310001 && row.Quantity == 1 && row.IsScroll) &&
                standard.Requirements.Any(row => row.ItemId == 102000001 && row.Quantity == 40) &&
                standard.Requirements.Any(row => row.ItemId == 104000001 && row.Quantity == 40),
                "The equipment output, required scroll or material costs differed from the reference recipe.");

            var compose = recipes.Single(recipe => recipe.Kind == "treasure" && recipe.Id == 419000001);
            uint[] firstFormula = [210001001, 211001001, 215000001];
            Require(compose.ResultItemId == 419000001 && compose.Variants.Count == 7 &&
                compose.Variants.All(variant => variant.SoulCost == 100 && variant.Probability == 1 &&
                    variant.Requirements.Count == 3 &&
                    variant.Requirements.All(row => row.Bag == "equipment" && row.Quantity == 1 && !row.IsScroll)) &&
                compose.Variants.Any(variant =>
                    variant.Requirements.Select(row => row.ItemId).Order().SequenceEqual(firstFormula)),
                "The treasure output, alternative formulas or ingredient bag differed from the reference recipe.");
            Require(recipes.Count(r => r.Kind == "equipment") == 310 &&
                recipes.Count(r => r.Kind == "treasure") == 20 &&
                recipes.Where(r => r.Kind == "treasure").Sum(r => r.Variants.Count) == 224 &&
                recipes.Count(r => r.Role == "通用" && r.Slot == "ornament") == 16 &&
                make.MatchesQuery(" 金蚕丝 ") && make.MatchesQuery("104000001") &&
                make.MatchesQuery("风廉麟甲制作书") && !make.MatchesQuery("棕椰木制作书"),
                "Reference catalog coverage or ingredient search changed.");
        });

        check("crafting_combines_stacks_and_repeated_costs_without_spending_other_variants", () =>
        {
            var inventory = Inventory(Bag(Item(100, 3), Item(100, 8), Item(101, 2)), Bag(Item(200, 4)));
            var variant = new CraftingRecipeVariant("第一种配方",
                [new(100, "材料", 2, "items", false), new(100, "材料", 3, "items", false),
                 new(101, "制作书", 1, "items", true), new(200, "装备材料", 1, "equipment", false)], 12);
            var estimate = CraftingRecipeCatalog.Estimate(variant, inventory, 35);
            Require(estimate.MaterialLimit == 2 && estimate.Rows.Count == 3 && estimate.Rows[0].Requirement.Quantity == 5 &&
                estimate.Rows[0].Available == 11 && estimate.Rows[1].Requirement.IsScroll &&
                estimate.Rows[2].Available == 4 && estimate.SoulsMissing == 0,
                "Repeated materials, stacked items, scroll, equipment, or soul arithmetic differed.");
            var alternative = new CraftingRecipeVariant("第二种配方", [new(100, "材料", 3, "items", false)], 0);
            var next = CraftingRecipeCatalog.Estimate(alternative, inventory, null);
            Require(next.MaterialLimit == 3, "Separate alternative was charged resources from the first variant.");

            var planned = CraftingRecipeCatalog.Estimate(variant, inventory, 35, plannedAttempts: 3);
            Require(planned.Rows.Select(row => row.Required).SequenceEqual(new long[] { 15, 3, 3 }) &&
                planned.Rows.Select(row => row.Missing).SequenceEqual(new long?[] { 4, 1, 0 }) &&
                planned.SoulsRequired == 36 && planned.SoulsMissing == 1 && planned.MaterialLimit == 2,
                "Planned totals or missing quantities changed the single-attempt limit.");
        });

        check("crafting_preserves_unknowns_and_detects_known_shortages", () =>
        {
            var variant = new CraftingRecipeVariant("配方",
                [new(100, "材料", 2, "items", false), new(200, "装备材料", 1, "equipment", false)], 20);
            var partial = CraftingRecipeCatalog.Estimate(variant, Inventory(Bag(Item(100, 6), Item(200, 20)), null), null, plannedAttempts: 4);
            Require(partial.MaterialLimit is null && partial.Rows[0].Missing == 2 && partial.Rows[1].Required == 4 &&
                partial.Rows[1].Available is null && partial.Rows[1].Missing is null && partial.SoulsRequired == 80 && partial.SoulsMissing is null,
                "An unread equipment bag or soul balance was treated as confirmed or counted the wrong bag.");
            var shortage = CraftingRecipeCatalog.Estimate(variant, Inventory(Bag(), null), 18);
            Require(shortage.MaterialLimit == 0 && shortage.Rows[0].Available == 0 && shortage.Rows[0].Missing == 2 &&
                shortage.Rows[1].Missing is null && shortage.SoulsMissing == 2,
                "Known empty bag and insufficient souls did not report exact shortages.");
            var unknownCost = CraftingRecipeCatalog.Estimate(variant with { SoulCost = null },
                Inventory(Bag(Item(100, 6)), Bag(Item(200, 1))), 50);
            Require(unknownCost.MaterialLimit is null && unknownCost.SoulCost is null && unknownCost.SoulsMissing is null,
                "Unknown soul cost was treated as free.");
        });
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    private static GameInventoryItem Item(uint id, uint quantity) => new(id, "样例", "材料", quantity, "", null,
        new Dictionary<string, double>());

    private static GameInventoryBag Bag(params GameInventoryItem[] rows) => new(null, rows.Length, rows);

    private static GameInventoryReadback Inventory(GameInventoryBag? items, GameInventoryBag? equipment) =>
        new(new("sample", "sample", "sample", "sample"), DateTimeOffset.UtcNow, items, equipment);
}
