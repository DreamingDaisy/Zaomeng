using System.Text.Json;
using DreamAssistant.Core;

static class PreparedDailyChecks
{
    static void Require(bool value){if(!value)throw new InvalidOperationException("Prepared daily check failed.");}
    public static void Run(Catalog catalog,Action<string,Action> check,string root)
    {
        void Test(string name,Func<Task> run)=>check(name,()=>run().GetAwaiter().GetResult());
        TaskInstance Task()=>FeatureOrganization.CreateAction(catalog.Button("BTN-370062325"));
        check("quick_daily_75_fields_save_reopen_and_isolate_custom_plan",()=>
        {
            var workspace=WorkspaceState.Create(catalog);
            var original=workspace.ActivePlan.PlanId;
            var draft=QuickDailyPlan.Draft(catalog,workspace.ActiveProfile);
            Require(draft.Tasks.Count==34 && draft.Tasks.Sum(t=>t.Values.Count+1)==75 &&
                draft.Tasks.All(t=>!t.Enabled && DailyExecutionCatalog.Find(t)!=null));
            File.WriteAllText(Path.Combine(root,"quick-daily-defaults.json"),JsonSerializer.Serialize(draft,JsonFormat.Options));
            var arena=draft.Tasks.FindIndex(t=>t.DefinitionId=="RCP-002");
            Require(draft.Tasks[arena-1].DefinitionId=="BTN-370062323");
            foreach(var task in draft.Tasks)
            {
                task.Enabled=true;
                if (task.Kind=="daily")
                    foreach(var field in catalog.Task(task.DefinitionId).Fields.Where(f=>f.Key!="enabled"))
                        task.Values[field.Key]=field.Type=="choice"?field.Options.Last(o=>o.IsSelectable).Index:17;
            }
            draft.Tasks[arena].Daily.Count=4;
            workspace.ActiveProfile.QuickDaily=draft;
            var store=new WorkspaceStore(Path.Combine(root,"quick-daily"),catalog);
            store.Save(workspace);
            var loaded=store.Load();
            var copy=QuickDailyPlan.Draft(catalog,loaded.ActiveProfile);
            Require(copy.Tasks[arena].Daily.Count==4 && loaded.ActivePlan.PlanId==original &&
                copy.Tasks.Zip(draft.Tasks).All(p=>p.First.Enabled && p.First.DefinitionId==p.Second.DefinitionId &&
                p.First.Values.SequenceEqual(p.Second.Values)));
            copy.Tasks[arena].Daily.Count=9;
            Require(loaded.ActiveProfile.QuickDaily!.Tasks[arena].Daily.Count==4);
            copy.Tasks.Reverse();Require(!QuickDailyPlan.HasOriginalOrder(catalog,copy));
            loaded.ActiveProfile.QuickDaily=copy;
            try { store.Save(loaded); throw new Exception("invalid order saved"); } catch(InvalidDataException) {}
        });
        check("quick_daily_save_scope_persists_without_cross_account_grants",()=>
        {
            var workspace=WorkspaceState.Create(catalog);
            var store=new WorkspaceStore(Path.Combine(root,"daily-per-save"),catalog);
            var profile=workspace.ActiveProfile;
            var a=new GameSaveKey("provider","private-actor-772","realm-A","slot-one");
            var b=a with {SaveId="slot-two"};
            TaskInstance Pick(RoutinePlan p)=>p.Tasks.Single(t=>t.DefinitionId=="RCP-019");
            var local=QuickDailyPlan.Create(catalog);
            var first=Pick(local);
            first.Enabled=true;first.Values["count"]=3;
            first.Daily.DisassembleFeathers=true;
            first.Daily.AllowItems=true;first.Daily.ItemLimit=9;
            first.Daily.AllowContribution=true;first.Daily.ContributionBudget=30;
            first.Settings.AllowPointCurrency=true;first.Settings.PointBudget=80;
            first.Daily.PetTeam=["p1","p2","p3"];
            profile.QuickDaily=local;
            var draft=QuickDailyPlan.Draft(catalog,profile,a);
            var bound=Pick(draft);
            Require(bound.Enabled && bound.Values["count"]==3 && QuickDailyPlan.ExtraCosts(bound)==null &&
                bound.Daily.PetTeam.All(string.IsNullOrEmpty) && bound.Settings.PointBudget==0 && bound.Daily.ItemLimit==0 &&
                bound.Daily.ContributionBudget==0 && first.Daily.DisassembleFeathers);
            bound.Daily.DisassembleFeathers=true;bound.Values["count"]=5;
            Require(QuickDailyPlan.Commit(profile,a,draft,()=>{store.Save(workspace);return true;}));
            bound.Values["count"]=11;
            Require(Pick(QuickDailyPlan.Draft(catalog,profile,a)).Values["count"]==5);
            var other=QuickDailyPlan.Draft(catalog,profile,b);
            Pick(other).Values["count"]=8;
            Require(QuickDailyPlan.Commit(profile,b,other,()=>{store.Save(workspace);return true;}));
            Require(!File.ReadAllText(store.FilePath).Contains("private-actor-772"));
            var loaded=store.Load().ActiveProfile;
            Require(Pick(QuickDailyPlan.Draft(catalog,loaded,a)).Daily.DisassembleFeathers &&
                Pick(QuickDailyPlan.Draft(catalog,loaded,b)).Values["count"]==8 &&
                !Pick(QuickDailyPlan.Draft(catalog,loaded,b)).Daily.DisassembleFeathers &&
                Pick(QuickDailyPlan.Draft(catalog,loaded)).Values["count"]==3);
            foreach(var otherSave in new[]{a with {AccountId="other"},a with {ServerId="other"},a with {ProviderId="other"}})
                Require(!QuickDailyPlan.HasSave(loaded,otherSave) && !Pick(QuickDailyPlan.Draft(catalog,loaded,otherSave)).Daily.DisassembleFeathers);
            Require(!QuickDailyPlan.Commit(loaded,a,other,()=>false) &&
                Pick(QuickDailyPlan.Draft(catalog,loaded,a)).Values["count"]==5);
            var extra=a with {SaveId="third"};
            try {QuickDailyPlan.Commit(loaded,extra,other,()=>throw new IOException());}catch(IOException){}
            Require(!QuickDailyPlan.HasSave(loaded,extra));
            profile.SaveDailyPlans[QuestReceipt.Scope(a)].Tasks.Reverse();
            try {store.Save(workspace);throw new Exception("invalid scoped order saved");}catch(InvalidDataException){}
        });
        check("daily_multitarget_expansion_and_fixed_count_guards",()=>
        {
            var glacier=catalog.Task("RCP-021").Create();
            glacier.Values["target"]=3;
            glacier.Values["count"]=3;
            Require(DailyExecutionCatalog.BattleRounds(glacier)==9 && DailyExecutionCatalog.RoundHint(glacier)!.Contains("共 9 轮"));
            glacier.Values["count"]=3334;
            Require(DailyExecutionCatalog.Blocker(glacier)!=null);
            var sand=catalog.Task("RCP-022").Create();
            sand.Values["target"]=5;sand.Values["count"]=12;
            Require(DailyExecutionCatalog.FixedRounds(sand) && DailyExecutionCatalog.BattleRounds(sand)==2);
            var mount=catalog.Task("RCP-019").Create();
            mount.Values["target"]=4;mount.Values["count"]=1251;
            Require(DailyExecutionCatalog.Blocker(mount)==null);
            mount.Daily.DisassembleFeathers=true;
            Require(DailyExecutionCatalog.Blocker(mount)!=null);
        });
        check("daily_35_nightmares_and_51_rohan_tiers_match_independent_catalog",()=>
        {
            var nightmare=catalog.Task("RCP-032").Create();
            nightmare.Enabled=true;
            foreach(var target in catalog.Task("RCP-032").Fields.Single(f=>f.Key=="target").Options)
            {
                nightmare.Values["target"]=target.Index;
                var map=DungeonExecutionCatalog.Maps.Single(m=>m.Name=="噩梦"+target.Text.Trim().Replace("钟暑","钟晷") ||
                    target.Index==8 && m.MapId==380);
                Require(DailyExecutionCatalog.RouteHint(nightmare)!.Contains(map.Name.Replace("钟暑","钟晷")) &&
                    DailyExecutionCatalog.Blocker(nightmare)==null);
            }
            var rohan=catalog.Task("RCP-020").Create();
            rohan.Enabled=true;
            int exact=0,alias=0,missing=0;
            var mode=catalog.Task("RCP-020").Fields.Single(f=>f.Key=="mode");
            foreach(var target in catalog.Task("RCP-020").Fields.Single(f=>f.Key=="target").Options)
            {
                rohan.Values["target"]=target.Index;
                var choices=DailyExecutionCatalog.DisplayChoices(rohan,mode);
                foreach(var tier in choices)
                {
                    rohan.Values["mode"]=tier.Index;
                    var label=target.Text+(tier.Index==0 ? "" : (tier.Index+1)+"阶");
                    var map=DungeonExecutionCatalog.Maps.SingleOrDefault(m=>m.Name==label);
                    if (map!=null)
                    {
                        Require(DailyExecutionCatalog.TierNote(rohan,tier.Index)==null &&
                            DailyExecutionCatalog.RouteHint(rohan)!.EndsWith(label));exact++;
                    }
                    else if (DailyExecutionCatalog.HasRoute(rohan))
                    {
                        Require(tier.Text.Contains("实际执行") && DailyExecutionCatalog.RouteHint(rohan)!.Contains("实际执行"));alias++;
                    }
                    else
                    {
                        Require(tier.Text.Contains("无对应路线") && DailyExecutionCatalog.PlanBlocker(new(){Tasks=[rohan]})!=null);missing++;
                    }
                }
            }
            Require((exact,alias,missing)==(27,18,6) && mode.Options[2].Text=="三阶");
        });
        check("quick_daily_blocks_only_selected_missing_routes",()=>
        {
            var plan=QuickDailyPlan.Create(catalog);
            var task=plan.Tasks.Single(t=>t.DefinitionId=="RCP-020");
            task.Values["target"]=0;task.Values["mode"]=2;
            Require(QuickDailyPlan.Unavailable(plan)==null);
            task.Enabled=true;Require(QuickDailyPlan.Unavailable(plan)!=null);
            task.Values["mode"]=0;Require(QuickDailyPlan.Unavailable(plan)==null);
        });
        check("daily_original_recipe_and_button_coverage_and_route_preview",()=>
        {
            Require(catalog.Tasks.Select(t=>t.Create()).Where(t=>!DailyExecutionCatalog.IsLocalSurvival(t)).All(t=>DailyExecutionCatalog.Find(t) is not null));
            Require(catalog.Buttons.Where(b=>FeatureOrganization.Locate(b).CanQueue).All(b=>DailyExecutionCatalog.Find(FeatureOrganization.CreateAction(b)) is not null));
            var t=catalog.Task("RCP-020").Create();t.Values["target"]=0;t.Values["mode"]=2;
            Require(DailyExecutionCatalog.RouteHint(t)!.Contains("没有"));t.Values["mode"]=0;Require(DailyExecutionCatalog.RouteHint(t)!.Contains("挑战顺序"));
        });
        check("survival_old_plan_entries_load_but_only_local_preview_is_available",()=>
        {
            var old = catalog.Task("RCP-007").Create();
            old.Enabled = true;
            var weekday = new TaskInstance { Kind = "action", DefinitionId = "BTN-369431616", Enabled = true };
            var plan = new RoutinePlan { Tasks = [old, weekday] };
            Require(new PlanValidator(catalog).Validate(plan).Count == 0);
            Require(plan.Tasks.All(t => DailyExecutionCatalog.IsLocalSurvival(t) && DailyExecutionCatalog.Find(t) is null));
            Require(DailyExecutionCatalog.PlanBlocker(plan) is not null);
            plan.Tasks.Add(Task());
            Require(DailyExecutionCatalog.PlanBlocker(plan) is null);
        });
        check("daily_legacy_defaults_preserve_native_counts_and_explicit_null_is_invalid",()=>
        {
            var data=JsonSerializer.SerializeToNode(FeatureOrganization.CreateAction(catalog.Button("BTN-370062315")),JsonFormat.Options)!.AsObject();data.Remove("daily");
            var old=JsonSerializer.Deserialize<TaskInstance>(data,JsonFormat.Options)!;
            Require(old.Daily.Count==3);
            data["daily"]=null;var bad=JsonSerializer.Deserialize<TaskInstance>(data,JsonFormat.Options)!;
            Require(new PlanValidator(catalog).Validate(new(){Tasks=[bad]}).Count>0);
            var copy=old.Copy();copy.Daily.PetTeam[0]="other";copy.Daily.Answers[0]=2;
            Require(old.Daily.PetTeam[0]=="" && old.Daily.Answers[0]==1);
        });
        check("daily_competition_single_uses_remaining_and_batch_preserves_native_ten",()=>
        {
            foreach(var pair in new[]{("BTN-370062311","RCP-002"),("BTN-370062317","RCP-003")})
            {
                var single=FeatureOrganization.CreateAction(catalog.Button(pair.Item1));var batch=catalog.Task(pair.Item2).Create();
                Require(single.Daily.ChallengeCountMode=="available" && batch.Daily.ChallengeCountMode=="fixed" && batch.Daily.Count==10);
                var data=JsonSerializer.SerializeToNode(single,JsonFormat.Options)!.AsObject();data["daily"]!.AsObject().Remove("challengeCountMode");
                Require(JsonSerializer.Deserialize<TaskInstance>(data,JsonFormat.Options)!.Daily.ChallengeCountMode=="fixed");
                var copy=single.Copy();copy.Daily.ChallengeCountMode="fixed";Require(single.Daily.ChallengeCountMode=="available");
            }
        });
        check("noncombat_plan_keeps_shop_and_donation_without_battles_or_authorizations",()=>
        {
            var daily=DailyExecutionCatalog.CreateNonCombatTemplate(catalog);
            Require(daily.Tasks.Select(t=>t.DefinitionId).SequenceEqual(new[]{"RCP-011","RCP-013","BTN-370062323","RCP-004","RCP-005","RCP-008","RCP-009","RCP-012","RCP-006"}));
            Require(daily.Tasks.All(t=>!t.Enabled && !t.Settings.AllowPointCurrency && !t.Daily.AllowSouls && !t.Daily.AllowContribution));
            Require(new PlanValidator(catalog).Validate(daily).Count==0);
            daily.Tasks[0].Enabled=true;
            Require(!DailyExecutionCatalog.CreateNonCombatTemplate(catalog).Tasks[0].Enabled);
        });
        check("legacy_template_adds_weekend_before_arena_without_changing_legacy_definitions",()=>
        {
            var old=RoutinePlan.Create(catalog);var current=DailyExecutionCatalog.CreateCurrentTemplate(catalog);
            Require(old.Tasks.Count==34 && current.Tasks.Count==35 && current.Tasks.All(t=>!t.Enabled));
            Require(current.Tasks.FindIndex(t=>t.DefinitionId=="BTN-370062323")<current.Tasks.FindIndex(t=>t.DefinitionId=="RCP-002"));
            Require(current.Tasks.Where(t=>t.Kind=="daily").Select(t=>t.DefinitionId).SequenceEqual(old.Tasks.Select(t=>t.DefinitionId)));
            Require(new PlanValidator(catalog).Validate(current).Count==0);
        });
        Test("missing_pet_team_stops_current_daily_once_and_keeps_actionable_history",async()=>
        {
            var b=new Backend { MissingTeam=true };var result=await new DungeonPlanRunner(b,_=>{},_=>{},(_,_)=>System.Threading.Tasks.Task.CompletedTask,b).RunAsync(new(){Tasks=[Task()]});
            Require(b.Sends==1 && result.Tasks[0].Attempts==1 && result.Tasks[0].Status=="not-eligible");
            Require(DailyHistory.Status(result.Tasks[0].DailySteps!.Single()).Contains("选择三只"));
        });
        Test("daily_prepared_steps_expand_and_journal_before_each_send",async()=>
        {
            var b=new Backend();var written=new List<DungeonExecutionRecord>();
            b.CheckPending=(step)=>Require(written.Last().Tasks[0].DailySteps!.Last().Status=="pending");
            var t=Task();var runner=new DungeonPlanRunner(b,_=>throw new Exception("unexpected dungeon"),written.Add,(_,_)=>System.Threading.Tasks.Task.CompletedTask,b);
            var result=await runner.RunAsync(new(){Tasks=[t]});
            Require(result.Status=="completed" && result.Tasks[0].Planned==3 && result.Tasks[0].TaskId==t.InstanceId && b.Sends==3);
        });
        Test("daily_partial_known_drops_and_charges_survive_unknown_stop_and_history",async()=>
        {
            var journal=new DungeonExecutionJournal(Path.Combine(root,"prepared-"+Guid.NewGuid().ToString("N")));var b=new Backend { Partial=true };
            var t=Task();t.Settings.AllowPointCurrency=true;t.Settings.PointBudget=100;
            var result=await new DungeonPlanRunner(b,_=>{},journal.Write,(_,_)=>System.Threading.Tasks.Task.CompletedTask,b).RunAsync(new(){Tasks=[t,Task()]});
            Require(result.Status=="uncertain" && b.Sends==2 && result.Drops.Single().Quantity==5 && result.PointsSpent==25 && result.UnknownPointCharges==1);
            var read=journal.Read().Single();Require(read.Drops.Single().Quantity==5 && read.Tasks[0].DailySteps![1].Rewards!.Single().Quantity==3);
        });
        check("daily_partial_parser_retains_only_valid_reward_and_cost_records",()=>
        {
            var id=Guid.NewGuid();var flow=DailyExecutionCatalog.Workflows[0];
            var good=new DailyStepReply(id,flow.Key,0,"uncertain",null,[new(1,"synthetic",2)],"Partial",10,"unknown",1,[new("souls",1000)]);
            Require(OfficialGameAccountAdapter.ParseDailyReply(JsonSerializer.SerializeToElement(good,JsonFormat.Options),flow,0,id).Rewards!.Count==1);
            foreach(var bad in new[]{good with { Outcome=null },good with { Costs=[new("souls",-1)] },good with { PointStatus="arbitrary" },good with { UnknownRewardParts=-1 }})
            {try{OfficialGameAccountAdapter.ParseDailyReply(JsonSerializer.SerializeToElement(bad,JsonFormat.Options),flow,0,id);throw new Exception("bad accepted");}catch(InvalidDataException){}}
        });
        Test("daily_already_done_is_visible_without_false_confirmed_count",async()=>
        {
            var b=new Backend { Already=true };var result=await new DungeonPlanRunner(b,_=>{},_=>{},(_,_)=>System.Threading.Tasks.Task.CompletedTask,b).RunAsync(new(){Tasks=[Task()]});
            Require(result.Status=="completed" && result.Confirmed==0 && result.Tasks[0].DailySteps!.All(s=>s.Outcome=="AlreadyCompleted"));
        });
    }
    sealed class Backend:IDailyStepBackend,IDungeonRoundBackend
    {
        public int Sends;public bool Partial,Already,MissingTeam;public Action<int>? CheckPending;
        public Task<DailyWorkflow> PrepareAsync(TaskInstance task,Guid invocation,CancellationToken token)=>System.Threading.Tasks.Task.FromResult(new DailyWorkflow("prepared:"+invocation.ToString("D"),"synthetic daily",[new(task.Kind,task.DefinitionId)],Enumerable.Range(0,3).Select(n=>new DailyStep("synthetic step "+n,"",JsonSerializer.SerializeToElement(new{}),"runtime",0)).ToArray()));
        public Task<DailyStepReply> ExecuteAsync(DailyWorkflow flow,int step,Guid invocation,Guid id,CancellationToken token)
        {
            CheckPending?.Invoke(step);Sends++;
            return System.Threading.Tasks.Task.FromResult(MissingTeam?new DailyStepReply(id,flow.Key,step,"rejected",0,null,"PetTeamRequired"):Already?new DailyStepReply(id,flow.Key,step,"rejected",0,null,"AlreadyCompleted"):
                Partial && step==1?new DailyStepReply(id,flow.Key,step,"uncertain",null,[new(1,"synthetic",3)],"Partial",15,"unknown"):
                new DailyStepReply(id,flow.Key,step,"confirmed",200,[new(1,"synthetic",2)],PointsSpent:Partial?10:0,PointStatus:Partial?"confirmed":"free"));
        }
        public Task<DungeonRoundPermit> PreflightAsync(ExecutableDungeon m,ExecutionSettings s,CancellationToken t)=>throw new Exception("unexpected dungeon");
        public Task<MaterialTrialReply> BeginAsync(ExecutableDungeon m,Guid id,CancellationToken t)=>throw new Exception("unexpected dungeon");
        public Task<MaterialTrialReply> SettleAsync(ExecutableDungeon m,Guid id,CancellationToken t)=>throw new Exception("unexpected dungeon");
    }
}
