using System.Text.Json;
using DreamAssistant.Core;

internal static class ActivityExecutionChecks
{
    public static void Run(Catalog catalog,Action<string,Action> check)
    {
        static void Require(bool condition) { if(!condition) throw new InvalidOperationException("Activity execution contract failed"); }
        void Test(string name,Func<Task> run) => check(name,()=>run().GetAwaiter().GetResult());
        Test("quick_variant_respects_selected_map_and_delays",async () =>
        {
            var stage=QuickStage.SlotOptions(catalog).Single(s=>s.Map.ControlId==371119356 && s.VariantId=="normal");
            var backend=new Backend();
            var waits=new List<int>();
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},(ms,_)=>{waits.Add(ms);return Task.CompletedTask;})
                .RunAsync(new() { Tasks=[stage.TaskFor(2,false,1745,372)] });
            Require(backend.Maps.Count==2 && backend.Maps.All(m=>m.MapId==2033 && m.DoNotClear) &&
                result.Confirmed==2 && waits.SequenceEqual([1745,372,1745]));
        });
        Test("quick_clear_65_ordered_no_premium_and_partial_range", async () =>
        {
            var plan = QuickStage.ClearRange(catalog, 1, 65);
            new PlanValidator(catalog).RequireValid(plan);
            Require(plan.Tasks.Count == 65 && plan.Tasks.All(t => t.Enabled && !t.Settings.DoNotClear &&
                t.Settings.OnInsufficient == "stop" && !t.Settings.AllowPointCurrency));
            var backend = new Backend();
            var run = await new DungeonPlanRunner(backend, _=>{}, _=>{}, (_,_)=>Task.CompletedTask).RunAsync(plan);
            Require(run.Confirmed == 65 && backend.Maps.Select(m=>m.MapId).SequenceEqual(Enumerable.Range(1,65)));
            Require(backend.Maps.All(m=>!m.DoNotClear));
            Require(QuickStage.ClearRange(catalog, 16, 17).Tasks.Count == 2);
            try { QuickStage.ClearRange(catalog, 3, 1); throw new InvalidOperationException(); }
            catch (ArgumentException) { }
        });
        Test("quick_souls_repeats_without_progress_and_stops_on_uncertain_result", async () =>
        {
            var task = QuickStage.Mainline(catalog).First().TaskFor(3, false);
            var backend = new Backend();
            var run = await new DungeonPlanRunner(backend, _=>{}, _=>{}, (_,_)=>Task.CompletedTask).RunAsync(new() { Tasks=[task] });
            Require(run.Confirmed == 3 && backend.Maps.All(m=>m.DoNotClear));
            backend = new Backend { FailSettlement = true };
            run = await new DungeonPlanRunner(backend, _=>{}, _=>{}, (_,_)=>Task.CompletedTask).RunAsync(QuickStage.ClearRange(catalog, 2, 6));
            Require(backend.Maps.Count == 1 && run.Confirmed == 0);
        });
        TaskInstance Target(ActivityVariant choice)
        {
            var f=catalog.Families.Single(f=>f.Regions.Any(r=>r.Stages.Any(s=>s.Id==choice.ControlId)));
            var r=f.Regions.Single(r=>r.Stages.Any(s=>s.Id==choice.ControlId));
            return new() { Kind="dungeon",DefinitionId="DUNGEON",Enabled=true,Dungeon=new() { FamilyId=f.Id,RegionId=r.Id,StageId=choice.ControlId,VariantId=choice.Id },Settings=new() { RepeatCount=2,DoNotClear=choice.ControlId!=372070188,SettlementDelayMs=1,BetweenRoundsMs=0 } };
        }
        Test("activity_all_25_entries_and_30_variants_use_selected_maps_delays_and_confirmed_loot",async()=>
        {
            Require(ActivityExecutionCatalog.Defaults.Count==25 && ActivityExecutionCatalog.Variants.Count==30 && DungeonExecutionCatalog.Maps.Count==260);
            foreach(var choice in ActivityExecutionCatalog.Variants)
            {
                var task=Target(choice);var backend=new Backend();var delays=new List<int>();var journal=new List<MaterialRunRecord>();
                var result=await new DungeonPlanRunner(backend,journal.Add,_=>{},(ms,_)=>{ delays.Add(ms);return Task.CompletedTask; }).RunAsync(new() { Tasks=[task] });
                Require(result.Status=="completed" && result.Attempts==2 && result.Confirmed==2 && backend.Maps.Count==2);
                Require(backend.Maps.All(m=>m.ControlId==choice.ControlId && m.SpecialEntranceId==choice.ControlId && m.MapId==(choice.Map.MapId<0?(choice.Id=="normal"?2140:2141):choice.Map.MapId)));
                Require(delays.Count(ms=>ms==10000)==(choice.Map.MinimumDelayMs==10000?2:0));
                Require(result.Drops.Single().Quantity==6 && journal.Where(r=>r.EndedAt is not null).All(r=>r.Confirmed));
                new PlanValidator(catalog).RequireValid(new RoutinePlan { Tasks=[task] });
                var withPoints=task.Copy();withPoints.Settings.AllowPointCurrency=true;Require(DungeonExecutionCatalog.Blocker(withPoints) is not null);
            }
        });
        Test("activity_variant_and_basket_copy_export_and_backward_compatibility",()=>
        {
            var task=Target(ActivityExecutionCatalog.Variants.First(v=>v.ControlId==369540338 && v.Id=="normal"));
            var plan=new RoutinePlan { Tasks=[task] };var validator=new PlanValidator(catalog);
            var copy=task.Copy();copy.Dungeon!.VariantId="default";Require(task.Dungeon!.VariantId=="normal");
            var roundtrip=JsonSerializer.Deserialize<RoutinePlan>(JsonSerializer.Serialize(plan,JsonFormat.Options),JsonFormat.Options)!;
            Require(DungeonExecutionCatalog.Find(roundtrip.Tasks[0])!.MapId==2083);
            var old=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(plan,JsonFormat.Options))!;
            old["tasks"]![0]!["dungeon"]!.AsObject().Remove("variantId");
            Require(DungeonExecutionCatalog.Find(JsonSerializer.Deserialize<RoutinePlan>(old.ToJsonString(),JsonFormat.Options)!.Tasks[0])!.MapId==2084);
            task.Dungeon.VariantId="invalid";Require(validator.Validate(plan).Count>0 && DungeonExecutionCatalog.Blocker(task) is not null);
            task.Dungeon.VariantId="default";Require(DungeonExecutionCatalog.Find(task)!.MapId==2084);
            var basket=Target(ActivityExecutionCatalog.Variants.Single(v=>v.ControlId==371149108));basket.Settings.AllowActivityItems=true;
            Require(basket.Copy().Settings.AllowActivityItems);
            Require(DungeonExecutionCatalog.Blocker(basket) is null);
            task.Settings.AllowActivityItems=true;Require(DungeonExecutionCatalog.Blocker(task) is not null);
            var challenge=Target(ActivityExecutionCatalog.Variants.Single(v=>v.ControlId==372070188));challenge.Settings.DoNotClear=true;
            ConfigurationMigration.Upgrade(new RoutinePlan { Tasks=[challenge] });Require(!challenge.Settings.DoNotClear);
            return Task.CompletedTask;
        });
        Test("activity_pan_tao_dynamic_map_is_required_bound_and_not_an_independent_task",async()=>
        {
            var task=Target(ActivityExecutionCatalog.Variants.First(v=>v.ControlId==371149055));
            var backend=new Backend { WrongResolved=true };
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},(_,_)=>Task.CompletedTask).RunAsync(new() { Tasks=[task] });
            Require(result.Status=="uncertain" && result.Attempts==0 && backend.Maps.Count==0);
            Require(ActivityExecutionCatalog.ResolvedMaps.All(m=>m.QuotaLimit==1 && m.QuotaPool=="quota:2140,2141,2174,2175"));
        });
        Test("activity_zhu_xie_fresh_progress_unknown_and_cap_eight",async()=>
        {
            var task=Target(ActivityExecutionCatalog.Variants.Single(v=>v.ControlId==372070188));task.Settings.RepeatMode="available";
            var backend=new Backend { Progress=5 };
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},(_,_)=>Task.CompletedTask).RunAsync(new() { Tasks=[task] });
            Require(result.Status=="completed" && result.Confirmed==3 && backend.Progress==8 && backend.Maps.Count==3);
            var now=DateTimeOffset.UtcNow;var map=ActivityExecutionCatalog.Defaults.Single(m=>m.ControlId==372070188);
            var resources=new GameResourceReadback(new("p","a","s","1"),now,new Dictionary<string,ResourceObservation>(),[]);
            Require(!DungeonRoundPermit.Check(map,task.Settings,resources,now).Allowed);
            resources=resources with { Values=new Dictionary<string,ResourceObservation>{{"zhu-xie-current",new(8,now)}} };
            Require(DungeonRoundPermit.Check(map,task.Settings,resources,now).Status=="insufficient");
            Require(!DungeonRoundPermit.Check(map,task.Settings,resources with { ObservedAt=now.AddMinutes(-3) },now).Allowed);
            task.Settings.DoNotClear=true;Require(DungeonExecutionCatalog.Blocker(task) is not null);
        });
        Test("activity_stop_settles_entered_round_and_unknown_reward_stops_queue",async()=>
        {
            var task=Target(ActivityExecutionCatalog.Variants.Single(v=>v.ControlId==371333512));
            var backend=new Backend();var runner=new DungeonPlanRunner(backend,_=>{},_=>{},(_,_)=>Task.CompletedTask);backend.OnBegin=runner.RequestStop;
            var result=await runner.RunAsync(new() { Tasks=[task] });Require(result.Status=="stopped" && result.Confirmed==1 && backend.Maps.Count==1);
            backend=new Backend { FailSettlement=true };result=await new DungeonPlanRunner(backend,_=>{},_=>{},(_,_)=>Task.CompletedTask).RunAsync(new() { Tasks=[task,Target(ActivityExecutionCatalog.Variants[0])] });
            Require(result.Status=="uncertain" && result.Confirmed==0 && backend.Maps.Count==1 && result.Drops.Count==0);
        });
    }
    private sealed class Backend:IDungeonRoundBackend
    {
        public List<ExecutableDungeon> Maps {get;}=[];
        public bool WrongResolved,FailSettlement;
        public int Progress;
        public Action? OnBegin;
        public Task<DungeonRoundPermit> PreflightAsync(ExecutableDungeon map,ExecutionSettings settings,CancellationToken token)
        {
            if(map.ActivityOperation.StartsWith("pan-tao-")) return Task.FromResult(DungeonRoundPermit.Free with { ResolvedMap=map with { MapId=WrongResolved?60:map.ActivityOperation=="pan-tao-normal"?2140:2141 } });
            if(map.ActivityOperation=="zhu-xie")
            {
                var now=DateTimeOffset.UtcNow;
                return Task.FromResult(DungeonRoundPermit.Check(map,settings,new(new("p","a","s","1"),now,new Dictionary<string,ResourceObservation>{{"zhu-xie-current",new(Progress,now)}},[]),now));
            }
            return Task.FromResult(DungeonRoundPermit.Free);
        }
        public Task<MaterialTrialReply> BeginAsync(ExecutableDungeon map,Guid id,CancellationToken token)
        { Maps.Add(map);OnBegin?.Invoke();return Task.FromResult(new MaterialTrialReply(id,"entered",null,null)); }
        public Task<MaterialTrialReply> SettleAsync(ExecutableDungeon map,Guid id,CancellationToken token)
        { if(map.ActivityOperation=="zhu-xie")Progress++;return Task.FromResult(new MaterialTrialReply(id,FailSettlement?"uncertain":"confirmed",FailSettlement?"SettlementRejected":null,null,FailSettlement?null:[new(102000015,"桃木枝",3)])); }
    }
}
