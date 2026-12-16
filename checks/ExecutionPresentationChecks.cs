using System.Text.Json;
using DreamAssistant.Core;

internal static class ExecutionPresentationChecks
{
    private static void Require(bool value){if(!value)throw new InvalidDataException("Execution presentation check failed.");}
    public static void Run(Catalog catalog,Action<string,Action> check,string root)
    {
        check("inventory_comparison_journal_reopens_per_profile_and_preserves_other_results", () =>
        {
            string directory = Path.Combine(root, "inventory-comparisons-" + Guid.NewGuid().ToString("N"));
            var profile = Guid.NewGuid();
            var journal = new InventoryComparisonJournal(directory, profile);
            var now = DateTimeOffset.UtcNow;
            var first = new InventoryComparisonRecord(now, now.AddMinutes(1), [new(15, "测试材料", "道具", 4)]);
            var second = new InventoryComparisonRecord(now, now.AddMinutes(2), []);
            journal.Write(first);
            journal.Write(second);
            journal.Write(first);
            var reopened = new InventoryComparisonJournal(directory, profile).Read();
            Require(reopened.Count == 2 && reopened[0].AfterAt == second.AfterAt && reopened[1].Changes.Single().Delta == 4);
            Require(new InventoryComparisonJournal(directory, Guid.NewGuid()).Read().Count == 0);
            string saved = File.ReadAllText(Directory.GetFiles(directory).Single());
            Require(!saved.Contains("account", StringComparison.OrdinalIgnoreCase) && !saved.Contains("saveId", StringComparison.OrdinalIgnoreCase));
        });
        check("inventory_delta_uses_same_save_and_keeps_bags_and_signed_changes_separate", () =>
        {
            var save = new GameSaveKey("fixture", "account", "server", "save1");
            var item = new GameInventoryItem(101, "样例材料", "道具", 2, "", null, new Dictionary<string, double>());
            var before = new GameInventoryReadback(save, DateTimeOffset.UtcNow,
                new(10, 2, [item, item with { Quantity = 3 }]), new(10, 1, [item with { Quantity = 1 }]));
            var after = before with { ObservedAt = before.ObservedAt.AddSeconds(1), Items = new(10, 1, [item with { Quantity = 8 }]),
                Equipment = new(10, 0, []) };
            var rows = InventoryComparison.Compare(before, after);
            Require(rows.Count == 2 && rows[0] is { Bag: "道具", Delta: 3 } && rows[1] is { Bag: "装备", Delta: -1 });
            Require(InventoryComparison.CanRetainBaseline(before, null) && InventoryComparison.CanRetainBaseline(before, save) &&
                !InventoryComparison.CanRetainBaseline(before, save with { SaveId = "save2" }) &&
                !InventoryComparison.CanRetainBaseline(before, save with { AccountId = "other" }));
            Require(!InventoryComparison.IsComplete(after with { Equipment = null }));
            try { InventoryComparison.Compare(before, after with { Save = save with { SaveId = "save2" } }); }
            catch (ArgumentException) { return; }
            throw new InvalidDataException("Accepted a different save.");
        });
        check("survival_history_hides_only_empty_tail_and_keeps_the_final_score", () =>
        {
            var begin = new DailyStepRecord(Guid.NewGuid(), "读取并继续生存大冒险 · 星期1", "confirmed", 200, []);
            var final = new DailyStepRecord(Guid.NewGuid(), "回答下一题", "confirmed", 200, [], Detail: "累计积分：73");
            var empty = new DailyStepRecord(Guid.NewGuid(), "回答下一题", "rejected", 0, null, "AlreadyCompleted");
            var task = new DungeonTaskProgress(Guid.NewGuid(), "生存大冒险", 11, 4, 2, "completed", Kind: "daily", DailySteps: [begin, final, empty, empty]);
            Require(ExecutionPresentation.VisibleDailySteps(task).SequenceEqual([begin, final]) && task.DailySteps!.Count == 4);
            Require(ExecutionPresentation.VisibleDailySteps(task with { Status = "partial" }).Count == 4);
            Require(ExecutionPresentation.VisibleDailySteps(task with { DailySteps = [begin, final, empty with { Detail = "有效记录" }] }).Count == 3);
        });
        check("rejected_daily_chain_stops_once_and_shows_failure_not_no_drops",()=>
        {
            var t=catalog.Task("RCP-016").Create();t.Enabled=true;var backend=new Backend { RejectOutcome="Partial" };
            var tracker=new TaskRewardTracker();TaskRewardSummary? summary=null;
            var runner=new DungeonPlanRunner(backend,_=>{},_=>{},(_,_)=>Task.CompletedTask,backend);
            runner.Changed+=r=>summary=tracker.Observe(r)??summary;
            var result=runner.RunAsync(new(){Tasks=[t]}).GetAwaiter().GetResult();
            Require(result.Status=="partial" && backend.Sends==1 && result.Confirmed==0);
            Require(summary!.Text.Contains("500") && summary.Text.Contains("奖励未确认") && !summary.Text.Contains("无物品"));
        });
        check("no_available_attempts_is_skipped_without_fake_battle_or_empty_reward_claim",()=>
        {
            var t=catalog.Task("RCP-002").Create();t.Enabled=true;var backend=new Backend { RejectOutcome="NoAvailableAttempts" };
            var tracker=new TaskRewardTracker();TaskRewardSummary? summary=null;
            var runner=new DungeonPlanRunner(backend,_=>{},_=>{},(_,_)=>Task.CompletedTask,backend);
            runner.Changed+=r=>summary=tracker.Observe(r)??summary;
            var result=runner.RunAsync(new(){Tasks=[t]}).GetAwaiter().GetResult();
            Require(result.Status=="completed" && backend.Sends==1 && summary!.Skipped && summary.Text.Contains("已跳过") && summary.Text.Contains("次数已用完") && !summary.Text.Contains("收益"));
            Require(ExecutionPresentation.Progress(result)=="免费挑战次数已用完");
        });
        check("invalid_initial_daily_condition_does_not_run_dependent_following_steps",()=>
        {
            foreach(var outcome in new[]{"StateUnverified","NotOpen","SelectionUnavailable"})
            {
                var t=catalog.Task("RCP-002").Create();t.Enabled=true;var b=new Backend { RejectOutcome=outcome };
                var result=new DungeonPlanRunner(b,_=>{},_=>{},(_,_)=>Task.CompletedTask,b).RunAsync(new(){Tasks=[t]}).GetAwaiter().GetResult();
                Require(b.Sends==1 && result.Status=="partial");
            }
        });
        check("spent_star_skips_only_that_step_in_both_entry_points",()=>
        {
            foreach(var task in new[]{catalog.Task("RCP-001").Create(),FeatureOrganization.CreateAction(catalog.Button("BTN-370062310"))})
            {
                task.Enabled=true;
                var backend=new Backend {RejectOutcome="NoAvailableAttempts",FirstOnly=true};
                var result=new DungeonPlanRunner(backend,_=>{},_=>{},(_,_)=>Task.CompletedTask,backend)
                    .RunAsync(new(){Tasks=[task]}).GetAwaiter().GetResult();
                Require(backend.Sends==3 && result.Status=="completed" && result.Confirmed==2 &&
                    result.Tasks[0].DailySteps!.First().Outcome=="NoAvailableAttempts" &&
                    ExecutionPresentation.TaskState(result.Tasks[0]).Contains("其余步骤"));
            }
        });
        check("mixed_queue_limit_respects_expanded_daily_work_and_never_reports_truncated_dungeon_as_complete",()=>
        {
            var map=QuickStage.Mainline(catalog)[0];
            var daily=catalog.Task("RCP-002").Create();daily.Enabled=true;
            var fixedRun=map.TaskFor(9999,false);
            var backend=new Backend();
            var runner=new DungeonPlanRunner(backend,_=>{},_=>{},(_,_)=>Task.CompletedTask,backend);
            var result=runner.RunAsync(new(){Tasks=[daily,fixedRun]}).GetAwaiter().GetResult();
            Require(result.Status=="stopped" && result.Reason==ExecutionCapacity.LimitReason &&
                result.Attempts==10000 && result.Tasks[1] is { Confirmed:9997,Planned:9999,Status:"stopped" });
            Require(!ExecutionPresentation.TaskLine(result.Tasks[1]).Contains("已完成"));
            var manual=map.TaskFor(1,false);manual.Settings.RepeatMode="manual";
            Require(DailyExecutionCatalog.PlanBlocker(new(){Tasks=[manual,daily]})!=null);
            var glacier=catalog.Task("RCP-021").Create();glacier.Enabled=true;glacier.Values["target"]=3;
            glacier.Values["count"]=2;
            Require(DailyExecutionCatalog.PlanBlocker(new(){Tasks=[glacier,map.TaskFor(9995,false)]})!=null);
            Require(DailyExecutionCatalog.PlanBlocker(new(){Tasks=[glacier,map.TaskFor(9994,false)]})==null);
        });
        check("mixed_step_status_prioritizes_failure_and_preserves_gains",()=>
        {
            var taskId=Guid.NewGuid();
            var error=new DailyStepRecord(Guid.NewGuid(),"领取","rejected",500,null,"ConditionNotMet");
            var skipped=new DailyStepRecord(Guid.NewGuid(),"检查","rejected",0,null,"AlreadyCompleted");
            var task=new DungeonTaskProgress(taskId,"样例",2,2,0,"not-eligible",Kind:"daily",DailySteps:[error,skipped]);
            var now=DateTimeOffset.UtcNow;
            var run=new DungeonExecutionRecord(Guid.NewGuid(),"样例",now,now,"partial","部分完成",0,2,[task],[],0);
            var summary=new TaskRewardTracker().Observe(run);
            Require(summary?.Reason?.Contains("500")==true && !summary.Skipped);
            var step=new DailyStepRecord(Guid.NewGuid(),"挑战","confirmed",200,[],Costs:[new("souls",20)],Gains:[new("arena-coins",8)]);
            var line=ExecutionPresentation.StepLine(step);
            Require(line.Contains("灵魂支出 20") && line.Contains("竞技币 +8"));
            Require(ExecutionPresentation.TaskLine(task with { Status="completed", DailySteps=[skipped] }).Contains("已跳过"));
            var interrupted=new DungeonTaskProgress(taskId,"样例",3,1,0,"running");
            Require(DailyHistory.Interrupted(interrupted).Status=="uncertain");
        });
        check("task_summaries_cover_more_than100_rounds_and_do_not_mix_task_rewards",()=>
        {
            var f=catalog.Families[0];var region=f.Regions[0];
            TaskInstance Map(int count)=>new(){Kind="dungeon",DefinitionId="DUNGEON",Enabled=true,Dungeon=new(){FamilyId=f.Id,RegionId=region.Id,StageId=region.Stages[0].Id},Settings=new(){RepeatCount=count,BetweenRoundsMs=0}};
            var daily=catalog.Task("RCP-002").Create();daily.Enabled=true;
            var tracker=new TaskRewardTracker();var summaries=new List<TaskRewardSummary>();var backend=new Backend();
            var runner=new DungeonPlanRunner(backend,_=>{},_=>{},(_,_)=>Task.CompletedTask,backend);
            runner.Changed+=r=>{if(tracker.Observe(r) is {} summary)summaries.Add(summary);};
            var result=runner.RunAsync(new(){Tasks=[Map(135),daily,Map(2)]}).GetAwaiter().GetResult();
            Require(result.Status=="completed" && summaries.Count==3);
            Require(summaries[0].Drops.Single().Quantity==270 && summaries[0].UnknownParts==0);
            Require(summaries[1].Drops.Single().Quantity==3 && summaries[1].Gains.Single().Amount==600);
            Require(summaries[2].Drops.Single().Quantity==4 && summaries[2].Gains.Count==0);
            Require(summaries[1].Text.Contains("斗宠积分 +600") && summaries[1].Text.Contains("测试奖励 × 3"));
            Require(tracker.Observe(result) is null);
        });
        check("partial_task_summary_keeps_confirmed_gains_and_unknown_rewards",()=>
        {
            var t=catalog.Task("RCP-002").Create();t.Enabled=true;var backend=new Backend { Partial=true };
            var tracker=new TaskRewardTracker();TaskRewardSummary? summary=null;
            var runner=new DungeonPlanRunner(backend,_=>{},_=>{},(_,_)=>Task.CompletedTask,backend);
            runner.Changed+=r=>summary=tracker.Observe(r)??summary;
            var result=runner.RunAsync(new(){Tasks=[t]}).GetAwaiter().GetResult();
            Require(result.Status=="uncertain" && summary is {UnknownParts:1});
            Require(summary!.Drops.Single().Quantity==1 && summary.Gains.Single().Amount==400 && summary.Text.Contains("缺少明细"));
        });
        check("daily_gain_history_roundtrips_and_older_history_stays_unknown",()=>
        {
            var t=catalog.Task("RCP-002").Create();t.Enabled=true;var backend=new Backend();
            var journal=new DungeonExecutionJournal(Path.Combine(root,"gain-history"));
            new DungeonPlanRunner(backend,_=>{},journal.Write,(_,_)=>Task.CompletedTask,backend).RunAsync(new(){Tasks=[t]}).GetAwaiter().GetResult();
            var record=journal.Read().Single();Require(ExecutionPresentation.Gains(record.Tasks[0].DailySteps!).Single().Amount==600);
            var old=new DailyStepRecord(Guid.NewGuid(),"竞技场","confirmed",200,[]);
            Require(JsonSerializer.Deserialize<DailyStepRecord>(JsonSerializer.Serialize(old,JsonFormat.Options),JsonFormat.Options)!.Gains is null);
            Require(ExecutionPresentation.Gains([old]).Count==0);
        });
        check("gain_parser_rejects_wallets_duplicates_and_unconfirmed_claims",()=>
        {
            var flow=DailyExecutionCatalog.Workflows[0];var id=Guid.NewGuid();
            var good=new DailyStepReply(id,flow.Key,0,"confirmed",200,[],Gains:[new("pet-arena-points",200)]);
            Require(OfficialGameAccountAdapter.ParseDailyReply(JsonSerializer.SerializeToElement(good,JsonFormat.Options),flow,0,id).Gains!.Single().Amount==200);
            foreach(var bad in new[]{good with { Gains=[new("wallet",10000)] },good with {Gains=[new("pet-arena-points",-1)]},good with {Gains=[new("pet-arena-points",200),new("pet-arena-points",200)]},good with {Status="rejected",Code=0,Rewards=null}})
            {try{OfficialGameAccountAdapter.ParseDailyReply(JsonSerializer.SerializeToElement(bad,JsonFormat.Options),flow,0,id);throw new Exception("invalid gains accepted");}catch(InvalidDataException){}}
        });
        check("all16_fixed_theme_selections_migrate_without_changing_map_or_settings",()=>
        {
            var tasks=Enumerable.Range(0,16).Select(n=>new TaskInstance {Kind="dungeon",DefinitionId="DUNGEON",Enabled=true,Dungeon=new(){FamilyId="family-3",RegionId="family-3/all",StageId=(uint)(369431643+n)},Settings=new(){RepeatCount=7}}).ToList();
            var path=Path.Combine(root,"legacy-theme.json");File.WriteAllText(path,JsonSerializer.Serialize(new RoutinePlan {Tasks=tasks},JsonFormat.Options));
            var imported=new WorkspaceStore(Path.Combine(root,"theme-import"),catalog).ImportPlan(path);
            Require(imported.Tasks.Select(t=>t.Dungeon!.StageId).SequenceEqual(tasks.Select(t=>t.Dungeon!.StageId)));
            Require(imported.Tasks.Select(t=>t.Dungeon!.RegionId).Distinct().Count()==4 && imported.Tasks.All(t=>t.Settings.RepeatCount==7));
            Require(catalog.Families[3].Regions.All(r=>r.Stages.Count==4));
        });
    }
    private sealed class Backend:IDungeonRoundBackend,IDailyStepBackend
    {
        public bool Partial,FirstOnly;public string? RejectOutcome;public int Sends;
        public Task<DungeonRoundPermit> PreflightAsync(ExecutableDungeon map,ExecutionSettings settings,CancellationToken token)=>Task.FromResult(DungeonRoundPermit.Free);
        public Task<MaterialTrialReply> BeginAsync(ExecutableDungeon map,Guid id,CancellationToken token)=>Task.FromResult(new MaterialTrialReply(id,"entered",null,null));
        public Task<MaterialTrialReply> SettleAsync(ExecutableDungeon map,Guid id,CancellationToken token)=>Task.FromResult(new MaterialTrialReply(id,"confirmed",null,1,[new(1,"测试材料",2)]));
        public Task<DailyWorkflow> PrepareAsync(TaskInstance task,Guid executionId,CancellationToken token)=>Task.FromResult(new DailyWorkflow("synthetic","斗宠大会",[],Enumerable.Range(1,3).Select(n=>new DailyStep("斗宠大会 · 第"+n+"次","",JsonSerializer.SerializeToElement(new{}),"runtime",0)).ToArray()));
        public Task<DailyStepReply> ExecuteAsync(DailyWorkflow flow,int step,Guid executionId,Guid id,CancellationToken token)
        {
            Sends++;
            if(RejectOutcome is {} outcome && (!FirstOnly || step==0))return Task.FromResult(new DailyStepReply(id,flow.Key,step,"rejected",outcome=="Partial"?500:0,outcome=="Partial"?[]:null,outcome,Detail:outcome=="Partial"?"蟾之地狱：进入未确认（服务器代码 500）":null));
            return Task.FromResult(Partial && step==1
            ?new DailyStepReply(id,flow.Key,step,"uncertain",null,null,"Partial",UnknownRewardParts:1,Gains:[new("pet-arena-points",200)])
            :new DailyStepReply(id,flow.Key,step,"confirmed",200,[new(2,"测试奖励",1)],Gains:[new("pet-arena-points",200)]));
        }
    }
}
