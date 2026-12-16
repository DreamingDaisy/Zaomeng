using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    // In-process control/event checks on the capture-only in-memory fixture.
    // This does not automate the OS or connect to any game process.
    private sealed class IconFixture(byte[] png):System.Net.Http.HttpMessageHandler
    {
        internal readonly List<Uri> Calls=[];
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,CancellationToken token)
        {
            var url=request.RequestUri!;
            Calls.Add(url);
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK){
                Content=new System.Net.Http.ByteArrayContent(url.AbsolutePath.EndsWith("/999.png")?[1,2,3]:png)
            });
        }
    }

    private async Task RunPlannerUiChecksAsync()
    {
        var results = new List<string>();
        var tasks = Plan.Tasks.ToList();
        var selected = selectedTask;
        var events = localEvents.ToList();
        bool previousDirty = dirty;
        string previousStatus = FooterStatus.Text;
        void Require(bool condition, string name)
        { if (!condition) throw new InvalidDataException("UI check failed: " + name); results.Add(name); }
        try
        {
            foreach (var pair in new[] { (RoutineNav, "routine"), (InventoryNav, "inventory"), (CompanionsNav, "companions"), (FarmingNav, "farming"), (DailyNav, "daily") })
            {
                pair.Item1.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Require(page == pair.Item2 && PageHost.Children.Count == 1, "navigation_" + pair.Item2);
            }
            Go("routine"); UpdateLayout();
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "九转炼丹"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            UpdateLayout();
            var alchemyInput = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "炼丹棋盘输入");
            Require(Descendants<Button>(PageHost).Count(b=>b.Content is "免费正式局" or "在线练习" or "继续正式局" && !b.IsEnabled)==3,
                "alchemy_online_requires_connection");
            Require(!Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"核对对局")).IsEnabled,
                "alchemy_inspect_requires_selected_save");
            WithAutoDialog(() => Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"计时练习"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "关闭", dialog =>
            {
                void Tap(string name) => Descendants<Button>(dialog).Single(b=>Equals(b.Content,name))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Tap("开始");
                var cells=Descendants<Button>(dialog).Where(b=>AutomationProperties.GetName(b).StartsWith("丹炉位置 ")).ToArray();
                Require(cells.Length==30 && cells.All(c=>c.IsEnabled),"alchemy_practice_has_thirty_active_tiles");
                cells[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("丹气 1 ·")),"alchemy_manual_tile_updates_score");
                Tap("自动落子"); Tap("停止自动");
                var progressLog=(TextBox)Descendants<Expander>(dialog).Single(t=>Equals(t.Header,"本局落子记录")).Content;
                Require(progressLog.IsReadOnly && progressLog.Text.Contains("第 1 步") &&
                    progressLog.Text.Contains("最高 1 阶") && progressLog.Text.Contains("已停止自动落子"),"alchemy_move_feedback");
                Require(Descendants<ComboBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="达标结算").SelectedIndex==4 &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("常规模式")),"alchemy_goal_and_strategy");
                Descendants<Expander>(dialog).Single(t=>Equals(t.Header,"本局落子记录")).IsExpanded=true;
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"alchemy-practice.png"));
                Tap("结算本局");
                Require(!Descendants<Button>(dialog).Any(b=>Equals(b.Content,"核对奖励到账") && b.IsVisible),
                    "alchemy_practice_cannot_verify_real_rewards");
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("练习结束")),"alchemy_practice_finishes_without_reward");
            });
            alchemyInput.Text = "1 1\nX .";
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text == "2 行 × 2 列 · 空格 1 · 丹渣 1") &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text == "1 阶 × 2"), "alchemy_preview_counts_board_slots_and_tiers");
            alchemyInput.Text = "1 2\n3";
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("相同的格数")), "alchemy_preview_rejects_uneven_boards");
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "生存推衍"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            UpdateLayout();
            Require(Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "初始属性模板").Items.Count == 7,
                "survival_preview_opens_with_official_starting_attributes");
            Require(Descendants<Button>(PageHost).All(button => !Equals(button.Content, "生存冒险")),
                "survival_deduplicates_routine_navigation");
            var survivalQuestions = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "推衍题目编号");
            var questionIndex = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "题目索引");
            Require(questionIndex.Items.Count == 41 && survivalQuestions.Text.Length == 0,
                "survival_local_question_index_and_empty_input");
            questionIndex.SelectedIndex = 0;
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "加入题目"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(survivalQuestions.Text == "1001", "survival_picks_a_question_in_order");
            var calculate = Descendants<Button>(PageHost).Single(b => Equals(b.Content, "开始本地推衍"));
            survivalQuestions.Text = "0";
            calculate.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("本地规则表中的题目编号")),
                "survival_preview_warns_about_unknown_questions");
            var ids = new[] { 1001, 2005, 2008, 3003, 3004, 3009, 4001, 4002, 4006, 5004 };
            var route = SurvivalPreview.Solve(ids, SurvivalAttributes.From(SurvivalPreview.Starters[0].Values));
            Require(route is { Score: 94, FinalAttributes.Health: 3 } &&
                route.Steps.Select(step => step.Answer).SequenceEqual(new[] { 1, 1, 2, 1, 1, 2, 1, 1, 2, 2 }) &&
                route.Steps.Sum(step => step.Score) == route.Score &&
                route.Steps.Zip(route.Steps.Skip(1)).All(pair => pair.First.After == pair.Second.Before) &&
                SurvivalPreview.Solve([1001], new(0, 4, 4, 4, 4, 4)) is null,
                "survival_local_solves_ten_question_replay_and_respects_zero_health");
            survivalQuestions.Text = string.Join("，", ids);
            calculate.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!calculate.IsEnabled && DateTime.UtcNow < deadline) await Task.Delay(15);
            Require(calculate.IsEnabled &&
                Descendants<TextBlock>(PageHost).Count(t => t.Text.StartsWith("最高分路线 ·", StringComparison.Ordinal)) == 1 &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("预计 94 分 · 剩余生命 3")) &&
                Descendants<Button>(PageHost).All(button => !Equals(button.Content, "比较候选路线") && !Equals(button.Content, "采用为本地路线")),
                "survival_shows_only_the_highest_score_route");
            Descendants<Expander>(PageHost).Single(expander => Equals(expander.Header, "逐题推衍明细")).IsExpanded = true;
            UpdateLayout();
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("题目 5004 · 选项 2 · 成功 · +19 分 · 累计 94 分")),
                "survival_shows_the_selected_route_steps");
            CaptureVisual(PageHost, Path.Combine(captureDirectory!, "survival-local-light.png"));
            survivalQuestions.Text = "1002, 1003";
            Require(Descendants<TextBlock>(PageHost).All(t => !t.Text.StartsWith("最高分路线 ·", StringComparison.Ordinal)),
                "survival_input_change_clears_stale_route");
            routineGroup = "普通任务";
            Go("settings"); UpdateLayout();
            Require(onlineIcons==null && Descendants<CheckBox>(PageHost).Any(b=>b.Content?.ToString()?.StartsWith("缺图时从 4399")==true &&
                b.IsChecked==false && !b.IsEnabled),"online_icons_opt_in_and_offline_isolation");
            Require(Descendants<Expander>(PageHost).Any(expander => Equals(expander.Header, "旧版 日常迁移")),
                "legacy_daily_migration_is_available_in_settings");
            RoutinePlan? adoptedLegacyPlan = null;
            var migrationPane = BuildLegacyMigrationPane(plan => adoptedLegacyPlan = plan);
            PageHost.Children.Clear(); PageHost.Children.Add(migrationPane); UpdateLayout();
            var legacyInput = Descendants<TextBox>(migrationPane).Single(t => AutomationProperties.GetName(t) == "旧版 日常键值");
            var legacyPreview = Descendants<Button>(migrationPane).Single(button => Equals(button.Content, "预览迁移"));
            var legacySave = Descendants<Button>(migrationPane).Single(button => Equals(button.Content, "另存本地方案"));
            var legacyRows = Descendants<ListBox>(migrationPane).Single();
            legacyInput.Text = ".自动周末双倍.是否开启=1\n.周末双倍.是否开启=0\n[未知节]\n未知键=代表原始输入的样例";
            legacyPreview.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(!legacySave.IsEnabled && legacyRows.Items.Cast<string>().Count(line => line.Contains("键值冲突")) == 2 &&
                !legacyRows.Items.Cast<string>().Any(line => line.Contains("代表原始输入的样例")),
                "legacy_daily_preview_blocks_alias_conflicts_and_masks_unknown_values");
            legacyInput.Text = ".自动周末双倍.是否开启=1\n.周末双倍.是否开启=1\n.自动竞技场.是否开启=0";
            legacyPreview.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(legacySave.IsEnabled && legacyRows.Items.Cast<string>().Count(line => line.Contains("重复值已合并")) == 1,
                "legacy_daily_preview_merges_identical_aliases");
            legacySave.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(adoptedLegacyPlan is { Tasks.Count: 35 } &&
                adoptedLegacyPlan.Tasks.Single(task => task.DefinitionId == "BTN-370062323").Enabled &&
                !adoptedLegacyPlan.Tasks.Single(task => task.DefinitionId == "RCP-002").Enabled,
                "legacy_daily_preview_creates_a_separate_plan_with_verified_values");
            legacyInput.Text = ".自动周末双倍.是否开启=9";
            Require(!legacySave.IsEnabled, "legacy_daily_input_change_invalidates_the_previous_preview");
            Go("companions");
            foreach (var tab in new[] { "捕捉宠物", "捕捉坐骑" })
            {
                Descendants<Button>(PageHost).Single(b => Equals(b.Content, tab))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                UpdateLayout();
                bool pet = tab == "捕捉宠物";
                var targets = Descendants<ComboBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "目标品种");
                Require(targets.Items.Count == (pet ? 8 : 6), "capture_target_options_" + tab);
                targets.SelectedIndex=1;
                Require(Descendants<TextBlock>(PageHost).Any(t=>t.Text.Contains(pet ? "兔仔 → 咕咕兔" : "朱雀街密道")) &&
                    Descendants<Button>(PageHost).Count(b=>b.Content is "开始前台捕捉" or "记录捕捉前背包" or "核对捕捉结果" && !b.IsEnabled)==3,
                    "capture_source_and_offline_guard_"+tab);
                Require(Descendants<TextBlock>(PageHost).Any(t=>pet ?
                    t.Text.Contains("390–530") && t.Text.Contains("450–600") : t.Text.Contains("470–630")),
                    "capture_initial_ranges_"+tab);
                CaptureVisual(this, Path.Combine(captureDirectory!,pet ? "pet-capture-source.png" : "mount-capture-source.png"));
                targets.SelectedIndex=0;
                Require(Descendants<TextBox>(PageHost).Count(t => AutomationProperties.GetName(t).Length > 0) == (pet ? 7 : 4) &&
                    Descendants<CheckBox>(PageHost).Any(t => Equals(t.Content, "仅宝宝")) == pet &&
                    Descendants<Button>(PageHost).Any(b => Equals(b.Content, "保存本地捕捉条件")), "capture_settings_matches_original_fields_" + tab);
            }
            foreach (var tab in new[] { "宠物背包", "坐骑背包" })
            {
                Descendants<Button>(PageHost).Single(b => Equals(b.Content, tab))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                UpdateLayout();
                Require(inventoryRefreshButton is { IsEnabled: false } &&
                    Descendants<TextBlock>(PageHost).Any(t => t.Text == "进入存档后即可读取背包。") &&
                    !Descendants<DataGrid>(PageHost).Any(), "companion_tab_requires_selected_save_" + tab);
            }
            companionGroup = "捕捉宠物";
            var filterRule = new CompanionCaptureSettings(3, 200, 0, null, 9, 12, 0, true, "咕咕兔");
            var captureSample = new GameCompanion(2000310, "小白", "咕咕兔", 10, 200, 0, null, 9, 12, 0);
            Require(filterRule.Evaluate(captureSample, false) == "身份待核" &&
                filterRule.Evaluate(captureSample with { IsBaby = true }, false) == "达标" &&
                filterRule.Evaluate(captureSample with { IsBaby = false }, false) == null &&
                filterRule.Evaluate(captureSample with { Potential = 8 }, false) == null &&
                filterRule.Evaluate(captureSample with { Potential = null }, false) == "资质缺失" &&
                (filterRule with { Target = "熊山君" }).Evaluate(captureSample with { SpeciesName = "熊山君跑酷" }, true) == null,
                "capture_checks_exact_species_baby_and_unknown_aptitudes");
            var previousCapture = state.ActiveProfile.PetCapture;
            state.ActiveProfile.PetCapture = filterRule;
            var linked = BuildCompanionBagBrowser(new GameCompanionBag(10, 3,
                [captureSample, captureSample with { IsBaby = true }, captureSample with { SpeciesName = "兔仔" }]), "宠物",
                new CompanionBagFilters { ApplyProfile = state.ActiveProfile.ProfileId });
            PageHost.Children.Clear(); PageHost.Children.Add(Card(linked)); UpdateLayout();
            var linkedTable = Descendants<DataGrid>(linked).Single();
            Require(linkedTable.Items.Cast<CompanionBagRow>().Select(r => r.Status).SequenceEqual(["身份待核", "达标"]),
                "saved_capture_rule_applies_to_bag");
            Descendants<Button>(linked).Single(b => Equals(b.Content, "清空筛选")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(linkedTable.Items.Count == 3, "clearing_capture_rule_restores_full_bag");
            state.ActiveProfile.PetCapture = previousCapture;
            var companions = new GameCompanionBag(12, 1, [new(2000100, "样例宠物", "样例品种", 17, 204, 0, null)]);
            var companionBrowser = BuildCompanionBagBrowser(companions, "宠物", new());
            PageHost.Children.Clear(); PageHost.Children.Add(Card(companionBrowser)); UpdateLayout();
            var companionTable = Descendants<DataGrid>(companionBrowser).Single();
            var companionValues = Descendants<TextBlock>(companionTable).Select(t => t.Text).ToArray();
            Require(companionTable.IsReadOnly && companionTable.Items.Count == 1 &&
                new[] { "样例宠物", "样例品种", "17", "204", "0", "—", "资质缺失" }.All(companionValues.Contains),
                "companion_table_displays_aptitudes_and_unknown_values");
            CaptureVisual(this, Path.Combine(captureDirectory!, "companion-inventory-fixture-light.png"));
            {
                var tag=new string('a',64);
                var unit=companions.Rows[0] with {ComparisonTag=tag};
                var individual=companions with {Rows=[unit],ComparisonScope=new string('b',64),
                    Actions=new Dictionary<string,CompanionActions>{{tag,new(0,Guid.NewGuid().ToString("N"),null,Guid.NewGuid().ToString("N"))}}};
                var panel=BuildCompanionBagBrowser(individual,"宠物",new());
                PageHost.Children.Clear();PageHost.Children.Add(Card(panel));UpdateLayout();
                var visual=Descendants<DataGridRow>(panel).Single();
                var selectedUnit=(CompanionBagRow)visual.Item;
                Require(visual.ContextMenu!=null && visual.ContextMenu.Items.OfType<MenuItem>().Count(m=>!m.IsEnabled)==4 &&
                    visual.ContextMenu.Items.OfType<MenuItem>().Any(m=>Equals(m.Header,"放生…")),"companion_row_menu_offline_disabled");
                WithAutoDialog(()=>CompanionConfirmation(selectedUnit,true,0,"1").ShowDialog(),"取消",dialog=>{
                    var field=Descendants<TextBox>(dialog).Single();
                    var confirm=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认放生"));
                    Require(!confirm.IsEnabled && Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault,
                        "companion_release_defaults_cancel");
                    field.Text="放生2";
                    Require(!confirm.IsEnabled,"companion_release_rejects_wrong_slot");
                    field.Text="放生1";
                    Require(confirm.IsEnabled,"companion_release_typed_slot");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"companion-release.png"));
                });
                WithAutoDialog(()=>CompanionConfirmation(selectedUnit,true,2,"1").ShowDialog(),"取消",dialog=>{
                    Require(Descendants<Button>(dialog).Any(b=>Equals(b.Content,"确认为 2P 出战")) &&
                        !Descendants<TextBox>(dialog).Any(),"companion_fight_confirms_role");
                });
                var beforeCompanion=new GameInventoryReadback(new("p","u","server","1"),DateTimeOffset.Now,null,null,Pets:individual);
                Require(CaptureReport.Snapshot(beforeCompanion,false).Pets?.Actions==null,"companion_capture_never_retains_action_keys");
            }
            var filterBag = new GameCompanionBag(30, 4,
            [
                new(2020001, "小雪", "雪鸟", 22, 200, 100, 80, Potential: 8, Bone: 10, Spirit: 12),
                new(2020001, "雪影", "雪鸟", 24, 210, 110, null, Potential: 9, Bone: 12),
                new(2020001, "雪斑", "雪鸟", 18, 205, 115, null),
                new(2020002, "夜羽", "夜鸟", 25, 220, 130, 95)
            ]);
            var filteredPets = BuildCompanionBagBrowser(filterBag, "宠物", petBagFilters);
            PageHost.Children.Clear(); PageHost.Children.Add(Card(filteredPets)); UpdateLayout();
            var petTable = Descendants<DataGrid>(filteredPets).Single();
            var petSearch = Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "搜索宠物");
            petSearch.Text = "小雪";
            bool nicknameMatches = petTable.Items.Cast<CompanionBagRow>().Single().Companion.Name == "小雪";
            petSearch.Text = "2020002";
            Require(nicknameMatches && petTable.Items.Cast<CompanionBagRow>().Single().Companion.Name == "夜羽",
                "companion_search_matches_nickname_species_and_id");
            petSearch.Text = "雪鸟";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低等级").Text = "20";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低生命资质").Text = "200";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低攻击资质").Text = "100";
            var defenseFilter = Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低防御资质");
            defenseFilter.Text = "70";
            Require(petTable.Items.Cast<CompanionBagRow>().Select(row => row.Status).SequenceEqual(new[] { "达标", "资质缺失" }) &&
                Descendants<TextBlock>(filteredPets).Any(t => t.Text == "达标 1 项 · 资质缺失 1 项"),
                "companion_thresholds_exclude_known_failures_and_keep_unknown_stats_pending");
            defenseFilter.Text = "-1";
            Require(petTable.Items.Count == 0 && Descendants<TextBlock>(filteredPets).Any(t => t.Text.Contains("请输入非负整数")),
                "companion_thresholds_report_invalid_input_without_showing_stale_counts");
            defenseFilter.Text = "";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低潜力").Text = "8";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低根骨").Text = "10";
            Descendants<TextBox>(filteredPets).Single(t => AutomationProperties.GetName(t) == "最低灵力").Text = "12";
            var trainedPets = petTable.Items.Cast<CompanionBagRow>().ToArray();
            Require(trainedPets.Select(row => row.Status).SequenceEqual(new[] { "达标", "资质缺失" }) && trainedPets[0].Companion is { Potential:8,Bone:10,Spirit:12 } &&
                new[]{"潜力","根骨","灵力","品种编号"}.All(label=>petTable.Columns.Any(c=>Equals(c.Header,label) && c.CanUserSort)),
                "pet_training_filters_apply_together_and_keep_missing_values_pending");
            var filteredMounts = BuildCompanionBagBrowser(filterBag, "坐骑", mountBagFilters);
            PageHost.Children.Clear(); PageHost.Children.Add(Card(filteredMounts)); UpdateLayout();
            var mountTable = Descendants<DataGrid>(filteredMounts).Single();
            var mountSearch = Descendants<TextBox>(filteredMounts).Single(t => AutomationProperties.GetName(t) == "搜索坐骑");
            Require(mountTable.Items.Count == 4 && mountSearch.Text == "" && petTable.Items.Count == 2 &&
                !Descendants<TextBox>(filteredMounts).Any(t => AutomationProperties.GetName(t) == "最低潜力"),
                "pet_and_mount_filters_are_independent");
            mountSearch.Text = "夜鸟";
            Descendants<TextBox>(filteredMounts).Single(t => AutomationProperties.GetName(t) == "最低等级").Text = "25";
            Require(mountTable.Items.Cast<CompanionBagRow>().Single().Status == "达标",
                "mount_filters_match_species_and_inclusive_thresholds");
            Descendants<Button>(filteredMounts).Single(b => Equals(b.Content, "清空筛选"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(mountTable.Items.Count == 4 && mountSearch.Text == "" && petTable.Items.Count == 2,
                "clearing_mount_filters_restores_rows_without_touching_pet_filters");
            Go("inventory");
            Require(inventoryRefreshButton is { IsEnabled: false }, "inventory_refresh_requires_selected_save");
            var itemBag = new GameInventoryBag(8, 2,
            [
                new(110000003, "蜈蚣皮", "材料", 150, "螺旋地狱掉落的制作材料。", null, new Dictionary<string, double>()),
                new(119310001, "风廉麟甲制作书", "制作书", 2, "制作悟空防具。", null, new Dictionary<string, double>())
            ]);
            var bagPanel = BuildInventoryList(itemBag);
            PageHost.Children.Clear();
            PageHost.Children.Add(bagPanel);
            UpdateLayout();
            var bagRows = Descendants<ListBox>(bagPanel).Single();
            var bagSearch = Descendants<TextBox>(bagPanel).Single();
            var bagFilter = Descendants<ComboBox>(bagPanel).Single();
            {
                var singleRoleItem=itemBag.Rows[0] with { ActionKey=Guid.NewGuid().ToString("N"),PrimaryRole="悟空 Lv.35" };
                var dual=singleRoleItem with { SecondRole="唐僧 Lv.42",SecondActionKey=Guid.NewGuid().ToString("N") };
                var player=UsePlayerSelector(dual);
                Require(UsePlayerSelector(singleRoleItem) is { IsEnabled:false,SelectedIndex:0 } &&
                    player.IsEnabled && player.SelectedIndex==-1 && player.Items.Count==2,"inventory_two_players_require_explicit_selection");
                player.SelectedIndex=1;
                Require(player.SelectedItem is UsePlayer pick && pick.Key==dual.SecondActionKey &&
                    UsePlayerSelector(dual with { SecondActionKey=dual.ActionKey }).Items.Count==0,"inventory_role_key_binding");
                int useRole=0,useCount=0;
                WithAutoDialog(()=>UseItemsDialog(dual,12,2,(p,n)=>{useRole=p;useCount=n;}).ShowDialog(),"取消",dialog=>{
                    var number=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="使用次数");
                    var send=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认使用"));
                    Require(useRole==2 && useCount==1 && send.IsEnabled,"item_count_uses_requested_role_and_default_one");
                    number.Text="13";
                    Require(!send.IsEnabled && useCount==0,"item_count_cannot_exceed_stock");
                    number.Text="3";
                    Require(send.IsEnabled && useCount==3 && Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("预计剩余 9 个")),
                        "item_count_updates_remaining");
                    dialog.UpdateLayout();
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"item-use-count.png"));
                    Descendants<ComboBox>(dialog).Single().SelectedIndex=0;
                    Require(useRole==1 && useCount==3,"item_count_preserves_player_choice");
                });
                var itemMenu=bagRows.ContextMenu!;
                var propRow=dual with {Quantity=12,SaleKey=Guid.NewGuid().ToString("N"),SalePrice=50};
                var saleView=new GameInventoryReadback(new("fixture","fixture","s","1"),DateTimeOffset.UtcNow,
                    new(12,1,[propRow]),null,Souls:101);
                FillItemMenu(itemMenu,new InventoryListRow(propRow,null));
                Require(itemMenu.Items.Cast<MenuItem>().Any(m=>Equals(m.Header,"出售整组（12 个）…") && !m.IsEnabled) &&
                    itemMenu.Items.Cast<MenuItem>().Count(m=>m.Header.ToString()!.StartsWith("给 "))==2,"prop_sale_separate_from_role_use");
                WithAutoDialog(()=>PropSaleDialog(new PropSale(propRow,saleView)).ShowDialog(),"取消",dialog=>{
                    var field=Descendants<TextBox>(dialog).Single();
                    var accept=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认出售整组"));
                    Require(!accept.IsEnabled && Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault &&
                        Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("预计合计 600 灵魂")),"prop_sale_total_and_default_cancel");
                    field.Text="出售1个";
                    Require(!accept.IsEnabled,"prop_sale_reject_partial");
                    field.Text="出售12个";
                    Require(accept.IsEnabled,"prop_sale_requires_explicit_stack");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"prop-sale.png"));
                });
                FillItemMenu(itemMenu,new InventoryListRow(dual,null));
                var choices=itemMenu.Items.Cast<MenuItem>().ToArray();
                Require(choices.Length==3 && choices[1].Header.ToString()!.Contains("1P") &&
                    choices[2].Header.ToString()!.Contains("2P") && !choices[1].IsEnabled && !choices[2].IsEnabled,
                    "inventory_context_roles_disabled_for_detached_rows");
                Require(UsePlayerSelector(dual,2).SelectedItem is UsePlayer chosenRole && chosenRole.Key==dual.SecondActionKey &&
                    UsePlayerSelector(singleRoleItem,2).SelectedIndex==-1,"inventory_context_no_role_fallback");
                var folder=Path.Combine(store.DirectoryPath,"ItemIcons");
                Directory.CreateDirectory(folder);
                var sampleIcon=new DrawingVisual();
                using(var dc=sampleIcon.RenderOpen())
                {
                    dc.DrawEllipse(Brushes.MediumSeaGreen,null,new Point(20,20),18,18);
                    dc.DrawGeometry(Brushes.White,null,Geometry.Parse("M9,22 L17,13 L27,12 L30,18 L19,29 Z"));
                }
                var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(40,40,96,96,PixelFormats.Pbgra32);
                bitmap.Render(sampleIcon);
                var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using(var target=File.Create(Path.Combine(folder,"110000003.png"))) encoder.Save(target);
                var pngSample=File.ReadAllBytes(Path.Combine(folder,"110000003.png"));
                var transport=new IconFixture(pngSample);
                using(var source=new OnlineIcons(transport))
                {
                    var resolver=new ItemPictures(folder,source);
                    Require(resolver.Get(itemBag.Rows[0] with {ItemId=110000003}) is System.Windows.Media.Imaging.BitmapSource &&
                        source.Get("../22.png",false)==null && source.Get("7.png?other",true)==null && transport.Calls.Count==0,
                        "online_icon_local_first_and_filename_constraints");
                    var prop=resolver.Get(itemBag.Rows[0] with {ItemId=105200006});
                    var pet=resolver.Portrait(1000500);
                    var gear=resolver.Gear(200001002);
                    var fallback=resolver.Get(itemBag.Rows[0] with {ItemId=0});
                    var failed=source.Get("999.png",false,fallback);
                    var same=source.Get("6898.png",false);
                    for(int i=0;i<150 && source.Pending>0;i++)await Task.Delay(20);
                    bool Loaded(ImageSource? image)=>image is DrawingImage {Drawing:ImageDrawing {ImageSource:System.Windows.Media.Imaging.BitmapSource {PixelWidth:40}}};
                    Require(source.Pending==0 && Loaded(prop) && Loaded(gear) && Loaded(pet) &&
                        ReferenceEquals(prop,same) && transport.Calls.Count==4,"online_icon_fixture_decode_and_shared_cache");
                    Require(transport.Calls.All(u=>u.Scheme=="https" && u.Host=="sbai.4399.com" && u.Query=="" && u.UserInfo=="") &&
                        transport.Calls.Any(u=>u.AbsolutePath.EndsWith("/petHeadIcon/1000500V1.png")) &&
                        transport.Calls.Any(u=>u.AbsolutePath.EndsWith("/prop/6864.png")) &&
                        failed is DrawingImage {Drawing:ImageDrawing d} && d.ImageSource==fallback,"online_icon_fixed_paths_and_invalid_fallback");
                    var oversize=(byte[])pngSample.Clone();
                    oversize[18]=3;
                    Require(!OnlineIcons.PngHeader(oversize) && !OnlineIcons.PngHeader(new byte[33]),"online_icon_rejects_oversized_or_invalid_header");
                    source.Dispose();
                    Require(source.Get("888.png",false)==null && transport.Calls.Count==4,"online_icon_disabled_no_more_requests");
                }
                Directory.CreateDirectory(Path.Combine(folder,"resource"));
                File.Copy(Path.Combine(folder,"110000003.png"),Path.Combine(folder,"resource","420.png"),true);
                Require(new ItemPictures(folder).Get(itemBag.Rows[1]) is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40},
                    "bag_resource_png_without_direct_match");
                File.Move(Path.Combine(folder,"resource","420.png"),Path.Combine(folder,"resource","unused-420.png"),true);
                var tree=Path.Combine(folder,"test-tree");
                var iconsRoot=Path.Combine(tree,"assets","icon");
                foreach(var (group,filename) in new[]{("prop","6898.png"),("petHeadIcon","2000800.png"),("challengeIcon","1000500V1.png")})
                {
                    Directory.CreateDirectory(Path.Combine(iconsRoot,group));
                    File.Copy(Path.Combine(folder,"110000003.png"),Path.Combine(iconsRoot,group,filename),true);
                }
                var mappedPictures=new ItemPictures(tree);
                Require(mappedPictures.Portrait(2000801)!=null && mappedPictures.Portrait(1000500)!=null &&
                    mappedPictures.Portrait(0)==null,"portrait_shared_and_versioned_resources");
                Require(new[]{tree,Path.Combine(tree,"assets"),iconsRoot,Path.Combine(iconsRoot,"prop")}.All(root=>
                    new ItemPictures(root).Get(itemBag.Rows[0] with {ItemId=105200006}) is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40}),
                    "bag_nested_complete_resources");
                var petFolder=Path.Combine(store.DirectoryPath,"PetIcons");
                Directory.CreateDirectory(petFolder);
                File.Copy(Path.Combine(folder,"110000003.png"),Path.Combine(petFolder,"2000301.png"),true);
                var fire=ShopPreviewCatalog.Offers.First(o=>o.ItemId==105700004);
                File.Copy(Path.Combine(folder,"110000003.png"),Path.Combine(folder,"resource",$"{fire.IconId}.png"),true);
                Require(new ItemPictures(folder).Get(fire) is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40},
                    "shop_fallback_resource_number");
                File.Copy(Path.Combine(folder,"110000003.png"),Path.Combine(folder,"105700004.png"),true);
                File.WriteAllBytes(Path.Combine(folder,"119310001.png"),new byte[80]);
                var toggle=Descendants<CheckBox>(bagPanel).Single(c=>Equals(c.Content,"加载道具图片"));
                Require(bagRows.SelectedItem is InventoryListRow {Picture:null},"inventory_no_image_by_default");
                toggle.IsChecked=true;toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));UpdateLayout();
                Require(bagRows.Items[0] is InventoryListRow {HasLocalImage:true} &&
                    bagRows.Items[1] is InventoryListRow {Picture:DrawingImage},"inventory_png_and_invalid_picture_fallback");
                FillItemMenu(itemMenu,(InventoryListRow)bagRows.SelectedItem);
                Require(itemMenu.Items.Count==2 && !((MenuItem)itemMenu.Items[1]).IsEnabled,"inventory_unusable_item_has_no_role_action");
                WithAutoDialog(()=>((MenuItem)itemMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),"关闭",dialog=>
                {
                    string words=string.Join(" ",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                    Require(words.Contains("图片资源 #518") && words.Contains("螺旋地狱掉落") && words.Contains("#110000003"),
                        "inventory_context_shows_current_item_and_picture_number");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"item-context.png"));
                });
                CaptureVisual(bagPanel as FrameworkElement ?? PageHost,Path.Combine(captureDirectory!,"item-pictures.png"));
                bagRows.SelectedIndex=1;
                toggle.IsChecked=false;toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));UpdateLayout();
                Require(bagRows.SelectedIndex==1 && bagRows.SelectedItem is InventoryListRow {Picture:null},"inventory_picture_toggle_keeps_selection");
            }
            bagSearch.Text="螺旋地狱";
            Require(bagRows.Items.Count==1 && bagRows.SelectedItem is InventoryListRow { Item.ItemId:110000003 },
                "inventory_search_description");
            bagSearch.Text = "119310001";
            bool foundBook = bagRows.SelectedItem is InventoryListRow { Item.Category: "制作书" };
            bagSearch.Text = "";
            bagFilter.SelectedItem = "材料";
            Require(foundBook && bagRows.Items.Count == 1 && bagRows.SelectedItem is InventoryListRow { Item.Quantity: 150 },
                "inventory_search_and_type_filter_select_real_rows");
            inventoryCategory = "全部类型";
            var equipmentBag = new GameInventoryBag(20, 1,
            [
                new(200001002, "守心棒", "武器", 1, "守心系列武器", 2,
                    new Dictionary<string, double> { ["atk"] = 13, ["hit"] = 2.75 }, Guid.NewGuid().ToString("N"),
                    QualityCode: 0, EquipmentPart: "weapon", Locked: false)
            ]);
            var gearRoot=Path.Combine(store.DirectoryPath,"ItemIcons");
            var gearTree=Path.Combine(gearRoot,"assets","icon","equipment");
            Directory.CreateDirectory(gearTree);
            foreach(string fileName in new[]{"6864.png","28.png"})
                File.Copy(Path.Combine(gearRoot,"110000003.png"),Path.Combine(gearTree,fileName),true);
            var gearPanel = BuildEquipmentOrganizer(equipmentBag, current: true);
            PageHost.Children.Clear();
            PageHost.Children.Add(gearPanel);
            UpdateLayout();
            Require(Descendants<TextBlock>(gearPanel).Any(t => t.Text == "攻击  13") &&
                Descendants<TextBlock>(gearPanel).Any(t => t.Text.StartsWith("命中", StringComparison.Ordinal)) &&
                Descendants<Button>(gearPanel).Any(b => Equals(b.Content, "出售这件装备…") && !b.IsEnabled),
                "inventory_equipment_selection_displays_server_attributes");
            CaptureVisual(this, Path.Combine(captureDirectory!, "inventory-equipment-fixture-light.png"));
            var gearToggle=Descendants<CheckBox>(gearPanel).Single(c=>Equals(c.Content,"显示装备图片"));
            var gearList=Descendants<ListBox>(gearPanel).Single(box=>AutomationProperties.GetName(box)=="装备列表");
            var priorGear=gearList.SelectedItem;
            Require(gearList.ContextMenu?.Items.OfType<MenuItem>().Any(m=>Equals(m.Header,"出售此件…") && !m.IsEnabled)==true,
                "gear_context_single_sale_offline_blocked");
            gearToggle.IsChecked=true;
            gearToggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));UpdateLayout();
            Require(gearList.SelectedItem==priorGear && Descendants<Image>(gearPanel).Count(i=>i.Source is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40})>=2 &&
                Descendants<TextBlock>(gearPanel).Any(t=>t.Text.Contains("图片资源 #6864")),"gear_list_and_detail_local_image");
            Require(gearPictures?.Gear(419000001)!=null && gearPictures.Gear(110000003)==null,"gear_treasure_no_unrelated_prop");
            CaptureVisual(this,Path.Combine(captureDirectory!,"gear-pictures.png"));
            var equipment = equipmentBag.Rows[0];
            var organizerBag = new GameInventoryBag(20, 5,
            [
                equipment,
                equipment with { Quantity = 2, Level = 4, ActionKey = null, Attributes=new Dictionary<string,double>{{"atk",105},{"hit",0},{"reduceMagDef",2.5}} },
                equipment with { ItemId = 235000007, Name = "锁定样例", Category = "饰品", Description = "", Quantity = 1, ActionKey = null,
                    QualityCode = 31, EquipmentPart = "ornament", Locked = true },
                equipment with { ItemId = 211011001, Attributes=new Dictionary<string,double>(), Name = "锁定状态未知样例", Category = "防具", Description = "", Quantity = 1, ActionKey = null,
                    QualityCode = 1101, EquipmentPart = "armor", Locked = null },
                equipment with { ItemId = 215000005, Name = "可整理饰品", Category = "饰品", Description = "", Quantity = 1, ActionKey = null,
                    QualityCode = 3, EquipmentPart = "ornament", Locked = false }
            ]);
            var organizer = BuildEquipmentOrganizer(organizerBag, current: true);
            PageHost.Children.Clear(); PageHost.Children.Add(organizer); UpdateLayout();
            var checkBoxes = Descendants<CheckBox>(organizer).Where(c=>c.DataContext is EquipmentOrganizerRow).ToArray();
            Require(checkBoxes.Length == 5 && checkBoxes.Count(c => c.IsEnabled) == 3 &&
                Descendants<TextBlock>(organizer).Any(t => t.Text == "已锁定"),
                "equipment_organizer_labels_locked_and_excludes_unverified_lock_states");
            foreach (var box in checkBoxes.Where(c => c.IsEnabled && c.DataContext is EquipmentOrganizerRow { Item.ItemId: 200001002 }))
            {
                box.SetCurrentValue(CheckBox.IsCheckedProperty, true);
                box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
            var queue = Descendants<ListBox>(organizer).Single(l => AutomationProperties.GetName(l) == "待整理装备清单");
            Require(queue.Items.Count == 2 && Descendants<TextBlock>(organizer).Any(t => t.Text == "已选 3 件 · 预计腾出 2 格"),
                "equipment_organizer_counts_units_and_distinct_slots_for_duplicate_item_ids");
            UpdateLayout();
            CaptureVisual(this, Path.Combine(captureDirectory!, "equipment-organizer-fixture-light.png"));

            WithAutoDialog(()=>Descendants<Button>(organizer).Single(b=>Equals(b.Content,"属性对比"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),"定位到背包",dialog=>
            {
                var grid=Descendants<DataGrid>(dialog).Single();
                var picker=Descendants<ComboBox>(dialog).Single();
                var only=Descendants<CheckBox>(dialog).Single();
                Require(grid.IsReadOnly && grid.FrozenColumnCount==2 && grid.Items.Count==5 &&
                    grid.Columns.Skip(7).Take(16).Select(c=>c.Header).SequenceEqual(new[]{"生命","魔法","攻击","防御","魔抗","命中","闪避","暴击","回血","回魔","吸血","反伤","幸运","破魔","守护","韧性"}),
                    "gear_compare_all_original_columns");
                picker.SelectedIndex=3;
                dialog.UpdateLayout();
                var sorted=grid.Items.Cast<GearComparisonRow>().ToArray();
                Require(sorted.First().Slot==2 && sorted.Last().Slot==4 && sorted[0].Stats["hit"]==0 &&
                    sorted[^1].Stats["hit"]==null && grid.Columns.Single(c=>Equals(c.Header,"攻击")).DisplayIndex==2 &&
                    Descendants<TextBlock>(grid).Any(t=>t.Text=="105"),"gear_compare_numeric_missing_last_zero_known");
                grid.SelectedItem=sorted[0];
                dialog.UpdateLayout();
                Require(grid.Columns.Any(c=>Equals(c.Header,"图片资源")) &&
                    Descendants<Image>(dialog).Any(i=>i.Source is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40}),"gear_comparison_resource_preview");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"gear-comparison.png"));
                only.IsChecked=true;
                Require(grid.Items.Count==2 && grid.SelectedItem==sorted[0] &&
                    !Descendants<Button>(dialog).Any(b=>b.Content?.ToString()?.Contains("出售")==true),
                    "gear_compare_readonly_selection");
            });
            Require(Descendants<ListBox>(organizer).Single(l=>AutomationProperties.GetName(l)=="装备列表")
                .SelectedItem is EquipmentOrganizerRow {Index:1} && queue.Items.Count==2 &&
                equipmentOrganizer.Selected.SetEquals([0,1]),"gear_comparison_locates_duplicate_by_slot");
            var qualityFilter = Descendants<ComboBox>(organizer).Single(c => AutomationProperties.GetName(c) == "装备品质");
            var partFilter = Descendants<ComboBox>(organizer).Single(c => AutomationProperties.GetName(c) == "装备部位");
            var gearSearch = Descendants<TextBox>(organizer).Single(t => AutomationProperties.GetName(t) == "搜索装备");
            qualityFilter.SelectedItem = "史诗（紫）";
            partFilter.SelectedItem = "饰品";
            gearSearch.Text = "锁定样例";
            UpdateLayout();
            var equipmentList = Descendants<ListBox>(organizer).Single(l => AutomationProperties.GetName(l) == "装备列表");
            Require(equipmentList.Items.Count == 1 && queue.Items.Count == 2 &&
                !Descendants<CheckBox>(equipmentList).Single().IsEnabled,
                "equipment_organizer_combines_filters_without_dropping_hidden_selections");
            var includeVisible = Descendants<Button>(organizer).Single(b => Equals(b.Content,"勾选筛选结果"));
            var excludeVisible = Descendants<Button>(organizer).Single(b => Equals(b.Content,"取消筛选结果的勾选"));
            Require(!includeVisible.IsEnabled && !excludeVisible.IsEnabled, "equipment_bulk_selection_disables_locked_only_results");
            gearSearch.Text = "";
            UpdateLayout();
            Require(includeVisible.IsEnabled && equipmentList.Items.Count == 2, "equipment_bulk_selection_uses_combined_filters");
            includeVisible.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            UpdateLayout();
            Require(queue.Items.Count == 3 && !includeVisible.IsEnabled && excludeVisible.IsEnabled &&
                Descendants<TextBlock>(organizer).Any(t => t.Text == "已选 4 件 · 预计腾出 3 格") &&
                Descendants<TextBlock>(organizer).Any(t => t.Text == "整理后预计剩余 18 格") &&
                Descendants<CheckBox>(equipmentList).Count(c => c.IsChecked == true && c.IsEnabled) == 1,
                "equipment_bulk_selection_adds_only_eligible_visible_rows_and_recounts_slots");
            CaptureVisual(this, Path.Combine(captureDirectory!, "equipment-bulk-preview-fixture-light.png"));
            excludeVisible.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(queue.Items.Count == 2 && includeVisible.IsEnabled && !excludeVisible.IsEnabled,
                "equipment_bulk_selection_clears_only_the_current_filter");
            var refreshed = BuildEquipmentOrganizer(organizerBag with { Capacity = null }, current: true);
            PageHost.Children.Clear(); PageHost.Children.Add(refreshed); UpdateLayout();
            Require(Descendants<TextBlock>(refreshed).Any(t => t.Text == "已选 0 件 · 预计腾出 0 格"),
                "equipment_organizer_discards_selections_when_snapshot_changes");
            Descendants<Button>(refreshed).Single(b => Equals(b.Content,"勾选筛选结果"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(Descendants<TextBlock>(refreshed).Any(t => t.Text == "已选 1 件 · 预计腾出 1 格") &&
                !Descendants<TextBlock>(refreshed).Any(t => t.Text.StartsWith("整理后预计剩余", StringComparison.Ordinal)),
                "equipment_bulk_selection_keeps_remaining_capacity_unknown");
            equipmentOrganizer.Search = "";
            equipmentOrganizer.Quality = "全部品质";
            equipmentOrganizer.Part = "全部部位";
            equipmentOrganizer.Bag = null;

            var amuletBag = new GameInventoryBag(75, 5,
            [
                equipment,
                new(419000001, "究天古剑", "法宝", 1, "", null, new Dictionary<string, double>(), QualityCode: 1, EquipmentPart: "amulet", Locked: false),
                new(439000002, "风廉羽扇", "法宝", 1, "", null, new Dictionary<string, double>(), QualityCode: 3, EquipmentPart: "amulet", Locked: false),
                new(439000007, "二阶罗悲净瓶", "法宝", 1, "", null, new Dictionary<string, double>(), QualityCode: 3, EquipmentPart: "amulet", Locked: true),
                new(449000014, "烛时金轮", "法宝", 1, "", null, new Dictionary<string, double>(), QualityCode: 6, EquipmentPart: "amulet", Locked: false)
            ]);
            var amuletPanel = BuildEquipmentOrganizer(amuletBag, current: true);
            PageHost.Children.Clear(); PageHost.Children.Add(amuletPanel); UpdateLayout();
            var amuletList = Descendants<ListBox>(amuletPanel).Single(l => AutomationProperties.GetName(l) == "装备列表");
            var amuletPart = Descendants<ComboBox>(amuletPanel).Single(c => AutomationProperties.GetName(c) == "装备部位");
            amuletPart.SelectedItem = "法宝";
            Require(amuletList.Items.Cast<EquipmentOrganizerRow>().Select(r => r.Item.ItemId)
                    .SequenceEqual(new uint[] { 419000001, 439000002, 439000007, 449000014 }),
                "equipment_organizer_shows_configured_amulet_slot");
            var amuletQuality = Descendants<ComboBox>(amuletPanel).Single(c => AutomationProperties.GetName(c) == "装备品质");
            amuletQuality.SelectedItem = "史诗（紫）";
            var amuletSearch = Descendants<TextBox>(amuletPanel).Single(t => AutomationProperties.GetName(t) == "搜索装备");
            amuletSearch.Text = "风廉羽扇";
            bool matchedName = amuletList.Items.Cast<EquipmentOrganizerRow>().Single().Item.ItemId == 439000002;
            amuletSearch.Text = "439000007";
            UpdateLayout();
            Require(matchedName && amuletList.Items.Cast<EquipmentOrganizerRow>().Single().Item.Name == "二阶罗悲净瓶" &&
                !Descendants<CheckBox>(amuletList).Single().IsEnabled,
                "equipment_organizer_finds_amulets_by_name_or_id_and_keeps_locked_ones_disabled");
            amuletQuality.SelectedItem = "全部品质";
            amuletSearch.Text = "烛时金轮";
            Descendants<Button>(amuletPanel).Single(b => Equals(b.Content, "勾选筛选结果"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Descendants<Button>(amuletPanel).Single(b => Equals(b.Content, "按品质生成清单"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var legacyEquipment = Descendants<ListBox>(amuletPanel).Single(l => AutomationProperties.GetName(l) == "待整理装备清单").Items.Cast<string>().ToArray();
            Require(amuletSearch.Text == "" && Equals(amuletQuality.SelectedItem, "白、绿、蓝、紫、橙") &&
                legacyEquipment.Any(x => x.Contains("究天古剑")) && legacyEquipment.Any(x => x.Contains("风廉羽扇")) &&
                legacyEquipment.All(x => !x.Contains("烛时金轮") && !x.Contains("二阶罗悲净瓶")),
                "equipment_legacy_rebuild_replaces_old_selection_and_excludes_locked_and_high_quality_items");
            equipmentOrganizer.Search = "";
            equipmentOrganizer.Quality = "全部品质";
            equipmentOrganizer.Part = "全部部位";
            equipmentOrganizer.Bag = null;
            Go("inventory");
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "羽毛背包"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            UpdateLayout();
            Require(inventoryRefreshButton is { IsEnabled: false } &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text == "进入存档后即可读取背包。"),
                "feather_inventory_requires_a_selected_save");
            var featherBag = new GameInventoryBag(20, 5,
            [
                equipment with { ItemId = 691000001, Name = "雪鸟之羽", Quantity = 2, QualityCode = 1 },
                equipment with { ItemId = 692000001, Name = "蓝凫之羽", QualityCode = 2, Locked = true },
                equipment with { ItemId = 693000001, Name = "紫燕之羽", QualityCode = 3, Locked = null },
                equipment with { ItemId = 694000001, Name = "金鹏之羽", QualityCode = 4 },
                equipment with { ItemId = uint.MaxValue, Name = "未知羽毛", QualityCode = null }
            ]);
            var featherPane = BuildEquipmentOrganizer(featherBag, current: true, feathers: true);
            PageHost.Children.Clear(); PageHost.Children.Add(featherPane); UpdateLayout();
            var featherList = Descendants<ListBox>(featherPane).Single(l => AutomationProperties.GetName(l) == "羽毛列表");
            Descendants<ComboBox>(featherPane).Single().SelectedItem = "白、蓝、紫";
            Require(featherList.Items.Cast<EquipmentOrganizerRow>().Select(r => r.Item.ItemId)
                .SequenceEqual(new uint[] { 691000001, 692000001, 693000001 }), "feather_filter_groups_the_original_three_qualities");
            WithAutoDialog(()=>Descendants<Button>(featherPane).Single(b=>Equals(b.Content,"属性对比"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),"关闭",dialog=>
            {
                var table=Descendants<DataGrid>(dialog).Single();
                Require(table.Items.Count==3,"feather_compare_filtered_rows");
                Descendants<CheckBox>(dialog).Single().IsChecked=true;
                Require(table.Items.Count==0 && !Descendants<Button>(dialog).Single(b=>Equals(b.Content,"定位到背包")).IsEnabled,
                    "feather_compare_empty_selection");
            });
            Descendants<Button>(featherPane).Single(b => Equals(b.Content, "勾选筛选结果"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            UpdateLayout();
            Require(Descendants<TextBlock>(featherPane).Any(t => t.Text == "已选 2 件 · 预计腾出 1 格") &&
                Descendants<ListBox>(featherPane).Single(l => AutomationProperties.GetName(l) == "待整理羽毛清单").Items.Count == 1 &&
                !Descendants<Button>(featherPane).Any(b => Equals(b.Content, "出售这件装备…")),
                "feather_preview_counts_only_selected_eligible_rows_and_has_no_sale_action");
            var featherSearch = Descendants<TextBox>(featherPane).Single();
            featherSearch.Text = "691000001";
            Require(featherList.Items.Cast<EquipmentOrganizerRow>().Single().Item.Name == "雪鸟之羽",
                "feather_search_matches_item_id");
            Descendants<Button>(featherPane).Single(b => Equals(b.Content, "按品质生成清单"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(featherSearch.Text == "" && Descendants<TextBlock>(featherPane).Any(t => t.Text == "当前有 2 项已锁定或锁定状态未读取。") &&
                Descendants<ListBox>(featherPane).Single(l => AutomationProperties.GetName(l) == "待整理羽毛清单").Items.Count == 1,
                "feather_legacy_rebuild_reports_withheld_items_and_excludes_other_qualities");
            var featherReloaded = BuildEquipmentOrganizer(featherBag with { Capacity = null }, current: true, feathers: true);
            PageHost.Children.Clear(); PageHost.Children.Add(featherReloaded); UpdateLayout();
            Require(Descendants<TextBlock>(featherReloaded).Any(t => t.Text == "已选 0 件 · 预计腾出 0 格"),
                "feather_snapshot_change_clears_the_checklist");
            inventoryGroup = "道具背包";
            inventoryCategory = "全部类型";
            Go("inventory"); UpdateLayout();
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "装备打造"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout();
            var recipeSearch = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "搜索配方");
            recipeSearch.Text = "119310001";
            UpdateLayout();
            Require(Descendants<TextBlock>(PageHost).Any(t=>t.Text.StartsWith("图片资源 #")) &&
                Descendants<CheckBox>(PageHost).Any(c=>Equals(c.Content,"显示装备图片") && c.IsChecked==true),"craft_product_resource_preview");
            Require(Descendants<ListBox>(PageHost).Single().SelectedItem is CraftingRecipe { Id: 119310001 } &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text == "刷新背包后可估算尝试次数") &&
                inventoryRefreshButton is { IsEnabled: false }, "crafting_equipment_can_browse_without_a_save");
            recipeSearch.Text = "金蚕丝";
            var roles = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "适用角色");
            var slots = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "装备部位");
            var suites = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "装备套装");
            roles.SelectedItem = "孙悟空";
            slots.SelectedItem = "防具";
            var filtered = Descendants<ListBox>(PageHost).Single().ItemsSource.Cast<CraftingRecipe>().ToArray();
            Require(filtered.Any(r => r.Id == 119310001) && filtered.All(r => r.Role == "孙悟空" && r.Slot == "armor" && r.MatchesQuery("金蚕丝")),
                "crafting_filters_by_role_slot_and_ingredient");
            suites.SelectedItem = "风廉";
            var suiteRows = Descendants<ListBox>(PageHost).Single().Items.Cast<CraftingRecipe>().ToArray();
            Require(suiteRows.Any(r => r.Id == 119310001) && suiteRows.All(r => r.Suite == "风廉" && r.Role == "孙悟空" && r.Slot == "armor"),
                "crafting_suite_filter_combines_with_role_and_equipment_slot");
            suites.SelectedItem = "全部套装";
            roles.SelectedItem = "全部角色";
            slots.SelectedItem = "全部部位";
            recipeSearch.Text = "119310001";
            var preview = new GameInventoryReadback(new("fixture", "fixture", "fixture", "fixture"),
                DateTimeOffset.UtcNow, new(8, 3, [itemBag.Rows[1],
                    new(102000001, "材料一", "材料", 90, "", null, new Dictionary<string, double>()),
                    new(104000001, "材料二", "材料", 80, "", null, new Dictionary<string, double>())]),
                equipmentBag, Souls: 5000);
            var make = BuildCraftingBrowser(treasure: false, preview);
            PageHost.Children.Clear(); PageHost.Children.Add(make); UpdateLayout();
            Require(Descendants<TextBlock>(make).Any(t => t.Text == "按材料与灵魂估算可尝试 2 次") &&
                Descendants<TextBlock>(make).Any(t => t.Text == "5,000"), "crafting_preview_uses_inventory_and_souls");
            var planned = Descendants<TextBox>(make).Single(t => AutomationProperties.GetName(t) == "计划次数");
            planned.Text = "0";
            Require(Descendants<TextBlock>(make).Any(t => t.Text.StartsWith("请输入 1 到", StringComparison.Ordinal)),
                "crafting_preview_rejects_an_invalid_plan_count");
            planned.Text = "3";
            Require(Descendants<TextBlock>(make).Any(t => t.Text == "6,000") &&
                Descendants<TextBlock>(make).Any(t => t.Text == "1,000") &&
                Descendants<TextBlock>(make).Any(t => t.Text == "按材料与灵魂估算可尝试 2 次"),
                "crafting_preview_updates_totals_and_shortages_without_changing_the_limit");
            Require(!Descendants<Button>(make).Single(b => Equals(b.Content, "开始打造")).IsEnabled,
                "craft_make_requires_active_save");
            CaptureVisual(this, Path.Combine(captureDirectory!, "equipment-recipe-fixture-light.png"));
            var targetBag = new GameInventoryBag(75, 4,
            [
                equipment with { ItemId = 231001002, Attributes = new Dictionary<string, double> { ["phyDef"] = 42 } },
                equipment with { ItemId = 231001002, Attributes = new Dictionary<string, double> { ["phyDef"] = 44, ["hpMax"] = 1280 } },
                equipment with { ItemId = 231001002, Attributes = new Dictionary<string, double> { ["hpMax"] = 1290 } },
                equipment with { ItemId = 231001002, Attributes = new Dictionary<string, double> { ["phyDef"] = 46, ["hpMax"] = 1150 } }
            ]);
            var targetPreview = BuildCraftingBrowser(treasure: false, preview with { Equipment = targetBag });
            PageHost.Children.Clear(); PageHost.Children.Add(targetPreview); UpdateLayout();
            Descendants<Expander>(targetPreview).Single(e => Equals(e.Header, "装备属性预览")).IsExpanded = true;
            UpdateLayout();
            Descendants<TextBox>(targetPreview).Single(t => AutomationProperties.GetName(t) == "最低防御").Text = "43";
            Descendants<TextBox>(targetPreview).Single(t => AutomationProperties.GetName(t) == "最低生命").Text = "1200";
            var allGear=Descendants<CheckBox>(targetPreview).Single(c=>Equals(c.Content,"要求全部词条达标"));
            Require(allGear.IsChecked==false && Descendants<TextBlock>(targetPreview).Any(t=>t.Text=="同款装备 4 项 · 达标 3 项 · 未达标 0 项 · 属性缺失 1 项"),"equipment_any_goal_default");
            allGear.IsChecked=true;
            Require(Descendants<TextBlock>(targetPreview).Any(t => t.Text == "同款装备 4 项 · 达标 1 项 · 未达标 2 项 · 属性缺失 1 项"),
                "crafting_equipment_target_distinguishes_matching_missing_and_below_threshold");
            var equipmentEvaluations = Descendants<ListBox>(targetPreview).Single(l => AutomationProperties.GetName(l) == "同款装备逐件判定");
            var evaluationRows = equipmentEvaluations.Items.Cast<string>().ToArray();
            Require(evaluationRows.Length == 4 && evaluationRows.Any(row => row.Contains("属性缺失") && row.Contains("未读取")) &&
                evaluationRows.All(row => row.Contains("要求 ≥ 43") && row.Contains("要求 ≥ 1200")), "equipment_target_exposes_each_copy_and_threshold");
            Descendants<TextBox>(targetPreview).Single(t => AutomationProperties.GetName(t) == "最低防御").Text = "?";
            Require(equipmentEvaluations.Visibility == Visibility.Collapsed && equipmentEvaluations.Items.Count == 0,
                "invalid_equipment_threshold_removes_stale_evaluations");
            var isolated=new CraftingSelection();
            var limitsDialog=new AppDialog(this,"贪妄云甲 · 属性目标",820);
            var rangeEditor=(Expander)BuildEquipmentTarget(212011041,null,isolated);
            rangeEditor.IsExpanded=true;
            limitsDialog.Body.Children.Add(rangeEditor);
            limitsDialog.AddAction("关闭",DialogChoice.Cancel);
            WithAutoDialog(()=>limitsDialog.ShowDialog(),"关闭",dialog=>
            {
                var boxes=Descendants<TextBox>(dialog).ToDictionary(b=>AutomationProperties.GetName(b));
                Require(boxes.Count==10 && boxes.ContainsKey("最低魂御率") && !boxes.ContainsKey("最低攻击"),"craft_dynamic_available_stats");
                var life=boxes["最低生命"];
                life.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,
                    System.Windows.Input.MouseButton.Left){RoutedEvent=Control.PreviewMouseDoubleClickEvent});
                Require(life.Text=="7088" && isolated.TargetsFor(231001002).Count==0,"craft_fill_cap_isolated_by_result");
                life.Text="7089";
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("配置上限 7088")),"craft_over_cap_warning");
                life.Text="7088";
                boxes["最低幸运"].Text="4";boxes["最低吸血"].Text="30";
                var strict=Descendants<CheckBox>(dialog).Single();
                Require(!Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("最多出现 1 项随机属性")) &&
                    strict.IsChecked==false,"gear_random_alternatives_allowed");
                life.Text="999999";
                Require(!Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("超出范围")),"ignore_legacy_sentinel");
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"equipment-any.png"));
                strict.IsChecked=true;
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("最多出现 1 项随机属性")),"craft_random_conflict_warning");
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"equipment-limits.png"));
            });
            Go("inventory"); UpdateLayout();
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "法宝合成"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout();
            Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "搜索配方").Text = "究天古剑";
            var recipePicker = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "选择配方");
            var firstRecipe = (CraftingRecipeVariant)recipePicker.SelectedItem;
            recipePicker.SelectedIndex = 1;
            var secondRecipe = (CraftingRecipeVariant)recipePicker.SelectedItem;
            UpdateLayout();
            Require(recipePicker.Items.Count == 7 && !firstRecipe.Requirements.SequenceEqual(secondRecipe.Requirements) &&
                secondRecipe.Requirements.All(row => Descendants<TextBlock>(PageHost).Any(t => t.Text == row.Name)),
                "crafting_treasure_picker_updates_the_materials");
            Descendants<Expander>(PageHost).Single(e => Equals(e.Header, "法宝条件预览")).IsExpanded = true;
            UpdateLayout();
            Descendants<CheckBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "五行火").IsChecked = true;
            var growthTarget = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "最低成长率");
            growthTarget.Text = 1.4m.ToString(CultureInfo.CurrentCulture);
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("五行目标 火") && t.Text.Contains("目标高于配置上限")),
                "crafting_treasure_preview_flags_a_growth_target_above_the_official_limit");
            growthTarget.Text = 1.3m.ToString(CultureInfo.CurrentCulture);
            Require(Descendants<TextBlock>(PageHost).Any(t => t.Text.Contains("目标在配置上限内")),
                "crafting_treasure_preview_accepts_the_official_growth_boundary");
            var selectedGoal=treasureCrafting.TreasureFor(419000001);
            var otherGoal=treasureCrafting.TreasureFor(419000002);
            Require(selectedGoal.TargetElements.SetEquals([4u]) && selectedGoal.MinimumGrowth==growthTarget.Text &&
                otherGoal.TargetElements.Count==0 && otherGoal.MinimumGrowth=="" && !otherGoal.ExactElements,"treasure_goals_isolated_per_item");
            CaptureVisual(this, Path.Combine(captureDirectory!, "treasure-recipe-offline-light.png"));

            var treasureInventory = preview with
            {
                Equipment = new(20, 3, firstRecipe.Requirements.Select(row => new GameInventoryItem(row.ItemId,
                    row.Name, "装备", 1, "", 0, new Dictionary<string, double>(),Locked:false,InstanceToken:Guid.NewGuid().ToString("N"))).ToArray()),
                Souls = 200
            };
            var compose = BuildCraftingBrowser(treasure: true, treasureInventory);
            PageHost.Children.Clear(); PageHost.Children.Add(compose); UpdateLayout();
            var composePicker = Descendants<ComboBox>(compose).Single(c=>AutomationProperties.GetName(c)=="选择配方");
            Require(!Descendants<Button>(compose).Single(b => Equals(b.Content, "开始合成")).IsEnabled,
                "craft_compose_requires_active_save");
            Descendants<TextBox>(compose).Single(t => AutomationProperties.GetName(t) == "计划次数").Text = "2";
            composePicker.SelectedIndex = 0;
            Require(Descendants<TextBlock>(compose).Any(t => t.Text == "按材料与灵魂估算可尝试 1 次"),
                "crafting_treasure_preview_counts_equipment_for_the_selected_formula");
            composePicker.SelectedIndex = 1;
            Require(Descendants<TextBlock>(compose).Any(t => t.Text == "按材料与灵魂估算可尝试 0 次") &&
                Descendants<TextBox>(compose).Single(t => AutomationProperties.GetName(t) == "计划次数").Text == "2",
                "crafting_treasure_switch_preserves_plan_and_recalculates_the_shortage");
            UpdateLayout();
            CaptureVisual(this, Path.Combine(captureDirectory!, "treasure-recipe-fixture-light.png"));
            var compare=Descendants<Button>(compose).Single(b=>Equals(b.Content,"对比合成公式"));
            WithAutoDialog(()=>compare.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),"取消",dialog=>
            {
                Require(Descendants<Button>(dialog).Count(b=>Equals(b.Content,"选择此公式"))==7 &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("材料与灵魂可供 1 次")) &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("缺 1）")),"treasure_compare_shows_all_material_gaps");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"treasure-formulas.png"));
            });
            WithAutoDialog(()=>compare.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),"双击公式",dialog=>
            {
                var card=Descendants<ContentControl>(dialog).Single(c=>AutomationProperties.GetName(c)=="双击选择 "+firstRecipe.Label);
                Require(firstRecipe.Requirements.All(material=>Descendants<TextBlock>(card).Any(t=>t.Text.Contains("#"+material.ItemId))),
                    "treasure_all_formula_item_ids");
                card.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                    Environment.TickCount,System.Windows.Input.MouseButton.Left){RoutedEvent=Control.MouseDoubleClickEvent});
                Require(!dialog.IsVisible && dialog.Choice==DialogChoice.Primary,"treasure_double_click_applies_selection_only");
            });
            UpdateLayout();
            Require(treasureCrafting.VariantIndex==0 && Descendants<TextBox>(compose).Single(t=>AutomationProperties.GetName(t)=="计划次数").Text=="2",
                "treasure_double_click_preserves_plan");
            var materialRole=Descendants<ComboBox>(compose).Single(c=>AutomationProperties.GetName(c)=="法宝材料角色");
            materialRole.SelectedItem="唐三藏";
            UpdateLayout();
            var narrowed=Descendants<ComboBox>(compose).Single(c=>AutomationProperties.GetName(c)=="选择配方");
            Require(narrowed.Items.Count==1 && narrowed.SelectedIndex==0 && treasureCrafting.VariantIndex==1 &&
                secondRecipe.Requirements.All(r=>Descendants<TextBlock>(compose).Any(t=>t.Text==r.Name)),
                "treasure_role_filtered_index_retains_original_variant");
            var switchSearch=Descendants<TextBox>(compose).Single(t=>AutomationProperties.GetName(t)=="搜索配方");
            switchSearch.Text="摩愿佛珠";UpdateLayout();
            Require(Descendants<ComboBox>(compose).Single(c=>AutomationProperties.GetName(c)=="选择配方").SelectedItem
                is CraftingRecipeVariant picked && picked.Label.StartsWith("唐三藏") &&
                treasureCrafting.PlannedAttempts=="2","treasure_switch_keeps_material_role_and_plan");
            materialRole.SelectedIndex=0;
            switchSearch.Text="究天古剑";UpdateLayout();
            var exactPreview = BuildCraftingBrowser(treasure: true, preview with
            {
                Equipment = new(20, 4,
                [
                    equipment with { ItemId = 419000001, FiveElements = [4, 2], Attributes = new Dictionary<string, double> { ["growthRate"] = 1.3 } },
                    equipment with { ItemId = 419000001, FiveElements = [1, 2, 4], Attributes = new Dictionary<string, double> { ["growthRate"] = 1.3 } },
                    equipment with { ItemId = 419000001, FiveElements = [2, 4], Attributes = new Dictionary<string, double> { ["growthRate"] = 1.29 } },
                    equipment with { ItemId = 419000001, Attributes = new Dictionary<string, double> { ["growthRate"] = 1.3 } }
                ])
            });
            PageHost.Children.Clear(); PageHost.Children.Add(exactPreview); UpdateLayout();
            Descendants<Expander>(exactPreview).Single(e => Equals(e.Header, "法宝条件预览")).IsExpanded = true;
            UpdateLayout();
            Descendants<CheckBox>(exactPreview).Single(c => AutomationProperties.GetName(c) == "五行木").IsChecked = true;
            var exactElements = Descendants<CheckBox>(exactPreview).Single(c => AutomationProperties.GetName(c) == "完全匹配五行");
            exactElements.IsChecked = true;
            Require(Descendants<TextBlock>(exactPreview).Any(t => t.Text == "同款法宝 4 项 · 达标 1 项 · 未达标 2 项 · 属性缺失 1 项") &&
                CraftingTargets.GrowthMeets(1.3 - 0.00000005, 1.3m) && !CraftingTargets.GrowthMeets(1.3 - 0.000001, 1.3m),
                "treasure_exact_elements_distinguish_supersets_and_keep_the_original_growth_tolerance");
            var treasureEvaluations = Descendants<ListBox>(exactPreview).Single(l => AutomationProperties.GetName(l) == "同款法宝逐件判定");
            Require(treasureEvaluations.Items.Cast<string>().Any(row => row.Contains("未达标") && row.Contains("五行")) &&
                treasureEvaluations.Items.Cast<string>().Any(row => row.Contains("属性缺失") && row.Contains("未读取")),
                "treasure_target_exposes_actual_elements_and_unknown_readback_per_copy");
            var reasons=treasureEvaluations.Items.Cast<string>().ToArray();
            Require(reasons[0].Contains("五行完全匹配") && reasons[1].Contains("多出金") &&
                reasons[2].Contains("成长率低于") && reasons[3].Contains("五行待核") && !reasons[3].Contains("五行 五行"),"treasure_per_copy_reasons");
            UpdateLayout();
            CaptureVisual(this,Path.Combine(captureDirectory!,"treasure-reasons.png"));
            exactElements.IsChecked = false;
            Require(Descendants<TextBlock>(exactPreview).Any(t => t.Text == "同款法宝 4 项 · 达标 4 项 · 未达标 0 项 · 属性缺失 0 项"),
                "treasure_any_mode_accepts_growth_or_element_alone");
            Require(Descendants<TextBlock>(exactPreview).Any(t=>t.Text.Contains("预留至少 4 个") && t.Text.Contains("16 格")),
                "treasure_space_guidance");
            Descendants<TextBox>(exactPreview).Single(t=>AutomationProperties.GetName(t)=="最低成长率").Text="";
            Require(Descendants<TextBlock>(exactPreview).Any(t=>t.Text=="同款法宝 4 项 · 达标 3 项 · 未达标 0 项 · 属性缺失 1 项"),
                "treasure_empty_growth_uses_elements_only");

            inventoryGroup = "道具背包";
            equipmentCrafting.Query = treasureCrafting.Query = "";
            equipmentCrafting.PlannedAttempts = treasureCrafting.PlannedAttempts = "1";

            Go("inventory"); UpdateLayout();
            Descendants<Button>(PageHost).Single(b => Equals(b.Content, "商城兑换"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout();
            Require(inventoryRefreshButton is { IsEnabled: false } &&
                Descendants<ComboBox>(PageHost).Single(c=>AutomationProperties.GetName(c)=="商城类型").Items.Count == 3 &&
                Descendants<ListBox>(PageHost).Single().Items.Count == 39,
                "shop_preview_opens_offline_with_three_stores");
            var shopPicker = Descendants<ComboBox>(PageHost).Single(c => AutomationProperties.GetName(c) == "商城类型");
            var shopQuery = Descendants<TextBox>(PageHost).Single(t => AutomationProperties.GetName(t) == "搜索商品");
            var goodsFilter=Descendants<ComboBox>(PageHost).Single(c=>AutomationProperties.GetName(c)=="兑换物品");
            var statusFilter=Descendants<ComboBox>(PageHost).Single(c=>AutomationProperties.GetName(c)=="兑换条件");
            goodsFilter.SelectedItem=goodsFilter.Items.Cast<ShopProduct>().Single(p=>p.Id==105700004);
            statusFilter.SelectedIndex=4;
            UpdateLayout();
            var prices=Descendants<ListBox>(PageHost).Single().Items.Cast<ShopOffer>().ToArray();
            Require(prices.Length==6 && prices.All(o=>o.ItemId==105700004) && prices.Select(o=>o.Id).Distinct().Count()==6 &&
                prices.SequenceEqual(prices.OrderBy(o=>(decimal)o.Price/o.Quantity)),"shop_filter_preserves_all_matching_offer_ids");
            var offerList=Descendants<ListBox>(PageHost).Single();
            var shopImages=Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"加载道具图片"));
            var numbers=Descendants<ComboBox>(PageHost).Single(c=>AutomationProperties.GetName(c)=="商城商品编号");
            Require(numbers.Items.Cast<ShopOffer>().SequenceEqual(prices),"shop_numbers_keep_sorted_tier_order");
            var chosen=prices[1];
            numbers.SelectedIndex=1;UpdateLayout();
            Require(ReferenceEquals(offerList.SelectedItem,chosen) &&
                Descendants<TextBlock>(PageHost).Any(t=>t.Text.Contains($"商品编号 {chosen.Id} ·")),"shop_number_selects_exact_tier");
            offerList.SelectedItem=prices[3];
            Require(ReferenceEquals(numbers.SelectedItem,prices[3]),"shop_number_follows_row");
            offerList.SelectedItem=chosen;
            Require(offerList.Tag==null && !state.ActiveProfile.LoadShopIcons,"shop_icons_off_by_default");
            shopImages.IsChecked=true;shopImages.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            UpdateLayout();
            Require(Descendants<System.Windows.Controls.Image>(offerList).Any(i=>i.IsVisible &&
                i.Source is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40}) &&
                !state.ActiveProfile.LoadItemIcons && state.ActiveProfile.LoadShopIcons &&
                Equals(offerList.SelectedItem,chosen),"shop_icons_use_item_not_offer_id_and_preserve_selection");
            var contextOptions=offerList.ContextMenu!.Items.Cast<MenuItem>().ToArray();
            WithAutoDialog(()=>contextOptions[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),"关闭",dialog=>
            {
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("彤鹤之羽") && t.Text.Contains($"#{chosen.Id}")),
                    "shop_context_description_matches_selected_offer");
            });
            var buyOption=contextOptions.Single(o=>Equals(o.Header,"购买…"));
            WithAutoDialog(()=>buyOption.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),"填入预算",dialog=>{
                var amount=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="购买份数");
                var apply=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"填入预算"));
                var submit=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"下一步核对"));
                bool HasLabel(string term)=>Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains(term));
                Require(amount.Text=="1" && HasLabel($"商品 #{chosen.Id}") && HasLabel($"物品 #{chosen.ItemId}") &&
                    !submit.IsEnabled && Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault,
                    "shop_context_purchase_identity_cancel_and_offline");
                foreach(string bad in new[]{"0","-2","2.5","10001",""})
                {
                    amount.Text=bad;
                    Require(!apply.IsEnabled && !submit.IsEnabled && !HasLabel("预计扣除"),"shop_quantity_invalid_"+bad);
                }
                amount.Text="3";
                Require(HasLabel($"共 {chosen.Quantity*3:N0} 件 · 预计扣除 {chosen.Price*3:N0}") &&
                    apply.IsEnabled && !submit.IsEnabled,"shop_context_budget_bundle_count");
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"shop-buy-quantity.png"));
            });
            Require(Descendants<TextBox>(PageHost).Single(t=>AutomationProperties.GetName(t)=="预算份数").Text=="3" &&
                shopBudgets[chosen.Id]=="3" && shopBudgets.GetValueOrDefault(prices[0].Id)!="3","shop_right_click_budget_only_selected_price_tier");
            contextOptions[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));UpdateLayout();
            Require(offerList.Items.Count==6 && Equals(offerList.SelectedItem,chosen) && statusFilter.SelectedIndex==0,
                "shop_context_all_tiers_keep_offer");
            CaptureVisual(this,Path.Combine(captureDirectory!,"shop-price-tiers.png"));
            shopImages.IsChecked=false;shopImages.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));UpdateLayout();
            Require(offerList.Tag==null && !Descendants<System.Windows.Controls.Image>(offerList).Any(i=>i.IsVisible &&
                AutomationProperties.GetName(i)=="商城道具图"),"shop_icons_disable_clears_visuals");
            statusFilter.SelectedIndex=1;
            Require(Descendants<ListBox>(PageHost).Single().Items.Count==0,"shop_offline_never_shows_ready_offers");
            Require(!numbers.IsEnabled && numbers.SelectedItem==null && numbers.Items.Count==0,"shop_number_clears_on_empty");
            statusFilter.SelectedIndex=0;
            shopPicker.SelectedValue = "mid-autumn";
            Require(goodsFilter.SelectedIndex==0 && !goodsFilter.Items.Cast<ShopProduct>().Any(p=>p.Id==105700004),
                "shop_item_filter_resets_on_shop_change");
            shopQuery.Text = "4101";
            var midAutumn = Descendants<ListBox>(PageHost).Single().SelectedItem as ShopOffer;
            Require(numbers.IsEnabled && numbers.SelectedItem is ShopOffer {Id:4101} &&
                numbers.Items.Cast<ShopOffer>().All(o=>o.Shop=="mid-autumn"),"shop_number_tracks_category_and_search");
            Require(midAutumn is { Id: 4101 } &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text == "每份 160 月饼") &&
                Descendants<TextBlock>(PageHost).Any(t => t.Text == "月饼余额未读取"),
                "shop_preview_search_and_price_do_not_depend_on_login");
            CaptureVisual(this, Path.Combine(captureDirectory!, "shop-preview-mid-autumn-light.png"));
            shopPicker.SelectedValue = "theme";
            shopQuery.Text = "13008";
            var shopInventory = preview with { Items = new(8, 1, [new(143200009,"样例货币","道具",80,"",null,new Dictionary<string,double>())]) };
            var shopPane = BuildShopPreviewBrowser(shopInventory, new DateTimeOffset(2026,11,24,0,0,0,TimeSpan.FromHours(8)));
            PageHost.Children.Clear(); PageHost.Children.Add(shopPane); UpdateLayout();
            var shopDetails = Descendants<TextBlock>(shopPane).Select(t => t.Text).ToArray();
            Require(shopDetails.Contains("每份 30 主题币") && shopDetails.Contains("当前持有 80 主题币") &&
                shopDetails.Contains("每周限购 1 份 · 本周剩余未读取"), "shop_preview_shows_currency_balance_and_configured_weekly_limit");
            var shopBudget = Descendants<TextBox>(shopPane).Single(t => AutomationProperties.GetName(t) == "预算份数");
            Require(!Descendants<Button>(shopPane).Single(b => Equals(b.Content, "兑换所选商品")).IsEnabled &&
                shopDetails.Contains("本周已购记录未读取。"), "shop_exchange_disabled_for_unverified_weekly_balance");
            shopBudget.Text = "3";
            shopDetails = Descendants<TextBlock>(shopPane).Select(t => t.Text).ToArray();
            Require(shopDetails.Contains("预算 3 件 · 合计 90 主题币") &&
                shopDetails.Contains("还缺 10 主题币 · 按余额最多负担 2 份") &&
                shopDetails.Contains("预算份数超过限购上限 1 份。"), "shop_budget_shows_shortfall_and_limit_separately");
            CaptureVisual(this, Path.Combine(captureDirectory!, "shop-preview-fixture-light.png"));
            shopBudget.Text = "0";
            Require(Descendants<TextBlock>(shopPane).Any(t => t.Text.StartsWith("请输入 1 到", StringComparison.Ordinal)) &&
                !Descendants<TextBlock>(shopPane).Any(t => t.Text == "预算 3 件 · 合计 90 主题币"),
                "shop_budget_rejects_invalid_quantities_and_clears_stale_totals");
            Descendants<ComboBox>(shopPane).Single(c=>AutomationProperties.GetName(c)=="商城类型").SelectedValue = "mid-autumn";
            Descendants<TextBox>(shopPane).Single(t => AutomationProperties.GetName(t) == "搜索商品").Text = "4101";
            Require(Descendants<TextBlock>(shopPane).Any(t => t.Text.StartsWith("已过资料所列下架时间", StringComparison.Ordinal)) &&
                Descendants<TextBox>(shopPane).Single(t => AutomationProperties.GetName(t) == "预算份数").Text == "1",
                "shop_preview_distinguishes_expired_catalog_windows");
            var filterWindows = Descendants<CheckBox>(shopPane).Single(b => Equals(b.Content, "隐藏未上架、过期和关闭项"));
            filterWindows.IsChecked = true;
            Require(Descendants<ListBox>(shopPane).Single().Items.Count == 0 &&
                Descendants<TextBlock>(shopPane).Any(t => t.Text == "没有匹配的商品。"),
                "shop_configured_time_filter_hides_expired_search_matches");
            filterWindows.IsChecked = false;
            Require(Descendants<ListBox>(shopPane).Single().SelectedItem is ShopOffer { Id: 4101 },
                "shop_configured_time_filter_preserves_search_and_restores_offline_offers");
            shopCategoryId = "theme";
            shopSearch = "13008";
            shopBudgets[13008] = "1";
            var weeklyOffer = ShopPreviewCatalog.Offers.Single(offer => offer.Id == 13008);
            var boughtInventory = shopInventory with
            {
                WeeklyShopPurchases = new Dictionary<uint, uint> { [weeklyOffer.ItemId] = 1 }
            };
            var boughtPane = BuildShopPreviewBrowser(boughtInventory, DateTimeOffset.UtcNow);
            PageHost.Children.Clear(); PageHost.Children.Add(boughtPane); UpdateLayout();
            Require(Descendants<TextBlock>(boughtPane).Any(t => t.Text.Contains("本周剩余 0 份")) &&
                Descendants<TextBlock>(boughtPane).Any(t => t.Text == "预算份数超过本周剩余 0 份。"),
                "shop_preview_marks_exhausted_current_save_quota");
            shopCategoryId = "souls";
            shopSearch = "";
            selectedShopOffer = null;
            shopBudgets.Clear();
            inventoryGroup = "道具背包";
            var previousDraft=state.ActiveProfile.FarmingDraft;
            try
            {
                var family=catalog.Families[2];
                state.ActiveProfile.FarmingDraft=new() { Kind="dungeon",DefinitionId="DUNGEON",Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions[0].Id,StageId=370391366 } };
                Go("farming");UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("共用每周 10 次"),"mythic_mirror_exposes_shared_weekly_limit");
                CaptureVisual(this,Path.Combine(captureDirectory!,"mythic-mirror-light.png"));
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions[3].Id,StageId=369431328 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("神域每轮消耗 120 体力。完成所选关卡和后续关卡计 1 轮。"),"mythic_hidden_entrance_exposes_120_stamina_and_complete_round");
                CaptureVisual(this,Path.Combine(captureDirectory!,"mythic-hidden-light.png"));
                Require(catalog.Families[3].ToString()=="主题挑战","family_picker_displays_theme_challenge");
                var spiralFamily=catalog.Families.Single(f=>f.Regions.Any(r=>r.Stages.Any(s=>s.Id==369433209)));
                var spiralRegion=spiralFamily.Regions.Single(r=>r.Stages.Any(s=>s.Id==369433209));
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=spiralFamily.Id,RegionId=spiralRegion.Id,StageId=369433209 };
                RenderPage();UpdateLayout();
                var spiralFarmingText=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
                Require(!Descendants<CheckBox>(PageHost).Any(c=>Equals(c.Content,"不通关")) && spiralFarmingText.Contains("通关领奖") && spiralFarmingText.Contains("次数副本，不消耗体力") && !spiralFarmingText.Contains("保留体力"),"spiral_farming_shows_clear_and_claim");
                var spiralInline=new StackPanel();BuildPlanDungeonEditor(spiralInline,state.ActiveProfile.FarmingDraft);
                Require(!Descendants<CheckBox>(spiralInline).Any(c=>Equals(c.Content,"不通关")) && Descendants<TextBlock>(spiralInline).Any(t=>t.Text=="通关领奖") && !Descendants<TextBlock>(spiralInline).Any(t=>t.Text=="保留体力"),"spiral_inline_plan_editor_shows_clear_and_claim");
                CaptureVisual(this,Path.Combine(captureDirectory!,"spiral-prerequisite-light.png"));
                family=catalog.Families[6];
                var ancient=family.Regions.Single(r=>r.Id==DungeonCatalogCompatibility.AncientRegionId);
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=ancient.Id,StageId=ancient.Stages.Last().Id };
                RenderPage();UpdateLayout();
                var regionPicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<MapRegion>);
                var stagePicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<StageDefinition>);
                Require(regionPicker.Items.OfType<MapRegion>().Count(r=>r.Name.Contains("太古秘境"))==1 && ((MapRegion)regionPicker.SelectedItem).Name=="太古秘境","ancient_region_picker_has_one_flat_group");
                Require(stagePicker.Items.Count==10 && ((StageDefinition)stagePicker.SelectedItem).Id==ancient.Stages.Last().Id,"ancient_small_map_picker_keeps_all_ten_and_selection");
                CaptureVisual(this,Path.Combine(captureDirectory!,"ancient-flat-light.png"));
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("10 个祭坛共用每日 2 次"),"ancient_ui_exposes_shared_two_use_pool");
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==369413930)).Id,StageId=369413930 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("所选关卡和三才祖巫计 1 轮"),"guardian_north_ui_exposes_complete_chain");
                CaptureVisual(this,Path.Combine(captureDirectory!,"guardian-north-light.png"));
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==369433331)).Id,StageId=369433331 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("森林水底 → 赤鲤巢穴"),"forest_ui_exposes_entry_and_selected_nest");
                CaptureVisual(this,Path.Combine(captureDirectory!,"forest-nest-light.png"));

                var activityRegion=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==369540338));
                state.ActiveProfile.FarmingDraft=new() { Kind="dungeon",DefinitionId="DUNGEON",Dungeon=new() { FamilyId=family.Id,RegionId=activityRegion.Id,StageId=369540338 } };
                RenderPage();UpdateLayout();
                var variantPicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<ActivityVariant>);
                Require(((ActivityVariant)variantPicker.SelectedItem).Id=="default" && variantPicker.Items.Count==2,"activity_flower_preserves_original_default_nightmare");
                variantPicker.SelectedIndex=0;UpdateLayout();
                Require(state.ActiveProfile.FarmingDraft.Dungeon.VariantId=="normal" && DungeonExecutionCatalog.Find(state.ActiveProfile.FarmingDraft)!.MapId==2083,"activity_difficulty_picker_changes_execution_binding");
                CaptureVisual(this,Path.Combine(captureDirectory!,"activity-flower-light.png"));
                stagePicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<StageDefinition>);
                stagePicker.SelectedItem=activityRegion.Stages.Single(s=>s.Id==371149108);UpdateLayout();
                Require(state.ActiveProfile.FarmingDraft.Dungeon.VariantId=="default" && !state.ActiveProfile.FarmingDraft.Settings.AllowActivityItems,"activity_target_change_resets_variant_and_consumable");
                var basket=Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"尝试使用 1 个蟠桃篮领取额外奖励"));
                basket.IsChecked=true;basket.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Require(state.ActiveProfile.FarmingDraft.Settings.AllowActivityItems,"activity_consumable_requires_explicit_checkbox");
                CaptureVisual(this,Path.Combine(captureDirectory!,"activity-basket-light.png"));
                stagePicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<StageDefinition>);
                stagePicker.SelectedItem=activityRegion.Stages.Single(s=>s.Id==372070188);UpdateLayout();
                Require(!state.ActiveProfile.FarmingDraft.Settings.AllowActivityItems && !state.ActiveProfile.FarmingDraft.Settings.DoNotClear,"zhu_xie_selection_clears_inapplicable_settings");
                Require(!Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"不通关")).IsEnabled && string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("前八关"),"zhu_xie_ui_explains_cap_and_disables_nonclear");
                CaptureVisual(this,Path.Combine(captureDirectory!,"activity-zhu-xie-light.png"));

                state.ActiveProfile.FarmingDraft=new() { Kind="dungeon",DefinitionId="DUNGEON",Dungeon=new() { FamilyId=family.Id,RegionId=activityRegion.Id,StageId=371149055 } };
                var activityTask=state.ActiveProfile.FarmingDraft.Copy();Plan.Tasks.Add(activityTask);selectedTask=activityTask;page="daily";RenderPage();UpdateLayout();
                variantPicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<ActivityVariant>);
                variantPicker.SelectedIndex=0;UpdateLayout();
                Require(activityTask.Dungeon!.VariantId=="normal" && DungeonSummary(activityTask).Contains("普通"),"activity_inline_plan_editor_keeps_difficulty_and_summary");
                Plan.Tasks.Remove(activityTask);selectedTask=selected;page="farming";

                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==369432056)).Id,StageId=369432056 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("本组每日共用 3 次"),"mount_exposes_shared_quota_and_chain");
                CaptureVisual(this,Path.Combine(captureDirectory!,"mount-four-stage-light.png"));
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==369432386)).Id,StageId=369432386 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("结算后领取训练奖励"),"pet_training_exposes_reward_step");
                CaptureVisual(this,Path.Combine(captureDirectory!,"pet-training-light.png"));
                family=catalog.Families[0];
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions[6].Id,StageId=372446793 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("完成材料关卡，随后结算"),"material_only_explains_skipped_boss");
                CaptureVisual(this,Path.Combine(captureDirectory!,"special-materials-light.png"));
                state.ActiveProfile.FarmingDraft.Dungeon=new() { FamilyId=family.Id,RegionId=family.Regions[7].Id,StageId=372446803 };
                RenderPage();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("幽冥鬼子"),"second_art_exposes_exact_hidden_branch");
                Require(Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"开始刷取")) && Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"加入当前方案")),"special_entrances_have_single_and_plan_actions");
                CaptureVisual(this,Path.Combine(captureDirectory!,"special-weapon-light.png"));

                var pointMap=DungeonExecutionCatalog.Maps.Single(m=>m.MapId==2068);
                family=catalog.Families.Single(f=>f.Regions.Any(r=>r.Stages.Any(s=>s.Id==pointMap.ControlId)));
                var pointRegion=family.Regions.Single(r=>r.Stages.Any(s=>s.Id==pointMap.ControlId));
                state.ActiveProfile.FarmingDraft=new() { Kind="dungeon",DefinitionId="DUNGEON",Dungeon=new() { FamilyId=family.Id,RegionId=pointRegion.Id,StageId=pointMap.ControlId } };
                RenderPage();UpdateLayout();
                var points=Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"允许点券刷图"));
                Require(points.IsEnabled && points.IsChecked!=true,"point_switch_is_available_but_off_by_default");
                points.IsChecked=true;points.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));UpdateLayout();
                Require(DungeonExecutionCatalog.Blocker(state.ActiveProfile.FarmingDraft)?.Contains("支出上限")==true && string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("每轮花费 200 点券"),"point_switch_exposes_price_and_requires_positive_budget");
                state.ActiveProfile.FarmingDraft.Settings.PointBudget=700;RenderPage();UpdateLayout();
                var budgetInput=Descendants<TextBox>(PageHost).Single(t=>t.Text=="700");budgetInput.Text="400";
                Require(state.ActiveProfile.FarmingDraft.Settings.PointBudget==400 && DungeonExecutionCatalog.Blocker(state.ActiveProfile.FarmingDraft) is null,"point_budget_editor_commits_valid_amount");
                budgetInput.BringIntoView();UpdateLayout();CaptureVisual(this,Path.Combine(captureDirectory!,"point-budget-light.png"));
                var pointTask=state.ActiveProfile.FarmingDraft.Copy();Plan.Tasks.Add(pointTask);selectedTask=pointTask;page="daily";RenderPage();UpdateLayout();
                points=Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"允许点券刷图"));points.IsChecked=false;points.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));UpdateLayout();
                Require(!pointTask.Settings.AllowPointCurrency && pointTask.Settings.PointBudget==400 && DungeonExecutionCatalog.Blocker(pointTask) is null,"inline_point_switch_can_disable_spending_without_erasing_budget");
                Plan.Tasks.Remove(pointTask);selectedTask=selected;page="farming";RenderPage();UpdateLayout();
                var pointFamilyPicker=Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<FeatureFamily>);pointFamilyPicker.SelectedIndex=0;UpdateLayout();
                Require(!state.ActiveProfile.FarmingDraft.Settings.AllowPointCurrency && state.ActiveProfile.FarmingDraft.Settings.PointBudget==400,"changing_feature_does_not_inherit_point_spending_authorization");
                Require(!Descendants<CheckBox>(PageHost).Single(c=>Equals(c.Content,"允许点券刷图")).IsEnabled,"stamina_or_free_only_target_does_not_offer_unverified_point_payment");
            }
            finally { state.ActiveProfile.FarmingDraft=previousDraft; }
            routineGroup = "普通任务"; Go("routine"); UpdateLayout();
            var add = Descendants<Button>(PageHost).First(b => Equals(b.Content, "配置并加入"));
            WithAutoDialog(() => add.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "加入执行方案");
            Require(page == "daily" && Plan.Tasks.Count == tasks.Count + 1 && Plan.Tasks[^1].Kind == "action", "daily_card_adds_action_to_active_plan");
            Plan.Tasks.RemoveAt(Plan.Tasks.Count - 1);

            var recipe = Plan.Tasks.First(t => t.Kind == "daily" && t.Values.ContainsKey("count"));
            selectedTask = recipe; RefreshTasks(); UpdateLayout();
            var countInput = Descendants<TextBox>(PageHost).Single(t => t.Text == recipe.Values["count"].ToString());
            int countBefore = recipe.Values["count"];
            countInput.Text = "0";
            Require(inputErrors.Contains(recipe.InstanceId + ".count") && recipe.Values["count"] == countBefore, "invalid_inline_count_is_visible_and_does_not_commit");
            countInput.Text = "9";
            Require(inputErrors.Count == 0 && recipe.Values["count"] == 9 && rowSummaries[recipe.InstanceId].Text.Contains("9 次"), "inline_count_updates_model_and_card_summary");
            recipe.Values["count"] = countBefore;

            var dungeon = Plan.Tasks.First(t => t.Kind == "dungeon");
            var before = dungeon.Dungeon!.Copy(); selectedTask = dungeon; RefreshTasks(); UpdateLayout();
            var familyPicker = Descendants<ComboBox>(PageHost).Single(c => c.ItemsSource is List<FeatureFamily>);
            familyPicker.SelectedIndex = 1;
            var nextFamily = catalog.Families[1];
            Require(dungeon.Dungeon.FamilyId == nextFamily.Id && dungeon.Dungeon.RegionId == nextFamily.Regions[0].Id && dungeon.Dungeon.StageId == nextFamily.Regions[0].Stages[0].Id, "inline_family_change_resets_region_and_stage");
            dungeon.Dungeon = before;

            bool[] flags = Plan.Tasks.Select(t => t.Enabled).ToArray();
            var uncheckedDaily = Plan.Tasks.First(t => t.Kind == "action"); uncheckedDaily.Enabled = false;
            var beforeDelete = System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options);
            planFacet = "日常任务"; dailyQuery = ""; onlyEnabled = false; page = "daily"; RenderPage();
            bool hiddenFlag = dungeon.Enabled;
            var initial = Plan.Tasks.Select(t=>t.Enabled).ToArray();
            selectVisible!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(uncheckedDaily.Enabled && dungeon.Enabled == hiddenFlag && Equals(selectVisible.Content,"取消全选"), "plan_select_all_visible");
            selectVisible.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(!uncheckedDaily.Enabled && !recipe.Enabled && dungeon.Enabled == hiddenFlag && Equals(selectVisible.Content,"全选"), "plan_deselect_visible");
            dailyQuery="__empty_filter_for_check__"; RefreshTasks();
            Require(!selectVisible.IsEnabled,"plan_empty_filter_disables_select_all");
            dailyQuery="";
            for (int i=0;i<initial.Length;i++) Plan.Tasks[i].Enabled=initial[i];
            RefreshTasks();
            var menu = BuildBatchMenu();
            var labels = menu.Items.OfType<MenuItem>().Select(m => m.Header.ToString() ?? "").ToList();
            Require(labels.Count == 3 && labels.Any(n => n.StartsWith("删除已勾选")) && labels.All(n => !n.Contains("启用") && !n.Contains("停用")), "batch_menu_offers_delete_and_undo_without_enable_disable");
            DeleteFilteredTasks(true);
            Require(!Plan.Tasks.Contains(recipe) && Plan.Tasks.Contains(uncheckedDaily) && Plan.Tasks.Contains(dungeon), "delete_respects_filter_and_keeps_unchecked_and_hidden_tasks");
            RestoreLastRemoval();
            Require(System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options) == beforeDelete && lastRemoval is null, "undo_restores_exact_order_identity_options_and_flags");
            for (int i = 0; i < flags.Length; i++) Plan.Tasks[i].Enabled = flags[i];

            var resources = string.Join("\n", Descendants<TextBlock>(MonitorHost).Select(t => t.Text));
            Require(resources.Contains("灵魂数") && resources.Contains("体力值") && !resources.Contains("共享体力"), "monitor_exposes_souls_and_plain_stamina_label");
            string queueBefore = System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options);
            routineGroup = "普通任务"; Go("routine"); UpdateLayout();
            var single = Descendants<Button>(PageHost).First(b => Equals(b.Content, "单独启动"));
            WithAutoDialog(() => single.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "取消", dialog =>
            {
                if (!dialog.Title.StartsWith("配置任务 · ") || dialog.WindowStyle != WindowStyle.None) throw new InvalidDataException("Unexpected standalone dialog");
                CaptureVisual(dialog, Path.Combine(captureDirectory!, "single-start-light.png"));
            });
            Require(System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options) == queueBefore, "standalone_button_preflights_without_adding_or_changing_plan");
            Require(!CheckStandalone(catalog.Task("RCP-020").Create()).Available, "standalone_respects_unconnected_backend");
            WithAutoDialog(() => EditRecipe(catalog.Task("RCP-020"), true), "取消", dialog =>
            {
                Descendants<Expander>(dialog).Single(e=>Equals(e.Header,"消耗与预算")).IsExpanded=true;dialog.UpdateLayout();
                if (dialog.WindowStyle != WindowStyle.None || Descendants<ComboBox>(dialog).Count() != 3) throw new InvalidDataException("Recipe form lost style, original selectors or resource policy");
                var third=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"三阶 · 1 ▾"));
                var fuhu=third.ContextMenu!.Items.Cast<MenuItem>().Single();
                fuhu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                dialog.UpdateLayout();
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("配置等级 90 · 挑战顺序：伏虎罗汉3阶")) && fuhu.InputGestureText=="Lv.90","recipe_select_exact_third");
                CaptureVisual(dialog, Path.Combine(captureDirectory!, "recipe-dialog-light.png"));
            });
            Require(System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options) == queueBefore, "styled_recipe_form_cancel_keeps_plan_unchanged");
            WithAutoDialog(()=>EditRecipe(catalog.Task("RCP-001")),"取消",dialog=>
            {
                Require(!Descendants<CheckBox>(dialog).Any(c=>Equals(c.Content,"不通关")) && string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text)).Contains("通关后结算"),"three_stars_recipe_exposes_completion_policy");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"three-stars-daily-light.png"));
            });
            var threeStarsButton=catalog.Buttons.Single(b=>b.Id=="BTN-370062310");
            WithAutoDialog(()=>EditDailyOperation(FeatureOrganization.CreateAction(threeStarsButton),false),"取消",dialog=>
            {
                Require(!Descendants<CheckBox>(dialog).Any(c=>Equals(c.Content,"不通关")) && string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text)).Contains("通关后结算"),"three_stars_single_uses_same_completion_policy");
            });
            WithAutoDialog(()=>EditRecipe(catalog.Task("RCP-016")),"取消",dialog=>
            {
                var text=string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(!Descendants<CheckBox>(dialog).Any(c=>Equals(c.Content,"不通关")) && text.Contains("通关领奖") && text.Contains("次数副本，不消耗体力") && !text.Contains("保留体力"),"spiral_recipe_shows_clear_and_claim");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"spiral-daily-prerequisite-light.png"));
            });
            var spiralButton=catalog.Buttons.Single(b=>b.Id=="BTN-370062320");
            WithAutoDialog(()=>EditDailyOperation(FeatureOrganization.CreateAction(spiralButton),false),"取消",dialog=>
            {
                var text=string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(!Descendants<CheckBox>(dialog).Any(c=>Equals(c.Content,"不通关")) && text.Contains("通关领奖") && text.Contains("次数副本，不消耗体力") && !text.Contains("保留体力"),"spiral_five_shortcut_shows_clear_and_claim");
            });
            WithAutoDialog(() => EditRecipe(catalog.Task("RCP-003")), "取消", dialog =>
            {
                Require(Descendants<ComboBox>(dialog).Count(c=>c.SelectedValuePath=="EntityId")==3 && Descendants<Button>(dialog).Any(b=>Equals(b.Content,"读取宠物列表")),"pet_daily_exposes_three_real_pet_selectors");
                var timingText=string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(timingText.Contains("场次间隔 ms") && !timingText.Contains("结算间隔 ms"),"pet_arena_shows_round_gap_without_unused_settlement_delay");
                Descendants<Expander>(dialog).Single(e=>Equals(e.Header,"消耗与预算")).IsExpanded=true;dialog.UpdateLayout();
                Require(Descendants<CheckBox>(dialog).All(b=>b.IsChecked!=true),"daily_consumption_permissions_are_off_by_default");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"daily-pet-team-light.png"));
            });
            Require(System.Text.Json.JsonSerializer.Serialize(Plan.Tasks, JsonFormat.Options)==queueBefore,"daily_extended_dialog_cancel_keeps_saved_plan_unchanged");
            WithAutoDialog(()=>EditDailyOperation(FeatureOrganization.CreateAction(catalog.Button("BTN-370062311")),false),"取消",dialog=>
            {
                Require(Descendants<ComboBox>(dialog).Any(c=>Equals(c.SelectedItem,"按当前剩余免费次数")),"arena_shortcut_defaults_to_current_free_challenges");
                var timingText=string.Join("\n",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(timingText.Contains("场次间隔 ms") && !timingText.Contains("结算间隔 ms"),"arena_shows_round_gap_without_unused_settlement_delay");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"arena-shortcut-light.png"));
            });
            string? renamed = "unset";
            WithAutoDialog(() => renamed = AskName("重命名方案", "方案名称", Plan.Name), "取消", dialog =>
            {
                if (dialog.WindowStyle != WindowStyle.None) throw new InvalidDataException("Native name dialog returned");
                CaptureVisual(dialog, Path.Combine(captureDirectory!, "name-dialog-light.png"));
            });
            Require(renamed is null, "styled_name_dialog_cancel_keeps_name_unchanged");

            dirty = true;
            WithAutoDialog(Close, "继续编辑", dialog =>
            {
                if (dialog.Title != "保存更改后退出？" || dialog.WindowStyle != WindowStyle.None) throw new InvalidDataException("Native exit prompt returned");
                CaptureVisual(dialog, Path.Combine(captureDirectory!, "exit-dialog-light.png"));
            });
            Require(IsVisible && dirty, "styled_exit_cancel_keeps_window_open_and_unsaved_edits");
            DialogChoice result = DialogChoice.Cancel;
            WithAutoDialog(() => result = AppDialog.ShowMessage(this, "保存更改后退出？", "你有未保存的更改。", "保存并退出", "不保存退出", "继续编辑"), "不保存退出");
            Require(result == DialogChoice.Secondary, "styled_dialog_discard_result_is_distinct_from_cancel");
            WithAutoDialog(() => result = AppDialog.ShowMessage(this, "保存更改后退出？", "你有未保存的更改。", "保存并退出", "不保存退出", "继续编辑"), "保存并退出");
            Require(result == DialogChoice.Primary, "styled_dialog_save_result_is_distinct_from_discard");
            WithAutoDialog(ShowResourceDetails, "关闭", dialog =>
            {
                if (dialog.WindowStyle != WindowStyle.None || !Descendants<TextBox>(dialog).Any()) throw new InvalidDataException("Resource details dialog unavailable");
                CaptureVisual(dialog, Path.Combine(captureDirectory!, "resource-details-light.png"));
            });
            Require(AccountState.Resources is null, "resource_details_without_game_session_does_not_fabricate_balances");
            Go("farming"); UpdateLayout();
            Require(!Descendants<Button>(PageHost).Single(b => Equals(b.Content,"开始刷取")).IsEnabled,
                "material_trial_button_stays_disabled_without_real_selected_save");
            if (CaptureReader.Create() is { } captureReader)
            {
                var creature=CaptureSpecies.Find("咕咕兔",false)!;
                var settings=new CompanionCaptureSettings(2,null,null,null,Target:creature.Name);
                {
                    var detected=new List<int>();
                    foreach(int fontSize in new[]{24,28,32,36,38,42,46,50})
                    {
                        var captureVisual=new DrawingVisual();
                        using(var dc=captureVisual.RenderOpen())
                        {
                            dc.DrawRectangle(Brushes.White,null,new Rect(0,0,860,700));
                            int y=12;
                            foreach(string line in new[]{"本次宠物捕捉成功","兔仔","普通品质","生命资质 480","攻击资质 510","防御资质 430","潜力 3","根骨 2","灵力 2","放生"})
                            {
                                if(line=="放生" && fontSize!=36)
                                    dc.DrawRoundedRectangle(Brushes.LightYellow,new Pen(Brushes.Goldenrod,2),new Rect(450,593,245,95),8,8);
                                dc.DrawText(new FormattedText(line=="放生" && fontSize>=50?"放生本次捕获":line,CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,
                                    new Typeface("Microsoft YaHei UI"),line=="放生"?fontSize==50?30:fontSize:38,Brushes.Black,1.0),new Point(line=="放生"?fontSize==50?478:560-fontSize:320,y));
                                y+=67;
                            }
                        }
                        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(860,700,96,96,PixelFormats.Pbgra32);
                        bitmap.Render(captureVisual);
                        var pixels=new byte[860*700*4];bitmap.CopyPixels(pixels,3440,0);
                        var frame=await captureReader.Classify(pixels,860,700,creature,settings with {Health=500},
                            clientWidth:1000,clientHeight:800,autoRelease:true);
                        if(frame.Release?.Cue!=ReleaseCue.Offer)continue;
                        Require(frame is {Assessment:"未达标",Release.Point.Y:>.80,Release.Point.X:>.56 and <.74} &&
                            frame.Observed is {HealthAptitude:480,Spirit:2,IsBaby:false},"ocr_new_capture_release_position_"+fontSize);
                        detected.Add(fontSize);
                    }
                    Require(detected.Any(n=>n!=50),"ocr_new_capture_release_offer_"+string.Join("_",detected));
                }
                foreach (bool payment in new[]{false,true})
                {
                    var mapVisual=new DrawingVisual();
                    using (var dc=mapVisual.RenderOpen())
                    {
                        dc.DrawRectangle(Brushes.White,null,new Rect(0,0,720,360));
                        void DrawLabel(string value,int y)=>dc.DrawText(new FormattedText(value,
                            CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,
                            new Typeface("Microsoft YaHei UI"),38,Brushes.Black,1.0),new Point(200,y));
                        DrawLabel("神兽森林",80);
                        if (payment) DrawLabel("确认购买",215);
                    }
                    var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(720,360,96,96,PixelFormats.Pbgra32);
                    bitmap.Render(mapVisual);
                    var pixels=new byte[720*360*4];
                    bitmap.CopyPixels(pixels,2880,0);
                    var forest=CaptureSpecies.Find("吱吱鼠",false)!;
                    var observed=await captureReader.Classify(pixels,720,360,forest,settings with {Target=forest.Name},
                        entry:"神兽森林",clientWidth:800,clientHeight:480);
                    Require(payment ? observed.UnsafeScreen && observed.Entry==null :
                        observed.Entry is { X:>.34 and <.44,Y:>.2 and <.4,ClientWidth:800,ClientHeight:480 },
                        payment ? "windows_ocr_entry_no_payment" : "windows_ocr_entry_location");
                }
                foreach (bool left in new[]{false,true})
                {
                    var sampleScene=new DrawingVisual();
                    using (var dc=sampleScene.RenderOpen())
                    {
                        dc.DrawRectangle(Brushes.White,null,new Rect(0,0,850,250));
                        foreach (var pair in new[]{("小明",left?600:80),("咕咕兔",left?80:600)})
                            dc.DrawText(new FormattedText(pair.Item1,CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,
                                new Typeface("Microsoft YaHei UI"),38,Brushes.Black,1.0),new Point(pair.Item2,95));
                    }
                    var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(850,250,96,96,PixelFormats.Pbgra32);
                    bitmap.Render(sampleScene);
                    var pixels=new byte[850*250*4];
                    bitmap.CopyPixels(pixels,3400,0);
                    var observed=await captureReader.Classify(pixels,850,250,creature,settings,player:"小明");
                    Require(observed.Cue==CaptureCue.Target && observed.Distance is { } offset &&
                        (left ? offset.X < -0.5 : offset.X>0.5) && Math.Abs(offset.Y)<.05,
                        "windows_ocr_nameplate_direction_"+(left?"left":"right"));
                }
                {
                    var routeVisual=new DrawingVisual();
                    using (var dc=routeVisual.RenderOpen())
                    {
                        dc.DrawRectangle(Brushes.White,null,new Rect(0,0,800,300));
                        dc.DrawText(new FormattedText("小明",CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,
                            new Typeface("Microsoft YaHei UI"),38,Brushes.Black,1.0),new Point(80,120));
                        dc.DrawRectangle(Brushes.OrangeRed,null,new Rect(500,120,48,48));
                        dc.DrawEllipse(Brushes.Navy,null,new Point(524,144),16,16);
                    }
                    var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(800,300,96,96,PixelFormats.Pbgra32);
                    bitmap.Render(routeVisual);
                    var patch=new byte[48*48*4];
                    bitmap.CopyPixels(new Int32Rect(500,120,48,48),patch,48*4,0);
                    var pixels=new byte[800*300*4];
                    bitmap.CopyPixels(pixels,3200,0);
                    var mountTarget=CaptureSpecies.Find("青鬃狮王",true)!;
                    var markRoute=new CaptureRoute(mountTarget,[new(RouteTask.Door,new RouteMark(patch,48,48),"门")],false);
                    var frame=await captureReader.Classify(pixels,800,300,mountTarget,settings,player:"小明",route:markRoute);
                    Require(frame.ClearScene && frame.MarkDistance is { X:>.45 and <.55, Y:>-.06 and <.06 },"route_ocr_player_and_native_png_mark");
                }
                {
                    var resultPanel=new DrawingVisual();
                    using(var dc=resultPanel.RenderOpen())
                    {
                        dc.DrawRectangle(Brushes.White,null,new Rect(0,0,620,310));
                        void Put(string text,double x,double y)=>dc.DrawText(new FormattedText(text,CultureInfo.GetCultureInfo("zh-CN"),
                            FlowDirection.LeftToRight,new Typeface("Microsoft YaHei UI"),34,Brushes.Black,1.0),new Point(x,y));
                        Put("宠物捕捉成功",30,12); Put("咕咕兔",30,70);
                        Put("生命资质",30,135);Put("520",212,135);
                        Put("攻击资质",30,209);Put("530",212,209);
                    }
                    var rendered=new System.Windows.Media.Imaging.RenderTargetBitmap(620,310,96,96,PixelFormats.Pbgra32);
                    rendered.Render(resultPanel);
                    var pixels=new byte[620*310*4];
                    rendered.CopyPixels(pixels,2480,0);
                    var outcome=await captureReader.Classify(pixels,620,310,creature,new(3,500,510,null,Target:creature.Name));
                    Require(outcome is {Assessment:"达标",Observed.HealthAptitude:520,Observed.AttackAptitude:530},
                        "windows_ocr_separate_stat_columns_"+outcome.Cue+"_"+outcome.Assessment);
                }
                foreach(var (line,expected) in new[]{
                    ("恭喜你！宠物捕捉成功",CaptureCue.Success),
                    ("没有捕捉到该宠物",CaptureCue.Miss),
                    ("你没有捕捉宠物的葫芦",CaptureCue.Blocked),
                    ("咕咕兔",CaptureCue.Target)})
                {
                    var visual=new DrawingVisual();
                    using(var dc=visual.RenderOpen())
                    {
                        dc.DrawRectangle(Brushes.White,null,new Rect(0,0,600,100));
                        dc.DrawText(new FormattedText(line,CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,
                            new Typeface("Microsoft YaHei UI"),34,Brushes.Black,1.0),new Point(30,25));
                    }
                    var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(600,100,96,96,PixelFormats.Pbgra32);
                    bitmap.Render(visual);
                    var pixels=new byte[600*100*4];
                    bitmap.CopyPixels(pixels,2400,0);
                    var observed=await captureReader.Classify(pixels,600,100,creature,settings);
                    Require(observed.Cue==expected,"windows_ocr_fixture_"+expected+"_read_"+observed.Cue);
                }
                {
                    var samplePet=new GameCompanion(2000301,"小白","兔仔",1,510,530,490,4,5,3,true,"a");
                    var bottle=new GameInventoryItem(156100001,"木灵葫芦","其他道具",5,"",null,new Dictionary<string,double>());
                    var earlier=new GameInventoryReadback(new("p","a","s","1"),DateTimeOffset.UtcNow,
                        new(20,1,[bottle]),null,Pets:new(4,1,[samplePet],"save"));
                    var criteria=new CompanionCaptureSettings(4,500,null,null,Target:"咕咕兔");
                    var baseline=new CaptureBaseline(CaptureReport.Snapshot(earlier,false),criteria);
                    var missRow=new GameCompanion(2000300,"小灰","兔仔",1,410,510,430,3,2,2,false,"new");
                    var newBag=earlier with {ObservedAt=earlier.ObservedAt.AddMinutes(1),
                        Pets=new(4,2,[samplePet,missRow],"save",new Dictionary<string,CompanionActions>{{"new",new(0,Release:Guid.NewGuid().ToString("N"))}})};
                    var missPlan=CaptureRelease.Prepare(earlier,newBag,criteria,false,1)!;
                    WithAutoDialog(()=>RunForegroundCapture(creature,criteria,_=>{},baseline),"停止并关闭",dialog=>{
                        var opt=Descendants<CheckBox>(dialog).Single(b=>b.Content?.ToString()?.StartsWith("未达标自动放生")==true);
                        Require(opt.IsChecked==false && opt.IsEnabled,"capture_auto_release_default_off");
                        opt.IsChecked=true;dialog.UpdateLayout();
                        var phrase=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="自动放生确认");
                        Require(phrase.IsVisible && Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("生命 ≥ 500")),"capture_auto_release_targets_visible");
                        CaptureVisual(dialog,Path.Combine(captureDirectory!,"auto-release.png"));
                        phrase.Text="自动放生";opt.IsChecked=false;
                        Require(phrase.Text=="","capture_auto_release_uncheck_clears");
                    });
                    var selectedMisses=new List<CaptureMiss>();
                    WithAutoDialog(()=>CaptureReleaseDialog(missPlan,selectedMisses,"1",false).ShowDialog(),"取消",dialog=>{
                        var approve=Descendants<Button>(dialog).Single(c=>Equals(c.Content,"逐只放生并核对"));
                        var pickMiss=Descendants<CheckBox>(dialog).Single();
                        var phrase=Descendants<TextBox>(dialog).Single();
                        Require(pickMiss.IsChecked==false && !approve.IsEnabled && selectedMisses.Count==0,"capture_release_empty_default");
                        pickMiss.IsChecked=true;
                        phrase.Text="放生2只";
                        Require(!approve.IsEnabled && selectedMisses.Single().Row==missRow,"capture_release_count_must_match");
                        phrase.Text="放生1只";
                        Require(approve.IsEnabled && Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("生命 410 < 500")),"capture_release_explicit_reason");
                        CaptureVisual(dialog,Path.Combine(captureDirectory!,"capture-release-review.png"));
                        pickMiss.IsChecked=false;
                        Require(!approve.IsEnabled && phrase.Text=="" && selectedMisses.Count==0,"capture_release_edit_invalidates_consent");
                    });
                    var tracked=new CaptureBaseline(baseline.View,criteria);
                    tracked.Record(1,0,1,attempts:[new(1,"失败",null,true)]);
                    tracked.Record(1,1,0,attempts:[new(1,"未达标",missRow with {SpeciesName="咕咕兔",ComparisonTag=null},true)]);
                    Require(tracked.Matches(newBag,false),"capture_attempt_batch_reconciled");
                    Require(!tracked.CanReleaseAllMisses(missPlan),"capture_no_implicit_release");
                    tracked.ReleaseOnReview=true;
                    Require(tracked.CanReleaseAllMisses(missPlan) && !tracked.CanAutoRelease,"capture_auto_review_same_batch");
                    var freed=new CaptureBaseline(baseline.View,criteria);
                    freed.Record(1,1,0,attempts:[new(1,"已放生",missRow,true)]);
                    Require(freed.Remaining==3 && freed.Retained==0 && freed.Matches(earlier,false) && !freed.Matches(newBag,false),
                        "released_companion_not_reserved_or_released_twice");
                    var afterMiss=earlier with {ObservedAt=newBag.ObservedAt.AddSeconds(1),
                        Items=new(20,1,[bottle with {Quantity=3}])};
                    var resumed=tracked.AfterRelease(newBag,afterMiss,missPlan.Candidates,false)!;
                    Require(resumed is {Left:2,Sent:0,PriorAttempts:2,Remaining:3} && resumed.Stock(bottle.ItemId)==3 &&
                        resumed.View.Pets?.Actions==null && resumed.Attempts.Count==0,"capture_resume_new_snapshot_and_budget");
                    Require(tracked.AfterRelease(newBag,null,missPlan.Candidates,false)==null &&
                        tracked.AfterRelease(newBag,earlier,missPlan.Candidates,false)==null &&
                        tracked.AfterRelease(newBag,afterMiss,[],false)==null &&
                        tracked.AfterRelease(newBag,afterMiss with {Pets=new(4,1,[missRow],"save")},missPlan.Candidates,false)==null &&
                        tracked.AfterRelease(newBag,afterMiss with {Save=earlier.Save with {SaveId="2"}},missPlan.Candidates,false)==null,
                        "capture_resume_reject_partial_stale_changed_or_other_save");
                    WithAutoDialog(()=>RunForegroundCapture(creature,criteria,_=>{},resumed),"停止并关闭",dialog=>{
                        Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("已尝试 2/4")) &&
                            Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("本批最多 2 次")),"capture_resume_remaining_visible");
                        CaptureVisual(dialog,Path.Combine(captureDirectory!,"capture-resume.png"));
                    });
                    var again=newBag with {ObservedAt=afterMiss.ObservedAt.AddMinutes(1)};
                    resumed.Record(1,1,0,attempts:[tracked.Attempts[1]]);
                    var last=resumed.AfterRelease(again,afterMiss with {ObservedAt=again.ObservedAt.AddSeconds(1)},missPlan.Candidates,false)!;
                    Require(resumed.Attempts.Single().Number==3 && last.Left==1 && last.TotalSent==3,"capture_resume_second_cycle");
                    last.Record(1,1,0,attempts:[tracked.Attempts[1]]);
                    var finalBag=again with {ObservedAt=again.ObservedAt.AddSeconds(2)};
                    Require(last.Left==0 && last.Attempts.Single().Number==4 &&
                        last.AfterRelease(finalBag,afterMiss with {ObservedAt=again.ObservedAt.AddSeconds(3)},missPlan.Candidates,false)==null,
                        "capture_resume_no_budget_reset");
                    WithAutoDialog(()=>CaptureResults(CaptureReport.Compare(earlier,newBag,criteria,false),tracked,
                        "咕咕兔 · 新增候选 1 · 未达标 1",matched:true).ShowDialog(),"关闭",dialog=>{
                        var log=Descendants<TextBox>(dialog).Single(t=>t.Text.Contains("第 1 次"));
                        Require(log.IsReadOnly && log.Text.Contains("第 2 次") && log.Text.Contains("生命 410") &&
                            log.Text.Contains("失败"),"capture_attempts_visible_readonly");
                        CaptureVisual(dialog,Path.Combine(captureDirectory!,"capture-attempts.png"));
                    });
                    var successful=new CaptureBaseline(baseline.View,criteria);
                    successful.Record(1,1,0,attempts:[new(1,"达标",samplePet with {SpeciesName="咕咕兔"},true)]);
                    Require(successful.GoalReached && successful.Left==3 && successful.StartCaption.Contains("已停止")
                        && !tracked.GoalReached && !resumed.GoalReached,"capture_goal_stays_stopped_across_dialogs");
                    var pendingGoal=new CaptureBaseline(baseline.View,criteria);
                    pendingGoal.Record(1,1,0,attempts:[new(1,"达标",samplePet,false)]);
                    Require(!pendingGoal.GoalReached && !new CaptureBaseline(baseline.View,criteria).GoalReached,
                        "capture_unconfirmed_and_new_batch_not_marked_success");
                    baseline.Record(3,1,1);
                    Require(!baseline.Matches(newBag,false),"capture_manual_never_reconciled");
                    Require(baseline.Remaining==1,"capture_unconfirmed_attempt_reserves_slot");
                    var later=earlier with {ObservedAt=earlier.ObservedAt.AddMinutes(1),
                        Items=new(20,1,[bottle with {Quantity=2}]),
                        Pets=new(4,2,[samplePet with {HealthAptitude=540},samplePet with {Name="小雪",ComparisonTag="b"}],"save")};
                    var audit=CaptureReport.Compare(earlier,later,criteria,false);
                    var reviewPane=BuildCompanionBagBrowser(later.Pets!,"宠物",new(),audit);
                    var reviewDialog=new AppDialog(this,"捕捉后宠物背包",1180);
                    ((FrameworkElement)reviewPane).Height=320;
                    reviewDialog.Body.Children.Add(reviewPane);
                    reviewDialog.AddAction("关闭",DialogChoice.Cancel);
                    WithAutoDialog(()=>reviewDialog.ShowDialog(),"关闭",window=>
                    {
                        var rows=Descendants<DataGrid>(window).Single();
                        var delta=Descendants<ComboBox>(window).Single(c=>AutomationProperties.GetName(c)=="捕捉变化");
                        var icons=Descendants<CheckBox>(window).Single(c=>Equals(c.Content,"显示图片"));
                        Require(rows.Items.Cast<CompanionBagRow>().Select(row=>row.Change).SequenceEqual(["原有变化","新增达标"]) &&
                            rows.Items.Cast<CompanionBagRow>().All(row=>row.Portrait==null),"capture_bag_slots_link_to_baseline");
                        icons.IsChecked=true;icons.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));window.UpdateLayout();
                        Require(Descendants<System.Windows.Controls.Image>(rows).Any(i=>i.IsVisible &&
                            i.Source is System.Windows.Media.Imaging.BitmapSource {PixelWidth:40}),"pet_portrait_by_species");
                        CaptureVisual(window,Path.Combine(captureDirectory!,"capture-bag-links.png"));
                        delta.SelectedIndex=2;
                        Require(rows.Items.Cast<CompanionBagRow>().Single() is {Slot:2,Companion.Name:"小雪"},"capture_bag_filter_retains_readback_slot");
                        delta.SelectedIndex=3;
                        Require(rows.Items.Cast<CompanionBagRow>().Single().Slot==1,"capture_bag_excludes_new_when_filtering_changes");
                    });
                    WithAutoDialog(()=>CaptureResults(audit,baseline,"咕咕兔 · 新增候选 1 · 达标 1 · 原有变化 1").ShowDialog(),"关闭",dialog=>
                    {
                        var content=string.Join(" ",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                        Require(content.Contains("木灵葫芦") && content.Contains("未确认 1") && content.Contains("原有个体变化") &&
                            content.Contains("小雪") && content.Contains("根骨 5"),"capture_report_shows_individual_and_tool_delta");
                        CaptureVisual(dialog,Path.Combine(captureDirectory!,"capture-reconciliation.png"));
                    });
                    WithAutoDialog(()=>RunForegroundCapture(creature,criteria,_=>{},baseline),"停止并关闭",dialog=>
                    {
                        Require(!Descendants<CheckBox>(dialog).Single(b=>b.Content?.ToString()?.StartsWith("保留未达标")==true).IsEnabled,
                            "capture_last_slot_disables_resume");
                    });
                }
                WithAutoDialog(()=>RunForegroundCapture(creature,settings,_=>{}),"停止并关闭",dialog=>
                {
                    Require(Descendants<CheckBox>(dialog).Count(c=>c.IsChecked==true)==1 &&
                        !Descendants<Button>(dialog).Single(b=>Equals(b.Content,"准备捕捉")).IsEnabled,
                        "capture_preview_recognition_default_no_key_registration");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"capture-recognition.png"));
                    var move=Descendants<CheckBox>(dialog).Single(c=>c.Content?.ToString()?.StartsWith("自动靠近")==true);
                    var hop=Descendants<CheckBox>(dialog).Single(c=>c.Content?.ToString()?.StartsWith("同层目标")==true);
                    var down=Descendants<CheckBox>(dialog).Single(c=>c.Content?.ToString()?.Contains("S+K")==true);
                    Require(!down.IsEnabled && !down.IsVisible && down.IsChecked==false,"pet_descent_opt_in");
                    Require(!hop.IsEnabled && hop.IsChecked==false && !hop.IsVisible,"capture_hop_opt_in");
                    Require(move.IsChecked==false,"capture_movement_requires_opt_in");
                    move.IsChecked=true;
                    dialog.UpdateLayout();
                    var player=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="画面中的角色名");
                    player.Text="小明";
                    Require(player.IsVisible,"capture_approach_player_input");
                    Require(hop.IsEnabled && hop.IsVisible && hop.IsChecked==false,"capture_hop_requires_movement");
                    Require(down.IsEnabled && down.IsVisible && down.IsChecked==false,"pet_descent_requires_movement");
                    var align=Descendants<CheckBox>(dialog).Single(c=>c.Content?.ToString()?.Contains("斜下方")==true);
                    Require(!align.IsEnabled && !align.IsVisible,"pet_alignment_requires_descent");
                    down.IsChecked=true;dialog.UpdateLayout();
                    Require(align.IsEnabled && align.IsVisible && align.IsChecked==false,"pet_alignment_opt_in");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"pet-alignment.png"));
                    down.IsChecked=false;dialog.UpdateLayout();
                    hop.IsChecked=true;
                    dialog.UpdateLayout();
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"capture-approach.png"));
                    var entrance=Descendants<ComboBox>(dialog).Single(c=>AutomationProperties.GetName(c)=="捕捉场景入口");
                    var search=Descendants<CheckBox>(dialog).Single(c=>c.Content?.ToString()?.StartsWith("未见目标时")==true);
                    Require(entrance.SelectedIndex==0 && entrance.Items.Count==3 && search.IsEnabled &&
                        search.IsChecked==false,"capture_navigation_explicit_opt_in");
                    entrance.SelectedIndex=1;
                    search.IsChecked=true;
                    dialog.UpdateLayout();
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"capture-navigation.png"));
                });
                var bear=CaptureSpecies.Find("熊山君",true)!;
                var routeArchive=new CaptureRouteStore(captureDirectory!,bear);
                var routePixels=new byte[32*32*4];
                new Random(44).NextBytes(routePixels);
                for(int p=3;p<routePixels.Length;p+=4)routePixels[p]=255;
                routeArchive.Save([new(RouteTask.Strike,new(routePixels,32,32),"sample"),new(RouteTask.Door,new(routePixels,32,32),"sample")]);
                var lure=new GameInventoryItem(bear.ToolId,bear.Tool,"消耗品",1,"",null,new Dictionary<string,double>());
                var lureView=new GameInventoryReadback(new("p","a","s","1"),DateTimeOffset.Now,
                    new(20,2,[lure,lure with { ItemId=138100002,Quantity=3 }]),null,Mounts:new(6,0,[]));
                var bearRule=settings with {Target=bear.Name,Attempts=3};
                var lureBaseline=new CaptureBaseline(CaptureReport.Snapshot(lureView,true),bearRule);
                lureBaseline.Record(1,0,1,bear.ToolId);
                Require(lureBaseline.Stock(bear.ToolId)==0 && lureBaseline.Stock(138100002)==3 && lureBaseline.Remaining==6,
                    "mount_lure_failed_attempt_reserves_item_only");
                lureBaseline.Refresh(lureView with {Items=null},6);
                Require(lureBaseline.Stock(bear.ToolId)==0,"mount_missing_stock_does_not_reset");
                WithAutoDialog(()=>RunForegroundCapture(bear,bearRule,_=>{},lureBaseline),"停止并关闭",dialog=>{
                    var mode=Descendants<ComboBox>(dialog).Single(c=>c.Items.Contains("W · 普通捕捉"));
                    mode.SelectedIndex=1;
                    Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("没有可用的蜂王浆")),"mount_no_stock_notice");
                    mode.SelectedIndex=0;
                    Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("已尝试 1/3")) &&
                        Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("本批最多 2 次")),"mount_ordinary_independent_limit");
                });
                lureBaseline.Refresh(lureView,6);
                WithAutoDialog(()=>RunForegroundCapture(bear,bearRule,_=>{},lureBaseline),"停止并关闭",dialog=>
                {
                    var options=Descendants<CheckBox>(dialog).ToArray();
                    var extras=options.Where(c=>c.Content?.ToString()?.Contains("（K，")==true || c.Content?.ToString()?.Contains("（J，")==true).ToArray();
                    Require(!options.Any(c=>c.Content?.ToString()?.Contains("S+K")==true),"mount_no_descent_key_collision");
                    Require(extras.Length==2 && extras.All(c=>!c.IsEnabled && c.IsChecked==false),"mount_extras_opt_in");
                    options.Single(c=>c.Content?.ToString()?.StartsWith("自动靠近")==true).IsChecked=true;
                    dialog.UpdateLayout();
                    Require(extras.All(c=>c.IsVisible && c.IsEnabled && c.IsChecked==false),"mount_extras_require_movement");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"capture-mount-controls.png"));
                    var mode=Descendants<ComboBox>(dialog).Single(c=>c.Items.Contains("W · 普通捕捉"));
                    bool Says(string label)=>Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains(label));
                    Require(mode.SelectedIndex==0 && Says("普通捕捉才按 W"),"capture_ordinary_prompt_default");
                    mode.SelectedIndex=1;
                    Require(Says("道具捕捉才按 S，消耗蜂王浆"),"capture_item_prompt_switch");
                    Require(Says("按记录可用蜂王浆 1 个，本批最多 1 次") &&
                        !options.Single(c=>c.Content?.ToString()?.StartsWith("保留未达标")==true).IsEnabled,"mount_lure_caps_retry");
                    mode.SelectedIndex=0;
                    var routeBox=options.Single(c=>c.Content?.ToString()?.StartsWith("密道图样路线")==true);
                    Require(routeBox.IsChecked==false && routeBox.IsEnabled,"route_requires_explicit_opt_in");
                    routeBox.IsChecked=true;
                    dialog.UpdateLayout();
                    Require(Descendants<Button>(dialog).Single(b=>Equals(b.Content,"加门图")).IsVisible &&
                        !Descendants<Button>(dialog).Any(b=>Equals(b.Content,"加冰封图")),"bear_route_has_door_without_ice");
                    Require(Says("已恢复") && Says("2. 进门 W"),"route_auto_restore");
                    Require(Descendants<Button>(dialog).Single(b=>Equals(b.Content,"加门内路标")).IsVisible &&
                        Says("确认隐藏关名"),"route_interior_available");
                    Require(Descendants<Button>(dialog).Any(b=>Equals(b.Content,"加路标") && b.IsVisible) &&
                        Says("靠近后直接找下一图"),"route_landmarks_available_without_attack");
                    void RouteClick(string label,int i=0)
                    {
                        Descendants<Button>(dialog).Where(b=>Equals(b.Content,label)).ElementAt(i).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        dialog.UpdateLayout();
                    }
                    RouteClick("上移",1);
                    RouteClick("保存路线");
                    Require(Says("请依次添加") && routeArchive.Load()[0].Task==RouteTask.Strike,"route_reorder_invalid_keeps_saved");
                    RouteClick("恢复路线");
                    RouteClick("移除");
                    RouteClick("保存路线");
                    Require(routeArchive.Load().Single().Task==RouteTask.Door,"route_remove_save");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"route.png"));
                    RouteClick("删除已存路线");
                    Require(routeArchive.Load().Length==0 && Says("1. 进门 W"),"route_delete_retains_session");
                });
            }
            WithAutoDialog(() => Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"城西购买次数"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "取消", dialog =>
            {
                Require(!Descendants<Button>(dialog).Single(b=>Equals(b.Content,"支付 400 点券购买 1 次")).IsEnabled,
                    "west_reward_offline_never_charges");
            });
            WithAutoDialog(() => WestDialog(new WestReward(400,0,1,860,80,true,5,false,true,Guid.NewGuid().ToString("N")),
                "离线样例 · 存档 2",null).ShowDialog(),"取消",dialog=>
            {
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("剩余 460 点券")) &&
                    Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault &&
                    !Descendants<Button>(dialog).Single(b=>Equals(b.Content,"支付 400 点券购买 1 次")).IsEnabled,
                    "west_reward_confirmation_preview_no_default_purchase");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"west-reward-preview.png"));
            });
            var taskPreview=new QuestOverview([
                new(20001,"战二头虫","daily",true,true,"打败二头虫获得冰晶。","战胜二头虫",false,40001),
                new(20019,"战天蝉若虫","daily",true,false,"完成指定挑战。","战天蝉若虫",false,40019,3,2),
                new(20021,"战四翅巨蝉","daily",true,false,"完成指定挑战。","战四翅巨蝉",false,40021,3,null),
                new(20002,"战四头虫","daily",false,false,"前往悲鸣冰川。","战胜四头虫",false,40002),
                new(100039,"究天古剑","side",true,false,"合成法宝。","合成法宝究天古剑",true,70039)
            ],new(1,4));
            WithAutoDialog(()=>ShowQuestBoard("daily",taskPreview,null,new(){[20019]=new(DateTimeOffset.UtcNow,[new(987654321,"示例物品",2)])}),"关闭",dialog=>
            {
                string Lines()=>string.Join(" ",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(Lines().Contains("预计剩余 3/4") && Lines().Contains("奖励编号 40001"),"quest_remaining_and_reward_reference");
                var searchReceipt=Descendants<TextBox>(dialog).Single();
                searchReceipt.Text="沙底层";dialog.UpdateLayout();
                Require(Lines().Contains("任务地点  沙底层 #2094") && Lines().Contains("战天蝉若虫") &&
                    !Lines().Contains("战二头虫"),"quest_search_location_in_current_board");
                searchReceipt.Text="沙晶";dialog.UpdateLayout();
                Require(Lines().Contains("沙晶 × 6") && Lines().Contains("配置奖励") && Lines().Contains("上次交付物品") &&
                    !Lines().Contains("战二头虫"),"quest_search_config_rewards_separate_from_receipt");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quest-reward-preview.png"));
                searchReceipt.Text="示例物品";dialog.UpdateLayout();
                Require(Lines().Contains("上次交付物品") && Lines().Contains("示例物品 × 2") && !Lines().Contains("战二头虫"),"quest_search_previous_handover");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quest-receipt.png"));
                searchReceipt.Text="";dialog.UpdateLayout();
                var questMenus=Descendants<Border>(dialog).Where(b=>b.ContextMenu!=null).Select(b=>b.ContextMenu!).ToArray();
                var readyMenu=questMenus.Single(m=>m.Items[0] is MenuItem title && title.Header.ToString()!.Contains("#20001"));
                Require(readyMenu.Items.Cast<MenuItem>().Any(m=>Equals(m.Header,"交付") && !m.IsEnabled) &&
                    questMenus.Length==4 && questMenus.All(m=>m.Items.Cast<MenuItem>().All(op=>!op.IsEnabled)),
                    "quest_context_matches_card_and_offline_guard");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quest-overview.png"));
                var filter=Descendants<ComboBox>(dialog).Single();
                filter.SelectedIndex=4;dialog.UpdateLayout();
                Require(Lines().Contains("进度 2/3 · 还需 1") && !Lines().Contains("战四翅巨蝉"),"quest_filter_partial_progress");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quest-progress.png"));
                filter.SelectedIndex=5;dialog.UpdateLayout();
                Require(Lines().Contains("进度未读取") && !Descendants<Button>(dialog).Any(b=>Equals(b.Content,"启动功能")),
                    "quest_unconfirmed_progress_disables_battle");
                filter.SelectedIndex=1;
                dialog.UpdateLayout();
                Require(!Lines().Contains("战四头虫") && Lines().Contains("战二头虫"),"quest_filter_ready_to_hand_over");
                Descendants<TextBox>(dialog).Single().Text="40002";dialog.UpdateLayout();
                Require(Lines().Contains("没有符合条件"),"quest_search_combines_reward_and_state");
            });
            WithAutoDialog(()=>ShowQuestBoard("side",taskPreview,null),"关闭",dialog=>
                Require(!Descendants<Button>(dialog).Any(b=>Equals(b.Content,"启动功能")) &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("需在游戏内完成")),"quest_manual_goal_not_a_battle"));
            var sampleSlot=new GameSaveDescriptor(new("fixture","fixture","fixture","101"),2,"悟空样例",72);
            var priorSession=AccountState;
            var slotRoles=new List<int>();
            WithAutoDialog(()=>NewSlotDialog("离线样例",2,slotRoles).ShowDialog(),"取消",dialog=>{
                var firstRole=Descendants<ComboBox>(dialog).Single(b=>AutomationProperties.GetName(b)=="1P 角色");
                var secondRole=Descendants<ComboBox>(dialog).Single(b=>AutomationProperties.GetName(b)=="2P 角色");
                var dualSlot=Descendants<CheckBox>(dialog).Single();
                var createSlot=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认创建"));
                Require(!createSlot.IsEnabled && !secondRole.IsEnabled && firstRole.Items.Count==7,"slot_role_no_default");
                firstRole.SelectedIndex=5;
                Require(createSlot.IsEnabled && slotRoles.SequenceEqual([20001]),"slot_single_role");
                dualSlot.IsChecked=true;
                Require(!createSlot.IsEnabled && slotRoles.Count==0,"slot_second_required");
                secondRole.SelectedIndex=6;
                Require(createSlot.IsEnabled && slotRoles.SequenceEqual([20001,20002]),"slot_preserves_role_order");
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"slot-create.png"));
                dualSlot.IsChecked=false;
                Require(slotRoles.SequenceEqual([20001]),"slot_disable_second");
            });
            var eraseInput=new TextBox();
            WithAutoDialog(()=>DeleteSlotDialog("离线样例",sampleSlot,eraseInput).ShowDialog(),"取消",dialog=>{
                var deleteSlot=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"删除整个存档"));
                Require(!deleteSlot.IsEnabled && Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault,
                    "slot_delete_cancel_default");
                eraseInput.Text="删除";
                Require(!deleteSlot.IsEnabled,"slot_reject_partial_phrase");
                eraseInput.Text="确认删除";
                Require(deleteSlot.IsEnabled && Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("悟空样例")),"slot_delete_exact_phrase");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"slot-delete.png"));
            });
            var slotPanel=AccountState with {Phase=AccountSessionPhase.SignedIn,Account=new("fixture","fixture","离线账号"),
                SavesStatus=AccountSaveListStatus.Loaded,Saves=[sampleSlot]};
            PageHost.Children.Clear();
            RenderAccount(slotPanel,"存档状态样例",[new(3,false),new(1,true)]);
            UpdateLayout();
            var labelsForSlots=Descendants<TextBlock>(PageHost).Select(t=>t.Text).ToList();
            Require(labelsForSlots.Where(t=>t.StartsWith("槽位 ")).SequenceEqual(["槽位 1","槽位 2","槽位 3"]) &&
                labelsForSlots.Contains("此位置无存档数据") && labelsForSlots.Contains("此存档暂不可进入") &&
                Descendants<Button>(PageHost).Count(b=>Equals(b.Content,"进入此存档"))==1,
                "slot_summary_preserves_server_order_and_only_one_entry");
            RenderPage();UpdateLayout();
            WithAutoDialog(()=>ConfirmSaveEntry(sampleSlot).ShowDialog(),"取消",dialog=>{
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("槽位 2")) &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("悟空样例") && t.Text.Contains("101")) &&
                    Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault,"save_confirmation_names_and_cancel");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"save-confirmation.png"));
            });
            Require(priorSession==AccountState,"save_confirmation_cancel_no_change");
            var directRow=new WantedRow(10031,"挑战化蛇","守卫须弥",true,"open");
            WithAutoDialog(()=>ConfirmWantedAction(this,directRow,new("normal",5,1,[directRow]),"101").ShowDialog(),"取消",dialog=>{
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("接取、完成并交付")) &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("挑战化蛇") && t.Text.Contains("#10031")) &&
                    Descendants<Button>(dialog).Single(b=>Equals(b.Content,"取消")).IsDefault,"direct_wanted_review_and_cancel");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"wanted-direct.png"));
            });
            WithAutoDialog(()=>ShowWantedBoard([
                new("normal",6,2,[new(10031,"挑战化蛇","守卫须弥",true,"accepted"),new(10032,"捉拿大盗","捉拿大盗",true,"ready")]),
                new("shenyu",5,5,[new(11001,"深海逃脱","深海逃脱",true,"claimed")])]),"取消",dialog=>
            {
                var checkboxes=Descendants<CheckBox>(dialog).ToArray();
                var a=checkboxes.Single(c=>Equals(c.Content,"普通悬赏"));
                var b=checkboxes.Single(c=>Equals(c.Content,"神域悬赏"));
                var combo=Descendants<ComboBox>(dialog).Single();
                var join=Descendants<Button>(dialog).Single(c=>Equals(c.Content,"加入执行方案"));
                string Content()=>string.Join(" ",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                Require(Content().Contains("剩余 4/6") && Content().Contains("剩余 0/5") &&
                    !Descendants<Button>(dialog).Single(c=>Equals(c.Content,"查询当前悬赏")).IsEnabled,"wanted_board_counts_offline");
                Require(Content().Contains("1级宝石袋 × 1") && Content().Contains("莲珠宝箱 × 1"),"wanted_config_rewards_both_groups");
                var individual=Descendants<Button>(dialog).Where(b=>Equals(b.Content,"配置此条悬赏…")).ToArray();
                Require(individual.Length==2 && individual.All(b=>!b.IsEnabled),"single_wanted_offline_and_quota_gate");
                var actions=Descendants<Border>(dialog).Where(p=>p.ContextMenu!=null)
                    .SelectMany(p=>p.ContextMenu!.Items.OfType<MenuItem>()).ToArray();
                Require(new[]{"完成此任务","交付此任务","已经完成"}.All(c=>actions.Any(m=>Equals(m.Header,c) && !m.IsEnabled)),
                    "wanted_right_click_status_and_offline_guard");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"wanted-board.png"));
                var wantedSearch=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="搜索悬赏和奖励");
                wantedSearch.Text="碧落海南岸";dialog.UpdateLayout();
                Require(Content().Contains("任务地点  碧落海南岸 #100001") && !Content().Contains("挑战化蛇"),
                    "wanted_search_by_map_name");
                wantedSearch.Text="莲珠宝箱";dialog.UpdateLayout();
                Require(Content().Contains("11001") && !Content().Contains("10031") && Content().Contains("将加入 2 项任务") &&
                    a.IsChecked==true && b.IsChecked==true && combo.SelectedIndex==0,"wanted_reward_search_display_only");
                wantedSearch.Text="";
                combo.SelectedIndex=1;dialog.UpdateLayout();
                Require(!Content().Contains("10032") && Content().Contains("10031") && Content().Contains("11001"),"wanted_normal_filter_preserves_shenyu");
                var wantedMenu=Descendants<Border>(dialog).Single(panel=>panel.ContextMenu?.Items[0] is MenuItem title &&
                    title.Header.ToString()!.Contains("#10031")).ContextMenu!;
                ((MenuItem)wantedMenu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));dialog.UpdateLayout();
                Require(a.IsChecked==true && b.IsChecked==false && combo.SelectedIndex==1 &&
                    !Content().Contains("11001") && Content().Contains("10031") && dialog.IsVisible,"wanted_context_filters_no_execution");
                a.IsChecked=b.IsChecked=false;
                Require(!join.IsEnabled && !combo.IsEnabled,"wanted_none_blocks_append");
            });
            var fixedWanted=new WantedRow(10031,"挑战化蛇","守卫须弥",true,"open").SelectedTask("normal")!;
            WithAutoDialog(()=>EditDailyOperation(fixedWanted,false),"取消",dialog=>
            {
                var action=Descendants<ComboBox>(dialog).Single(c=>c.Items.Contains("仅接取"));
                Require(dialog.Title.Contains("挑战化蛇") && dialog.Title.Contains("10031") && action.SelectedIndex==1,
                    "single_wanted_name_and_action");
                action.SelectedIndex=2;
                Require(fixedWanted.Daily.TaskAction=="accept","single_wanted_cancel_preserves_action");
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"wanted-single.png"));
            });
            WithAutoDialog(()=>ShowQuickDungeon(-1,new("normal",5,4,[
                new(10018,"守卫太宗","守卫太宗",true,"open"),new(10021,"守卫太宗","守卫太宗",true,"accepted"),
                new(10017,"护送公主","护送公主",true,"open"),new(10026,"守卫太宗","守卫太宗",true,"ready")])),
                "取消",dialog=>{
                    var route=Descendants<ComboBox>(dialog).Single(c=>c.Items.Contains(PalaceSouls.Title));
                    Require(route.SelectedIndex==0,"soul_palace_first_default");
                    var choices=Descendants<CheckBox>(dialog).Where(c=>c.Content?.ToString()?.StartsWith("#")==true).ToArray();
                    Require(choices.Length==2 && choices.All(c=>c.IsChecked==false),"soul_palace_available_tasks_only");
                    choices[0].IsChecked=true;
                    Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("已选 1 条")) &&
                        !Descendants<Button>(dialog).Single(b=>Equals(b.Content,"确认完成并交付")).IsEnabled,"soul_palace_guard");
                    CaptureVisual(dialog,Path.Combine(captureDirectory!,"palace-souls.png"));
                    choices[1].IsChecked=true;
                    Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("超出可用次数")),"soul_palace_quota");
                });
            foreach (var quickLabel in new[] { "刷灵魂", "一键通关", "位置 1 · 设置副本", "位置 2 · 设置副本", "位置 3 · 设置副本" })
            {
                WithAutoDialog(() => Descendants<Button>(PageHost).Single(b => Equals(b.Content, quickLabel))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)), "取消", dialog =>
                {
                    if(quickLabel=="刷灵魂")
                    {
                        Descendants<ComboBox>(dialog).Single(c=>c.Items.Contains(PalaceSouls.Title)).SelectedIndex=1;
                        dialog.UpdateLayout();
                    }
                    var selectors = Descendants<ComboBox>(dialog).Where(b => b.ItemsSource is QuickStage[]).ToArray();
                    bool disabled = !Descendants<Button>(dialog).Single(b => Equals(b.Content, "确认并运行")).IsEnabled;
                    if (quickLabel == "一键通关")
                    {
                        var order=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="主线执行顺序");
                        selectors[0].SelectedIndex=62;
                        selectors[1].SelectedIndex=64;
                        dialog.UpdateLayout();
                        Require(order.IsReadOnly && order.Text.Split(Environment.NewLine).Length==3 &&
                            order.Text.Contains("伏龙宝树") && order.Text.Contains("金蟾宝宫-BOSS #1051"),"quick_clear_preview_lists_config_links");
                        CaptureVisual(dialog,Path.Combine(captureDirectory!,"quick-clear-range.png"));
                        selectors[0].SelectedIndex = 5;
                        selectors[1].SelectedIndex = 2;
                        Require(order.Text.Length==0,"quick_invalid_range_clears_preview");
                        Require(disabled && selectors[0].Items.Count == 65 &&
                            !Descendants<Button>(dialog).Single(b => Equals(b.Content, "加入当前方案")).IsEnabled,
                            "quick_mainline_invalid_range_disables_append");
                    }
                    else
                    {
                        var fields=Descendants<TextBox>(dialog).ToList();
                        var edit=fields.Single(t=>AutomationProperties.GetName(t)=="快捷次数");
                        var timing=fields.Single(t=>AutomationProperties.GetName(t)=="快捷结算间隔");
                        var gap=fields.Single(t=>AutomationProperties.GetName(t)=="快捷轮间等待");
                        var save = Descendants<Button>(dialog).Single(b => Equals(b.Content, "仅保存"));
                        timing.Text="0";
                        bool invalid=!save.IsEnabled;
                        timing.Text="1555"; gap.Text="60001";
                        Require(invalid && !save.IsEnabled,"quick_invalid_intervals_"+quickLabel);
                        gap.Text="0";
                        if (quickLabel.StartsWith("位置"))
                        {
                            var stagePicker=selectors.Single();
                            var lookup=fields.Single(t=>AutomationProperties.GetName(t)=="查找关卡和奖励");
                            var previewLabel=Descendants<TextBlock>(dialog).Single(t=>AutomationProperties.GetName(t)=="关卡奖励预览");
                            var expanded=Descendants<CheckBox>(dialog).Single(c=>Equals(c.Content,"含扩展副本"));
                            Require(stagePicker.Items.Count==65 && expanded.IsChecked==false,"quick_mainline_default_"+quickLabel);
                            lookup.Text="寅将军";
                            Require(stagePicker.Items.Count==1 && previewLabel.Text.Contains("究天防具"),"quick_boss_filter_"+quickLabel);
                            lookup.Text="贪妄饰品制作书";
                            Require(stagePicker.SelectedItem is QuickStage {Map.MapId:65} && previewLabel.Text.Contains("贪欲魔主"),
                                "quick_prize_filter_"+quickLabel);
                            if(quickLabel.StartsWith("位置 1"))
                            {
                                dialog.UpdateLayout();
                                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quick-mainline-rewards.png"));
                            }
                            lookup.Text="不存在的副本奖励";
                            Require(!save.IsEnabled && stagePicker.SelectedItem==null && !previewLabel.Text.Contains("贪欲魔主"),
                                "quick_empty_search_no_stale_plan_"+quickLabel);
                            lookup.Clear();
                            expanded.IsChecked=true;
                            var stages=(QuickStage[])selectors.Single().ItemsSource;
                            selectors.Single().SelectedItem=stages.Single(stage=>stage.Map.ControlId==371119356 && stage.VariantId=="normal");
                            Require(fields.Any(t=>t.IsReadOnly && t.Text.Contains("暂无运行记录")) && save.IsEnabled,
                                "quick_independent_drops_and_variant_"+quickLabel);
                            if (quickLabel.StartsWith("位置 1"))
                            {
                                dialog.UpdateLayout();
                                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quick-slot.png"));
                            }
                        }
                        edit.Text = "10001";
                        bool rejected = !save.IsEnabled;
                        edit.Text = "2";
                        Require(disabled && rejected && save.IsEnabled && selectors.Single().Items.Count >= 65,
                            "quick_repetition_and_offline_guard_" + quickLabel);
                    }
                });
            }
            try
            {
                materialTrialActive = true; materialStopRequested = false;
                materialStopButton!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Require(materialStopRequested && !materialStopButton.IsEnabled,"material_stop_is_boundary_request_and_disables_repeat_click");
                var closing = new System.ComponentModel.CancelEventArgs(); OnClosing(this,closing);
                Require(closing.Cancel,"window_close_waits_for_active_material_round");
            }
            finally { materialTrialActive = false; materialStopRequested = false; RefreshMaterialIndicators(); }
            try
            {
                var at = DateTimeOffset.UtcNow;
                var sample = new MaterialRunRecord(Guid.NewGuid(),at,at,"completed","ended",true,true,null,0,
                    [new(102000015,"桃木枝",3),new(103000015,"丹霞土",2),new(104000015,"赤焰葛",1)]);
                MaterialJournal.Write(sample);
                MaterialJournal.Write(sample with { RunId = Guid.NewGuid(), Drops = null });
                MaterialJournal.Write(sample with { RunId = Guid.NewGuid(), Status = "uncertain", Confirmed = false, Drops = null });
                Go("history"); UpdateLayout();
                var history = string.Join("\n",Descendants<TextBlock>(PageHost).Select(t => t.Text));
                Require(history.Contains("桃木枝 × 3") && history.Contains("丹霞土 × 2") && history.Contains("赤焰葛 × 1"),"history_displays_material_names_and_round_quantities");
                Require(history.Contains("此记录未保存掉落明细。") && !history.Contains("本次无物品掉落。"),"legacy_history_is_unknown_not_empty");
                var legacyNamedDrop = new MaterialDrop(439000007, "未识别物品（439000007）", 2);
                var oldNameRecord = sample with { RunId = Guid.NewGuid(), Drops = [legacyNamedDrop, new(uint.MaxValue, "未识别物品", 1)] };
                MaterialJournal.Write(oldNameRecord);
                Go("history"); UpdateLayout();
                history = string.Join("\n", Descendants<TextBlock>(PageHost).Select(t => t.Text));
                Require(history.Contains("二阶罗悲净瓶 × 2") && history.Contains("未识别物品 × 1") &&
                    MaterialJournal.Read().Single(r => r.RunId == oldNameRecord.RunId).Drops![0] == legacyNamedDrop,
                    "history_recovers_official_names_without_rewriting_saved_drops");
                MaterialJournal.Write(sample with { RunId = Guid.NewGuid(), PartialDropDetails = true });
                MaterialJournal.Write(sample with { RunId = Guid.NewGuid(), Drops = [] });
                Go("history"); UpdateLayout();
                var partialCard = Descendants<TextBlock>(PageHost).Single(t => t.Text == "另有掉落明细未读取。");
                Require(partialCard.Parent is StackPanel contents && Descendants<TextBlock>(contents).Any(t => t.Text == "桃木枝 × 3"),"partial_history_keeps_known_quantities_and_warns");
                Require(Descendants<TextBlock>(PageHost).Any(t => t.Text == "本次无物品掉落。"),"complete_empty_history_has_no_drops");
                CaptureVisual(this,Path.Combine(captureDirectory!,"material-history-light.png"));
                var batch=new DungeonExecutionRecord(Guid.NewGuid(),"材料方案",at,at,"completed","方案已完成",1,2,
                    [new(Guid.NewGuid(),"幽都鬼城",3,3,3,"completed"),new(Guid.NewGuid(),"桃止山",2,2,2,"completed",PointBudget:200,PointsSpent:100)],
                    [new(102000015,"桃木枝",15),new(103000015,"丹霞土",7)],1);
                ExecutionJournal.Write(batch);
                MaterialJournal.Write(sample with { RunId=Guid.NewGuid(),BatchId=batch.BatchId,MapName="桃止山",Round=2,ExpectedPointCost=100,PointsSpent=100,PointStatus="confirmed",PartialDropDetails=true });
                Go("history");UpdateLayout();
                history=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
                Require(history.Contains("累计收益") && history.Contains("桃木枝 × 15") && history.Contains("确认成功 5 轮"),"batch_history_shows_total_rounds_and_aggregated_drops");
                CaptureVisual(this,Path.Combine(captureDirectory!,"execution-history-light.png"));
                Descendants<Expander>(PageHost).Single(e=>e.Header?.ToString()?.StartsWith("查看逐轮明细")==true).IsExpanded=true;UpdateLayout();
                history=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
                Require(history.Contains("点券支出：100") && history.Contains("实扣 100 点券"),"history_shows_actual_entry_fee_and_task_budget");
                Require(history.Contains("有 1 次奖励缺少明细") && history.Contains("桃木枝 × 3、丹霞土 × 2、赤焰葛 × 1\n另有掉落明细未读取。"),"partial_batch_history_shows_totals_and_round_warning");
                CaptureVisual(this,Path.Combine(captureDirectory!,"point-history-light.png"));
                ExecutionJournal.Write(batch with { UnknownDropRounds = 0 });
                Go("history"); UpdateLayout();
                history = string.Join("\n", Descendants<TextBlock>(PageHost).Select(t => t.Text));
                Require(history.Contains("有 1 次奖励缺少明细") && history.Contains("桃木枝 × 15"),
                    "legacy_batch_history_reports_unread_retained_rounds_without_changing_totals");
                var pendingBatch=new DungeonExecutionRecord(Guid.NewGuid(),"点券待核对示例",at,at,"uncertain","执行已停止，需要核对",0,1,
                    [new(Guid.NewGuid(),"造梦花园",1,1,1,"uncertain",PointBudget:100,UnknownPointCharges:1)],[],0);
                ExecutionJournal.Write(pendingBatch);
                MaterialJournal.Write(sample with { RunId=Guid.NewGuid(),BatchId=pendingBatch.BatchId,ExpectedPointCost=100,PointsSpent=null,PointStatus="unknown" });
                Go("history");UpdateLayout();
                Descendants<Expander>(PageHost).First(e=>e.Header?.ToString()?.StartsWith("查看逐轮明细")==true).IsExpanded=true;UpdateLayout();
                history=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
                Require(history.Contains("另有 1 次扣费未确认") && history.Contains("扣费未确认（预计 100 点券）") && !history.Contains("实扣 0 点券"),"unknown_point_charge_is_never_rendered_as_zero_actual_expense");
                CaptureVisual(this,Path.Combine(captureDirectory!,"point-uncertain-history-light.png"));
                executionRun=batch with { EndedAt=null,Status="running",Stage="正在结算 · 桃止山" };
                materialStage=executionRun.Stage;materialTrialActive=true;RefreshMaterialIndicators();
                Require(monitorStage!.Text=="桃止山 · 2 / 2" && !monitorIdentity!.Text.Contains("桃止山"),"monitor_displays_task_name_once_with_compact_progress");
                Require(FooterStatus.Text=="正在执行 · 第 2 / 2 项" && !FooterStatus.Text.Contains("桃止山"),"footer_does_not_repeat_task_plan_and_step_names");
                Require(!StartPlanButton.IsEnabled,"second_plan_start_is_disabled_during_execution");
                Require(!monitorIdentity!.Text.Contains("本项点券") && !monitorIdentity.Text.Contains("方案点券支出") && !monitorIdentity.Text.Contains("累计尝试"),"monitor_hides_detailed_counters_and_fees");
                UpdateLayout();
                var eventViewport=MonitorHost.Children.OfType<ScrollViewer>().Single();
                Require(eventViewport.ActualHeight>MonitorHost.ActualHeight*0.45,"monitor_gives_events_substantial_space_during_execution");
                CaptureVisual(this,Path.Combine(captureDirectory!,"monitor-running-light.png"));
            }
            finally
            {
                executionRun=null;materialTrialActive=false;materialStopRequested=false;
                File.Delete(Path.Combine(store.DirectoryPath,"material-runs.json"));
                File.Delete(Path.Combine(store.DirectoryPath,"execution-runs.json"));
                RefreshMaterialIndicators();
            }
            var previousReadback = resourceReadback;
            try
            {
                resourceReadback = new(new("synthetic", "123", "test", "3"), DateTimeOffset.UtcNow,
                    new Dictionary<string, ResourceObservation>(), [
                    new(10, "合成计数记录", "副本", 2, 1, 3, "daily", "quota:10", true),
                    new(11, "合成配置参考", "副本", 3, 0, 3, "daily", "quota:11", false),
                    new(12, "合成内部阶段", "副本", 999, 0, 999, "daily", "quota:12", true)]);
                WithAutoDialog(ShowResourceDetails, "关闭", dialog =>
                {
                    var text = string.Join("\n", Descendants<TextBlock>(dialog).Select(t => t.Text));
                    Require(text.Contains("预计剩余 2 / 3") && !text.Contains("合成配置参考") && !text.Contains("999 / 999"), "quota_default_shows_recorded_estimates_not_internal_or_reference_rows");
                    Descendants<CheckBox>(dialog).Single().IsChecked = true;
                    text = string.Join("\n", Descendants<TextBlock>(dialog).Select(t => t.Text));
                    Require(text.Contains("合成配置参考") && text.Contains("每日上限 3 次 · 剩余次数未读取"), "quota_reference_requires_opt_in_and_explicit_unknown_label");
                    CaptureVisual(dialog, Path.Combine(captureDirectory!, "resource-quota-reference-light.png"));
                });
            }
            finally { resourceReadback = previousReadback; }
            routineGroup="普通任务";Go("routine");UpdateLayout();
            var claimCards=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
            Require(claimCards.Contains("商店、联盟贡献等非战斗任务") && DailyExecutionCatalog.CreateCurrentTemplate(catalog).Tasks.Count == 35,"current_daily_template_exposes_legacy_weekend_extension");
            Require(claimCards.Contains("项操作") && claimCards.Contains("另含两项活跃度任务"),"daily_library_shows_live_claims_and_shortcut_difference");
            var priorPlan=Plan;
            WithAutoDialog(()=>Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"一键日常"))
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)),"保存配置",dialog=>
            {
                var toggles=Descendants<CheckBox>(dialog).Where(b=>AutomationProperties.GetName(b).StartsWith("RCP-") ||
                    AutomationProperties.GetName(b).StartsWith("BTN-")).ToArray();
                var fields=Descendants<ComboBox>(dialog).Where(c=>AutomationProperties.GetName(c).StartsWith("RCP-")).ToArray();
                var counts=Descendants<TextBox>(dialog).Where(c=>AutomationProperties.GetName(c).StartsWith("RCP-")).ToArray();
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.StartsWith("离线模板")) &&
                    state.ActiveProfile.SaveDailyPlans.Count==0,"quick_daily_offline_template_identified");
                Require(toggles.Length==34 && toggles.Length+fields.Length+counts.Length==75 &&
                    !Descendants<Button>(dialog).Single(b=>Equals(b.Content,"开始执行")).IsEnabled,"quick_daily_fields_and_offline_gate");
                var number=counts.Single(t=>AutomationProperties.GetName(t)=="RCP-020.count");
                number.Text="0";
                Require(!Descendants<Button>(dialog).Single(b=>Equals(b.Content,"保存配置")).IsEnabled,"quick_daily_invalid_count");
                number.Text="6";
                toggles.Single(b=>AutomationProperties.GetName(b)=="RCP-020").IsChecked=true;
                var mode=fields.Single(c=>AutomationProperties.GetName(c)=="RCP-020.mode");
                mode.SelectedValue=2;
                Require(Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("没有对应路线")),"quick_daily_missing_route_notice");
                var target=fields.Single(c=>AutomationProperties.GetName(c)=="RCP-020.target");
                var secondTier=Descendants<Button>(dialog).Single(b=>Equals(b.Content,"二阶 · 9 ▾"));
                secondTier.ContextMenu!.Items.Cast<MenuItem>().Single(m=>Equals(m.Header,"坐鹿罗汉2阶")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Require(mode.SelectedValue is 1 && target.SelectedValue is 0 && number.Text=="6" &&
                    !Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("没有对应路线")),"quick_daily_choose_exact_tier_preserves_count");
                mode.SelectedValue=2;
                target.SelectedValue=2;
                Require(mode.SelectedValue is 2 && mode.SelectedItem is ChoiceOption alias && alias.Text.Contains("实际执行二阶"),
                    "daily_rohan_mode_discloses_lower_tier");
                target.SelectedValue=11;
                Require(mode.SelectedValue is 2 && mode.SelectedItem is ChoiceOption real && real.Text=="三阶" &&
                    mode.ToolTip?.ToString()?.Contains("伏虎罗汉3阶")==true,"daily_rohan_fuhu_real_third_tier");
                var nightmare=fields.Single(c=>AutomationProperties.GetName(c)=="RCP-032.target");
                nightmare.SelectedValue=6;
                Require(nightmare.ToolTip?.ToString()?.Contains("噩梦夙夜径")==true,"daily_nightmare_suye_path");
                var glacier=fields.Single(c=>AutomationProperties.GetName(c)=="RCP-021.target");
                glacier.SelectedValue=3;
                var sand=fields.Single(c=>AutomationProperties.GetName(c)=="RCP-022.target");
                sand.SelectedValue=5;
                var sandCount=counts.Single(t=>AutomationProperties.GetName(t)=="RCP-022.count");
                Require(!sandCount.IsEnabled && Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("共 9 轮")) &&
                    Descendants<TextBlock>(dialog).Any(t=>t.Text.Contains("固定各 1 次")),"daily_multi_and_fixed_rounds_shown");
                sand.SelectedValue=0;
                Require(sandCount.IsEnabled,"daily_single_target_restores_input");
                foreach(string id in new[]{"RCP-013","BTN-370062323","RCP-014","RCP-021","RCP-025","RCP-017","RCP-032"})
                    toggles.Single(b=>AutomationProperties.GetName(b)==id).IsChecked=true;
                Descendants<CheckBox>(dialog).Single(b=>Equals(b.Content,"只看已选")).IsChecked=true;
                dialog.UpdateLayout();
                CaptureVisual(dialog,Path.Combine(captureDirectory!,"quick-daily.png"));
            });
            Require(ReferenceEquals(Plan,priorPlan) && state.ActiveProfile.QuickDaily?.Tasks.Count(t=>t.Enabled)==8,
                "quick_daily_save_preserves_current_plan");
            WithAutoDialog(ShowQuickDaily,"取消",dialog=>
            {
                var number=Descendants<TextBox>(dialog).Single(t=>AutomationProperties.GetName(t)=="RCP-020.count");
                Require(number.Text=="6","quick_daily_reopens_saved_config");
                number.Text="9";
            });
            Require(state.ActiveProfile.QuickDaily!.Tasks.Single(t=>t.DefinitionId=="RCP-020").Values["count"]==6,
                "quick_daily_cancel_does_not_edit_saved_settings");
            CaptureVisual(this,Path.Combine(captureDirectory!,"daily-claims-light.png"));
            routineGroup="方案任务库";Go("routine");UpdateLayout();
            Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("22 项操作"),"daily_recipe_shows_own_original_step_count");
            var claimRecipe=catalog.Task("RCP-006").Create();claimRecipe.Enabled=true;
            Require(DailyExecutionCatalog.PlanBlocker(new() { Tasks=[claimRecipe,Draft().Copy()] }) is null,"daily_recipe_and_dungeon_can_share_plan");
            var moment=DateTimeOffset.UtcNow;var dailyTask=new DungeonTaskProgress(Guid.NewGuid(),"活跃宝箱",22,3,1,"partial",Kind:"daily",DailySteps:[
                new(Guid.NewGuid(),"领取活跃度 30 奖励","confirmed",200,[new(102000015,"桃木枝",2)]),
                new(Guid.NewGuid(),"领取活跃度 60 奖励","rejected",500,null),
                new(Guid.NewGuid(),"领取活跃度 90 奖励","uncertain",null,null)]);
            var dailyRecord=new DungeonExecutionRecord(Guid.NewGuid(),"日常领取示例",moment,moment,"partial","方案部分完成",0,3,[dailyTask],[new(102000015,"桃木枝",2)],0);
            ExecutionJournal.Write(dailyRecord);Go("history");UpdateLayout();
            Descendants<Expander>(PageHost).Single(e=>Equals(e.Header,"活跃宝箱 · 查看执行步骤")).IsExpanded=true;UpdateLayout();
            var dailyHistory=string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
            Require(dailyHistory.Contains("1 / 22 步") && dailyHistory.Contains("游戏未接受操作（代码 500") && dailyHistory.Contains("结果未确认"),"daily_history_separates_confirmed_rejected_and_uncertain_steps");
            Require(dailyHistory.Contains("桃木枝 × 2") && dailyHistory.Contains("次操作"),"daily_history_displays_rewards_and_appropriate_units");
            CaptureVisual(this,Path.Combine(captureDirectory!,"daily-claim-history-light.png"));
            var oldRun=executionRun;var oldContext=materialLastContext;
            executionRun=dailyRecord with { Status="running",EndedAt=null,Round=3 };materialLastContext=AccountState.ResourceContext;RefreshMaterialIndicators();
            Require(monitorStage?.Text=="活跃宝箱 · 3 / 22" && !monitorIdentity!.Text.Contains("活跃宝箱"),"daily_monitor_displays_name_and_progress_once");
            executionRun=oldRun;materialLastContext=oldContext;
            page = "daily";
            var monitorText=string.Join("\n",Descendants<TextBlock>(MonitorHost).Select(t=>t.Text));
            Require(!monitorText.Contains("副本次数") && !monitorText.Contains("计划值") && Descendants<Button>(MonitorHost).Any(b=>Equals(b.Content,"查看资源详情")),"monitor_keeps_resource_details_button_without_redundant_quota_line_or_note");
            Require(Equals(InventoryNav.Content,"物资管理") && Equals(CompanionsNav.Content,"宠物坐骑") && Equals(CatalogNav.Content,"账号存档") && !Descendants<TextBlock>(this).Any(t=>t.Text=="让日常简单一点"),"navigation_uses_compact_names_and_settings_without_slogan");

            var donation=FeatureOrganization.CreateAction(catalog.Button("BTN-370062312"));
            var soulFields=new StackPanel();BuildDailyOptions(soulFields,donation,()=>{});
            Require(!Descendants<CheckBox>(soulFields).Any(c=>c.Content?.ToString()?.Contains("灵魂")==true) && !Descendants<TextBlock>(soulFields).Any(t=>t.Text=="灵魂消耗上限"),"daily_soul_spending_does_not_need_checkbox_or_budget");
            var themeFamily=catalog.Families[3];var previousThemeDraft=state.ActiveProfile.FarmingDraft;
            try
            {
                var themeRegion=themeFamily.Regions[2];
                state.ActiveProfile.FarmingDraft=new(){Kind="dungeon",DefinitionId="DUNGEON",Dungeon=new(){FamilyId=themeFamily.Id,RegionId=themeRegion.Id,StageId=themeRegion.Stages[0].Id}};
                page="farming";RenderPage();UpdateLayout();
                Require(Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<MapRegion>).Items.Count==4 && Descendants<ComboBox>(PageHost).Single(c=>c.ItemsSource is List<StageDefinition>).Items.Count==4,"theme_picker_groups_all16_fixed_maps_into_four_groups");
                CaptureVisual(this,Path.Combine(captureDirectory!,"theme-groups-light.png"));
            }
            finally { state.ActiveProfile.FarmingDraft=previousThemeDraft; }
            var previousExecution=executionRun;var previousExecutionContext=materialLastContext;var previousActive=materialTrialActive;
            try
            {
                var petSteps=Enumerable.Range(1,10).Select(n=>new DailyStepRecord(Guid.NewGuid(),"斗宠大会 · 第"+n+"次","confirmed",200,[],Gains:[new("pet-arena-points",200)])).ToArray();
                var petTask=new DungeonTaskProgress(Guid.NewGuid(),"一键斗宠大会",10,10,10,"completed",Kind:"daily",DailySteps:petSteps);
                var petRun=new DungeonExecutionRecord(Guid.NewGuid(),"一键斗宠大会",moment,moment,"completed","方案已完成",0,10,[petTask],[],0);
                var rewardTracker=new TaskRewardTracker();rewardTracker.Observe(petRun with { Tasks=[petTask with {Status="running",DailySteps=[]}],Status="running",Drops=[] });
                var rewardSummary=rewardTracker.Observe(petRun)!;
                LogLocal(rewardSummary.Text);executionRun=petRun;materialStage=petRun.Stage;materialLastContext=AccountState.ResourceContext;materialTrialActive=false;
                page="history";ExecutionJournal.Write(petRun);RenderPage();RefreshMaterialIndicators();UpdateLayout();
                Require(string.Join("\n",Descendants<TextBlock>(monitorEvents!).Select(t=>t.Text)).Contains("斗宠积分 +2,000"),"task_completion_event_shows_total_pet_reward");
                Require(string.Join("\n",Descendants<TextBlock>(PageHost).Select(t=>t.Text)).Contains("斗宠积分 +2,000"),"history_shows_structured_currency_rewards");
                CaptureVisual(this,Path.Combine(captureDirectory!,"task-reward-summary-light.png"));
                var noWork=petTask with { Name="一键竞技场",Confirmed=0,Attempts=1,Planned=1,DailySteps=[new(Guid.NewGuid(),"剩余免费挑战次数已用完","rejected",0,null,"NoAvailableAttempts")] };
                var noWorkTracker=new TaskRewardTracker();noWorkTracker.Observe(petRun with {Tasks=[noWork with {Status="running"}]});
                var noWorkSummary=noWorkTracker.Observe(petRun with {Tasks=[noWork]})!;LogLocal(noWorkSummary.Text);
                var failedTask=noWork with {Name="螺旋地狱五次",Planned=5,Status="not-eligible",DailySteps=[new(Guid.NewGuid(),"螺旋地狱前置关 → 蟾之地狱","rejected",500,[],"Partial",Detail:"蟾之地狱：进入未确认（服务器代码 500）")]};
                var failedTracker=new TaskRewardTracker();failedTracker.Observe(petRun with {Tasks=[failedTask with {Status="running"}]});
                LogLocal(failedTracker.Observe(petRun with {Tasks=[failedTask]})!.Text,true);UpdateLayout();
                var eventText=string.Join("\n",Descendants<TextBlock>(monitorEvents!).Select(t=>t.Text));
                Require(eventText.Contains("一键竞技场 · 已跳过") && eventText.Contains("剩余免费挑战次数已用完"),"skipped_daily_event_explains_exhaustion_instead_of_success_zero");
                Require(eventText.Contains("服务器代码 500") && !eventText.Contains("无物品或积分奖励"),"failed_chain_event_explains_stage_and_does_not_claim_no_drops");
                Require(Descendants<Button>(MonitorHost).Any(b=>Equals(b.Content,"独立输出")),"output_monitor_has_detached_view");
                Descendants<Button>(MonitorHost).Single(b=>Equals(b.Content,"独立输出"))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                var demo=outputWindow??throw new InvalidOperationException("output window missing");
                demo.UpdateLayout();
                Require(demo.IsVisible && demo.Owner==this && IsEnabled,"output_window_nonmodal_and_owned");
                var outputSearch=Descendants<TextBox>(demo).Single(t=>AutomationProperties.GetName(t)=="搜索运行输出");
                var outputText=Descendants<TextBox>(demo).Single(t=>AutomationProperties.GetName(t)=="运行输出内容");
                var warningToggle=Descendants<CheckBox>(demo).Single(c=>Equals(c.Content,"只看异常"));
                outputSearch.Text="斗宠积分";
                Require(outputText.IsReadOnly && outputText.Text.Contains("斗宠积分") && !outputText.Text.Contains("服务器代码 500"),"output_search_is_local");
                outputSearch.Text="";warningToggle.IsChecked=true;
                Require(outputText.Text.Contains("服务器代码 500") && !outputText.Text.Contains("斗宠积分 +2,000"),"output_warning_filter");
                warningToggle.IsChecked=false;
                AppendOutput(ExecutionPresentation.StepLine(petSteps[0]),false);
                var phaseOutput=DungeonOutput.Describe(new(Guid.NewGuid(),moment,moment,"completed","ended",true,true,null,1,
                    [new(987654321,"阶段素材",2)],"测试副本 · 阶段 1/2",PartialDropDetails:true));
                LogLocal(phaseOutput.Text,phaseOutput.Warning);
                await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                demo.UpdateLayout();
                Require(outputText.Text.Contains("斗宠积分 +200"),"output_updates_step_gains");
                CaptureVisual(demo,Path.Combine(captureDirectory!,"execution-output.png"));
                warningToggle.IsChecked=true;outputSearch.Text="阶段素材";
                Require(outputText.Text.Contains("阶段 1/2") && outputText.Text.Contains("另有掉落明细未读取"),"phase_in_warning_filter");
                var beforeClose=executionRun;
                Descendants<Button>(demo).Single(b=>Equals(b.Content,"关闭输出")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Require(ReferenceEquals(beforeClose,executionRun) && !demo.IsVisible,"output_close_keeps_active_run");
                Require(outputWindow==null && redrawOutput==null,"output_window_close_releases_subscription");
                ShowExecutionOutput();
                var reopened=outputWindow!;
                reopened.UpdateLayout();
                Require(Descendants<TextBox>(reopened).Any(t=>t.Text.Contains("阶段素材 × 2")),"output_reopen_keeps_phase_history");
                reopened.Close();
                CaptureVisual(this,Path.Combine(captureDirectory!,"daily-rejected-and-skipped-light.png"));
            }
            finally { executionRun=previousExecution;materialLastContext=previousExecutionContext;materialTrialActive=previousActive; }

            var previousPage=page;
            page="settings";RenderPage();UpdateLayout();
            int logCount=executionOutput.Count;
            ShowReleaseNotice(true," ");
            Require(releaseNotice==null,"empty_news_does_not_open");
            ShowReleaseNotice(true);
            var news=releaseNotice!;
            news.UpdateLayout();
            var shippedNotes=Path.Combine(store.DirectoryPath,$"notice-{ReleaseUpdate.Current}.txt");
            var expectedText=File.Exists(shippedNotes)?File.ReadAllText(shippedNotes):LocalNews;
            Require(news.IsVisible && news.Owner==this && IsEnabled && Descendants<TextBlock>(news).Any(t=>t.Text==expectedText),
                "startup_notice_is_local_and_nonmodal");
            CaptureVisual(news,Path.Combine(captureDirectory!,"latest-notice.png"));
            Descendants<Button>(news).Single(b=>Equals(b.Content,"我知道了")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            ShowReleaseNotice(true);
            var retryNews=releaseNotice!;
            ShowReleaseNotice(false);
            Require(retryNews.IsVisible && ReferenceEquals(releaseNotice,retryNews),"unacknowledged_news_reopens_without_duplicates");
            var muteNews=Descendants<CheckBox>(retryNews).Single(b=>Equals(b.Content,"下次更新前不再显示"));
            Require(muteNews.IsChecked==false,"announcement_default_repeats");
            muteNews.IsChecked=true;
            Descendants<Button>(retryNews).Single(b=>Equals(b.Content,"我知道了")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            ShowReleaseNotice(true);
            Require(releaseNotice==null && logCount==executionOutput.Count,"news_acknowledged_without_clearing_output");
            Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"版本公告")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(releaseNotice?.IsVisible==true,"news_reopened_from_settings");
            releaseNotice!.Close();
            CaptureVisual(this,Path.Combine(captureDirectory!,"github-updates.png"));
            var repository=Descendants<TextBox>(PageHost).Single(b=>AutomationProperties.GetName(b)=="GitHub 更新仓库");
            var sourceSave=Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"保存来源"));
            repository.Text="https://github.com/example/Zaomeng";
            sourceSave.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(updates.Repository=="example/Zaomeng" && UpdatePreferences.Load(store.DirectoryPath,AppContext.BaseDirectory)==updates,"github_source_saved_offline");
            var automatic=Descendants<CheckBox>(PageHost).Single(b=>b.Content?.ToString()?.StartsWith("启动时检查并下载")==true);
            automatic.IsChecked=false;automatic.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(!updates.Automatic,"github_auto_check_can_disable");
            repository.Text="";sourceSave.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Require(updates.Repository==UpdatePreferences.BuiltIn && repository.Text=="" && !Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"检查更新")).IsEnabled,"restore_default_source_offline");
            Require(UpdatePreferences.Load(store.DirectoryPath,AppContext.BaseDirectory)==updates && (updates.Repository=="" || !File.ReadAllText(Path.Combine(store.DirectoryPath,"updates.json")).Contains(updates.Repository)), "default_source_not_in_preferences");
            ShowReleaseNotice(true,"同版本更改公告");
            Require(releaseNotice==null,"announcement_same_version_hidden");
            ShowReleaseNotice(true,expectedText,new Version(ReleaseUpdate.Current.Major+1,0,0));
            Require(releaseNotice?.IsVisible==true,"updated_notice_visible");
            releaseNotice!.Close();
            page=previousPage;RenderPage();UpdateLayout();
            CheckFeatureLinks(Require);
            results.Add("catalog_search_links_restore_draft_and_open_guides");
            var comparisonTime = DateTimeOffset.UtcNow;
            new InventoryComparisonJournal(store.DirectoryPath, state.ActiveProfileId).Write(new(comparisonTime,
                comparisonTime.AddMinutes(1), [new(42, "对账测试物品", "道具", 3)]));
            Go("history"); UpdateLayout();
            Require(Descendants<Expander>(PageHost).Any(e => Equals(e.Header, "查看已保存的背包对账")) &&
                Descendants<ListBox>(PageHost).Any(box => box.Items.Cast<object>().Any(item => item is string label && label.Contains("对账测试物品") && label.EndsWith("+3"))),
                "history_shows_saved_inventory_deltas_without_logging_in");
            Plan.Tasks = []; selectedTask = null; planFacet = "全部"; page="daily"; RenderPage(); UpdateLayout();
            Require(Descendants<Button>(PageHost).Any(b => Equals(b.Content, "创建日常方案")), "empty_plan_exposes_daily_template_entry");
            var imports=Descendants<Button>(PageHost).Select(b=>b.Content as string).ToList();
            Require(imports.IndexOf("导入日常方案")>=0 && imports.IndexOf("导入全部活动")==imports.IndexOf("导入日常方案")+1,"plan_daily_import_before_all_activities");
            Require(!File.Exists(store.FilePath), "capture_fixture_never_saved_as_workspace");
        }
        finally
        {
            Plan.Tasks = tasks; selectedTask = selected; planFacet = "全部"; dailyQuery = ""; onlyEnabled = false;
            inputErrors.Clear(); localEvents.Clear(); localEvents.AddRange(events); dirty = previousDirty; page = "daily"; RenderPage(); FooterStatus.Text = previousStatus;
        }
        File.WriteAllText(Path.Combine(captureDirectory!, "ui-checks.json"), System.Text.Json.JsonSerializer.Serialize(new { total = results.Count, passed = results.Count, method = "in_process_WPF_control_events_not_OS_mouse", results }, JsonFormat.Options));
    }
    private void CheckFeatureLinks(Action<bool,string> Require)
    {
        var old=(catalogQuery,catalogGroup,selectedFeature,routineGroup,routineQuery,inventoryGroup,companionGroup);
        var originalDraft=state.ActiveProfile.FarmingDraft;
        void FindAndOpen(string id,string command)
        {
            catalogQuery=id;catalogGroup="全部分类";Go("catalog");UpdateLayout();
            if (featureList?.Items.Count!=1 || selectedFeature?.Id!="BTN-"+id)
                throw new InvalidDataException("Control lookup failed "+id);
            Descendants<Button>(PageHost).Single(b=>Equals(b.Content,command)).RaiseEvent(
                new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            UpdateLayout();
        }
        try
        {
            FindAndOpen("369394274","打开副本设置");
            if(page!="farming" || Draft().Dungeon?.StageId!=369394274) throw new InvalidDataException("stage");
            FindAndOpen("370330716","打开捕捉宠物");
            if (!ReferenceEquals(state.ActiveProfile.FarmingDraft,originalDraft) || catalogDungeon!=null ||
                !Descendants<ComboBox>(PageHost).Any(box=>Equals(box.SelectedItem,"咕咕兔"))) throw new InvalidDataException("species");
            FindAndOpen("370002554","打开羽毛背包");
            if(page!="inventory" || inventoryGroup!="羽毛背包") throw new InvalidDataException("feathers");
            FindAndOpen("370062311","打开日常任务");
            if(page!="routine" || routineQuery!="一键竞技场" || routineGroup!="普通任务") throw new InvalidDataException("daily");
            FindAndOpen("369412258","打开账号存档");
            if(page!="account" || !Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"更新账号信息") && !b.IsEnabled))
                throw new InvalidDataException("account");
            var originalLogins=state.WebLogins;
            try
            {
                var extra=new WebLoginSlot(Guid.NewGuid(),"测试位置 B").Remember("123456");
                state.WebLogins=originalLogins.Select(extra);
                FindAndOpen("372144960","打开账号存档");
                var picker=Descendants<ComboBox>(PageHost).Single(b=>AutomationProperties.GetName(b)=="网页登录位置");
                Require(picker.Items.Count==2 && Equals(picker.SelectedItem,extra) &&
                    Descendants<Button>(PageHost).Any(b=>Equals(b.Content,"快捷登录") && !b.IsEnabled),
                    "saved_web_login_entry_offline_never_authorizes");
                CaptureVisual(this,Path.Combine(captureDirectory!,"web-login-slots.png"));
                var identitySlot=new GameSaveDescriptor(new("fixture","u","r","654321"),2,"测试角色甲",52);
                var identitySample=AccountState with {Phase=AccountSessionPhase.SaveSelected,
                    Account=new("fixture","u","展示账号甲"),SelectedSave=identitySlot,SavesStatus=AccountSaveListStatus.Loaded,
                    Saves=[identitySlot]};
                void DrawIdentity()
                {
                    PageHost.Children.Clear();
                    RenderAccount(identitySample,"离线样例");
                    UpdateLayout();
                }
                DrawIdentity();
                var titleLabel=Descendants<TextBlock>(PageHost).First(t=>t.Text=="展示账号甲");
                titleLabel.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                    Environment.TickCount,System.Windows.Input.MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonUpEvent});
                Require(hideAccountDetails && state.WebLogins.Current==extra && MonitorOwner(identitySample).Contains("槽位 2") &&
                    !MonitorOwner(identitySample).Contains("展示账号甲"),"account_click_masks_without_changing_identity");
                DrawIdentity();
                string shown=string.Join(" ",Descendants<TextBlock>(PageHost).Select(t=>t.Text));
                var maskedSelector=Descendants<ComboBox>(PageHost).Single(b=>AutomationProperties.GetName(b)=="网页登录位置");
                Require(!new[]{"展示账号甲","测试角色甲","654321","测试位置 B","上次退出","本机最近进入"}.Any(shown.Contains) &&
                    shown.Contains("已隐藏信息") && shown.Contains("槽位 2") && maskedSelector.SelectedItem is WebLoginSlot {Label:"登录位置 2"},
                    "hidden_account_page_suppresses_labels_and_timestamps");
                CaptureVisual(this,Path.Combine(captureDirectory!,"account-privacy.png"));
                WithAutoDialog(()=>ConfirmSaveEntry(identitySlot).ShowDialog(),"取消",dialog=>{
                    string lines=string.Join(" ",Descendants<TextBlock>(dialog).Select(t=>t.Text));
                    Require(lines.Contains("槽位 2") && !lines.Contains("654321") && !lines.Contains("测试角色甲"),
                        "hidden_account_confirmation_preserves_slot_only");
                });
                RenderPage();UpdateLayout();
                var privateSlots=Descendants<ComboBox>(PageHost).Single(b=>AutomationProperties.GetName(b)=="网页登录位置");
                privateSlots.SelectedIndex=0;UpdateLayout();
                Require(hideAccountDetails && state.WebLogins.Current==originalLogins.Current && state.WebLogins.Entries.Contains(extra),
                    "masked_switch_does_not_persist_replacement_names");
                Descendants<Button>(PageHost).Single(b=>Equals(b.Content,"显示账号信息")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                UpdateLayout();
                Require(!hideAccountDetails && MonitorOwner(identitySample).Contains("测试角色甲") &&
                    Descendants<ComboBox>(PageHost).Single(b=>AutomationProperties.GetName(b)=="网页登录位置").Items.Contains(extra),
                    "restore_identity_and_login_labels");
                Require(state.WebLogins.CurrentId==Guid.Empty && BrowserFolder==Path.Combine(store.DirectoryPath,"OfficialBrowser"),
                    "web_login_slot_switch_preserves_default_folder");
                materialTrialActive=true;
                try { Require(!SaveLoginSlot(extra),"web_login_slot_switch_blocked_during_execution"); }
                finally { materialTrialActive=false; }
            }
            finally { state.WebLogins=originalLogins; }
            WithAutoDialog(()=>FindAndOpen("371523088","打开刷图说明"),"知道了");
            WithAutoDialog(()=>FindAndOpen("370997113","打开合成说明"),"知道了");
            catalogQuery="捕捉宠物";Go("catalog");UpdateLayout();
            CaptureVisual(this,Path.Combine(captureDirectory!,"catalog-links.png"));
        }
        finally
        {
            (catalogQuery,catalogGroup,selectedFeature,routineGroup,routineQuery,inventoryGroup,companionGroup)=old;
        }
    }
    private void WithAutoDialog(Action launch, string clickLabel, Action<AppDialog>? inspect = null)
    {
        bool seen = false; Exception? failure = null;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<AppDialog>().FirstOrDefault(w => w.IsVisible);
            if (dialog is null) return;
            timer.Stop(); seen = true;
            try
            {
                dialog.UpdateLayout(); inspect?.Invoke(dialog);
                if(dialog.IsVisible || clickLabel!="双击公式")
                    Descendants<Button>(dialog).Single(b => Equals(b.Content, clickLabel)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            }
            catch (Exception ex) { failure = ex; dialog.Finish(DialogChoice.Cancel); }
        };
        timer.Start();
        try { launch(); } finally { timer.Stop(); }
        if (!seen || failure is not null) throw new InvalidDataException("Dialog interaction failed: " + clickLabel, failure);
    }
    private async Task CaptureStylePreviews(string theme)
    {
        page = "daily"; RenderPage(); UpdateLayout();
        var anchor = Descendants<Button>(PageHost).Single(b => Equals(b.Content, "批量 ▾"));
        var menu = BuildBatchMenu(); menu.PlacementTarget = anchor; menu.IsOpen = true;
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        CaptureVisual(menu, Path.Combine(captureDirectory!, "batch-menu-" + theme + ".png")); menu.IsOpen = false;
        WithAutoDialog(() => AppDialog.ShowMessage(this, "保存更改后退出？", "你有未保存的更改。", "保存并退出", "不保存退出", "继续编辑"), "继续编辑", dialog => CaptureVisual(dialog, Path.Combine(captureDirectory!, "exit-dialog-" + theme + ".png")));
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
