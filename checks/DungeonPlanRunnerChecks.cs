using DreamAssistant.Core;

internal static class DungeonPlanRunnerChecks
{
    public static void Run(Catalog catalog, Action<string,Action> check)
    {
        TaskInstance TaskAt(int map,int count=1)
        {
            var target=DungeonExecutionCatalog.Maps.First(m=>m.MapId==map);
            var family=catalog.Families.Single(f=>f.Regions.Any(r=>r.Stages.Any(s=>s.Id==target.ControlId)));
            var region=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==target.ControlId));
            return new() { Kind="dungeon",DefinitionId="DUNGEON",Enabled=true,Dungeon=new() { FamilyId=family.Id,RegionId=region.Id,StageId=target.ControlId },Settings=new() { RepeatCount=count,SettlementDelayMs=1,BetweenRoundsMs=0 } };
        }
        static void Require(bool condition) { if (!condition) throw new InvalidOperationException("Execution contract failed"); }
        static Task Delay(int _,CancellationToken token) { token.ThrowIfCancellationRequested();return System.Threading.Tasks.Task.CompletedTask; }
        void Test(string name,Func<System.Threading.Tasks.Task> action) => check(name,()=>action().GetAwaiter().GetResult());
        TaskInstance MythicTask(uint control,int count=1)
        {
            var target=DungeonExecutionCatalog.Maps.Single(m=>m.ControlId==control);
            var family=catalog.Families.Single(f=>f.Regions.Any(r=>r.Stages.Any(s=>s.Id==control)));
            var region=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==control));
            return new() { Kind="dungeon",DefinitionId="DUNGEON",Enabled=true,Dungeon=new() { FamilyId=family.Id,RegionId=region.Id,StageId=control },Settings=new() { RepeatCount=count,SettlementDelayMs=1,BetweenRoundsMs=0 } };
        }
        Test("guardian_ancient_forest_twenty_exact_paths_and_both_modes",async()=>
        {
            var expected=new (uint Control,int[] Path)[] {
                (369413928,[2034]),(369413929,[2054]),(369413930,[2067,2080]),(369413931,[2126]),
                (371902876,[2146]),(371902881,[2160]),(371902877,[2147]),(371962822,[2162]),(371902878,[2155]),(371992378,[2163]),
                (371902879,[2158]),(371992455,[2167]),(371902880,[2150]),(372022041,[2168]),
                (369433331,[2024,2036]),(369433332,[2024,2037]),(369433333,[2024,2038]),(369433334,[2024,2043]),(369434166,[2025]),(369434169,[2049]) };
            foreach(var e in expected)
            foreach(var nonclear in new[]{true,false})
            {
                var task=MythicTask(e.Control);task.Settings.DoNotClear=nonclear;
                var map=DungeonExecutionCatalog.Find(task)!;task.Settings.RepeatCount=map.QuotaLimit==1?1:2;
                var backend=new Backend { ThemeRemaining=map.QuotaLimit };var records=new List<MaterialRunRecord>();
                Require(DungeonExecutionCatalog.Blocker(task) is null && map.SpecialEntranceId==e.Control && map.StaminaCost==0);
                var result=await new DungeonPlanRunner(backend,records.Add,_=>{},Delay).RunAsync(new() { Tasks=[task] });
                Require(result.Status=="completed" && result.Confirmed==task.Settings.RepeatCount);
                Require(backend.Begins.SequenceEqual(Enumerable.Range(0,task.Settings.RepeatCount).SelectMany(_=>e.Path)) && backend.Settles.SequenceEqual(backend.Begins));
                Require(backend.ClearModes.All(x=>x==nonclear) && backend.SpecialEntrances.All(x=>x==e.Control));
                Require(result.Drops.Single().Quantity==task.Settings.RepeatCount*e.Path.Length*3 && records.Where(r=>r.EndedAt is not null).All(r=>r.Confirmed));
                Require(backend.Stamina==600 && backend.ThemeRemaining==(map.QuotaLimit>0?map.QuotaLimit-task.Settings.RepeatCount:0));
            }
        });
        Test("ancient_available_consumes_one_shared_two_use_pool_across_ten_entries",async()=>
        {
            var maps=DungeonExecutionCatalog.Maps.Where(m=>m.ExecutionCategory=="ancient").ToArray();
            Require(maps.Length==10 && maps.All(m=>m.QuotaLimit==2 && m.QuotaPool=="quota:2146,2147,2150,2155,2158,2160,2162,2163,2167,2168"));
            var backend=new Backend { ThemeRemaining=2 };
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[MythicTask(371902876),MythicTask(372022041,2)] });
            Require(result.Status=="partial" && result.Confirmed==2 && backend.ThemeRemaining==0 && backend.Begins.SequenceEqual(new[]{2146,2168}));
            var available=MythicTask(371962822);available.Settings.RepeatMode="available";backend=new Backend { ThemeRemaining=2 };
            result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[available] });
            Require(result.Status=="completed" && result.Confirmed==2 && result.Tasks[0].Status=="exhausted");
        });
        Test("guardian_and_forest_finish_whole_chain_on_stop_and_preserve_front_when_child_fails",async()=>
        {
            foreach(var pair in new (uint Control,int Front,int Back)[]{(369413930,2067,2080),(369433331,2024,2036)})
            {
                var backend=new Backend { ThemeRemaining=1 };DungeonPlanRunner? runner=null;backend.OnBegin=()=>runner!.RequestStop();runner=new(backend,_=>{},_=>{},Delay);
                var result=await runner.RunAsync(new() { Tasks=[MythicTask(pair.Control,3)] });
                Require(result.Status=="stopped" && result.Confirmed==1 && backend.Begins.SequenceEqual(new[]{pair.Front,pair.Back}));
                backend=new Backend { ThemeRemaining=1,FailMap=pair.Back };
                result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[MythicTask(pair.Control),MythicTask(369413931)] });
                Require(result.Status=="uncertain" && result.Confirmed==0 && result.Drops.Single().Quantity==3 && backend.Begins.SequenceEqual(new[]{pair.Front,pair.Back}));
            }
        });
        Test("guardian_forest_ancient_keep_resource_rules_and_require_point_budget",async()=>
        {
            foreach(var map in DungeonExecutionCatalog.Maps.Where(m=>m.ExecutionCategory is "guardian" or "ancient" or "forest"))
            {
                var task=MythicTask(map.ControlId);task.Settings.AllowPointCurrency=true;Require(DungeonExecutionCatalog.Blocker(task) is not null);
                task.Settings.AllowPointCurrency=false;task.Settings.RepeatMode="available";
                Require((DungeonExecutionCatalog.Blocker(task) is null)==(map.QuotaLimit>0));
                if(map.QuotaLimit>0)
                {
                    var now=DateTimeOffset.UtcNow;
                    GameResourceReadback Snapshot(string pool,int limit,string period)=>new(new("p","a","s","1"),now,new Dictionary<string,ResourceObservation>(),[new(map.MapId,map.Name,"副本",1,limit-1,limit,period,pool)]);
                    Require(DungeonRoundPermit.Check(map,new(),Snapshot(map.QuotaPool!,map.QuotaLimit,"daily"),now).Allowed);
                    Require(!DungeonRoundPermit.Check(map,new(),Snapshot("wrong",map.QuotaLimit,"daily"),now).Allowed);
                    Require(!DungeonRoundPermit.Check(map,new(),Snapshot(map.QuotaPool!,999,"daily"),now).Allowed);
                    Require(!DungeonRoundPermit.Check(map,new(),Snapshot(map.QuotaPool!,map.QuotaLimit,"weekly"),now).Allowed);
                }
            }
            var west=DungeonExecutionCatalog.Maps.Single(m=>m.ControlId==369413931);
            Require(west.MapId==2126 && west.ContinuationMaps is null && west.QuotaLimit==0);
            await System.Threading.Tasks.Task.CompletedTask;
        });
        Test("companion_all_31_paths_modes_repeats_and_one_charge_per_chain",async()=>
        {
            var expected=new (uint Control,int[] Path)[] {
                (369432056,[2001,2004,2005,2006]),(369432057,[2026,2028,2031,2032]),(369432058,[2044,2045,2047,2048]),
                (369432059,[2094,2095]),(369432060,[2096,2097]),(369432061,[2098,2099]),(369432062,[2100,2101]),
                (369432063,[2102,2103]),(369432064,[2104,2105]),(369432065,[2106,2107]),(369432066,[2108,2109]),
                (369882464,[2128]),(370182249,[2129]),(370421539,[2130]),(370421540,[2131]),
                (369432386,[7001,7002]),(369432387,[7001,7003]),(369432388,[7001,7004]),(369432389,[7001,7005]),
                (369432395,[2112]),(369432396,[2113]),(369432397,[2114]),(369432398,[2115]),(369432400,[2123]),
                (369432401,[2122]),(369434256,[2124]),(369644793,[2125]),(371180171,[2142]),(371210236,[2143]),(371257959,[2144]),(371300326,[2145]) };
            foreach(var e in expected)
            foreach(var nonclear in new[]{true,false})
            {
                var task=MythicTask(e.Control,2);task.Settings.DoNotClear=nonclear;
                var map=DungeonExecutionCatalog.Find(task)!;var backend=new Backend { ThemeRemaining=map.QuotaLimit };
                Require(DungeonExecutionCatalog.Blocker(task) is null && map.SpecialEntranceId==e.Control);
                var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[task] });
                Require(result.Status=="completed" && result.Confirmed==2 && result.Attempts==2);
                Require(backend.Begins.SequenceEqual(e.Path.Concat(e.Path)) && backend.Settles.SequenceEqual(backend.Begins));
                Require(backend.SpecialEntrances.All(x=>x==e.Control) && backend.ClearModes.All(x=>x==nonclear));
                Require(backend.Stamina==600 && backend.ThemeRemaining==(map.QuotaLimit>0?map.QuotaLimit-2:0));
                Require(result.Drops.Single().Quantity==e.Path.Length*6);
            }
            Require(DungeonExecutionCatalog.Maps.Count==260);
        });
        Test("companion_stop_completes_four_scenes_and_tail_failure_keeps_front_drops",async()=>
        {
            var backend=new Backend();DungeonPlanRunner? runner=null;backend.OnBegin=()=>runner!.RequestStop();runner=new(backend,_=>{},_=>{},Delay);
            var result=await runner.RunAsync(new() { Tasks=[MythicTask(369432056,3)] });
            Require(result.Status=="stopped" && result.Confirmed==1 && backend.Begins.SequenceEqual(new[]{2001,2004,2005,2006}) && backend.ThemeRemaining==2);
            backend=new Backend { FailMap=2005 };
            result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[MythicTask(369432056,2),MythicTask(369432386)] });
            Require(result.Status=="uncertain" && result.Confirmed==0 && result.Drops.Single().Quantity==6 && backend.Begins.SequenceEqual(new[]{2001,2004,2005}));
        });
        Test("companion_available_uses_shared_pool_and_training_needs_explicit_rounds",async()=>
        {
            var backend=new Backend();var one=MythicTask(369432059,2);var two=MythicTask(369432060,2);
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[one,two] });
            Require(result.Status=="partial" && result.Confirmed==3 && backend.ThemeRemaining==0 && backend.Begins.SequenceEqual(new[]{2094,2095,2094,2095,2096,2097}));
            var available=MythicTask(369432395);available.Settings.RepeatMode="available";backend=new Backend { ThemeRemaining=2 };
            result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[available] });
            Require(result.Status=="completed" && result.Confirmed==2);
            var training=MythicTask(369432386);training.Settings.RepeatMode="available";
            Require(DungeonExecutionCatalog.Blocker(training) is not null);
            training.Settings.RepeatMode="fixed";training.Settings.AllowPointCurrency=true;
            Require(DungeonExecutionCatalog.Blocker(training) is not null);
        });
        Test("special_all_sixteen_original_routes_repeat_and_keep_modes",async()=>
        {
            var expected=new (uint Control,int[] Path)[] { (372446793,[45]),(372446792,[49]),(372446791,[52]),(372446790,[55]),(372446787,[58]),(372446788,[61]),(372446789,[63]),(372446796,[31,1016]),(372446797,[1017,34]),(372446798,[1019,37]),(372446799,[48,1027]),(372446800,[51,1031]),(372446801,[54,1036]),(372446802,[57,1041]),(372446803,[60,1045]),(372446804,[64,1050]) };
            foreach(var e in expected)
            foreach(var nonclear in new[]{true,false})
            {
                var task=MythicTask(e.Control,2);task.Settings.DoNotClear=nonclear;var map=DungeonExecutionCatalog.Find(task)!;
                Require(map.SpecialEntranceId==e.Control && map.RouteLabel is not null && DungeonExecutionCatalog.Blocker(task) is null);
                var backend=new Backend();var records=new List<MaterialRunRecord>();
                var result=await new DungeonPlanRunner(backend,records.Add,_=>{},Delay).RunAsync(new() { Tasks=[task] });
                Require(result.Status=="completed" && result.Confirmed==2 && result.Attempts==2 && backend.Begins.SequenceEqual(e.Path.Concat(e.Path)));
                Require(backend.SpecialEntrances.All(x=>x==e.Control) && backend.Settles.SequenceEqual(backend.Begins) && backend.Stamina==600 && backend.ClearModes.All(x=>x==nonclear));
                Require(result.Drops.Single().Quantity==e.Path.Length*6 && records.Last().Confirmed);
            }
        });
        Test("special_stops_after_complete_weapon_chain_and_retains_front_rewards_on_failure",async()=>
        {
            var backend=new Backend();DungeonPlanRunner? runner=null;backend.OnBegin=()=>runner!.RequestStop();runner=new(backend,_=>{},_=>{},Delay);
            var result=await runner.RunAsync(new() { Tasks=[MythicTask(372446803,4)] });
            Require(result.Status=="stopped" && result.Confirmed==1 && backend.Begins.SequenceEqual(new[]{60,1045}));
            backend=new Backend { FailMap=1045 };result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[MythicTask(372446803,2),MythicTask(372446793)] });
            Require(result.Status=="uncertain" && result.Confirmed==0 && result.Drops.Single().Quantity==3 && backend.Begins.SequenceEqual(new[]{60,1045}));
        });
        Test("special_does_not_change_normal_main_routes_and_blocks_points",async()=>
        {
            var backend=new Backend();var task=TaskAt(45);Require(DungeonExecutionCatalog.Find(task)!.SpecialEntranceId==0);
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[task,MythicTask(372446793)] });
            Require(result.Confirmed==2 && backend.Begins.SequenceEqual(new[]{45,45}));
            task=MythicTask(372446796);task.Settings.AllowPointCurrency=true;Require(DungeonExecutionCatalog.Blocker(task) is not null);
            task.Settings.AllowPointCurrency=false;task.Settings.RepeatMode="available";Require(DungeonExecutionCatalog.Blocker(task) is not null);
        });
        Test("mythic_thirteen_original_entries_preserve_targets_costs_and_both_modes",async()=>
        {
            var expected=new (uint Control,int Root,int? Next)[] { (370391366,90001,null),(370391385,90008,null),(370391365,90012,null),(369431322,9001,null),(369431321,9002,9003),(369431320,9004,null),(369431326,9005,9006),(369431325,9007,9008),(369431324,9009,9011),(369431332,9012,9013),(369431331,9014,9015),(369431328,9014,9016),(369431330,9017,9018) };
            foreach(var e in expected)
            foreach(var nonClear in new[]{true,false})
            {
                var task=MythicTask(e.Control);task.Settings.DoNotClear=nonClear;var map=DungeonExecutionCatalog.Find(task)!;
                Require(map.MapId==e.Root && DungeonExecutionCatalog.Blocker(task) is null);
                var backend=new Backend { ThemeRemaining=10 };var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[task] });
                Require(result.Status=="completed" && result.Attempts==1 && result.Confirmed==1 && backend.ClearModes.All(x=>x==nonClear));
                Require(backend.Begins.SequenceEqual(e.Next is int next?new[]{e.Root,next}:new[]{e.Root}) && backend.Settles.SequenceEqual(backend.Begins));
                Require(backend.Stamina==(e.Root>=90000?600:480) && result.Drops.Single().Quantity==(e.Next is null?3:6));
            }
        });
        Test("mirror_three_entrances_share_ten_weekly_uses_and_keep_stamina",async()=>
        {
            var backend=new Backend { ThemeRemaining=10 };var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[MythicTask(370391366,4),MythicTask(370391385,4),MythicTask(370391365,4)] });
            Require(result.Status=="partial" && result.Confirmed==10 && result.Attempts==10 && backend.ThemeRemaining==0 && backend.Stamina==600);
            Require(result.Tasks[2].Status=="insufficient" && result.Reason!.Contains("本周"));
        });
        Test("mirror_available_stops_at_weekly_pool_and_rejects_daily_substitution",async()=>
        {
            var task=MythicTask(370391366);task.Settings.RepeatMode="available";var backend=new Backend { ThemeRemaining=2 };
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[task] });
            Require(result.Status=="completed" && result.Confirmed==2 && result.Tasks[0].Status=="exhausted");
            var map=DungeonExecutionCatalog.Find(task)!;var now=DateTimeOffset.UtcNow;
            GameResourceReadback Snapshot(string period)=>new(new("p","a","s","1"),now,new Dictionary<string,ResourceObservation>(),[new(map.MapId,map.Name,"镜域",1,9,10,period,map.QuotaPool!)]);
            Require(DungeonRoundPermit.Check(map,new(),Snapshot("weekly"),now).Allowed);
            Require(!DungeonRoundPermit.Check(map,new(),Snapshot("daily"),now).Allowed);
        });
        Test("mythic_hidden_branch_finishes_before_stop_and_no_second_stamina_charge",async()=>
        {
            foreach(var control in new uint[]{369431331,369431328})
            {
                var backend=new Backend();DungeonPlanRunner? runner=null;backend.OnBegin=()=>runner!.RequestStop();runner=new(backend,_=>{},_=>{},Delay);
                var result=await runner.RunAsync(new() { Tasks=[MythicTask(control,3)] });
                Require(result.Status=="stopped" && result.Confirmed==1 && result.Attempts==1 && backend.Stamina==480 && backend.Begins.Count==2 && backend.Preflights==1);
            }
        });
        Test("mythic_hidden_failure_preserves_entry_rewards_without_replay",async()=>
        {
            var backend=new Backend { FailMap=9016 };var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[MythicTask(369431328,2),MythicTask(369431331)] });
            Require(result.Status=="uncertain" && result.Confirmed==0 && result.Attempts==1 && result.Drops.Single().Quantity==3 && backend.Begins.SequenceEqual(new[]{9014,9016}));
        });
        Test("rohan_observes_common_entry_count_instead_of_stage_count",async()=>
        {
            var map=DungeonExecutionCatalog.Maps.Single(m=>m.MapId==6002);var now=DateTimeOffset.UtcNow;
            GameResourceReadback Snapshot(int id)=>new(new("p","a","s","1"),now,new Dictionary<string,ResourceObservation>(),[new(id,"公共入口","副本",1,2,3,"daily","quota:6001")]);
            Require(DungeonRoundPermit.Check(map,new(),Snapshot(6001),now).Allowed);
            Require(!DungeonRoundPermit.Check(map,new(),Snapshot(6002),now).Allowed);
            var backend=new Backend { ThemeRemaining=1 };var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[TaskAt(6002,2)] });
            Require(result.Status=="partial" && result.Attempts==1 && result.Confirmed==1);
        });
        Test("spiral_settles_front_and_target_before_honoring_stop",async()=>
        {
            var backend=new Backend { ThemeRemaining=5,Stamina=0 };DungeonPlanRunner? runner=null;backend.OnBegin=()=>runner!.RequestStop();
            runner=new(backend,_=>{},_=>{},Delay);
            var task=TaskAt(2008,2);task.Settings.ReserveStamina=600;
            var result=await runner.RunAsync(new() { Tasks=[task] });
            Require(result.Status=="stopped" && result.Attempts==1 && result.Confirmed==1 && backend.Begins.SequenceEqual(new[]{2007,2008}) && backend.ThemeRemaining==4 && backend.Stamina==0);
        });
        Test("spiral_entry_bag_rejection_stops_and_explains_without_settling_target",async()=>
        {
            var backend=new Backend { ThemeRemaining=5,BagFullMap=2008 };
            var records=new List<MaterialRunRecord>();
            var result=await new DungeonPlanRunner(backend,records.Add,_=>{},Delay).RunAsync(new() { Tasks=[TaskAt(2008,2)] });
            Require(result.Status=="rejected" && result.Confirmed==0 && result.Reason!.Contains("背包空间不足"));
            Require(records.Last().Reason==result.Reason && backend.Begins.SequenceEqual(new[]{2007,2008}) && backend.Settles.SequenceEqual(new[]{2007}));
        });
        Test("turn_wheel_requires_own_quota_as_well_as_common_entry",async()=>
        {
            var map=DungeonExecutionCatalog.Maps.Single(m=>m.MapId==2023);var now=DateTimeOffset.UtcNow;
            GameResourceReadback Snapshot(long own)=>new(new("p","a","s","1"),now,new Dictionary<string,ResourceObservation>(),[new(2007,"入口","副本",5,0,5,"daily","quota:2007"),new(2023,"转轮","副本",own,1-own,1,"daily","quota:2023")]);
            Require(DungeonRoundPermit.Check(map,new(),Snapshot(1),now).Allowed);
            Require(!DungeonRoundPermit.Check(map,new(),Snapshot(0),now).Allowed);
            Require(DungeonExecutionCatalog.Blocker(TaskAt(2023)) is null);
            var clear=TaskAt(2023);clear.Settings.DoNotClear=false;Require(DungeonExecutionCatalog.Blocker(clear) is null);
            await System.Threading.Tasks.Task.CompletedTask;
        });
        Test("all_spiral_targets_clear_even_with_legacy_settings_and_keep_settlement_delay",async()=>
        {
            foreach(var mid in new[]{2008,2009,2010,2011,2012,2023})
            foreach(var nonclear in new[]{true,false})
            {
                var task=TaskAt(mid);task.Settings.DoNotClear=nonclear;
                var backend=new Backend { ThemeRemaining=5 };var records=new List<MaterialRunRecord>();var delays=new List<int>();
                var result=await new DungeonPlanRunner(backend,records.Add,_=>{},(ms,token)=>{delays.Add(ms);return Delay(ms,token);}).RunAsync(new() { Tasks=[task] });
                Require(result.Status=="completed" && backend.Begins.SequenceEqual(new[]{2007,mid}));
                Require(backend.ClearModes.SequenceEqual(new[]{false,false}) && delays[0]==1 && delays[1]==1);
                Require(records.All(record=>!record.DoNotClear) && task.Settings.DoNotClear==nonclear);
            }
        });
        Test("limited_dungeon_quota_pool_is_bound_to_public_rule",async()=>
        {
            var map=DungeonExecutionCatalog.Maps.Single(m=>m.MapId==6021);var now=DateTimeOffset.UtcNow;
            GameResourceReadback Snapshot(string pool)=>new(new("p","a","s","1"),now,new Dictionary<string,ResourceObservation>(),[new(map.MapId,map.Name,"副本",1,2,3,"daily",pool)]);
            Require(DungeonRoundPermit.Check(map,new(),Snapshot(map.QuotaPool!),now).Allowed);
            Require(!DungeonRoundPermit.Check(map,new(),Snapshot("quota:6026"),now).Allowed);
            Require(DungeonExecutionCatalog.Maps.Single(m=>m.MapId==6026).QuotaPool!=map.QuotaPool);
            await System.Threading.Tasks.Task.CompletedTask;
        });
        Test("theme_shared_daily_quota_is_not_reused_by_another_map",async()=>
        {
            var backend=new Backend();var first=TaskAt(2068,2);var second=TaskAt(2116,2);
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[first,second,TaskAt(60)] });
            Require(result.Status=="partial" && result.Confirmed==4 && backend.ThemeRemaining==0 && backend.Begins.SequenceEqual(new[]{2068,2068,2116,60}));
            Require(result.Tasks[1].Status=="insufficient");
        });
        Test("theme_available_mode_stops_at_pool_exhaustion_and_keeps_next_main",async()=>
        {
            var backend=new Backend { ThemeRemaining=2 };var theme=TaskAt(2070);theme.Settings.RepeatMode="available";
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[theme,TaskAt(60)] });
            Require(result.Status=="completed" && result.Confirmed==3 && result.Tasks[0].Status=="exhausted");
        });
        Test("theme_resource_without_matching_quota_is_unknown_not_free",async()=>
        {
            var map=DungeonExecutionCatalog.Maps.Single(m=>m.MapId==2068);var now=DateTimeOffset.UtcNow;
            Require(!DungeonRoundPermit.Check(map,new(),new(new("p","a","s","1"),now,new Dictionary<string,ResourceObservation>(),[]),now).Allowed);
            await System.Threading.Tasks.Task.CompletedTask;
        });
        Test("nightmare_available_mode_uses_current_shared_stamina_and_reserve",async()=>
        {
            var backend=new Backend { Stamina=240 };var first=TaskAt(513);first.Settings.RepeatMode="available";first.Settings.ReserveStamina=60;
            var second=TaskAt(500);second.Settings.RepeatMode="available";second.Settings.ReserveStamina=60;
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[first,second] });
            Require(result.Status=="completed" && result.Confirmed==3 && backend.Stamina==60 && backend.Begins.SequenceEqual(new[]{513,10390,513,10390,513,10390}));
            Require(result.Tasks.All(t=>t.Status=="exhausted") && backend.Preflights==5);
        });
        Test("nightmare_fixed_shortage_skip_retains_partial_and_runs_next_main",async()=>
        {
            var backend=new Backend { Stamina=60 };var first=TaskAt(513,3);
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[first,TaskAt(60)] });
            Require(result.Status=="partial" && result.Attempts==2 && result.Confirmed==2 && result.Tasks[0].Status=="insufficient" && backend.Begins.SequenceEqual(new[]{513,10390,60}));
        });
        Test("nightmare_fixed_shortage_stop_never_attempts_next_task",async()=>
        {
            var backend=new Backend { Stamina=0 };var first=TaskAt(513);first.Settings.OnInsufficient="stop";
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[first,TaskAt(60)] });
            Require(result.Status=="partial" && result.Attempts==0 && backend.Begins.Count==0);
        });
        Test("nightmare_available_stop_with_following_tasks_is_not_full_completion",async()=>
        {
            var backend=new Backend { Stamina=0 };var first=TaskAt(513);first.Settings.RepeatMode="available";first.Settings.OnInsufficient="stop";
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[first,TaskAt(60)] });
            Require(result.Status=="stopped" && result.Tasks[1].Status=="waiting" && result.Attempts==0);
        });
        Test("nightmare_two_phase_round_finishes_before_stop_and_charges_once",async()=>
        {
            foreach(var mid in new[]{460,515,501,504,507,510,513,601})
            {
                var backend=new Backend { Stamina=600 };DungeonPlanRunner? runner=null;backend.OnBegin=()=>runner!.RequestStop();
                var records=new List<MaterialRunRecord>();runner=new(backend,records.Add,_=>{},Delay);
                var result=await runner.RunAsync(new() { Tasks=[TaskAt(mid,2)] });
                var chain=new[]{mid}.Concat(DungeonExecutionCatalog.Maps.Single(m=>m.MapId==mid).ContinuationMaps!).ToArray();
                Require(result.Status=="stopped" && result.Attempts==1 && result.Confirmed==1 && backend.Begins.SequenceEqual(chain) && backend.Preflights==1);
                Require(backend.Stamina==600-DungeonExecutionCatalog.Maps.Single(m=>m.MapId==mid).StaminaCost && result.Drops.Single().Quantity==6 && records.Count(r=>r.Confirmed)==2);
            }
        });
        Test("nightmare_phase_two_failure_preserves_only_confirmed_drops",async()=>
        {
            var backend=new Backend { Stamina=600,FailMap=516 };
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[TaskAt(515,3),TaskAt(60)] });
            Require(result.Status=="uncertain" && result.Confirmed==0 && result.Attempts==1 && result.Drops.Single().Quantity==3 && backend.Begins.SequenceEqual(new[]{515,516}));
        });
        Test("nightmare_boss_reward_is_counted_only_after_both_phases",async()=>
        {
            foreach(var mid in new[]{501,504,507,510,513,601})
            foreach(var nonClear in new[]{true,false})
            {
                var backend=new Backend { EmptyNightmareEntry=true };var task=TaskAt(mid,2);task.Settings.DoNotClear=nonClear;
                var records=new List<MaterialRunRecord>();var result=await new DungeonPlanRunner(backend,records.Add,_=>{},Delay).RunAsync(new() { Tasks=[task] });
                Require(result.Status=="completed" && result.Attempts==2 && result.Confirmed==2 && result.Drops.Single().Quantity==6 && result.UnknownDropRounds==0);
                Require(records.Count(r=>r.Confirmed)==4 && records.All(r=>r.DropProjectionVersion==2) && backend.Stamina==480 && backend.Preflights==2);
                Require(backend.ClearModes.All(x=>x==nonClear) && records.Any(r=>r.MapName.Contains("BOSS 关")));
            }
        });
        Test("nightmare_boss_failure_does_not_count_entry_as_full_success_or_retry",async()=>
        {
            var backend=new Backend { EmptyNightmareEntry=true,FailMap=10390 };var task=TaskAt(513,3);
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[task,TaskAt(60)] });
            Require(result.Status=="uncertain" && result.Confirmed==0 && result.Attempts==1 && result.Drops.Count==0 && backend.Begins.SequenceEqual(new[]{513,10390}));
        });
        Test("legacy_nightmare_entry_only_history_is_identified_without_invented_rewards",async()=>
        {
            var directory=Path.Combine(Path.GetTempPath(),"dream-old-nightmare-"+Guid.NewGuid().ToString("N"));
            try
            {
                var journal=new DungeonExecutionJournal(directory);var task=TaskAt(513);
                var result=await new DungeonPlanRunner(new Backend(),_=>{},_=>{},Delay).RunAsync(new() { Tasks=[task] });
                journal.Write(result with { ExecutionFlowVersion=0,Drops=[] });
                var old=journal.Read().Single();Require(old.Status=="partial" && old.Confirmed==0 && old.Attempts==1 && old.Reason!.Contains("只包含噩梦副本首关") && old.Drops.Count==0);
                journal.Write(old);Require(journal.Read().Single().Reason==old.Reason);
                var rounds=new MaterialRunJournal(directory);rounds.Write(new(Guid.NewGuid(),DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,"completed","ended",true,true,null,null,[],"噩梦幽都鬼城",DropProjectionVersion:1));
                Require(rounds.Read().Single().Drops is null && rounds.Read().Single().Reason!.Contains("只包含首关"));
            }
            finally { if(Directory.Exists(directory)) Directory.Delete(directory,true); }
        });
        Test("nightmare_resource_observation_missing_stale_future_or_unconfirmed_blocks",async()=>
        {
            var map=DungeonExecutionCatalog.Maps.Single(m=>m.MapId==513);var now=DateTimeOffset.UtcNow;
            var settings=new ExecutionSettings { ReserveStamina=60 };
            GameResourceReadback Snapshot(DateTimeOffset at,bool confirmed=true)=>new(new("p","a","s","1"),at,new Dictionary<string,ResourceObservation>{{"stamina",new(120,at,confirmed)}},[]);
            Require(!DungeonRoundPermit.Check(map,settings,null,now).Allowed && !DungeonRoundPermit.Check(map,settings,Snapshot(now.AddMinutes(-3)),now).Allowed);
            Require(!DungeonRoundPermit.Check(map,settings,Snapshot(now.AddMinutes(1)),now).Allowed && !DungeonRoundPermit.Check(map,settings,Snapshot(now,false),now).Allowed);
            Require(DungeonRoundPermit.Check(map,settings,Snapshot(now),now).Allowed);
            await System.Threading.Tasks.Task.CompletedTask;
        });
        Test("queue_runs_maps_in_order_counts_exact_rounds_and_accumulates",async()=>
        {
            var backend=new Backend();var rounds=new List<MaterialRunRecord>();var states=new List<DungeonExecutionRecord>();
            var plan=new RoutinePlan { Tasks=[TaskAt(59,2),TaskAt(60,1),TaskAt(61,2),TaskAt(62,1)] };
            var runner=new DungeonPlanRunner(backend,rounds.Add,states.Add,Delay);
            var result=await runner.RunAsync(plan);
            Require(result.Status=="completed" && result.Confirmed==6 && result.Attempts==6);
            Require(backend.Begins.SequenceEqual(new[]{59,59,60,61,61,62}) && backend.Settles.SequenceEqual(backend.Begins));
            Require(result.Drops.Single().Quantity==18 && result.Tasks.All(t=>t.Status=="completed") && result.UnknownDropRounds==0);
            Require(rounds.Where(r=>r.Confirmed).All(r=>r.BatchId==result.BatchId) && rounds.Select(r=>r.RunId).Distinct().Count()==6);
        });
        Test("queue_preserves_clear_option_in_backend_and_persisted_round",async()=>
        {
            var backend=new Backend();var records=new List<MaterialRunRecord>();var task=TaskAt(60);task.Settings.DoNotClear=false;
            await new DungeonPlanRunner(backend,records.Add,_=>{},Delay).RunAsync(new() { Tasks=[task] });
            Require(backend.ClearModes.SequenceEqual(new[]{false}) && !records.Last().DoNotClear);
        });
        Test("queue_stop_during_entry_settles_current_round_once",async()=>
        {
            var backend=new Backend();DungeonPlanRunner? runner=null;
            backend.OnBegin=()=>runner!.RequestStop();runner=new(backend,_=>{},_=>{},Delay);
            var result=await runner.RunAsync(new() { Tasks=[TaskAt(60,4),TaskAt(59)] });
            Require(result.Status=="stopped" && result.Confirmed==1 && backend.Begins.Count==1 && backend.Settles.Count==1);
        });
        Test("queue_stop_in_between_round_wait_never_enters_next_map",async()=>
        {
            var backend=new Backend();DungeonPlanRunner? runner=null;
            runner=new(backend,_=>{},_=>{},(ms,token)=> { if(ms==7) runner!.RequestStop();return Delay(ms,token); });
            var first=TaskAt(60);first.Settings.BetweenRoundsMs=7;
            var result=await runner.RunAsync(new() { Tasks=[first,TaskAt(59)] });
            Require(result.Status=="stopped" && backend.Begins.SequenceEqual(new[]{60}) && result.Confirmed==1);
        });
        Test("queue_snapshot_ignores_midrun_plan_edits",async()=>
        {
            var backend=new Backend();var plan=new RoutinePlan { Tasks=[TaskAt(60),TaskAt(61,2)] };
            backend.OnBegin=()=> { plan.Tasks[1].Settings.RepeatCount=100;plan.Tasks[1].Dungeon!.StageId=0;plan.Tasks.Clear(); };
            var runner=new DungeonPlanRunner(backend,_=>{},_=>{},Delay);
            var result=await runner.RunAsync(plan);
            Require(result.Confirmed==3 && backend.Begins.SequenceEqual(new[]{60,61,61}));
        });
        Test("queue_uncertain_settlement_stops_without_replay_or_next_task",async()=>
        {
            var backend=new Backend { SettlementStatus="uncertain" };var rows=new List<MaterialRunRecord>();
            var result=await new DungeonPlanRunner(backend,rows.Add,_=>{},Delay).RunAsync(new() { Tasks=[TaskAt(60,3),TaskAt(59)] });
            Require(result.Status=="uncertain" && result.Confirmed==0 && result.Drops.Count==0 && backend.Begins.Count==1 && backend.Settles.Count==1);
            Require(rows.Last().Status=="uncertain" && !rows.Last().Confirmed);
        });
        Test("queue_unsupported_enabled_task_blocks_entire_plan_before_network",async()=>
        {
            var backend=new Backend();var bad=TaskAt(61);bad.Settings.AllowPointCurrency=true;
            try { await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[TaskAt(60),bad] });throw new Exception("Expected block"); }
            catch (InvalidOperationException) { Require(backend.Begins.Count==0); }
        });
        Test("queue_missing_drop_details_never_become_zero_and_disabled_tasks_stay_skipped",async()=>
        {
            var backend=new Backend { MissingDrops=true };var disabled=TaskAt(59,9);disabled.Enabled=false;
            var result=await new DungeonPlanRunner(backend,_=>{},_=>{},Delay).RunAsync(new() { Tasks=[disabled,TaskAt(60,2)] });
            Require(result.Confirmed==2 && result.UnknownDropRounds==2 && result.Drops.Count==0 && result.Tasks.Count==1);
        });
        Test("queue_keeps_verified_drop_totals_and_counts_partial_rounds",async()=>
        {
            var backend = new Backend { PartialDropDetails = true };
            var records = new List<MaterialRunRecord>();
            var summaries = new List<DungeonExecutionRecord>();
            var runner = new DungeonPlanRunner(backend,records.Add,summaries.Add,Delay);
            var result = await runner.RunAsync(new() { Tasks = [TaskAt(60,2)] });
            Require(result.Confirmed == 2 && result.UnknownDropRounds == 2 && result.Drops.Single().Quantity == 6);
            Require(records.Count(r => r.Confirmed && r.PartialDropDetails && r.Drops?.Single().Quantity == 3) == 2);
            Require(summaries.Last().UnknownDropRounds == 2 && summaries.Last().Drops.Single().Quantity == 6);
        });
        Test("queue_manual_last_task_runs_after_fixed_tasks_until_stop",async()=>
        {
            var backend=new Backend();DungeonPlanRunner? runner=null;
            var last=TaskAt(61);last.Settings.RepeatMode="manual";
            runner=new(backend,_=>{},state=> { if(state.Confirmed==4) runner!.RequestStop(); },Delay);
            var result=await runner.RunAsync(new() { Tasks=[TaskAt(60,2),last] });
            Require(result.Status=="stopped" && result.Confirmed==4 && backend.Begins.SequenceEqual(new[]{60,60,61,61}));
        });
        Test("queue_initial_journal_failure_prevents_all_game_operations",async()=>
        {
            var backend=new Backend();
            try { await new DungeonPlanRunner(backend,_=>{},_=>throw new IOException("synthetic write failure"),Delay).RunAsync(new() { Tasks=[TaskAt(60)] }); }
            catch (IOException) { }
            Require(backend.Begins.Count==0 && backend.Settles.Count==0);
        });
        Test("queue_journal_preserves_totals_and_never_resumes_interrupted_execution",async()=>
        {
            var directory=Path.Combine(Path.GetTempPath(),"dream-queue-"+Guid.NewGuid().ToString("N"));var journal=new DungeonExecutionJournal(directory);
            try
            {
                var result=await new DungeonPlanRunner(new Backend(),_=>{},journal.Write,Delay).RunAsync(new() { Tasks=[TaskAt(60,2)] });
                Require(journal.Read().Single().Drops.Single().Quantity==6 && journal.Read()[0].Confirmed==2);
                journal.Write(result with { EndedAt=null,Status="running" });
                Require(journal.Read().Single().Status=="uncertain" && journal.Read()[0].Confirmed==2);
            }
            finally { if(Directory.Exists(directory)) Directory.Delete(directory,true); }
        });
    }
    private sealed class Backend : IDungeonRoundBackend
    {
        public int Stamina { get;set; } = 600;
        public int ThemeRemaining { get;set; } = 3;
        public int Preflights { get;set; }
        public int FailMap { get;set; }
        public int BagFullMap { get;set; }
        public Task<DungeonRoundPermit> PreflightAsync(ExecutableDungeon map,ExecutionSettings settings,CancellationToken token)
        {
            if(map.StaminaCost==0 && map.QuotaLimit==0) return Task.FromResult(DungeonRoundPermit.Free);
            Preflights++;
            var now=DateTimeOffset.UtcNow;
            List<GameQuotaObservation> quotas=map.QuotaLimit==0?[]:[new(map.QuotaGameId==0?map.MapId:map.QuotaGameId,map.Name,"副本",ThemeRemaining,map.QuotaLimit-ThemeRemaining,map.QuotaLimit,map.QuotaPeriod,map.QuotaPool!)];
            if(map.OwnQuotaLimit>0)quotas.Add(new(map.MapId,map.Name,"副本",map.OwnQuotaLimit,0,map.OwnQuotaLimit,"daily","quota:"+map.MapId));
            return Task.FromResult(DungeonRoundPermit.Check(map,settings,new(new("p","a","s","1"),now,new Dictionary<string,ResourceObservation>{{"stamina",new(Stamina,now)}},quotas),now));
        }
        public List<int> Begins { get; }=[];
        public List<int> Settles { get; }=[];
        public List<bool> ClearModes { get; }=[];
        public List<int> SpecialEntrances { get; }=[];
        public Action? OnBegin { get;set; }
        public string SettlementStatus { get;set; }="confirmed";
        public bool MissingDrops { get;set; }
        public bool PartialDropDetails { get;set; }
        public bool EmptyNightmareEntry { get;set; }
        public Task<MaterialTrialReply> BeginAsync(ExecutableDungeon map,Guid id,CancellationToken token)
        {
            Begins.Add(map.MapId);
            if(BagFullMap!=0 && map.MapId==BagFullMap)
                return Task.FromResult(new MaterialTrialReply(id,"rejected","BagSpaceInsufficient",null));
            if(map.QuotaLimit>0 && (map.QuotaGameId==0 || map.QuotaGameId==map.MapId || map.QuotaGameId==6001))ThemeRemaining--;
            Stamina-=map.StaminaCost;SpecialEntrances.Add(map.SpecialEntranceId);ClearModes.Add(map.DoNotClear);var action=OnBegin;OnBegin=null;action?.Invoke();return Task.FromResult(new MaterialTrialReply(id,"entered",null,null));
        }
        public Task<MaterialTrialReply> SettleAsync(ExecutableDungeon map,Guid id,CancellationToken token)
        { Settles.Add(map.MapId);if(map.MapId==FailMap)return Task.FromResult(new MaterialTrialReply(id,"uncertain","SettlementUnconfirmed",null));return Task.FromResult(new MaterialTrialReply(id,SettlementStatus,SettlementStatus=="confirmed"?null:"SettlementUnconfirmed",null,MissingDrops||SettlementStatus!="confirmed"?null:EmptyNightmareEntry && map.MapId<10000?[]:[new(102000015,"桃木枝",3)],PartialDropDetails:PartialDropDetails)); }
    }
}
