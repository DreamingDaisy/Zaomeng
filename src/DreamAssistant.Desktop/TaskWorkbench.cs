using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private StackPanel? monitorEvents;
    private readonly List<(DateTime Time, string Message, bool Warning)> localEvents = [];

    private string TaskLabel(TaskInstance task) => task.Kind == "dungeon"
        ? catalog.Families.Single(f => f.Id == task.Dungeon!.FamilyId).Name
        : task.Kind=="quest" ? QuestLabel(task) : task.Kind == "action" ? catalog.Button(task.DefinitionId).Name : catalog.Task(task.DefinitionId).Name;
    private static string QuestLabel(TaskInstance task)
    {
        int id=task.Values.GetValueOrDefault("taskId");
        var group=DailyExecutionCatalog.Definition(task)?.Name??"任务";
        var reward=WantedRow.SelectedReward(task.DefinitionId,id);
        return group+(reward==null?"":" · "+reward.TaskName)+(id==0?"":" · "+id);
    }
    private string DungeonSummary(TaskInstance task)
    {
        var selection = task.Dungeon!;
        var family = catalog.Families.Single(f => f.Id == selection.FamilyId);
        var region = family.Regions.Single(r => r.Id == selection.RegionId);
        var stage = region.Stages.Single(s => s.Id == selection.StageId);
        var repetition = task.Settings.RepeatMode switch { "available" => "按剩余资源", "manual" => "手动停止", _ => task.Settings.RepeatCount + " 次" };
        return region.Name + " › " + (ActivityExecutionCatalog.Find(task.Dungeon!)?.Name??stage.Name) + " · " + repetition;
    }
    private TaskInstance Draft()
    {
        if (page=="farming" && catalogDungeon!=null) return catalogDungeon;
        if (state.ActiveProfile.FarmingDraft is not null) return state.ActiveProfile.FarmingDraft;
        var family = catalog.Families[0]; var region = family.Regions[0];
        state.ActiveProfile.FarmingDraft = new() { Kind = "dungeon", DefinitionId = "DUNGEON", Dungeon = new() { FamilyId = family.Id, RegionId = region.Id, StageId = region.Stages[0].Id } };
        return state.ActiveProfile.FarmingDraft;
    }
    private bool monitorDrawerOpen;
    private Button? collapseMonitor;

    private void ToggleMonitor(object sender, RoutedEventArgs e)
    {
        if (materialTrialActive) return;
        monitorDrawerOpen = !monitorDrawerOpen;
        RefreshMonitorDrawer();
    }

    private void RefreshMonitorDrawer()
    {
        bool visible = materialTrialActive || monitorDrawerOpen;
        MonitorDrawer.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        MonitorToggle.IsEnabled = !materialTrialActive;
        MonitorToggle.SetResourceReference(Control.ForegroundProperty, visible ? "AccentBrush" : "MutedBrush");
        MonitorToggle.ToolTip = materialTrialActive ? "运行期间保持展开" : visible ? "收起运行监视" : "展开运行监视";
        if (collapseMonitor is not null) collapseMonitor.IsEnabled = !materialTrialActive;
    }

    private void BuildMonitor()
    {
        MonitorHost.Children.Clear();
        var top = new StackPanel();
        var header = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var title = Text("运行监视", 15, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        Add(header, title, 0);
        collapseMonitor = new Button
        {
            Content = "×", Style = Resource<Style>("WindowControlButton"), Width = 28, Height = 28, ToolTip = "收起"
        };
        System.Windows.Automation.AutomationProperties.SetName(collapseMonitor, "收起");
        UiProps.SetIconData(collapseMonitor, UiProps.Close);
        collapseMonitor.Click += ToggleMonitor;
        Add(header, collapseMonitor, 1);
        top.Children.Add(header);

        monitorConnection = Text("游戏未连接", 11, false, "AccentBrush");
        monitorConnection.Margin = new Thickness(0, 5, 0, 6);
        top.Children.Add(monitorConnection);
        monitorStage = Text("未登录", 14, true);
        monitorStage.TextWrapping = TextWrapping.NoWrap;
        monitorStage.TextTrimming = TextTrimming.CharacterEllipsis;
        top.Children.Add(monitorStage);
        monitorIdentity = Text("", 12, false, "MutedBrush");
        monitorIdentity.TextWrapping = TextWrapping.NoWrap;
        monitorIdentity.TextTrimming = TextTrimming.CharacterEllipsis;
        monitorIdentity.Margin = new Thickness(0, 5, 0, 7);
        monitorIdentity.LineHeight = 18;
        IdentityShortcut(monitorIdentity);
        top.Children.Add(monitorIdentity);
        monitorBalances = Text("", 12, false, "MutedBrush");
        monitorBalances.FontFamily = Resource<System.Windows.Media.FontFamily>("MonoFont");
        monitorBalances.LineHeight = 18;
        top.Children.Add(monitorBalances);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 10) };
        var details = Button("查看资源详情", ShowResourceDetails);
        details.Padding = new Thickness(9, 5, 9, 5);
        details.FontSize = 12;
        actions.Children.Add(details);
        BuildMaterialMonitorControls(actions);
        top.Children.Add(actions);
        top.Children.Add(new Separator());
        var heading = Text("事件记录", 12, true);
        heading.Margin = new Thickness(0, 5, 0, 9);
        var eventsHeader=Columns(new GridLength(1,GridUnitType.Star),GridLength.Auto);
        var openOutput=Button("独立输出",ShowExecutionOutput);
        openOutput.Padding=new(8,3,8,3);
        openOutput.Margin=new(0,0,0,5);
        openOutput.FontSize=12;
        Add(eventsHeader,heading,0);
        Add(eventsHeader,openOutput,1);
        top.Children.Add(eventsHeader);
        DockPanel.SetDock(top, Dock.Top);
        MonitorHost.Children.Add(top);
        monitorEvents = new StackPanel();
        MonitorHost.Children.Add(Scroll(monitorEvents));
        RefreshMonitor();
    }
    private void LogLocal(string message, bool warning = false)
    {
        AppendOutput(message,warning);
        localEvents.Add((DateTime.Now, message, warning));
        if (localEvents.Count > 200) localEvents.RemoveAt(0);
        RefreshMonitor();
    }
    private void RefreshMonitor()
    {
        if (monitorEvents is null) return;
        RefreshAccountIndicators();
        UiProps.SetBadgeText(MonitorToggle, localEvents.Count == 0 ? null : localEvents.Count.ToString());
        monitorEvents.Children.Clear();
        foreach (var entry in localEvents.AsEnumerable().Reverse().Take(30))
        {
            var item = new StackPanel { Margin = new Thickness(0, 0, 0, 15) };
            var time = Text(entry.Time.ToString("HH:mm:ss"), 11, false, "DimBrush");
            time.FontFamily = Resource<System.Windows.Media.FontFamily>("MonoFont");
            item.Children.Add(time);
            var message = Text(entry.Message, 11, false, entry.Warning ? "ErrorBrush" : "TextBrush"); message.Margin = new Thickness(0, 5, 0, 0); item.Children.Add(message);
            monitorEvents.Children.Add(item);
        }
    }
    private static string ConstraintText(StageDefinition stage)
    {
        var map=DungeonExecutionCatalog.Maps.FirstOrDefault(m=>m.ControlId==stage.Id);
        if(DungeonExecutionCatalog.IsSpiral(map)) return "次数副本，不消耗体力。本组共用每日 5 次，转轮王另有每日 1 次限制。通关领奖，请预留背包格子。";
        if(stage.Id is >=369431643 and <=369431658)return "此处刷取所选地图，四组共用每日 3 次。「日常任务」可按本期主题选择难度。";
        if(map?.ExecutionCategory=="activity") return stage.Id switch {
            372070188=>"魔渊诛邪从当前进度继续，最多完成前八关。第九关请自行挑战。",
            371149055=>"蟠桃盛会按本期活动刷取所选难度，四种事件关卡共用每日 1 次。",
            371149108=>"仙境危机与桃园关卡共用每日 1 次。可以勾选使用 1 个蟠桃篮领取额外奖励。",
            371088642=>"浪里个浪每日可挑战 2 次，结算间隔至少 10 秒。",
            _=>map.QuotaLimit > 0 ? $"本组活动共用每日 {map.QuotaLimit} 次。" : "请设置固定次数，或选择持续刷取。"
        };
        if(map?.ExecutionCategory=="ancient") return "太古秘境的 10 个祭坛共用每日 2 次。材料、装备和制作书会记入运行记录。";
        if(map?.ExecutionCategory=="guardian") return "守卫须弥山："+(map.QuotaLimit>0?"此方向每日可挑战 1 次。":"城西可按固定次数刷取。")+(map.ContinuationMaps is null?"完成所选关卡后结算。":"完成所选关卡和三才祖巫计 1 轮。")+"请预留背包空间。";
        if(map?.ExecutionCategory=="forest") return "神兽森林："+(map.ContinuationMaps is null?"挑战所选关卡。":"刷取顺序："+map.RouteLabel+"。完成两段计 1 轮。");
        if(map?.ExecutionCategory is "mount" or "pet" or "pet-training")
        {
            var path=map.ContinuationMaps is null?"完成所选关卡后结算。":"刷取顺序："+map.RouteLabel+"。完成整条路线计 1 轮。";
            if(map.ExecutionCategory=="pet-training") return "万灵馆训练："+path+"结算后领取训练奖励。";
            return (map.ExecutionCategory=="mount"?"坐骑副本：":"宠物副本：")+path+"本组每日共用 "+map.QuotaLimit+" 次。开启点券后可按预算追加次数。";
        }
        if(map?.ExecutionCategory is "materials" or "second-art")
        {
            if(map.ContinuationMaps is null) return "材料专刷会完成材料关卡，随后结算。";
            return "第二心法武器："+map.Name+"。刷取顺序："+map.RouteLabel+"。完成两段计 1 轮，奖励合并记录。请先在游戏中解锁所选关卡。";
        }
        if(map?.QuotaPeriod=="weekly") return "镜域关卡共用每周 10 次。";
        if(map?.MapId is >=9001 and <=9018) return "神域每轮消耗 120 体力。"+(map.ContinuationMaps is null?"":"完成所选关卡和后续关卡计 1 轮。");
        if(map?.QuotaLimit>0) return $"本组关卡共用每日 {map.QuotaLimit} 次。"+(map.OwnQuotaLimit>0?$"目标关卡另有每日 {map.OwnQuotaLimit} 次限制。":"");
        return stage.ConstraintHint switch {
        "repeatable" => "设置计划刷取的次数。",
        "quota" => "进入存档后可查看挑战次数。",
        "stamina" => "此关卡与其他副本共用体力。",
        _ => "查看资源详情可了解当前存档的刷取条件。"
        };
    }
    private void RenderFarming()
    {
        var root = PageLayout("副本刷取", "选择目标关卡与刷取策略，常用配置可一键加入方案");
        var body = Columns(new GridLength(1, GridUnitType.Star), new GridLength(16), new GridLength(280));
        var fields = new StackPanel();
        fields.Children.Add(Text("关卡设置", 16, true));
        if (catalogDungeon!=null)
        {
            fields.Children.Add(Text("从功能资料临时打开。加入方案可保留本次设置，离开此页恢复原草稿。",12,false,"MutedBrush"));
            fields.Children.Add(Button("恢复原草稿",()=>{catalogDungeon=null; RenderPage();}));
        }
        fields.Children.Add(Divider());
        var target = MonoText(DungeonSummary(Draft()), 14, true, "AccentBrush");
        target.LineHeight = 23;
        target.Margin = new(0, 8, 0, 0);
        BuildDungeonFields(fields, Draft(), target);
        Add(body, Card(Scroll(fields)), 0);
        var summary = new StackPanel();
        summary.Children.Add(Text("刷取目标", 16, true));
        summary.Children.Add(target);
        summary.Children.Add(Divider(16, 16));
        summary.Children.Add(Text("当前方案", 12, false, "MutedBrush"));
        var plan = Text(Plan.Name, 15, true);
        plan.Margin = new(0, 5, 0, 10);
        summary.Children.Add(plan);
        var hint = Text("同一功能可以添加多次，分别选择地图、次数和资源预算。", 12, false, "MutedBrush");
        hint.LineHeight = 20;
        summary.Children.Add(hint);
        var add = Button("加入当前方案", () =>
        {
            if (!EditsValid() || Plan.Tasks.Count >= 500) return;
            var task = Draft().Copy(); task.Enabled = true;
            validator.RequireValid(new RoutinePlan { Tasks = [task] });
            AddToCurrentPlan(task);
        });
        add.Style = Resource<Style>("PrimaryButton");
        add.Margin = new(0, 16, 0, 10);
        summary.Children.Add(add);
        var start = Button("开始刷取", async () => await StartMaterialTrialAsync(Draft()));
        start.Style = Resource<Style>("AccentTintButton");
        start.Margin = new(0);
        materialStartButton = start;
        var blocker = MaterialTrialCapability.Blocker(Draft());
        start.IsEnabled = !materialTrialActive && !readingResources && AccountState.SelectedSave is not null && blocker is null;
        start.ToolTip = blocker ?? (AccountState.SelectedSave is null ? "请先登录并进入目标存档" : "按当前地图、次数和间隔执行。");
        ToolTipService.SetShowOnDisabled(start, true); summary.Children.Add(start);
        var gate = Text("点击停止后，会先完成当前场景的结算。", 12, false, "MutedBrush");
        gate.LineHeight = 20;
        gate.Margin = new(0, 12, 0, 0);
        summary.Children.Add(gate);
        summary.Children.Add(Divider(16, 10));
        summary.Children.Add(Button("刷图必看", ShowFarmingHelp));
        summary.Children.Add(Text("快捷副本", 14, true));
        var quick = new WrapPanel { Margin = new(0, 8, 0, 4) };
        quick.Children.Add(Button("刷灵魂", () => ShowQuickDungeon(-1)));
        quick.Children.Add(Button("一键通关", () => ShowQuickDungeon(0)));
        summary.Children.Add(quick);
        if (!readOnlyUseBuild)
        {
            var west = Button("城西购买次数", () => { });
            west.Margin = new Thickness(0,0,0,8);
            west.Click += async (_,_) =>
            {
                west.IsEnabled = false;
                try { await ShowWestRewardAsync(); }
                finally { west.IsEnabled = true; }
            };
            summary.Children.Add(west);
        }
        var options = QuickStage.SlotOptions(catalog);
        for (int i = 1; i <= 3; i++)
        {
            int slot = i;
            var saved = state.ActiveProfile.QuickSlots?.GetValueOrDefault(slot);
            var stage = options.FirstOrDefault(o => o.Map.ControlId == saved?.StageId && o.VariantId==saved.VariantId);
            var entry = Button(stage == null ? $"位置 {slot} · 设置副本" : $"{slot} · {stage.Map.Name} × {saved!.Count}",
                () => ShowQuickDungeon(slot));
            entry.Margin = new(0, 0, 0, 5);
            entry.ToolTip = stage?.Label ?? "选择副本、次数和通关方式";
            summary.Children.Add(entry);
        }
        var info = Button("查看功能资料", () => Go("catalog"));
        info.Style = Resource<Style>("GhostButton");
        info.Margin = new(0);
        summary.Children.Add(info);
        var card = Elevated(Scroll(summary), 18);
        card.VerticalAlignment = VerticalAlignment.Top;
        Add(body, card, 2);
        Add(root, body, 0, 1);
    }
    private static void ResetActivitySelection(TaskInstance task)
    {
        task.Dungeon!.VariantId="default";task.Settings.AllowActivityItems=false;task.Settings.AllowPointCurrency=false;
        if(task.Dungeon.StageId==372070188) task.Settings.DoNotClear=false;
    }
    private void BuildDungeonFields(StackPanel panel, TaskInstance task, TextBlock target)
    {
        var selection = task.Dungeon!;
        var family = catalog.Families.Single(f => f.Id == selection.FamilyId);
        var region = family.Regions.Single(r => r.Id == selection.RegionId);
        var stage = region.Stages.Single(s => s.Id == selection.StageId);
        void Edited() { MarkDirty(); UpdateSummary(task); target.Text = DungeonSummary(task); RefreshMonitor(); }
        void Rebuild() { Edited(); RenderPage(); }
        var choices = new List<FrameworkElement>();
        void Choice<T>(string label, IEnumerable<T> items, T current, Action<T> changed) where T : class
        {
            var combo = new ComboBox { ItemsSource = items, SelectedItem = current, MaxDropDownHeight = 330 };
            combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is not T next || ReferenceEquals(next, current)) return; if (!EditsValid()) { combo.SelectedItem = current; return; } changed(next); Rebuild(); };
            choices.Add(Field(label, combo));
        }
        Choice("功能", catalog.Families, family, next => { selection.FamilyId = next.Id; selection.RegionId = next.Regions[0].Id; selection.StageId = next.Regions[0].Stages[0].Id; ResetActivitySelection(task); });
        Choice("大图 / 分组", family.Regions, region, next => { selection.RegionId = next.Id; selection.StageId = next.Stages[0].Id; ResetActivitySelection(task); });
        Choice("小图 / 关卡", region.Stages, stage, next => { selection.StageId = next.Id; ResetActivitySelection(task); });
        var variants=ActivityExecutionCatalog.Choices(stage.Id);
        if(variants.Count>1) Choice(stage.Id==371119356?"任务选择":"难度",variants,variants.Single(v=>v.Id==selection.VariantId),next=>selection.VariantId=next.Id);
        var destinations = FormGrid(choices);
        if (choices.Count == 3)
        {
            Grid.SetColumnSpan(choices[2], 2);
            choices[2].Margin = new(0, 0, 0, 8);
        }
        panel.Children.Add(destinations);
        if(stage.Id==371149108)
        {
            var basket=new CheckBox { Content="尝试使用 1 个蟠桃篮领取额外奖励",IsChecked=task.Settings.AllowActivityItems,Margin=new Thickness(0,0,0,15) };
            basket.Click+=(_,_)=>{ task.Settings.AllowActivityItems=basket.IsChecked==true;Edited(); };panel.Children.Add(basket);
        }
        var rule = Text(ConstraintText(stage), 12, false, "AccentBrush");
        rule.LineHeight = 20;
        panel.Children.Add(rule);
        if (stage.OriginalPath.Contains("单刷材料"))
        {
            panel.Children.Add(Text("此关卡只刷材料。", 12, false, "MutedBrush"));
        }
        panel.Children.Add(Divider(14, 14));
        var settings = task.Settings;
        var repeatLabels = new[] { "固定次数", "按可用次数 / 资源", "持续刷取，手动停止" };
        var modeIds = new[] { "fixed", "available", "manual" };

        var repetition = new ComboBox { ItemsSource = repeatLabels, SelectedIndex = Array.IndexOf(modeIds, settings.RepeatMode) };
        repetition.SelectionChanged += (_, _) => { if (!EditsValid()) { repetition.SelectedIndex = Array.IndexOf(modeIds, settings.RepeatMode); return; } settings.RepeatMode = modeIds[repetition.SelectedIndex]; Rebuild(); };
        var repeat = Field("重复方式", repetition);
        if (settings.RepeatMode == "fixed")
        {
            var count = NumberEditor(settings.RepeatCount, task.InstanceId + ".repeat", value => { settings.RepeatCount = value; Edited(); });
            panel.Children.Add(FormGrid([repeat, Field("计划刷取次数", count)]));
        }
        else
        {
            panel.Children.Add(repeat);
            var hint = Text(settings.RepeatMode == "available" ? "按存档中的剩余次数和资源刷取。" : "可持续刷取，直到手动停止或资源用完。", 11, false, "MutedBrush");
            hint.Margin = new(0, 0, 0, 16);
            panel.Children.Add(hint);
        }
        var switches = new WrapPanel();
        if (!DungeonExecutionCatalog.IsSpiral(DungeonExecutionCatalog.Find(task)))
        {
            var noClear = new CheckBox { IsEnabled=stage.Id!=372070188, Content = "不通关", IsChecked = settings.DoNotClear, Margin = new Thickness(0, 0, 24, 15) };
            noClear.Click += (_, _) => { settings.DoNotClear = noClear.IsChecked == true; Edited(); };
            switches.Children.Add(noClear);
        }
        var currency = new CheckBox { IsEnabled=DungeonPointCosts.Supports(DungeonExecutionCatalog.Find(task)!) || settings.AllowPointCurrency, Content = "允许点券刷图", IsChecked = settings.AllowPointCurrency, Margin = new Thickness(0, 0, 0, 15) };
        currency.Click += (_, _) => { if (!EditsValid()) { currency.IsChecked = settings.AllowPointCurrency; return; } settings.AllowPointCurrency = currency.IsChecked == true; Rebuild(); };
        switches.Children.Add(currency);
        panel.Children.Add(switches);
        var pointHint=Text(DungeonPointCosts.Hint(DungeonExecutionCatalog.Find(task)),11,false,"MutedBrush");pointHint.Margin=new Thickness(0,0,0,15);panel.Children.Add(pointHint);
        var timing = Columns(new GridLength(1, GridUnitType.Star), new GridLength(10), new GridLength(1, GridUnitType.Star));
        var settlement = new StackPanel(); settlement.Children.Add(Text("结算间隔 ms", 11, false, "MutedBrush")); settlement.Children.Add(NumberEditor(settings.SettlementDelayMs, task.InstanceId + ".settlement", value => { settings.SettlementDelayMs = value; Edited(); }));
        var between = new StackPanel(); between.Children.Add(Text("轮间等待 ms", 11, false, "MutedBrush")); between.Children.Add(NumberEditor(settings.BetweenRoundsMs, task.InstanceId + ".between", value => { settings.BetweenRoundsMs = value; Edited(); }, 0));
        Add(timing, settlement, 0); Add(timing, between, 2); panel.Children.Add(timing);
        var resources = new StackPanel();
        if (!DungeonExecutionCatalog.IsSpiral(DungeonExecutionCatalog.Find(task)))
        {
            resources.Children.Add(Text("保留体力", 12, false, "MutedBrush"));
            resources.Children.Add(NumberEditor(settings.ReserveStamina, task.InstanceId + ".reserve", value => { settings.ReserveStamina = value; Edited(); }, 0));
        }
        resources.Children.Add(Text("本任务点券支出上限", 12, false, "MutedBrush")); resources.Children.Add(NumberEditor(settings.PointBudget, task.InstanceId + ".points", value => { settings.PointBudget = value; Edited(); }, 0));
        var warning = Text("优先使用免费次数。开启点券后，请设置此任务的支出上限。", 11, false, "MutedBrush"); warning.Margin = new Thickness(0, 0, 0, 15); resources.Children.Add(warning);
        resources.Children.Add(Text("资源不足时", 12, false, "MutedBrush"));
        var insufficient = new ComboBox { ItemsSource = new[] { "跳过当前任务，继续下一项", "停止整份方案" }, SelectedIndex = settings.OnInsufficient == "skip" ? 0 : 1, Margin = new Thickness(0, 0, 0, 16) };
        insufficient.SelectionChanged += (_, _) => { settings.OnInsufficient = insufficient.SelectedIndex == 0 ? "skip" : "stop"; Edited(); }; resources.Children.Add(insufficient);
        var policy = new Expander { Header = "资源与预算", Content = resources, IsExpanded = settings.AllowPointCurrency, Margin = new Thickness(0, 2, 0, 15) }; policy.SetResourceReference(Control.ForegroundProperty, "TextBrush"); panel.Children.Add(policy);
        var evidence = new Expander { Header = "原版关卡位置", Margin = new Thickness(0, 6, 0, 0), FontSize = 11 };
        evidence.SetResourceReference(Control.ForegroundProperty, "MutedBrush");
        evidence.Content = Text(string.Join(" › ", stage.OriginalPath) + "\n" + stage.OriginalName , 11, false, "MutedBrush"); panel.Children.Add(evidence);
    }
    private void OpenAccount(object sender, RoutedEventArgs e)
    { if (!EditsValid()) return; page = "account"; RenderPage(); }
}

