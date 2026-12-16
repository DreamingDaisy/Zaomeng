using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private StackPanel? planRows;
    private Button? selectVisible;
    private ScrollViewer? planScroll;
    private string planFacet = "全部";

    private void Go(string target)
    {
        if (!EditsValid()) return;
        page = target; RenderPage();
    }

    private Button PlannerCommand(string content, string icon, Action action)
    {
        var button = Button(content, action);
        button.Tag = content.Trim('↑', '↓', '▾', ' ');
        button.ContentTemplate = Resource<DataTemplate>("PlannerCommand");
        UiProps.SetIconData(button, icon);
        return button;
    }

    private void RenderDaily()
    {
        var chooser = new StackPanel { Width = 190 };
        chooser.Children.Add(Text("当前执行方案", 11, false, "MutedBrush"));
        planPicker = new ComboBox { ItemsSource = state.ActiveProfile.Plans, DisplayMemberPath = "Name", SelectedItem = Plan, Margin = new Thickness(0, 7, 0, 0) };
        planPicker.SelectionChanged += (_, _) =>
        {
            if (planPicker?.SelectedItem is not RoutinePlan next || next.PlanId == Plan.PlanId) return;
            if (!TrySave()) { planPicker.SelectedItem = Plan; return; }
            state.ActiveProfile.ActivePlanId = next.PlanId;
            selectedTask = null; dailyQuery = ""; onlyEnabled = false; planFacet = "全部";
            MarkDirty(); TrySave(); RenderPage();
        };
        chooser.Children.Add(planPicker);
        var root = PageLayout("执行方案", "编排日常与副本执行顺序，展开卡片即可微调参数", chooser);
        var content = new Grid();
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });

        if (lastRemoval?.PlanId == Plan.PlanId)
        {
            var undoRow = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
            var notice = Text($"已删除 {lastRemoval.Items.Count} 项任务", 12, false, "MutedBrush"); notice.VerticalAlignment = VerticalAlignment.Center; Add(undoRow, notice, 0);
            Add(undoRow, Button("撤销", RestoreLastRemoval), 1);
            var banner = Card(undoRow, new Thickness(12)); banner.Margin = new Thickness(0, 0, 0, 12); Add(content, banner, 0);
        }
        var shortcuts = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        shortcuts.Children.Add(Button("＋ 日常任务", () => { routineGroup = "方案任务库"; Go("routine"); }, true));
        shortcuts.Children.Add(Button("＋ 副本刷取", () => Go("farming")));
        var dailyImport = Button("导入日常方案", () => ImportTemplate(false));
        dailyImport.ToolTip = "新建非战斗方案，包含神秘商店、联盟贡献、签到和领奖等任务。保留当前方案。";
        shortcuts.Children.Add(dailyImport);
        var fullImport = Button("导入全部活动", () => ImportTemplate(true));
        fullImport.ToolTip = "按完整模板新建方案，包含日常、对战及副本任务。保留当前方案。";
        shortcuts.Children.Add(fullImport);
        var management = PlannerCommand("方案操作 ▾", "M1 2 L5 6 9 2", () => { });
        management.Click += (_, _) => ShowPlanMenu(management); shortcuts.Children.Add(management);
        Add(content, shortcuts, 0, 1);

        var filters = new StackPanel();
        var facets = new WrapPanel { Margin = new Thickness(0, 0, 0, 9) };
        foreach (string label in new[] { "全部", "日常任务", "副本刷取" })
        {
            string next = label;
            int count = label == "全部" ? Plan.Tasks.Count : Plan.Tasks.Count(t => FeatureOrganization.TaskGroup(t) == label);
            var chip = TabButton(label + "  " + count, () => { if (!EditsValid()) return; planFacet = next; RenderPage(); }, planFacet == label);
            chip.Padding = new Thickness(11, 7, 11, 7); facets.Children.Add(chip);
        }
        filters.Children.Add(facets);
        var searchRow = Columns(new GridLength(1, GridUnitType.Star), new GridLength(12), GridLength.Auto, new GridLength(10), GridLength.Auto);
        var search = new TextBox { Text = dailyQuery, Tag = "搜索任务或目标地图…", MinWidth = 110 };
        UiProps.SetIconData(search, UiProps.Search);
        search.TextChanged += (_, _) => { if (!EditsValid()) return; dailyQuery = search.Text; RefreshTasks(); };
        Add(searchRow, search, 0);
        var enabled = new CheckBox { Content = "只看已勾选", IsChecked = onlyEnabled, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        enabled.Click += (_, _) => { if (!EditsValid()) { enabled.IsChecked = onlyEnabled; return; } onlyEnabled = enabled.IsChecked == true; RefreshTasks(); };
        var selection = new StackPanel { Orientation = Orientation.Horizontal };
        selectVisible = Button("全选", () =>
        {
            if (!EditsValid()) return;
            var targets = VisibleTasks().Where(t => !DailyExecutionCatalog.IsLocalSurvival(t)).ToList();
            if (targets.Count == 0) return;
            bool check = targets.Any(t => !t.Enabled);
            foreach (var task in targets) task.Enabled = check;
            MarkDirty();
            RefreshTasks();
        });
        selectVisible.MinWidth = 82;
        selectVisible.Margin = new Thickness(0, 0, 12, 0);
        selection.Children.Add(selectVisible);
        selection.Children.Add(enabled);
        Add(searchRow, selection, 2);
        var batch = PlannerCommand("批量 ▾", "M1 2 L5 6 9 2", () => { }); batch.Margin = new Thickness(0);
        batch.Click += (_, _) =>
        {
            var menu = BuildBatchMenu();
            menu.PlacementTarget = batch; menu.IsOpen = true;
        };
        Add(searchRow, batch, 4); filters.Children.Add(searchRow);
        filters.Margin = new Thickness(0, 0, 0, 12); Add(content, filters, 0, 2);
        planRows = new StackPanel(); planScroll = Scroll(planRows); Add(content, planScroll, 0, 3);
        Add(root, content, 0, 1); RefreshTasks();
    }

    private ContextMenu NewMenu()
    {
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.SetResourceReference(Control.BackgroundProperty, "CardBrush");
        menu.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        return menu;
    }
    private static void MenuAction(ContextMenu menu, string label, Action action, bool enabled = true)
    { var item = new MenuItem { Header = label, IsEnabled = enabled }; item.Click += (_, _) => action(); menu.Items.Add(item); }
    private void ShowPlanMenu(Button anchor)
    {
        var menu = NewMenu();
        MenuAction(menu, "新建空白方案", () => CreatePlan(false));
        MenuAction(menu, "复制当前方案", () => CreatePlan(true));
        MenuAction(menu, "重命名", RenamePlan);
        menu.Items.Add(new Separator());
        MenuAction(menu, "导入方案…", ImportPlan); MenuAction(menu, "导出当前方案…", ExportPlan);
        menu.PlacementTarget = anchor; menu.IsOpen = true;
    }
    private IEnumerable<TaskInstance> VisibleTasks() => Plan.Tasks.Where(t =>
        (planFacet == "全部" || FeatureOrganization.TaskGroup(t) == planFacet) && (!onlyEnabled || t.Enabled && !DailyExecutionCatalog.IsLocalSurvival(t)) &&
        (TaskLabel(t) + Summary(t)).Contains(dailyQuery, StringComparison.OrdinalIgnoreCase));
    private void RefreshTasks(bool revealSelected = false)
    {
        if (planRows is null || page != "daily") return;
        double offset = planScroll?.VerticalOffset ?? 0;
        planRows.Children.Clear(); rowSummaries.Clear();
        var visible = VisibleTasks().ToList();
        if (selectVisible != null)
        {
            var targets = visible.Where(t => !DailyExecutionCatalog.IsLocalSurvival(t)).ToList();
            selectVisible.IsEnabled = targets.Count > 0;
            selectVisible.Content = targets.Count > 0 && targets.All(t => t.Enabled) ? "取消全选" : "全选";
            selectVisible.ToolTip = $"仅影响当前筛选结果中的 {targets.Count} 项可勾选任务";
        }
        Border? selectedCard = null;
        if (visible.Count == 0)
        {
            bool newPlan = Plan.Tasks.Count == 0;
            var hint = Text(newPlan ? "可导入日常方案或全部活动，也可以逐项添加任务。" :
                "换个关键词或分类，或关闭「只看已勾选」。", 12, false, "MutedBrush");
            var empty = Placeholder(newPlan ? "从一份日常开始，也可以只刷材料。" : "没有符合筛选条件的任务",
                hint, "M5 3H9 M15 3H19V22H5V3 M9 1H15V5H9Z M8 11L10 13 14 9 M8 17H16");
            var action = newPlan ? Button("创建日常方案", () => ImportTemplate(false), true)
                : Button("清除筛选", () => { if (!EditsValid()) return; planFacet = "全部"; dailyQuery = ""; onlyEnabled = false; RenderPage(); });
            action.HorizontalAlignment = HorizontalAlignment.Center;
            action.Margin = new(0);
            empty.Children.Add(action);
            planRows.Children.Add(Card(empty, new(20, 46, 20, 46)));
        }
        foreach (var task in visible)
        {
            bool expanded = selectedTask?.InstanceId == task.InstanceId;
            var body = new StackPanel();
            var header = Columns(GridLength.Auto, new GridLength(30), new GridLength(1, GridUnitType.Star), GridLength.Auto);
            var index = NeutralPill(MonoText((Plan.Tasks.IndexOf(task) + 1).ToString("00"), 12, true, expanded ? "AccentBrush" : "MutedBrush"));
            index.Margin = new(0, 0, 14, 0);
            Add(header, index, 0);
            bool localSurvival = DailyExecutionCatalog.IsLocalSurvival(task);
            var on = new CheckBox { IsChecked = !localSurvival && task.Enabled, IsEnabled = !localSurvival,
                VerticalAlignment = VerticalAlignment.Center, ToolTip = localSurvival ? "在生存推衍页使用" : "勾选此任务" };
            on.Click += (_, _) => { if (!EditsValid()) { on.IsChecked = task.Enabled; return; } task.Enabled = on.IsChecked == true; MarkDirty(); RefreshTasks(); };
            Add(header, on, 1);
            var labels = new StackPanel { Margin = new Thickness(0, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center };
            var heading = new WrapPanel();
            var title = Text(TaskLabel(task), 15, true);
            title.VerticalAlignment = VerticalAlignment.Center;
            title.Margin = new(0, 0, 10, 0);
            heading.Children.Add(title);
            heading.Children.Add(Pill(Text(FeatureOrganization.TaskGroup(task), 11, false, "AccentBrush")));
            labels.Children.Add(heading);
            var summary = MonoText(Summary(task));
            summary.Margin = new(0, 5, 0, 0);
            labels.Children.Add(summary);
            rowSummaries[task.InstanceId] = summary;
            Add(header, labels, 2);
            var expand = PlannerCommand(expanded ? "收起 ↑" : "设置 ↓", expanded ? "M1 6 L5 2 9 6" : "M1 2 L5 6 9 2", () => { if (!EditsValid()) return; selectedTask = expanded ? null : task; RefreshTasks(!expanded); });
            if (expanded) expand.Style = Resource<Style>("AccentTintButton");
            expand.Margin = new Thickness(0); expand.Padding = new Thickness(12, 6, 12, 6); expand.VerticalAlignment = VerticalAlignment.Center; Add(header, expand, 3);
            body.Children.Add(header);
            if (expanded)
            {
                body.Children.Add(Divider(13, 14));
                if (localSurvival) body.Children.Add(Button("打开本地推衍", () => { routineGroup = "生存推衍"; Go("routine"); }, true));
                else if (task.Kind == "dungeon") BuildPlanDungeonEditor(body, task);
                else if (task.Kind == "daily") BuildRecipeFields(body, task, () => { MarkDirty(); UpdateSummary(task); });
                else
                {
                    BuildDailyOptions(body,task,()=>{MarkDirty();UpdateSummary(task);});
                }
                body.Children.Add(Divider());
                var bar = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
                var tools = new WrapPanel();
                var up = PlannerCommand("↑ 上移", "M5 11 V1 M1 5 L5 1 9 5", () => MoveTask(-1)); up.IsEnabled = Plan.Tasks.IndexOf(task) > 0; tools.Children.Add(up);
                var down = PlannerCommand("↓ 下移", "M5 1 V11 M1 7 L5 11 9 7", () => MoveTask(1)); down.IsEnabled = Plan.Tasks.IndexOf(task) < Plan.Tasks.Count - 1; tools.Children.Add(down);
                tools.Children.Add(Button("复制", () => { if (!EditsValid() || Plan.Tasks.Count >= 500) return; var copy = task.Copy(); Plan.Tasks.Insert(Plan.Tasks.IndexOf(task) + 1, copy); selectedTask = copy; MarkDirty(); RenderPage(); }));
                Add(bar, tools, 0);
                var remove = Button("移出方案", () => { if (!EditsValid()) return; Plan.Tasks.Remove(task); selectedTask = null; MarkDirty(); RenderPage(); });
                remove.Style = Resource<Style>("DangerTintButton");
                remove.Margin = new(0);
                Add(bar, remove, 1);
                body.Children.Add(bar);
            }
            var card = Card(body, new(16, 12, 16, 12)); card.Margin = new(0, 0, 4, 10);
            if (expanded) { card.SetResourceReference(Border.BorderBrushProperty, "TintBorderBrush"); selectedCard = card; }
            planRows.Children.Add(card);
        }
        if (revealSelected && selectedCard is not null && planScroll is not null)
        {
            UpdateLayout(); planScroll.ScrollToVerticalOffset(selectedCard.TranslatePoint(new Point(0, 0), planRows).Y);
        }
        else planScroll?.ScrollToVerticalOffset(offset);
        RefreshFooter();
    }
    private void ImportTemplate(bool allActivities)
    {
        if (!EditsValid()) return;
        var profile = state.ActiveProfile;
        if (profile.Plans.Count >= 100) { Notice("已有 100 个方案，请先整理后再导入。"); return; }
        if (!TrySave()) return;
        var plan = allActivities ? DailyExecutionCatalog.CreateCurrentTemplate(catalog)
                                 : DailyExecutionCatalog.CreateNonCombatTemplate(catalog);
        string title = allActivities ? "全部活动" : "日常方案";
        plan.Name = title;
        for (int suffix = 2; profile.Plans.Any(p => p.Name == plan.Name); suffix++)
            plan.Name = $"{title} {suffix}";
        var previous = profile.ActivePlanId;
        profile.Plans.Add(plan);
        profile.ActivePlanId = plan.PlanId;
        if (!TrySave())
        {
            profile.ActivePlanId = previous;
            profile.Plans.Remove(plan);
            return;
        }
        selectedTask = null; dailyQuery = ""; onlyEnabled = false; planFacet = "全部";
        page = "daily"; RenderPage();
        LogLocal($"已导入「{plan.Name}」，共 {plan.Tasks.Count} 项，请按需勾选。");
    }
    private void AddToCurrentPlan(TaskInstance task)
    {
        if (!EditsValid() || Plan.Tasks.Count >= 500) return;
        validator.RequireValid(new RoutinePlan { Tasks = [task] });
        task.Enabled = true; Plan.Tasks.Add(task); selectedTask = task;
        planFacet = "全部"; dailyQuery = ""; onlyEnabled = false;
        MarkDirty(); LogLocal("已加入执行方案：" + TaskLabel(task)); page = "daily"; RenderPage();
        Dispatcher.BeginInvoke(new Action(() => RefreshTasks(true)));
    }

    private FrameworkElement Field(string label, UIElement input)
    {
        var field = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        field.Children.Add(Text(label, 11, false, "MutedBrush"));
        if (input is FrameworkElement element) element.Margin = new Thickness(0, 7, 0, 8);
        field.Children.Add(input); return field;
    }
    private static Grid FormGrid(IEnumerable<FrameworkElement> fields, int columns = 2)
    {
        var grid = new Grid();
        for (int col = 0; col < columns; col++) grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        int i = 0;
        foreach (var field in fields)
        {
            if (i % columns == 0) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            field.Margin = new Thickness(0, 0, i % columns == columns - 1 ? 0 : 12, field.Margin.Bottom);
            Add(grid, field, i % columns, i / columns); i++;
        }
        return grid;
    }
    private FrameworkElement RohanPicker(ComboBox target,ComboBox tier)
    {
        var strip=new WrapPanel {Margin=new Thickness(0,5,0,6)};
        strip.Children.Add(Text("按实际关卡选  ",12,true));
        var routes=DailyExecutionCatalog.RohanChoices(catalog.Task("RCP-020")).ToList();
        foreach(var group in routes.GroupBy(r=>r.Mode).OrderBy(g=>g.Key))
        {
            var menu=new ContextMenu();
            var button=Button(new[]{"一阶","二阶","三阶"}[group.Key]+$" · {group.Count()} ▾",()=>menu.IsOpen=true);
            button.Padding=new(8,3,8,3);
            button.ContextMenu=menu;
            menu.PlacementTarget=button;
            menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;
            foreach(var row in group)
            {
                var item=new MenuItem {Header=row.Map.Name,InputGestureText=$"Lv.{RohanLevels.For(row.Map.MapId)}",ToolTip=$"关卡编号 {row.Map.MapId} · 本地配置等级"};
                item.Click+=(_,_)=>{
                    target.SelectedValue=row.Target;
                    if(target.SelectedValue is int current && current==row.Target)tier.SelectedValue=row.Mode;
                };
                menu.Items.Add(item);
            }
            strip.Children.Add(button);
        }
        var data=shownResourceContext is {} context && context==AccountState.ResourceContext && context.Save==resourceReadback?.Save ?
            resourceReadback : null;
        strip.Children.Add(Text(DailyExecutionCatalog.RohanQuota(data),12,false,"MutedBrush"));
        foreach(FrameworkElement child in strip.Children)child.VerticalAlignment=VerticalAlignment.Center;
        return strip;
    }
    private void BuildRecipeFields(StackPanel panel, TaskInstance task, Action changed)
    {
        var definition = catalog.Task(task.DefinitionId);
        var fields = new List<FrameworkElement>();
        var route=Text(DailyExecutionCatalog.RouteHint(task)??"",11,false,"AccentBrush");
        ComboBox? tier=null,rohanTarget=null;
        bool adjustingTier=false;
        FrameworkElement? repeat=null;
        void Edited()
        {
            changed();route.Text=DailyExecutionCatalog.RouteHint(task)??"";
            if (repeat!=null) repeat.IsEnabled=!DailyExecutionCatalog.FixedRounds(task);
        }
        foreach (var field in definition.Fields.Where(f => f.Key != "enabled"))
        {
            UIElement input;
            if (field.Type == "choice")
            {
                var choice = new ComboBox { ItemsSource = DailyExecutionCatalog.DisplayChoices(task,field), SelectedValuePath = "Index", SelectedValue = task.Values[field.Key], MaxDropDownHeight = 330, ItemContainerStyle = Resource<Style>("ChoiceItemStyle") };
                if (task.DefinitionId=="RCP-020" && field.Key=="mode") tier=choice;
                if (task.DefinitionId=="RCP-020" && field.Key=="target") rohanTarget=choice;
                choice.SelectionChanged += (_, _) =>
                {
                    if (adjustingTier) return;
                    if (choice.SelectedItem is not ChoiceOption option || !option.IsSelectable) return;
                    if (!EditsValid()) { choice.SelectedValue = task.Values[field.Key]; return; }
                    task.Values[field.Key] = option.Index;
                    if (tier!=null && field.Key=="target")
                    {
                        adjustingTier=true;
                        tier.ItemsSource=DailyExecutionCatalog.DisplayChoices(task,definition.Fields.Single(f=>f.Key=="mode"));
                        tier.SelectedValue=task.Values["mode"];
                        adjustingTier=false;
                    }
                    Edited();
                };
                input = choice;
            }
            else input = NumberEditor(task.Values[field.Key], task.InstanceId + "." + field.Key, value => { task.Values[field.Key] = value; Edited(); }, trackDirty: false);
            if(field.Key=="count" && input is FrameworkElement editor)
            {
                repeat=editor;editor.IsEnabled=!DailyExecutionCatalog.FixedRounds(task);
            }
            fields.Add(Field(field.Label, input));
        }
        if (fields.Count > 0) panel.Children.Add(FormGrid(fields));
        if(rohanTarget!=null && tier!=null)panel.Children.Add(RohanPicker(rohanTarget,tier));
        if(route.Text.Length>0){route.Margin=new Thickness(0,12,0,0);panel.Children.Add(route);}
        BuildDailyOptions(panel,task,changed);
    }
    private void BuildPlanDungeonEditor(StackPanel panel, TaskInstance task)
    {
        var selection = task.Dungeon!; var settings = task.Settings;
        var family = catalog.Families.Single(f => f.Id == selection.FamilyId);
        var region = family.Regions.Single(r => r.Id == selection.RegionId);
        var stage = region.Stages.Single(s => s.Id == selection.StageId);
        void Edited() { MarkDirty(); UpdateSummary(task); }
        FrameworkElement Choice<T>(string label, IEnumerable<T> items, T current, Action<T> change) where T : class
        {
            var combo = new ComboBox { ItemsSource = items, SelectedItem = current, MaxDropDownHeight = 330 };
            combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is not T next || ReferenceEquals(next, current)) return; if (!EditsValid()) { combo.SelectedItem = current; return; } change(next); Edited(); RefreshTasks(); };
            return Field(label, combo);
        }
        panel.Children.Add(FormGrid([
            Choice("功能", catalog.Families, family, next => { selection.FamilyId = next.Id; selection.RegionId = next.Regions[0].Id; selection.StageId = next.Regions[0].Stages[0].Id; ResetActivitySelection(task); }),
            Choice("大图 / 分组", family.Regions, region, next => { selection.RegionId = next.Id; selection.StageId = next.Stages[0].Id; ResetActivitySelection(task); }),
            Choice("小图 / 关卡", region.Stages, stage, next => { selection.StageId = next.Id; ResetActivitySelection(task); })
        ], 3));
        var variants=ActivityExecutionCatalog.Choices(stage.Id);
        if(variants.Count>1) panel.Children.Add(Choice(stage.Id==371119356?"任务选择":"难度",variants,variants.Single(v=>v.Id==selection.VariantId),next=>selection.VariantId=next.Id));
        if(stage.Id==371149108)
        {
            var basket=new CheckBox { Content="尝试使用 1 个蟠桃篮领取额外奖励",IsChecked=settings.AllowActivityItems,Margin=new Thickness(0,8,0,15) };
            basket.Click+=(_,_)=>{ settings.AllowActivityItems=basket.IsChecked==true;Edited(); };panel.Children.Add(basket);
        }
        var modeIds = new[] { "fixed", "available", "manual" };
        var mode = new ComboBox { ItemsSource = new[] { "固定次数", "按可用次数 / 资源", "持续刷取，手动停止" }, SelectedIndex = Array.IndexOf(modeIds, settings.RepeatMode) };
        mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex < 0) return; if (!EditsValid()) { mode.SelectedIndex = Array.IndexOf(modeIds, settings.RepeatMode); return; } settings.RepeatMode = modeIds[mode.SelectedIndex]; Edited(); RefreshTasks(); };
        var repeat = NumberEditor(settings.RepeatCount, task.InstanceId + ".repeat", value => { settings.RepeatCount = value; Edited(); }, trackDirty: false);
        repeat.IsEnabled = settings.RepeatMode == "fixed";
        panel.Children.Add(FormGrid([Field("重复方式", mode), Field("计划次数（固定次数时生效）", repeat)]));
        var switches = new WrapPanel { Margin = new Thickness(0, 2, 0, 15) };
        if (DungeonExecutionCatalog.IsSpiral(DungeonExecutionCatalog.Find(task)))
        {
            var clear = Text("通关领奖", 12, false, "MutedBrush");
            clear.Margin = new Thickness(0, 0, 25, 0);
            switches.Children.Add(clear);
        }
        else
        {
            var noClear = new CheckBox { IsEnabled=stage.Id!=372070188, Content = "不通关", IsChecked = settings.DoNotClear, Margin = new Thickness(0, 0, 25, 0) };
            noClear.Click += (_, _) => { settings.DoNotClear = noClear.IsChecked == true; Edited(); }; switches.Children.Add(noClear);
        }
        var points = new CheckBox { IsEnabled=DungeonPointCosts.Supports(DungeonExecutionCatalog.Find(task)!) || settings.AllowPointCurrency, Content = "允许点券刷图", IsChecked = settings.AllowPointCurrency };
        points.Click += (_, _) => { if (!EditsValid()) { points.IsChecked = settings.AllowPointCurrency; return; } settings.AllowPointCurrency = points.IsChecked == true; Edited(); RefreshTasks(); }; switches.Children.Add(points); panel.Children.Add(switches);
        var price = Text(DungeonPointCosts.Hint(DungeonExecutionCatalog.Find(task)), 12, false, "MutedBrush");
        price.Margin = new(0, 0, 0, 12);
        panel.Children.Add(price);
        panel.Children.Add(FormGrid([
            Field("结算间隔 ms", NumberEditor(settings.SettlementDelayMs, task.InstanceId + ".settlement", value => { settings.SettlementDelayMs = value; Edited(); }, trackDirty: false)),
            Field("轮间等待 ms", NumberEditor(settings.BetweenRoundsMs, task.InstanceId + ".between", value => { settings.BetweenRoundsMs = value; Edited(); }, 0, false))
        ]));
        var resources = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var budget = Field("本任务点券支出上限", NumberEditor(settings.PointBudget, task.InstanceId + ".points", value => { settings.PointBudget = value; Edited(); }, 0, false));
        if (DungeonExecutionCatalog.IsSpiral(DungeonExecutionCatalog.Find(task)))
            resources.Children.Add(budget);
        else
            resources.Children.Add(FormGrid([
                Field("保留体力", NumberEditor(settings.ReserveStamina, task.InstanceId + ".reserve", value => { settings.ReserveStamina = value; Edited(); }, 0, false)),
                budget
            ]));
        var insufficient = new ComboBox { ItemsSource = new[] { "跳过当前任务", "停止整份方案" }, SelectedIndex = settings.OnInsufficient == "skip" ? 0 : 1 };
        insufficient.SelectionChanged += (_, _) => { settings.OnInsufficient = insufficient.SelectedIndex == 0 ? "skip" : "stop"; Edited(); };
        resources.Children.Add(Field("资源不足时", insufficient));
        resources.Children.Add(Text("优先使用免费次数。开启点券后，预算按任务累计。", 11, false, "MutedBrush"));
        var expander = new Expander { Header = "资源预算与不足处理", Content = resources, IsExpanded = settings.AllowPointCurrency };
        expander.SetResourceReference(Control.ForegroundProperty, "TextBrush"); panel.Children.Add(expander);
        var note = Text(ConstraintText(stage) + (stage.OriginalPath.Contains("单刷材料") ? " 此关卡只刷材料。" : ""), 11, false, "MutedBrush"); note.Margin = new Thickness(0, 13, 0, 0); panel.Children.Add(note);
    }
}
