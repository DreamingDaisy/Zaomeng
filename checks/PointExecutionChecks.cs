using DreamAssistant.Core;

internal static class PointExecutionChecks
{
    public static void Run(Catalog catalog,Action<string,Action> check)
    {
        static void Require(bool condition) { if(!condition) throw new InvalidOperationException("Point execution contract failed"); }
        static Task Delay(int _,CancellationToken token) { token.ThrowIfCancellationRequested();return Task.CompletedTask; }
        void Test(string name,Func<Task> run)=>check(name,()=>run().GetAwaiter().GetResult());
        TaskInstance Target(ExecutableDungeon map,int count=1,int budget=1000)
        {
            var f=catalog.Families.Single(f=>f.Regions.Any(r=>r.Stages.Any(s=>s.Id==map.ControlId)));
            var r=f.Regions.Single(r=>r.Stages.Any(s=>s.Id==map.ControlId));
            var variant=ActivityExecutionCatalog.Variants.FirstOrDefault(v=>v.Map==map);
            return new() { Kind="dungeon",DefinitionId="DUNGEON",Enabled=true,Dungeon=new() { FamilyId=f.Id,RegionId=r.Id,StageId=map.ControlId,VariantId=variant?.Id??"default" },Settings=new() { RepeatCount=count,AllowPointCurrency=true,PointBudget=budget,SettlementDelayMs=1,BetweenRoundsMs=0 } };
        }
        var flower=DungeonExecutionCatalog.Maps.Single(m=>m.MapId==2084);
        Test("points_all_supported_ui_bindings_pay_only_the_quoted_phase",async()=>
        {
            var cases=DungeonExecutionCatalog.Maps.Concat(ActivityExecutionCatalog.Variants.Select(v=>v.Map)).Where(DungeonPointCosts.Supports).DistinctBy(m=>(m.ControlId,m.MapId,m.Name)).ToArray();
            Require(cases.Length>=75 && DungeonPointCosts.Rules.Count==79);
            foreach(var map in cases)
            {
                var task=Target(map);Require(DungeonExecutionCatalog.Blocker(task) is null);
                var backend=new Backend { Exhausted=true };var rounds=new List<MaterialRunRecord>();
                var result=await new DungeonPlanRunner(backend,rounds.Add,_=>{},Delay).RunAsync(new() { Tasks=[task] });
                Require(result.Status=="completed" && result.Confirmed==1 && result.PointsSpent>0 && result.PointsSpent<=1000);
                Require(backend.Begins.Count(m=>m.ExpectedPointCost>0)==1 && rounds.Where(r=>r.EndedAt is not null).Sum(r=>r.PointsSpent??0)==result.PointsSpent);
                Require(backend.Begins.All(m=>m.AllowPointCurrency && m.PointBudgetRemaining>=m.ExpectedPointCost));
            }
        });
        Test("points_available_mode_uses_free_rounds_then_stops_at_task_budget",async()=>
        {
            var task=Target(flower,budget:200);task.Settings.RepeatMode="available";
            var backend=new Backend { Wallet=250 };
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[task] });
            Require(result.Status=="completed" && result.Confirmed==5 && result.PointsSpent==200 && backend.Wallet==50);
            Require(backend.Begins.Select(m=>m.ExpectedPointCost).SequenceEqual(new[]{0,0,0,100,100}));
        });
        Test("points_insufficient_wallet_skip_and_stop_preserve_actual_expense",async()=>
        {
            foreach(var policy in new[]{"skip","stop"})
            {
                var task=Target(flower,3,300);task.Settings.OnInsufficient=policy;
                var main=Target(DungeonExecutionCatalog.Maps.Single(m=>m.MapId==60 && m.ExecutionCategory=="standard"));main.Settings.AllowPointCurrency=false;
                var backend=new Backend { Wallet=150,Exhausted=true };
                var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[task,main] });
                Require(result.Status=="partial" && result.Tasks[0].Confirmed==1 && result.PointsSpent==100);
                Require(backend.Begins.Count==(policy=="skip"?2:1));
            }
        });
        Test("points_each_task_has_its_own_budget_and_queue_reports_sum",async()=>
        {
            var a=Target(flower,budget:100);a.Settings.RepeatMode="available";var b=a.Copy();b.Enabled=true;
            var result=await new DungeonPlanRunner(new Backend { Exhausted=true },_=>{},_=>{},Delay).RunAsync(new() { Tasks=[a,b] });
            Require(result.Status=="completed" && result.Confirmed==2 && result.PointsSpent==200 && result.Tasks.All(t=>t.PointsSpent==100 && t.PointBudget==100));
        });
        Test("points_unknown_or_changed_fee_settles_once_keeps_loot_and_stops_queue",async()=>
        {
            foreach(var mode in new[]{"unknown","mismatch"})
            {
                var backend=new Backend { Exhausted=true,FeeMode=mode };var rounds=new List<MaterialRunRecord>();
                var result=await new DungeonPlanRunner(backend,rounds.Add,_=>{},Delay).RunAsync(new() { Tasks=[Target(flower,3),Target(flower)] });
                Require(result.Status=="uncertain" && result.Confirmed==1 && result.Drops.Single().Quantity==2 && backend.Begins.Count==1 && backend.Settles==1);
                Require(result.PointsSpent==(mode=="unknown"?0:150) && result.UnknownPointCharges==(mode=="unknown"?1:0));
                var round=rounds.Last();Require(round.Confirmed && round.PointStatus==mode && round.PointsSpent==(mode=="unknown"?null:150));
            }
        });
        Test("points_lost_entry_response_is_unknown_and_never_replayed",async()=>
        {
            var backend=new Backend { Exhausted=true,TimeoutBegin=true };var rounds=new List<MaterialRunRecord>();DungeonExecutionRecord? pending=null;
            backend.OnBegin=()=>Require(pending?.UnknownPointCharges==1 && pending.PointsSpent==0);
            var result=await new DungeonPlanRunner(backend,rounds.Add,r=>pending=r,Delay).RunAsync(new() { Tasks=[Target(flower,2)] });
            Require(result.Status=="uncertain" && result.UnknownPointCharges==1 && backend.Begins.Count==1 && backend.Settles==0);
            Require(rounds.Last().PointStatus=="unknown" && rounds.Last().PointsSpent is null);
        });
        Test("points_rejected_settlement_retains_entry_fee_without_false_success",async()=>
        {
            var backend=new Backend { Exhausted=true,RejectSettlement=true };var rounds=new List<MaterialRunRecord>();
            var result=await new DungeonPlanRunner(backend,rounds.Add,_=>{},Delay).RunAsync(new() { Tasks=[Target(flower,3)] });
            Require(result.Status=="uncertain" && result.Confirmed==0 && result.PointsSpent==100 && rounds.Last().PointsSpent==100 && !rounds.Last().Confirmed);
        });
        Test("points_spiral_own_limit_blocks_before_paid_preparation",async()=>
        {
            var map=DungeonExecutionCatalog.Maps.Single(m=>m.MapId==2023);var backend=new Backend { Exhausted=true,OwnExhausted=true };
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[Target(map)] });
            Require(result.Status=="partial" && result.Attempts==0 && backend.Begins.Count==0 && result.PointsSpent==0);
        });
        Test("points_forged_quote_and_missing_balance_stop_before_entry",async()=>
        {
            foreach(var mode in new[]{"forged","missing","stale"})
            {
                var backend=new Backend { Exhausted=true,QuoteMode=mode };
                var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[Target(flower)] });
                Require(result.Status=="uncertain" && result.Attempts==0 && backend.Begins.Count==0);
            }
            Require(!DungeonPointCosts.Supports(DungeonExecutionCatalog.Maps.Single(m=>m.MapId==300)));
            var task=Target(flower,budget:0);Require(DungeonExecutionCatalog.Blocker(task) is not null);
            task.Settings.AllowPointCurrency=false;Require(DungeonExecutionCatalog.Blocker(task) is null);
        });
        Test("points_journals_keep_free_legacy_pending_and_actual_expense_distinct",()=>
        {
            var dir=Path.Combine(Path.GetTempPath(),"dream-points-"+Guid.NewGuid().ToString("N"));var journal=new MaterialRunJournal(dir);
            try
            {
                var now=DateTimeOffset.UtcNow;
                var old=new MaterialRunRecord(Guid.NewGuid(),now,now,"completed","ended",true,true,null,0,[]);
                journal.Write(old);Require(journal.Read().Single().PointsSpent==0);
                journal.Write(old with { RunId=Guid.NewGuid(),EndedAt=null,Status="running",Confirmed=false,ExpectedPointCost=100,PointsSpent=null,PointStatus="pending",Drops=null });
                Require(journal.Read()[0].PointStatus=="unknown" && journal.Read()[0].PointsSpent is null);
                journal.Write(old with { RunId=Guid.NewGuid(),ExpectedPointCost=100,PointsSpent=150,PointStatus="mismatch" });
                Require(journal.Read()[0].PointsSpent==150);
            }
            finally { if(Directory.Exists(dir)) Directory.Delete(dir,true); }
            return Task.CompletedTask;
        });
    }
    private sealed class Backend:IDungeonRoundBackend
    {
        public long Wallet=5000;
        public bool Exhausted,OwnExhausted,TimeoutBegin,RejectSettlement;
        public string FeeMode="normal",QuoteMode="normal";
        private readonly Dictionary<string,int> used=[];
        private readonly Dictionary<Guid,(long? Spent,string Status)> fees=[];
        public readonly List<ExecutableDungeon> Begins=[];
        public int Settles;
        public Action? OnBegin;
        public Task<DungeonRoundPermit> PreflightAsync(ExecutableDungeon map,ExecutionSettings settings,CancellationToken token)
        {
            var requested=map;
            if(map.MapId<0)map=ActivityExecutionCatalog.ResolvedMaps.Single(m=>m.MapId==(map.ActivityOperation=="pan-tao-normal"?2140:2141)) with { Name=map.Name,DoNotClear=map.DoNotClear,ReserveStamina=map.ReserveStamina };
            var now=DateTimeOffset.UtcNow;var quotas=new List<GameQuotaObservation>();
            if(map.QuotaLimit>0)
            {
                if(!used.ContainsKey(map.QuotaPool!)) used[map.QuotaPool!]=Exhausted?map.QuotaLimit:0;
                int value=used[map.QuotaPool!];quotas.Add(new(map.QuotaGameId==0?map.MapId:map.QuotaGameId,map.Name,"副本",Math.Max(0,map.QuotaLimit-value),value,map.QuotaLimit,map.QuotaPeriod,map.QuotaPool!));
                if(map.OwnQuotaLimit>0)quotas.Add(new(map.MapId,map.Name,"副本",OwnExhausted?0:map.OwnQuotaLimit,OwnExhausted?map.OwnQuotaLimit:0,map.OwnQuotaLimit,"daily","quota:"+map.MapId));
            }
            var values=new Dictionary<string,ResourceObservation>{{"stamina",new(600,now)}};
            if(QuoteMode!="missing") values["points"]=new(Wallet,QuoteMode=="stale"?now.AddMinutes(-3):now);
            var permit=DungeonRoundPermit.Check(map,settings,new(new("p","a","s","1"),now,values,quotas),now);
            if(QuoteMode=="forged")permit=DungeonRoundPermit.Free with { PointCharges=[new(map.MapId,101)] };
            if(requested.MapId<0)permit=permit with { ResolvedMap=map };
            return Task.FromResult(permit);
        }
        public Task<MaterialTrialReply> BeginAsync(ExecutableDungeon map,Guid id,CancellationToken token)
        {
            Begins.Add(map);OnBegin?.Invoke();if(TimeoutBegin)throw new TimeoutException("synthetic");
            long? spent=FeeMode=="unknown" && map.ExpectedPointCost>0?null:map.ExpectedPointCost+(FeeMode=="mismatch" && map.ExpectedPointCost>0?50:0);
            string status=map.ExpectedPointCost==0?"free":FeeMode=="normal"?"confirmed":FeeMode;
            Wallet-=spent??0;fees[id]=(spent,status);
            if(map.QuotaLimit>0 && map.MapId==(map.QuotaGameId==0?map.MapId:map.QuotaGameId))used[map.QuotaPool!]++;
            return Task.FromResult(new MaterialTrialReply(id,"entered",null,null,PointsSpent:spent,PointStatus:status));
        }
        public Task<MaterialTrialReply> SettleAsync(ExecutableDungeon map,Guid id,CancellationToken token)
        { Settles++;return Task.FromResult(new MaterialTrialReply(id,RejectSettlement?"uncertain":"confirmed",RejectSettlement?"SettlementRejected":null,null,RejectSettlement?null:[new(102000015,"桃木枝",2)],fees[id].Spent,fees[id].Status)); }
    }
}
