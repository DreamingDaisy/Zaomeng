using System.Text.Json;
using DreamAssistant.Core;

static class DailyExecutionChecks
{
    static void Require(bool value){if(!value)throw new InvalidOperationException("Daily execution check failed.");}
    static Task Delay(int _,CancellationToken token)=>Task.CompletedTask;
    static TaskInstance Daily(Catalog catalog,string id="RCP-006")
    {var t=id.StartsWith("BTN-")?FeatureOrganization.CreateAction(catalog.Button(id)):catalog.Task(id).Create();t.Enabled=true;return t;}
    static TaskInstance Dungeon(Catalog c)
    {var f=c.Families[0];var r=f.Regions[0];return new() { Kind="dungeon",DefinitionId="DUNGEON",Enabled=true,Dungeon=new() { FamilyId=f.Id,RegionId=r.Id,StageId=r.Stages[0].Id } };}
    public static void Run(Catalog catalog,Action<string,Action> check,string root)
    {
        void Test(string name,Func<Task> f)=>check(name,()=>f().GetAwaiter().GetResult());
        Test("native_competition_defaults_add_no_extra_round_delay",async()=>
        {
            foreach(var id in new[]{"RCP-002","RCP-003","BTN-370062311","BTN-370062317"})
            {
                var task=Daily(catalog,id);Require(task.Settings.BetweenRoundsMs==0);
                task.Settings.BetweenRoundsMs=123;Require(task.Copy().Settings.BetweenRoundsMs==123);
            }
            Require(Daily(catalog,"RCP-001").Settings.BetweenRoundsMs==1000);
            await Task.CompletedTask;
        });
        Test("daily_all_seven_bindings_share_source_flows_and_standalone_snapshot",async()=>
        {
            Require(DailyExecutionCatalog.Workflows.Count==6 && DailyExecutionCatalog.Workflows.Sum(f=>f.Bindings.Count)==7);
            foreach(var b in DailyExecutionCatalog.Workflows.SelectMany(f=>f.Bindings))
            {
                var t=Daily(catalog,b.DefinitionId);var flow=DailyExecutionCatalog.Find(t)!;var backend=new Backend();
                var result=await new DungeonPlanRunner(backend,_=>throw new Exception("daily must not create dungeon"),_=>{},Delay,backend).RunAsync(new() { Tasks=[t] });
                Require(result.Status=="completed" && result.Confirmed==flow.Steps.Count && backend.DailyCalls.Count==flow.Steps.Count && backend.Entries==0);
                Require(result.Tasks[0].DailySteps!.All(s=>s.Status=="confirmed"));
            }
        });
        Test("daily_recipe_and_shortcut_keep_22_and_24_steps",async()=>
        {
            foreach(var pair in new[]{("RCP-006",22),("BTN-370062326",24)})
            {
                var t=Daily(catalog,pair.Item1);var backend=new Backend();
                var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new() { Tasks=[t] });
                Require(result.Confirmed==pair.Item2 && result.Tasks[0].Planned==pair.Item2);
            }
        });
        Test("daily_mixed_queue_preserves_order_and_combines_actual_rewards",async()=>
        {
            var backend=new Backend();var ids=new[]{Daily(catalog,"RCP-008"),Dungeon(catalog),Daily(catalog,"BTN-370062322")};
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new() { Tasks=ids.ToList() });
            Require(result.Status=="completed" && result.Tasks.Select(t=>t.TaskId).SequenceEqual(ids.Select(t=>t.InstanceId)));
            Require(backend.Order.SequenceEqual(new[]{"grid-dice","dungeon","vip-daily"}) && result.Drops.Single().Quantity==6);
        });
        Test("daily_pending_journal_precedes_mutation_and_source_edits_do_not_change_queue",async()=>
        {
            var backend=new Backend();var source=new RoutinePlan { Tasks=[Daily(catalog)] };DungeonExecutionRecord? persisted=null;
            backend.BeforeDaily=()=>{Require(persisted?.Tasks[0].DailySteps?.Last().Status=="pending");source.Tasks.Clear();};
            var result=await new DungeonPlanRunner(backend,_=>{},r=>persisted=r,Delay,backend).RunAsync(source);
            Require(result.Confirmed==22 && source.Tasks.Count==0);
        });
        Test("daily_rejected_steps_remain_rejected_and_other_claims_continue",async()=>
        {
            var backend=new Backend { RejectAt=3 };var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new() { Tasks=[Daily(catalog),Daily(catalog,"RCP-008")] });
            Require(result.Status=="partial" && result.Tasks[0].Status=="partial" && result.Tasks[0].Confirmed==21 && result.Tasks[1].Status=="completed");
            Require(result.Tasks[0].DailySteps![3].Status=="rejected" && result.Tasks[0].DailySteps![3].Rewards is null);
        });
        Test("daily_unknown_or_lost_reply_stops_whole_queue_without_retry",async()=>
        {
            foreach(bool throws in new[]{false,true})
            {
                var backend=new Backend { UnknownAt=2,Throw=throws };var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new() { Tasks=[Daily(catalog),Dungeon(catalog)] });
                Require(result.Status=="uncertain" && backend.DailyCalls.Count==3 && backend.Entries==0 && result.Tasks[1].Status=="waiting");
                Require(result.Tasks[0].DailySteps![2].Status=="uncertain" && result.Confirmed==2 && result.Drops.Single().Quantity==4);
            }
        });
        Test("daily_shop_uncertain_refresh_then_skip_alias_and_continue",async()=>
        {
            foreach(var scenario in new[]{"ok","failed","stop","points"})
            {
                var backend=new Backend{UnknownAt=0,Recover=scenario!="failed"};
                var shop=Daily(catalog,"BTN-370062315");
                if(scenario=="points"){shop.Settings.AllowPointCurrency=true;shop.Settings.PointBudget=100;}
                DungeonExecutionRecord? written=null;
                var runner=new DungeonPlanRunner(backend,_=>{},r=>written=r,Delay,backend);
                backend.OnRefresh=()=>{
                    Require(written?.Tasks[0].Status=="uncertain");
                    backend.UnknownAt=-1;
                    if(scenario=="stop")runner.RequestStop();
                };
                var result=await runner.RunAsync(new(){Tasks=[shop,Daily(catalog,"RCP-005"),Daily(catalog,"BTN-370062317")]});
                if(scenario=="ok")
                {
                    Require(result.Status=="partial" && result.Tasks[0].Status=="uncertain" &&
                        result.Tasks[1].Attempts==0 && result.Tasks[1].EndReason!.Contains("跳过") &&
                        result.Tasks[2].Status=="completed" && backend.DailyCalls.Count==2 && backend.Refreshes==1);
                }
                else Require(result.Status=="uncertain" && result.Tasks[2].Attempts==0 &&
                    backend.DailyCalls.Count==1 && backend.Refreshes==(scenario=="points"?0:1));
            }
        });
        Test("daily_stop_waits_for_inflight_reply_then_starts_no_more_steps",async()=>
        {
            var backend=new Backend();DungeonPlanRunner? runner=null;backend.BeforeDaily=()=>runner!.RequestStop();
            runner=new(backend,_=>{},_=>{},Delay,backend);var result=await runner.RunAsync(new() { Tasks=[Daily(catalog),Dungeon(catalog)] });
            Require(result.Status=="stopped" && backend.DailyCalls.Count==1 && result.Confirmed==1 && backend.Entries==0);
        });
        Test("daily_stop_before_send_removes_unsent_pending_marker",async()=>
        {
            var backend=new Backend();var runner=new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend);
            runner.Changed+=r=>{if(r.Tasks[0].Attempts>0)runner.RequestStop();};
            var result=await runner.RunAsync(new() { Tasks=[Daily(catalog)] });
            Require(result.Status=="stopped" && backend.DailyCalls.Count==0 && result.Attempts==0 && result.Tasks[0].DailySteps!.Count==0);
        });
        Test("daily_journal_failure_blocks_request_and_unsupported_plan_blocks_all",async()=>
        {
            var backend=new Backend();
            try{await new DungeonPlanRunner(backend,_=>{},_=>throw new IOException("fixture"),Delay,backend).RunAsync(new() { Tasks=[Daily(catalog)] });}catch(IOException){}
            Require(backend.DailyCalls.Count==0);
            try{await new DungeonPlanRunner(backend,_=>{},_=>{},Delay,backend).RunAsync(new() { Tasks=[Daily(catalog,"RCP-008"),new TaskInstance { DefinitionId="RCP-unsupported",Enabled=true }] });throw new Exception("accepted unsupported");}
            catch(InvalidOperationException){}
            Require(backend.DailyCalls.Count==0);
        });
        check("daily_parser_rejects_mismatch_missing_fields_and_invalid_rewards",()=>
        {
            var flow=DailyExecutionCatalog.Workflows[0];var id=Guid.NewGuid();var good=new DailyStepReply(id,flow.Key,0,"confirmed",200,[new(102000015,"桃木枝",2)]);
            var parsed=OfficialGameAccountAdapter.ParseDailyReply(JsonSerializer.SerializeToElement(good,JsonFormat.Options),flow,0,id);Require(parsed.Rewards!.Single().Quantity==2);
            foreach(var bad in new[]{good with { RunId=Guid.NewGuid() },good with { Step=1 },good with { Code=500 },good with { Status="uncertain" },good with { Rewards=[new(1,"bad",0)] }})
            {try{OfficialGameAccountAdapter.ParseDailyReply(JsonSerializer.SerializeToElement(bad,JsonFormat.Options),flow,0,id);throw new Exception("bad accepted");}catch(InvalidDataException){}}
            var obj=JsonSerializer.SerializeToNode(good,JsonFormat.Options)!.AsObject();obj.Remove("rewards");
            try{OfficialGameAccountAdapter.ParseDailyReply(JsonSerializer.SerializeToElement(obj),flow,0,id);throw new Exception("missing accepted");}catch(InvalidDataException){}
        });
        Test("daily_history_roundtrip_interrupted_pending_and_unknown_reward_are_distinct",async()=>
        {
            var journal=new DungeonExecutionJournal(Path.Combine(root,"daily-history-"+Guid.NewGuid().ToString("N")));var backend=new Backend { NoRewards=true };
            var result=await new DungeonPlanRunner(backend,_=>{},journal.Write,Delay,backend).RunAsync(new() { Tasks=[Daily(catalog,"RCP-008")] });
            Require(result.UnknownDropRounds==1 && journal.Read().Single().Tasks[0].DailySteps!.Single().Rewards is null);
            var task=result.Tasks[0] with { Status="running",Confirmed=0,DailySteps=[new(Guid.NewGuid(),"领取步骤","pending",null,null)] };
            journal.Write(result with { EndedAt=null,Status="running",Tasks=[task] });
            var read=journal.Read().Single();Require(read.Status=="uncertain" && read.Tasks[0].DailySteps!.Single().Status=="uncertain");
        });
    }
    sealed class Backend:IDailyStepBackend,IDungeonRoundBackend
    {
        public bool Recover;public int Refreshes;public Action? OnRefresh;
        public Task<bool> RefreshSameSaveAsync(CancellationToken token)
        {Refreshes++;OnRefresh?.Invoke();return Task.FromResult(Recover);}
        public int RejectAt=-1,UnknownAt=-1,Entries;public bool Throw,NoRewards;public Action? BeforeDaily;
        public List<int> DailyCalls=[];public List<string> Order=[];
        public Task<DailyStepReply> ExecuteAsync(DailyWorkflow flow,int step,Guid execution,Guid id,CancellationToken token)
        {
            DailyCalls.Add(step);if(step==0)Order.Add(flow.Key);BeforeDaily?.Invoke();
            if(step==UnknownAt && Throw)throw new IOException("fixture lost reply");
            var status=step==UnknownAt?"uncertain":step==RejectAt?"rejected":"confirmed";
            return Task.FromResult(new DailyStepReply(id,flow.Key,step,status,status=="confirmed"?200:status=="rejected"?500:null,status=="confirmed" && !NoRewards?[new(102000015,"桃木枝",2)]:null));
        }
        public Task<DungeonRoundPermit> PreflightAsync(ExecutableDungeon map,ExecutionSettings settings,CancellationToken token)=>Task.FromResult(DungeonRoundPermit.Free);
        public Task<MaterialTrialReply> BeginAsync(ExecutableDungeon map,Guid id,CancellationToken token){Entries++;Order.Add("dungeon");return Task.FromResult(new MaterialTrialReply(id,"entered",null,null));}
        public Task<MaterialTrialReply> SettleAsync(ExecutableDungeon map,Guid id,CancellationToken token)=>Task.FromResult(new MaterialTrialReply(id,"confirmed",null,1,[new(102000015,"桃木枝",2)]));
    }
}
