using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private sealed class CraftingSelection
    {
        public string Query { get; set; } = "";
        public string Role { get; set; } = "全部角色";
        public string Slot { get; set; } = "";
        public string Suite { get; set; } = "全部套装";
        public uint? RecipeId { get; set; }
        public int VariantIndex { get; set; }
        public string? PreferredFormula { get; set; }
        public string PlannedAttempts { get; set; } = "1";
        public sealed class TreasureGoal
        {
            public HashSet<uint> TargetElements {get;}=[];
            public bool ExactElements {get;set;}
            public string MinimumGrowth {get;set;}="";
        }
        private readonly Dictionary<uint,TreasureGoal> treasureGoals=[];
        public TreasureGoal TreasureFor(uint id)
        {
            if(!treasureGoals.TryGetValue(id,out var goal))treasureGoals[id]=goal=new();
            return goal;
        }
        public HashSet<uint> RequireAll {get;}=[];
        private readonly Dictionary<uint,Dictionary<string,string>> equipmentTargets=[];
        public Dictionary<string,string> TargetsFor(uint? id)
        {
            if(id==null)return [];
            if(!equipmentTargets.TryGetValue(id.Value,out var values))equipmentTargets[id.Value]=values=[];
            return values;
        }
    }

    private readonly CraftingSelection equipmentCrafting = new();
    private readonly CraftingSelection treasureCrafting = new();

    private UIElement BuildCraftingPane(bool treasure)
    {
        inventoryPageContext = AccountState.ResourceContext;
        RefreshInventoryAccess();
        var snapshot = CurrentInventoryView;
        string status = inventoryPageContext is null ? "进入存档后，刷新背包即可核对库存。" :
            crafting ? craftProgress : inventoryMessage != null && !readingResources ? inventoryMessage :
            readingResources ? "正在读取当前存档…" :
            inventoryError ?? (inventoryRefreshNeeded ? "背包可能已变更，请刷新后重新估算。" :
                snapshot is null ? "刷新背包以核对已有材料和灵魂。" :
                $"当前存档 · 读取于 {snapshot.ObservedAt.ToLocalTime():HH:mm:ss}");

        return InventorySurface(MonoText(status, brush: inventoryError is null ? "MutedBrush" : "ErrorBrush"),
            BuildCraftingBrowser(treasure, snapshot));
    }

    private UIElement BuildCraftingBrowser(bool treasure, GameInventoryReadback? snapshot)
    {
        var selection = treasure ? treasureCrafting : equipmentCrafting;
        string kind = treasure ? "treasure" : "equipment";
        var budgetView=treasure ? CraftRun.UsableMaterials(snapshot) : snapshot;
        var recipes = CraftingRecipeCatalog.Recipes.Where(recipe => recipe.Kind == kind).ToArray();
        var search = new TextBox { Text = selection.Query, Tag = "搜索成品、材料或编号" };
        UiProps.SetIconData(search, UiProps.Search);
        AutomationProperties.SetName(search, "搜索配方");
        var count = MonoText("", 12, true, "AccentBrush");
        var badge = Pill(count);
        badge.Margin = new Thickness(0, 10, 0, 8);
        var list = new ListBox { ItemContainerStyle = Resource<Style>("SpacedListItem"), ItemTemplate = Resource<DataTemplate>("RecipeRow") };
        AutomationProperties.SetName(list, "配方列表");
        var details = new StackPanel();
        var catalogPanel = new DockPanel();
        var filters = new StackPanel();
        filters.Children.Add(search);
        if (treasure)
        {
            var roles=new[]{"全部角色"}.Concat(recipes.SelectMany(r=>r.Variants)
                .Select(v=>v.Label.Split(" · ")[0]).Distinct()).ToArray();
            var role=new ComboBox { ItemsSource=roles,SelectedItem=selection.Role,Margin=new(0,8,0,0) };
            AutomationProperties.SetName(role,"法宝材料角色");
            role.ToolTip="按材料装备所属角色筛选配方。";
            role.SelectionChanged+=(_,_)=>{
                if (role.SelectedItem is not string value) return;
                selection.Role=value;
                if (value!="全部角色" && selection.PreferredFormula is string old)
                    selection.PreferredFormula=value+" · "+old.Split(" · ")[^1];
                Populate();
            };
            filters.Children.Add(role);
        }
        else
        {
            var roles = new[] { "全部角色" }.Concat(recipes.Select(recipe => recipe.Role!).Distinct()).ToArray();
            var role = new ComboBox { ItemsSource = roles, SelectedItem = selection.Role };
            AutomationProperties.SetName(role, "适用角色");
            role.SelectionChanged += (_, _) =>
            {
                if (role.SelectedItem is not string value) return;
                selection.Role = value;
                Populate();
            };

            var suiteOptions = new[] { "全部套装" }.Concat(recipes.Select(recipe => recipe.Suite ?? "未归类").Distinct()).ToArray();
            var suite = new ComboBox { ItemsSource = suiteOptions, SelectedItem = selection.Suite };
            AutomationProperties.SetName(suite, "装备套装");
            suite.SelectionChanged += (_, _) =>
            {
                if (suite.SelectedItem is not string value) return;
                selection.Suite = value;
                Populate();
            };

            var slots = new[] { "", "armor", "weapon", "weaponTwo", "ornament" }
                .Select(key => (Key: key, Label: CraftingSlotLabel(key))).ToArray();
            var slot = new ComboBox
            {
                ItemsSource = slots.Select(entry => entry.Label).ToArray(),
                SelectedIndex = Array.FindIndex(slots, entry => entry.Key == selection.Slot)
            };
            AutomationProperties.SetName(slot, "装备部位");
            slot.SelectionChanged += (_, _) =>
            {
                if (slot.SelectedIndex < 0) return;
                selection.Slot = slots[slot.SelectedIndex].Key;
                Populate();
            };
            var pair = FormGrid([role, suite]);
            pair.Margin = new Thickness(0, 8, 0, 8);
            filters.Children.Add(pair);
            filters.Children.Add(slot);
        }
        DockPanel.SetDock(filters, Dock.Top);
        DockPanel.SetDock(badge, Dock.Top);
        catalogPanel.Children.Add(filters);
        catalogPanel.Children.Add(badge);
        catalogPanel.Children.Add(list);

        var columns = WorkbenchSplit(catalogPanel, details, new GridLength(280));

        void ShowSelection()
        {
            details.Children.Clear();
            if (list.SelectedItem is not CraftingRecipe recipe)
            {
                details.Children.Add(Text("没有匹配的配方。", 13, false, "MutedBrush"));
                return;
            }

            if (treasure) selection.VariantIndex=recipe.ResolveFormula(selection.Role,selection.PreferredFormula);
            else if (selection.RecipeId != recipe.Id) selection.VariantIndex = 0;
            selection.RecipeId = recipe.Id;
            var productHeader=new WrapPanel();
            void RefreshProductPicture()
            {
                productHeader.Children.Clear();
                if(recipe.ResultItemId is uint id)AddGearPicture(productHeader,id);
                productHeader.Children.Add(Text(recipe.Name,20,true));
            }
            RefreshProductPicture();
            details.Children.Add(productHeader);
            var tags = new WrapPanel { Margin = new Thickness(0, 6, 0, 14) };
            void AddTag(string label)
            {
                var tag = Pill(Text(label, 12, false, "AccentBrush"));
                tag.Margin = new Thickness(0, 0, 6, 0);
                tags.Children.Add(tag);
            }
            if (treasure)
            {
                tags.Children.Add(Button("对比合成公式",()=>{
                    int? index=CompareFormulas(recipe,selection,snapshot,budgetView);
                    if (index==null) return;
                    selection.PreferredFormula=recipe.Variants[index.Value].Label;
                    ShowSelection();
                }));
                tags.Children.Add(Button("法宝合成说明",ShowTreasureHelp));
            }
            else
            {
                AddTag(recipe.Role!);
                AddTag(CraftingSlotLabel(recipe.Slot!));
                if (recipe.Suite is { } set) AddTag($"{set}套装");
            }
            if(recipe.ResultItemId is uint productId && ItemIconCatalog.Gear(productId) is uint resource)
            {
                AddTag($"图片资源 #{resource}");
                tags.Children.Add(GearPictureControls(RefreshProductPicture));
            }
            details.Children.Add(tags);

            var requirements = new StackPanel();
            var attempts = new TextBox
            {
                Text = selection.PlannedAttempts, MaxLength = 8, Width = 96,
                FontFamily = Resource<FontFamily>("MonoFont")
            };
            AutomationProperties.SetName(attempts, "计划次数");
            var controls = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 10) };
            var plannedLabel = Text("计划次数", 12, false, "MutedBrush");
            plannedLabel.VerticalAlignment = VerticalAlignment.Center;
            plannedLabel.Margin = new Thickness(0, 0, 10, 0);
            controls.Children.Add(plannedLabel);
            controls.Children.Add(attempts);

            void ShowRequirements()
            {
                if (!int.TryParse(selection.PlannedAttempts, NumberStyles.None, CultureInfo.InvariantCulture, out int planned) ||
                    planned is < 1 or > CraftingRecipeCatalog.MaxPlannedAttempts)
                {
                    requirements.Children.Clear();
                    requirements.Children.Add(Text($"请输入 1 到 {CraftingRecipeCatalog.MaxPlannedAttempts:N0} 之间的整数。", 12, false, "ErrorBrush"));
                    return;
                }
                ShowCraftingRequirements(requirements, recipe.Variants[selection.VariantIndex], snapshot, budgetView, planned,treasure);
                if (treasure && selection.PreferredFormula is string expected && expected!=recipe.Variants[selection.VariantIndex].Label)
                    requirements.Children.Add(Text("此法宝没有所选心法，请核对当前配方。",12,true,"AccentBrush"));
            }

            selection.VariantIndex = Math.Clamp(selection.VariantIndex, 0, recipe.Variants.Count - 1);
            if (recipe.Variants.Count > 1)
            {
                var indices=recipe.FormulasFor(treasure ? selection.Role : "全部角色").ToArray();
                var variants = new ComboBox
                {
                    ItemsSource = indices.Select(i=>recipe.Variants[i]).ToArray(),
                    DisplayMemberPath = nameof(CraftingRecipeVariant.Label),
                    SelectedIndex = Array.IndexOf(indices,selection.VariantIndex),
                    MaxDropDownHeight = 330,
                    ItemContainerStyle = Resource<Style>("ChoiceItemStyle")
                };
                AutomationProperties.SetName(variants, "选择配方");
                variants.SelectionChanged += (_, _) =>
                {
                    if (variants.SelectedItem is not CraftingRecipeVariant) return;
                    selection.VariantIndex = indices[variants.SelectedIndex];
                    selection.PreferredFormula=recipe.Variants[selection.VariantIndex].Label;
                    ShowRequirements();
                };
                var variantLabel = Text("选择配方", 12, false, "MutedBrush");
                variantLabel.VerticalAlignment = VerticalAlignment.Center;
                variantLabel.Margin = new Thickness(18, 0, 10, 0);
                controls.Children.Add(variantLabel);
                controls.LastChildFill = true;
                controls.Children.Add(variants);
            }
            attempts.TextChanged += (_, _) => { selection.PlannedAttempts = attempts.Text; ShowRequirements(); };
            details.Children.Add(controls);
            details.Children.Add(requirements);
            details.Children.Add(treasure ? BuildTreasureTarget(recipe, snapshot?.Equipment, selection) :
                BuildEquipmentTarget(recipe.ResultItemId, snapshot?.Equipment, selection));
            if (!readOnlyUseBuild)
            {
                var start = Button(treasure ? "开始合成" : "开始打造", () => { }, true);
                start.IsEnabled = snapshot != null && CanActInventory && ReferenceEquals(CurrentInventoryView, snapshot);
                start.Click += async (_, _) => await RunCraftAsync(recipe, selection, snapshot);
                details.Children.Add(start);
                details.Children.Add(Text("达到目标即停止。未设条件时按次数制作并保留全部产物。", 12, false, "MutedBrush"));
            }
            ShowRequirements();
        }

        void SelectionChanged(object sender, SelectionChangedEventArgs args) => ShowSelection();

        void Populate()
        {
            selection.Query = search.Text;
            var matches = recipes.Where(recipe =>
                (treasure || selection.Role == "全部角色" || recipe.Role == selection.Role || recipe.Role == "通用") &&
                (treasure || selection.Suite == "全部套装" || (recipe.Suite ?? "未归类") == selection.Suite) &&
                (treasure || selection.Slot.Length == 0 || recipe.Slot == selection.Slot) && recipe.MatchesQuery(selection.Query,treasure ? selection.Role : "全部角色") && (!treasure || recipe.FormulasFor(selection.Role).Any())).ToArray();
            var selected = matches.FirstOrDefault(recipe => recipe.Id == selection.RecipeId) ?? matches.FirstOrDefault();
            list.SelectionChanged -= SelectionChanged;
            list.ItemsSource = matches;
            list.SelectedItem = selected;
            if (selected is not null) list.ScrollIntoView(selected);
            list.SelectionChanged += SelectionChanged;
            count.Text = $"{matches.Length:N0} 项";
            ShowSelection();
        }

        search.TextChanged += (_, _) => Populate();
        Populate();
        return columns;
    }

    private static string CraftingSlotLabel(string slot) => slot switch
    {
        "armor" => "防具",
        "weapon" => "第一心法武器",
        "weaponTwo" => "第二心法武器",
        "ornament" => "饰品",
        _ => "全部部位"
    };

    private UIElement BuildTreasureTarget(CraftingRecipe recipe, GameInventoryBag? bag, CraftingSelection selection)
    {
        var range = recipe.TreasureRange!;
        var goal=selection.TreasureFor(recipe.Id);
        string[] names = ["金", "木", "水", "火", "土"];
        var elements = new WrapPanel { IsEnabled = range.HasAllFiveElements };
        var exact = new CheckBox { Content = "完全匹配五行", IsEnabled = range.HasAllFiveElements, IsChecked = goal.ExactElements,
            ToolTip = "勾选后要求五行组合一致，成长率按下限核对。" };
        AutomationProperties.SetName(exact, "完全匹配五行");
        var growth = CraftingTargetInput(goal.MinimumGrowth, "最低成长率");
        var result = Text("", 12, false, "MutedBrush");
        var matches = Text("", 12, false, "MutedBrush");
        var evaluations = CraftingEvaluationList("同款法宝逐件判定");
        for (int i = 0; i < names.Length; i++)
        {
            uint value = (uint)(i + 1);
            var choice = new CheckBox { Content = names[i], Margin = new Thickness(0, 2, 12, 2), IsChecked = goal.TargetElements.Contains(value) };
            AutomationProperties.SetName(choice, "五行" + names[i]);
            choice.Checked += (_, _) => { goal.TargetElements.Add(value); Update(); };
            choice.Unchecked += (_, _) => { goal.TargetElements.Remove(value); Update(); };
            elements.Children.Add(choice);
        }
        var body = new StackPanel();
        string free=bag?.Remaining is int slots ? $"当前装备背包空位 {slots} 格。" : "当前空位未读取。";
        body.Children.Add(Text("原版建议合成前预留至少 4 个背包空位。"+free,12,false,"MutedBrush"));
        body.Children.Add(FormGrid([Field("五行目标", elements), Field("最低成长率", growth)], columns: 2));
        body.Children.Add(exact);
        body.Children.Add(Text("未勾选完全匹配时，命中任一所选五行或达到最低成长率即停。勾选后，五行组合须一致，已填的成长率也须达标。",12,false,"MutedBrush"));
        body.Children.Add(result);
        body.Children.Add(matches);
        body.Children.Add(evaluations);
        exact.Checked += (_, _) => Update();
        exact.Unchecked += (_, _) => Update();
        growth.TextChanged += (_, _) => Update();
        Update();
        return new Expander { Header = "法宝条件预览", Content = body, Margin = new Thickness(0, 6, 0, 10) };

        void Update()
        {
            goal.ExactElements = exact.IsChecked == true;
            goal.MinimumGrowth = growth.Text;
            string bounds = $"配置成长率 {range.MinimumGrowth:0.###}–{range.MaximumGrowth:0.###}";
            uint[] selected = range.HasAllFiveElements ? goal.TargetElements.Order().ToArray() : [];
            string target = !range.HasAllFiveElements ? " · 五行范围未收录" : selected.Length == 0 ? "" :
                $" · 五行目标 {string.Join("、", selected.Select(value => names[value - 1]))}";
            decimal? minimum = null;
            string check = "";
            matches.Text = "";
            evaluations.ItemsSource = null;
            evaluations.Visibility = Visibility.Collapsed;
            if (!string.IsNullOrWhiteSpace(growth.Text))
            {
                if (!TryParseTarget(growth.Text, out var parsed)) { result.Text = bounds + target + " · 请填写非负数字"; return; }
                minimum = parsed;
                check = CraftingTargets.GrowthMeets((double)range.MaximumGrowth, parsed) ? " · 目标在配置上限内" : " · 目标高于配置上限";
            }
            result.Text = bounds + target + check;
            if (range.HasAllFiveElements && goal.ExactElements && selected.Length == 0)
            { matches.Text = "完全匹配时，请至少选择一项五行。"; return; }
            if (minimum is not null || selected.Length > 0)
                matches.Text = ShowTargetMatches("法宝", bag, recipe.ResultItemId, evaluations,
                    item => CraftingTargets.TreasureMatches(item, selected, minimum, goal.ExactElements), item =>
                    {
                        string readElements = item.FiveElements is not {Count:>0} ? "未读取" : string.Join("、", item.FiveElements.Order()
                            .Select(value => value is >= 1 and <= 5 ? names[value - 1] : value.ToString(CultureInfo.InvariantCulture)));
                        string readGrowth = item.Attributes.TryGetValue("growthRate", out var value) ? value.ToString("0.########", CultureInfo.CurrentCulture) : "未读取";
                        var evaluation=CraftingTargets.EvaluateTreasure(item,selected,minimum,goal.ExactElements);
                        return $"五行 {readElements} · 成长率 {readGrowth} · {evaluation.Reason}";
                    });
        }
    }

    private UIElement BuildEquipmentTarget(uint? resultId, GameInventoryBag? bag, CraftingSelection selection)
    {
        if(GearLimits.For(resultId) is not {} limits)return Text("缺少该装备的打造属性配置。",12);
        var values=selection.TargetsFor(resultId);
        var keys=limits.Stats.Keys.OrderBy(k=>limits.Stats[k].Random).ToArray();
        var inputs = keys.Select(key => CraftingTargetInput(values.GetValueOrDefault(key, ""),
            "最低" + GameInventoryItem.AttributeNames[key])).ToArray();
        var result = Text("", 12, false, "MutedBrush");
        var evaluations = CraftingEvaluationList("同款装备逐件判定");
        var body = new StackPanel();
        uint gearId=resultId!.Value;
        var all=new CheckBox {Content="要求全部词条达标",IsChecked=selection.RequireAll.Contains(gearId),Margin=new(0,5,0,6)};
        body.Children.Add(all);
        var guide=Text("默认任一词条达标即保留并停止。留空或填 999999 忽略该项。双击填入上限，小数按原值填写。"+
            (limits.Rolls>0?$" 每件随机出现 {limits.Rolls} 项，可设多个备选。":""),12,false,"MutedBrush");
        body.Children.Add(guide);
        for(int i=0;i<keys.Length;i++)
        {
            var input=inputs[i];
            var cap=limits.Stats[keys[i]];
            input.ToolTip=(keys[i] switch {
                "soulCritical"=>"魂击率提高魂击概率。",
                "soulToughness"=>"原版写作「魂欲率」，游戏称魂御率，降低被魂击概率。",
                "reduceMagDef"=>"破魔对应减魔抗。",_=>""
            })+"双击填入上限 "+cap.Max.ToString("0.########",CultureInfo.CurrentCulture);
            input.PreviewMouseDoubleClick+=(_,e)=>{
                if(e.ChangedButton!=System.Windows.Input.MouseButton.Left)return;
                input.Text=cap.Max.ToString("0.########",CultureInfo.CurrentCulture);
                input.SelectAll();e.Handled=true;
            };
        }
        body.Children.Add(FormGrid(keys.Select((key, i) =>
            Field($"{(limits.Stats[key].Random?"随机 · ":"")}{GearLimits.Label(key)} {limits.Stats[key].Range}",inputs[i])), columns:3));
        body.Children.Add(result);
        body.Children.Add(evaluations);
        all.Checked+=(_,_)=>Update();
        all.Unchecked+=(_,_)=>Update();
        foreach (var input in inputs) input.TextChanged += (_, _) => Update();
        Update();
        return new Expander { Header = "装备属性预览", Content = body, Margin = new Thickness(0, 6, 0, 10) };

        void Update()
        {
            evaluations.ItemsSource = null;
            evaluations.Visibility = Visibility.Collapsed;
            bool requireAll=all.IsChecked==true;
            if(requireAll)selection.RequireAll.Add(gearId);else selection.RequireAll.Remove(gearId);
            for (int i = 0; i < keys.Length; i++) values[keys[i]] = inputs[i].Text;
            var targets = new Dictionary<string, decimal>();
            foreach (string key in keys)
            {
                string input = values[key];
                if (string.IsNullOrWhiteSpace(input)) continue;
                if (!TryParseTarget(input, out var target)) { result.Text = $"最低{GameInventoryItem.AttributeNames[key]}请输入非负数字。"; return; }
                if(target!=GearLimits.Ignore)targets[key] = target;
            }
            if(limits.Check(targets,requireAll) is string reason)
            {
                result.Text=reason;result.SetResourceReference(TextBlock.ForegroundProperty,"ErrorBrush");return;
            }
            result.SetResourceReference(TextBlock.ForegroundProperty,"MutedBrush");
            result.Text = targets.Count == 0 ? "未设置有效词条，制作时保留所有产物。" :
                ShowTargetMatches("装备", bag, resultId, evaluations, item => CraftingTargets.EquipmentMatches(item, targets,requireAll), item =>
                    string.Join(" · ", targets.Select(target =>
                    {
                        string value = item.Attributes.TryGetValue(target.Key, out var actual) ? actual.ToString("0.########", CultureInfo.CurrentCulture) : "未读取";
                        return $"{GameInventoryItem.AttributeNames[target.Key]} {value} / 要求 ≥ {target.Value:0.########}";
                    })));
        }
    }

    private ListBox CraftingEvaluationList(string label)
    {
        var list = new ListBox { ItemContainerStyle = Resource<Style>("SpacedListItem"), MaxHeight = 140, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(list, label);
        list.ItemTemplate = Resource<DataTemplate>("AuditRow");
        return list;
    }

    private static string ShowTargetMatches(string name, GameInventoryBag? bag, uint? resultId, ListBox evaluations,
        Func<GameInventoryItem, bool?> matches, Func<GameInventoryItem, string> describe)
    {
        if (bag is null || resultId is null) return $"刷新装备背包后可核对已持有的同款{name}。";
        var outcomes = bag.Rows.Select((item, index) => (Item: item, Slot: index + 1)).Where(row => row.Item.ItemId == resultId)
            .Select(row => (row.Item, row.Slot, Match: matches(row.Item))).ToArray();
        if (outcomes.Length > 0)
        {
            evaluations.ItemsSource = outcomes.Select(row => $"背包第 {row.Slot:N0} 项 · " +
                (row.Match switch { true => "达标", false => "未达标", null => "属性缺失" }) + " · " + describe(row.Item)).ToArray();
            evaluations.Visibility = Visibility.Visible;
        }
        return $"同款{name} {outcomes.Length:N0} 项 · 达标 {outcomes.Count(row => row.Match == true):N0} 项 · " +
            $"未达标 {outcomes.Count(row => row.Match == false):N0} 项 · 属性缺失 {outcomes.Count(row => row.Match is null):N0} 项";
    }

    private static TextBox CraftingTargetInput(string value, string name)
    {
        var input = new TextBox { Text = value, MaxLength = 20 };
        input.SetResourceReference(Control.FontFamilyProperty, "MonoFont");
        AutomationProperties.SetName(input, name);
        return input;
    }

    private static bool TryParseTarget(string input, out decimal value) =>
        decimal.TryParse(input.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out value) &&
        value is >= 0 and <= 1_000_000_000_000_000m;

    private int? CompareFormulas(CraftingRecipe recipe,CraftingSelection selection,
        GameInventoryReadback? snapshot,GameInventoryReadback? budget)
    {
        if (!int.TryParse(selection.PlannedAttempts,NumberStyles.None,CultureInfo.InvariantCulture,out int planned) ||
            planned is <1 or >CraftingRecipeCatalog.MaxPlannedAttempts)
        { Notice("请先填写 1 至 10000 的计划次数。"); return null; }
        var dialog=new AppDialog(this,$"{recipe.Name} · 对比合成公式",760);
        dialog.Body.Children.Add(AppDialog.Label($"{selection.Role} · 计划 {planned:N0} 次。每套公式单独估算，可能共用装备。双击公式或点按钮切换配方，不会提交合成。"));
        if (snapshot?.Equipment==null || snapshot.Souls==null)
            dialog.Body.Children.Add(AppDialog.Label("刷新装备背包与灵魂后可核对缺口。"));
        int? selected=null;
        var rows=recipe.FormulasFor(selection.Role).Select(index=>(index,variant:recipe.Variants[index],
            estimate:CraftingRecipeCatalog.Estimate(recipe.Variants[index],budget,snapshot?.Souls,planned)))
            .OrderByDescending(row=>row.estimate.MaterialLimit);
        foreach(var (index,variant,estimate) in rows)
        {
            var line=new DockPanel();
            void SelectVariant()
            {
                if(!dialog.IsVisible || selected.HasValue)return;
                selected=index;
                dialog.Finish(DialogChoice.Primary);
            }
            var choose=Button("选择此公式",SelectVariant);
            choose.VerticalAlignment=VerticalAlignment.Center;
            AutomationProperties.SetName(choose,"选用 "+variant.Label);
            DockPanel.SetDock(choose,Dock.Right);
            line.Children.Add(choose);
            var block=new StackPanel { Margin=new(0,0,12,0) };
            string limit=estimate.MaterialLimit is long value ? $"材料与灵魂可供 {value:N0} 次" : "库存待核对";
            block.Children.Add(Text($"{variant.Label}  ·  {limit}"+(index==selection.VariantIndex ? "  ·  当前" : ""),14,true));
            var needs=estimate.Rows.Select(r=>$"{r.Requirement.Name} #{r.Requirement.ItemId} × {r.Required:N0}"+
                (r.Missing is >0 ? $"（缺 {r.Missing:N0}）" : r.Missing==null ? "（待核）" : ""));
            block.Children.Add(AppDialog.Label(string.Join("、",needs)));
            block.Children.Add(Text($"灵魂 {CraftingAmount(estimate.SoulsRequired)}"+
                (estimate.SoulsMissing is >0 ? $"（缺 {estimate.SoulsMissing:N0}）" : ""),12,false,"MutedBrush"));
            var hit=new ContentControl {Content=block,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Cursor=System.Windows.Input.Cursors.Hand,ToolTip="双击选择此公式",Focusable=false};
            AutomationProperties.SetName(hit,"双击选择 "+variant.Label);
            hit.MouseDoubleClick+=(_,e)=>{
                if(e.ChangedButton!=System.Windows.Input.MouseButton.Left)return;
                e.Handled=true;
                SelectVariant();
            };
            line.Children.Add(hit);
            var card=Card(line,new Thickness(12,9,12,9));card.Margin=new(0,8,0,0);
            dialog.Body.Children.Add(card);
        }
        dialog.AddAction("取消",DialogChoice.Cancel);
        dialog.ShowDialog();
        return selected;
    }

    private void ShowCraftingRequirements(StackPanel panel, CraftingRecipeVariant variant, GameInventoryReadback? snapshot,
        GameInventoryReadback? budgetView,int plannedAttempts,bool treasure)
    {
        panel.Children.Clear();
        var estimate = CraftingRecipeCatalog.Estimate(variant, budgetView, snapshot?.Souls, plannedAttempts);
        if (treasure && snapshot?.Equipment is {} gear)
        {
            var excluded=estimate.Rows.Select(row=>(row.Requirement.Name,Count:
                gear.Rows.Where(i=>i.ItemId==row.Requirement.ItemId).Sum(i=>(long)i.Quantity)-(row.Available??0)))
                .Where(p=>p.Count>0).Select(p=>$"{p.Name} × {p.Count}").ToArray();
            if (excluded.Length>0)
                panel.Children.Add(Text("已排除锁定、强化或状态未确认的装备  "+string.Join("、",excluded),12,false,"MutedBrush"));
        }
        if (variant.Probability is double probability && probability < 1)
            panel.Children.Add(Text($"配方成品概率 {probability:0.##%}", 13));
        if (!string.IsNullOrWhiteSpace(variant.Note))
        {
            var note = Text(variant.Note, 12, false, "MutedBrush");
            note.Margin = new Thickness(0, 4, 0, 8);
            panel.Children.Add(note);
        }

        var heading = CraftingQuantityRow("所需物资", "每次", "合计", treasure ? "可用" : "已有", "缺少", header: true);
        heading.Margin = new Thickness(0, 5, 0, 0);
        panel.Children.Add(heading);
        foreach (var row in estimate.Rows)
        {
            string label = row.Requirement.IsScroll && !row.Requirement.Name.Contains("制作书", StringComparison.Ordinal)
                ? $"{row.Requirement.Name}（制作书）" : row.Requirement.Name;
            panel.Children.Add(CraftingQuantityRow(label, CraftingAmount(row.Requirement.Quantity),
                CraftingAmount(row.Required), CraftingAmount(row.Available), CraftingAmount(row.Missing), shortage: row.Missing > 0));
        }
        panel.Children.Add(CraftingQuantityRow("灵魂", CraftingAmount(estimate.SoulCost), CraftingAmount(estimate.SoulsRequired),
            CraftingAmount(estimate.SoulsAvailable), CraftingAmount(estimate.SoulsMissing),
            shortage: estimate.SoulsMissing > 0));

        string limit = estimate.MaterialLimit is long times
            ? $"按材料与灵魂估算可尝试 {times:N0} 次" : "刷新背包后可估算尝试次数";
        bool enough = estimate.MaterialLimit >= plannedAttempts;
        var result = new StackPanel();
        var summary = MonoText(limit, 15, true, enough ? "SuccessBrush" : "AccentBrush");
        result.Children.Add(summary);
        var banner = new Border
        {
            Child = result, CornerRadius = new CornerRadius(6), Padding = new Thickness(13, 10, 13, 10),
            Margin = new Thickness(0, 12, 0, 6)
        };
        banner.SetResourceReference(Border.BackgroundProperty, enough ? "SuccessTintBrush" : "TintBrush");
        panel.Children.Add(banner);
        if (estimate.MaterialLimit is long available && available > plannedAttempts)
            result.Children.Add(Text($"按尝试上限可规划 {plannedAttempts:N0} 次", 12, false, "MutedBrush"));
        if (snapshot is not null)
        {
            string slots = $"道具背包剩余 {CraftingAmount(snapshot.Items?.Remaining)} 格 · 装备背包剩余 {CraftingAmount(snapshot.Equipment?.Remaining)} 格";
            var hint = MonoText(slots);
            hint.Margin = new Thickness(0, 4, 0, 0);
            result.Children.Add(hint);
        }
    }

    private Grid CraftingQuantityRow(string name, string needed, string total, string available, string missing,
        bool header = false, bool shortage = false)
    {
        var row = Columns(new GridLength(2.5, GridUnitType.Star), new GridLength(.9, GridUnitType.Star),
            new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star), new GridLength(.9, GridUnitType.Star));
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = new GridLength(1) });
        if (header) row.SetResourceReference(Panel.BackgroundProperty, "ElevatedBrush");
        string[] labels = [name, needed, total, available, missing];
        for (int column = 0; column < labels.Length; column++)
        {
            string brush = header ? "MutedBrush" : column != 4 ? "TextBrush" :
                shortage ? "ErrorBrush" : missing == "—" ? "MutedBrush" : "SuccessBrush";
            var value = header || column == 0 ? Text(labels[column], 12, header, brush)
                : MonoText(labels[column], 13, column == 4, brush);
            value.Margin = new Thickness(column == 0 ? 10 : 4, 7, 10, 7);
            value.TextAlignment = column == 0 ? TextAlignment.Left : TextAlignment.Right;
            Add(row, value, column);
        }
        var divider = new Border();
        divider.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        Grid.SetColumnSpan(divider, labels.Length);
        Add(row, divider, 0, 1);
        return row;
    }

    private static string CraftingAmount(long? amount) => amount?.ToString("N0") ?? "—";
}

// Preserve the plain-text audit list and keep any additional separators in the attribute details.
public sealed class AuditFieldsConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string row ? row.Split(" · ", 3) : Array.Empty<string>();

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
