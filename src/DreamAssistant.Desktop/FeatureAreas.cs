using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private string routineGroup = "普通任务";
    private string routineQuery = "";
    private string inventoryGroup = "道具背包";
    private string companionGroup = "捕捉宠物";
    private StackPanel? routineItems;
    private string? catalogCaptureTarget;

    private void RenderRoutineHub()
    {
        var root = PageLayout("日常任务", "浏览日常项目与本地推衍工具，可查看配置或加入方案");
        var content = new Grid();
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var template = Columns(new GridLength(52), new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var icon = new System.Windows.Shapes.Path
        {
            Style = Resource<Style>("Glyph"), Width = 20, Height = 20,
            Data = Geometry.Parse("M4 3H20V21H4Z M8 1V5 M16 1V5 M4 8H20 M8 14L11 17 16 12")
        };
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        var stamp = new Border { Width = 38, Height = 38, CornerRadius = new(8), Child = icon, HorizontalAlignment = HorizontalAlignment.Left };
        stamp.SetResourceReference(Border.BackgroundProperty, "TintBrush");
        Add(template, stamp, 0);
        var templateText = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        templateText.Children.Add(Text("日常方案", 15, true));
        var templateHint = Text("导入商店、联盟贡献等非战斗任务，按需勾选。", 12, false, "MutedBrush");
        templateHint.Margin = new(0, 4, 0, 0);
        templateText.Children.Add(templateHint);
        Add(template, templateText, 1);
        var create = Button("导入日常方案", () => ImportTemplate(false));
        create.Style = Resource<Style>("AccentTintButton");
        create.Margin = new(0);
        create.VerticalAlignment = VerticalAlignment.Center;
        var quickButtons=new WrapPanel {VerticalAlignment=VerticalAlignment.Center};
        quickButtons.Children.Add(Button("一键日常",ShowQuickDaily,true));
        quickButtons.Children.Add(create);
        Add(template, quickButtons, 2);
        var templateCard = Card(template, new Thickness(18, 13, 18, 13));
        templateCard.Margin = new(0, 0, 0, 12);
        Add(content, templateCard, 0);
        var groups = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (string label in new[] { "普通任务", "活动任务", "生存推衍", "九转炼丹", "悬赏任务", "联盟增益", "次数重置", "方案任务库" })
        {
            var chip = TabButton(label, () => { if (!EditsValid()) return; routineGroup = label; RenderPage(); }, routineGroup == label);
            chip.Padding = new Thickness(11, 7, 11, 7); chip.Margin = new Thickness(0, 0, 7, 8); groups.Children.Add(chip);
        }
        Add(content, groups, 0, 1);
        var search = new TextBox { Text = routineQuery, Tag = "搜索日常名称…", Margin = new Thickness(0, 0, 0, 12) };
        UiProps.SetIconData(search, UiProps.Search);
        search.TextChanged += (_, _) => { routineQuery = search.Text; RefreshRoutineItems(); };
        if (routineGroup is not ("生存推衍" or "九转炼丹")) Add(content, search, 0, 2);
        routineItems = new StackPanel(); Add(content, Scroll(routineItems), 0, 3); Add(root, content, 0, 1); RefreshRoutineItems();
    }
    private void RefreshRoutineItems()
    {
        if (routineItems is null || page != "routine") return;
        routineItems.Children.Clear();
        if (routineGroup is "生存推衍" or "九转炼丹")
        {
            routineItems.Children.Add(routineGroup == "生存推衍" ? BuildSurvivalPreviewPane() : BuildAlchemyPreviewPane());
            return;
        }
        var items = new List<FrameworkElement>();
        if (routineGroup is "方案任务库" or "悬赏任务")
        {
            if (routineGroup=="悬赏任务" && "悬赏列表 普通悬赏 神域悬赏".Contains(routineQuery,StringComparison.OrdinalIgnoreCase))
            {
                var open=Button("悬赏列表与批量设置",()=>ShowWantedBoard(),true);
                open.Margin=new Thickness(0,0,0,12);
                open.HorizontalAlignment=HorizontalAlignment.Left;
                routineItems.Children.Add(open);
            }
            var recipes = catalog.Tasks.Where(t => t.Id != "RCP-007" && (routineGroup == "方案任务库" || t.Id is "RCP-017" or "RCP-018"));
            foreach (var definition in recipes.Where(t => t.Name.Contains(routineQuery, StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.OriginalOrder))
            {
                var flow=DailyExecutionCatalog.Find(definition.Create());
                var text = DailyExecutionCatalog.IsPrepared(definition.Create())?DailyHint(definition.Create()):flow is not null? $"包含 {flow.Steps.Count} 项操作。" : "查看此任务的设置。";
                items.Add(LibraryCard(definition.Name, "日常任务 · " + definition.Group, text, "配置并加入", () => EditRecipe(definition), () => EditRecipe(definition, true)));
            }
            if (routineGroup == "悬赏任务")
            {
                foreach (string name in new[] { "日常任务", "支线任务" }.Where(n => n.Contains(routineQuery, StringComparison.OrdinalIgnoreCase)))
                    items.Add(LibraryCard(name,"接取 → 完成 → 交付","打开任务列表，即可管理接取和交付。","读取任务列表",()=>_ = ShowQuestTasksAsync(name=="日常任务"?"daily":"side"),()=>_ = ShowQuestTasksAsync(name=="日常任务"?"daily":"side")));
            }
        }
        else
        {
            foreach (var button in catalog.Buttons.Where(b => FeatureOrganization.Locate(b) is var placement && placement.Area == "routine" && placement.Group == routineGroup && b.Name.Contains(routineQuery, StringComparison.OrdinalIgnoreCase)).OrderBy(b => b.OriginalControlId))
            {
                var placement = FeatureOrganization.Locate(button);
                string note = routineGroup switch
                {
                    "活动任务" => "查看活动任务设置。",
                    "次数重置" => "设置重置对应活动的挑战次数。",
                    "联盟增益" => "领取联盟增益，可为额外领取设置贡献预算。",
                    _ => "查看此项目的功能资料。"
                };
                var live=placement.CanQueue?DailyExecutionCatalog.Find(FeatureOrganization.CreateAction(button)):null;
                var draft=placement.CanQueue?FeatureOrganization.CreateAction(button):null;
                bool prepared=draft is not null && DailyExecutionCatalog.IsPrepared(draft);
                if (prepared) note = DailyHint(draft!);
                else if (live is { Steps.Count: 1 })
                    note = button.Name switch
                    {
                        "领取时光之礼" => "领取当前存档可用的时光之礼奖励。",
                        "冒险领取骰子" => "领取本日可用的冒险骰子。",
                        _ => "按当前存档状态执行此项日常任务。"
                    };
                else if (live is not null)
                    note = $"包含 {live.Steps.Count} 项操作。" + (live.Key == "liveness-shortcut" ? "另含两项活跃度任务。" : "");
                items.Add(LibraryCard(button.Name,"单项任务 · "+placement.Group,note,placement.CanQueue?"配置并加入":"查看资料",draft is null?null:()=>{if(prepared)EditDailyOperation(draft,false);else AddToCurrentPlan(draft.Copy());},draft is null?()=>StartUnavailableFeature(button.Name):()=>{if(prepared)EditDailyOperation(draft,true);else StartStandalone(draft);}));
            }
        }
        if (items.Count == 0 && routineItems.Children.Count==0)
        {
            routineItems.Children.Add(Card(Text("没有匹配的日常，试试其他名称或分类。", 13, false, "MutedBrush"))); return;
        }
        routineItems.Children.Add(FormGrid(items));
    }
    private Border LibraryCard(string title, string category, string description, string actionLabel, Action? action, Action startAction)
    {
        var body = new DockPanel();
        var header = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var heading = Text(title, 14, true);
        heading.VerticalAlignment = VerticalAlignment.Center;
        heading.Margin = new(0, 0, 8, 0);
        Add(header, heading, 0);
        Add(header, NeutralPill(Text(category, 11, false, "MutedBrush")), 1);
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        var footer = new StackPanel();
        footer.Children.Add(Divider(10, 9));
        var actions = new WrapPanel();
        var start = Button(action is null ? "查看资料" : readOnlyUseBuild ? "查看设置" : "单独启动", startAction);
        start.Style = Resource<Style>("AccentTintButton");
        start.Padding = new(11, 5, 11, 5);
        start.FontSize = 12;
        start.ToolTip = action is null ? "查看此项目的说明。" : readOnlyUseBuild ? "查看当前任务的设置。" : "运行当前任务。";
        actions.Children.Add(start);
        if (action is not null)
        {
            var add = Button(actionLabel, action);
            add.Padding = start.Padding;
            add.FontSize = start.FontSize;
            actions.Children.Add(add);
        }
        footer.Children.Add(actions);
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        var note = Text(description, 12, false, "MutedBrush");
        note.LineHeight = 19;
        note.Margin = new(0, 6, 0, 0);
        if (description.Length == 0) note.Visibility = Visibility.Collapsed;
        body.Children.Add(note);
        var card = Card(body, new Thickness(16, 13, 16, 12));
        card.Margin = new(0, 0, 0, 12);
        return card;
    }
    private void EditRecipe(TaskDefinition definition, bool runDirect = false)
    {
        if (!EditsValid()) return;
        var task = definition.Create(); task.Enabled = true;
        var dialog = new AppDialog(this, "配置任务 · " + definition.Name, 680);
        var note = Text(runDirect ? "设置完成后即可运行本项。" : "将任务添加到方案「" + Plan.Name + "」。", 12, false, "MutedBrush");
        note.Margin = new Thickness(0, 0, 0, 20); dialog.Body.Children.Add(note);
        BuildRecipeFields(dialog.Body, task, () => { });
        dialog.AddAction("取消", DialogChoice.Cancel);
        void Finish(DialogChoice choice)
        {
            if (!EditsValid() || choice==DialogChoice.Secondary && !CheckDailyTeam(task)) return;
            validator.RequireValid(new RoutinePlan { Tasks = [task] }); dialog.Finish(choice);
        }
        var join = Button("加入执行方案", () => Finish(DialogChoice.Primary), !runDirect); join.Margin = new Thickness(8, 0, 0, 0); join.IsDefault = !runDirect; dialog.Actions.Children.Add(join);
        var run = Button("单独启动", () => Finish(DialogChoice.Secondary), runDirect); run.Margin = new Thickness(8, 0, 0, 0); run.IsDefault = runDirect; dialog.Actions.Children.Add(run);
        dialog.ShowDialog();
        inputErrors.RemoveWhere(k => k.StartsWith(task.InstanceId.ToString(), StringComparison.Ordinal));
        if (dialog.Choice == DialogChoice.Primary) AddToCurrentPlan(task);
        else if (dialog.Choice == DialogChoice.Secondary) StartStandalone(task);
    }
    private void RenderInventory()
    {
        var root = PageLayout("物资管理", "清点背包库存、推算打造材料与核对商城兑换");
        var body = new DockPanel();
        var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (string group in new[] { "道具背包", "装备背包", "羽毛背包", "极限装备", "法宝合成", "商城兑换" })
        {
            var button = TabButton(group == "极限装备" ? "装备打造" : group, () => { if (!EditsValid()) return; inventoryGroup = group; RenderPage(); }, inventoryGroup == group);
            button.Margin = new Thickness(0, 0, 7, 8); tabs.Children.Add(button);
        }
        DockPanel.SetDock(tabs, Dock.Top); body.Children.Add(tabs);
        if (inventoryGroup is "道具背包" or "装备背包" or "羽毛背包")
        {
            body.Children.Add(BuildInventoryPane(inventoryGroup == "装备背包", feathers: inventoryGroup == "羽毛背包"));
            Add(root, body, 0, 1);
            return;
        }
        if (inventoryGroup is "极限装备" or "法宝合成")
        {
            body.Children.Add(BuildCraftingPane(inventoryGroup == "法宝合成"));
            Add(root, body, 0, 1);
            return;
        }
        body.Children.Add(BuildShopPreviewPane());
        Add(root, body, 0, 1);
    }
    private void RenderCompanions()
    {
        var root = PageLayout("宠物坐骑", "按资质与属性筛选宠物坐骑，管理当前档案捕捉条件");
        var body = new DockPanel(); var tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (string group in new[] { "捕捉宠物", "宠物背包", "捕捉坐骑", "坐骑背包" })
        {
            var button = TabButton(group, () => { if (!EditsValid()) return; companionGroup = group; RenderPage(); }, companionGroup == group); tabs.Children.Add(button);
        }
        DockPanel.SetDock(tabs, Dock.Top); body.Children.Add(tabs);
        if (companionGroup is "宠物背包" or "坐骑背包")
        {
            body.Children.Add(BuildCompanionBagPane(companionGroup == "坐骑背包"));
            Add(root, body, 0, 1);
            return;
        }
        var panel = new StackPanel();
        panel.Children.Add(Elevated(BuildCompanionCaptureSettings(companionGroup == "捕捉坐骑"), 20));
        panel.Children.Add(SourceActions("companions", companionGroup));
        body.Children.Add(Scroll(panel)); Add(root, body, 0, 1);
    }

    private UIElement BuildCompanionCaptureSettings(bool mounts)
    {
        var profile = state.ActiveProfile;
        var saved = mounts ? profile.MountCapture : profile.PetCapture;
        var panel = new StackPanel();
        panel.Children.Add(Text(mounts ? "坐骑捕捉条件" : "宠物捕捉条件", 16, true));
        var subtitle = Text("留空项自动跳过，保存后仅作用于当前本地档案", 12, false, "MutedBrush");
        subtitle.Margin = new Thickness(0, 5, 0, 16);
        panel.Children.Add(subtitle);

        string[] targets = ["不限品种", .. CompanionCaptureSettings.Targets(mounts)];
        var target = new ComboBox { ItemsSource = targets, SelectedIndex = Math.Max(0, Array.IndexOf(targets, catalogCaptureTarget ?? saved?.Target)) };
        catalogCaptureTarget=null;
        System.Windows.Automation.AutomationProperties.SetName(target, "目标品种");
        panel.Children.Add(Field("目标品种", target));
        var source = Text("", 12, false, "MutedBrush");
        panel.Children.Add(source);
        void ShowSource()
        {
            var species = CaptureSpecies.Find(target.SelectedItem as string, mounts);
            if (species == null) { source.Text = "选择具体目标可查看捕捉地点、道具和资质范围。"; return; }
            string label = mounts ? species.Name : $"{species.YoungName} → {species.Name}";
            string tool = mounts ? (species.ToolId == 0 ? "普通捕捉" : species.Tool) : "木灵、火灵或紫金葫芦";
            source.Text = $"{label} · {species.Area} · {tool}\n" +
                $"原版地点  {species.OriginalLocation}\n"+CaptureRanges.For(species).Label;
        }
        target.SelectionChanged += (_,_) => ShowSource();
        ShowSource();
        if (!mounts) panel.Children.Add(Text("仅宝宝开启时，背包中无法确定身份的宠物会列为待核。", 12, false, "MutedBrush"));
        var attempts = NumberInput("尝试次数", saved?.Attempts);
        var health = NumberInput("最低生命资质", saved?.Health);
        var attack = NumberInput("最低攻击资质", saved?.Attack);
        var defense = NumberInput("最低防御资质", saved?.Defense);
        var potential = NumberInput("最低潜力", saved?.Potential);
        var bone = NumberInput("最低根骨", saved?.Bone);
        var spirit = NumberInput("最低灵力", saved?.Spirit);
        var baby = new CheckBox { Content = "仅宝宝", IsChecked = saved?.BabyOnly == true };
        if (!mounts)
        {
            baby.VerticalAlignment = VerticalAlignment.Center;
            baby.Margin = new Thickness(4, 8, 0, 0);
            panel.Children.Add(FormGrid([Field("尝试次数", attempts), baby], columns: 3));
        }
        var fields = new List<FrameworkElement>
        {
            Field("最低生命资质", health), Field("最低攻击资质", attack), Field("最低防御资质", defense)
        };
        if (mounts) fields.Insert(0, Field("尝试次数", attempts));
        else fields.AddRange([Field("最低潜力", potential), Field("最低根骨", bone), Field("最低灵力", spirit)]);
        panel.Children.Add(FormGrid(fields, columns: mounts ? 2 : 3));
        var status = Text("", 12, false, "MutedBrush");
        CompanionCaptureSettings? SaveRule()
        {
            if (!EditsValid()) return null;
            if (!TryRead(attempts, out int? count) || count == 0 || !TryRead(health, out int? minHealth) ||
                !TryRead(attack, out int? minAttack) || !TryRead(defense, out int? minDefense) ||
                !TryRead(potential, out int? minPotential) || !TryRead(bone, out int? minBone) || !TryRead(spirit, out int? minSpirit))
            {
                status.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
                status.Text = "尝试次数须为正整数，其余条件可填写非负整数。";
                return null;
            }

            string? species = target.SelectedIndex > 0 ? (string)target.SelectedItem : null;
            var settings = mounts ? new CompanionCaptureSettings(count, minHealth, minAttack, minDefense, Target: species)
                : new CompanionCaptureSettings(count, minHealth, minAttack, minDefense, minPotential, minBone, minSpirit, baby.IsChecked == true, species);
            var previous = mounts ? profile.MountCapture : profile.PetCapture;
            if (mounts) profile.MountCapture = settings; else profile.PetCapture = settings;
            if (TrySave())
            {
                status.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
                (mounts ? mountBagFilters : petBagFilters).ApplyProfile = profile.ProfileId;
                status.Text = "已保存，打开对应背包即可核对。";
                return settings;
            }
            else if (mounts) profile.MountCapture = previous;
            else profile.PetCapture = previous;
            return null;
        }
        var save = Button("保存本地捕捉条件", () => SaveRule(), true);
        save.HorizontalAlignment = HorizontalAlignment.Left;
        var actions = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        status.VerticalAlignment = VerticalAlignment.Center;
        actions.Children.Add(save);
        actions.Children.Add(status);
        panel.Children.Add(actions);
        panel.Children.Add(BuildCaptureActions(mounts,SaveRule));
        return panel;

        static TextBox NumberInput(string label, int? value)
        {
            var input = new TextBox { Text = value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", MaxLength = 10 };
            input.SetResourceReference(Control.FontFamilyProperty, "MonoFont");
            System.Windows.Automation.AutomationProperties.SetName(input, label);
            return input;
        }

        static bool TryRead(TextBox input, out int? value)
        {
            string text = input.Text.Trim();
            value = null;
            if (text.Length == 0) return true;
            if (!int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int parsed)) return false;
            value = parsed;
            return true;
        }
    }

    private Border SourceActions(string area, string group)
    {
        var panel = new StackPanel();
        foreach (var button in catalog.Buttons.Where(b => FeatureOrganization.Locate(b) is var p && p.Area == area && p.Group == group).OrderBy(b => b.OriginalControlId))
        {
            var link = Button(button.Name,()=>OpenFeature(button));
            link.Margin = new Thickness(0, 6, 0, 0);
            link.HorizontalAlignment=HorizontalAlignment.Left;
            panel.Children.Add(link);
        }
        var source = Button("查看全部功能资料", () => Go("catalog")); source.Margin = new Thickness(0, 20, 0, 0); source.HorizontalAlignment = HorizontalAlignment.Left; panel.Children.Add(source);
        var reference = Card(new Expander { Header = "原版功能资料", Content = panel }, new Thickness(14, 6, 14, 6));
        reference.Margin = new Thickness(0, 12, 0, 0);
        return reference;
    }
}
