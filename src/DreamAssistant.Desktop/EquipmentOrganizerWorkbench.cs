using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private sealed class OrganizerSelection
    {
        public string Search { get; set; } = "";
        public string Quality { get; set; } = "全部品质";
        public string Part { get; set; } = "全部部位";
        public GameInventoryBag? Bag { get; set; }
        public HashSet<int> Selected { get; } = [];
    }

    private ItemPictures? gearPictures;
    private string? gearFolder;
    private WrapPanel GearPictureControls(Action refresh)
    {
        var controls=new WrapPanel();
        var show=new CheckBox {Content="显示装备图片",IsChecked=gearPictures!=null,VerticalAlignment=VerticalAlignment.Center,
            Margin=new(8,0,8,0),ToolTip="装备、法宝、羽毛共用。先读物品编号.png，再按资源编号查找 resource、equipment、prop 或所选目录。仅本次运行有效。"};
        var pick=Button("选择装备图片目录",()=>{});
        pick.FontSize=12;
        pick.Padding=new(8,5,8,5);
        void Apply()
        {
            var path=gearFolder??itemIconFolder??System.IO.Path.Combine(store.DirectoryPath,"ItemIcons");
            gearPictures=show.IsChecked==true ? PicturesFor(path) : null;
            pick.ToolTip=path;
            refresh();
        }
        show.Click+=(_,_)=>Apply();
        pick.Click+=(_,_)=>{
            if(captureDirectory!=null)return;
            var dialog=new Microsoft.Win32.OpenFolderDialog {Title="选择本机装备图片目录（本次运行有效）"};
            if(dialog.ShowDialog(this)!=true)return;
            if(!ItemPictures.Local(dialog.FolderName)){Notice("请选择本机磁盘上的图片目录。");return;}
            gearFolder=dialog.FolderName;
            show.IsChecked=true;
            Apply();
        };
        controls.Children.Add(show);
        controls.Children.Add(pick);
        return controls;
    }
    private void AddGearPicture(Panel parent,uint id,bool feather=false)
    {
        if(gearPictures?.Gear(id,feather) is {} picture)
            parent.Children.Add(new Image {Source=picture,Width=36,Height=36,Margin=new(0,0,8,0),
                ToolTip=$"图片资源 #{(feather ? ItemIconCatalog.Find(id) : ItemIconCatalog.Gear(id))}"});
    }

    private readonly OrganizerSelection equipmentOrganizer = new();
    private readonly OrganizerSelection featherOrganizer = new();
    private const string LowFeatherQualities = "白、蓝、紫";
    private const string LegacyEquipmentQualities = "白、绿、蓝、紫、橙";

    private UIElement BuildEquipmentOrganizer(GameInventoryBag bag, bool current, bool feathers = false, Action<int>? updateFreed = null)
    {
        var selection = feathers ? featherOrganizer : equipmentOrganizer;
        string itemType = feathers ? "羽毛" : "装备";
        if (!current || !ReferenceEquals(bag, selection.Bag)) selection.Selected.Clear();
        selection.Bag = current ? bag : null;
        var rows = bag.Rows.Select((item, index) => new EquipmentOrganizerRow(index, item, current, feathers, this)).ToArray();
        string legacyQualities = feathers ? LowFeatherQualities : LegacyEquipmentQualities;
        var availableQualities = rows.Select(row => row.Quality).ToHashSet();
        IEnumerable<string> qualityOptions = feathers
            ? rows.OrderBy(row => row.Item.QualityCode ?? uint.MaxValue).Select(row => row.Quality).Distinct()
            : EquipmentOrganization.QualityOrder.Where(availableQualities.Contains);
        if (rows.Any(row => row.MatchesLegacyQuality)) qualityOptions = qualityOptions.Prepend(legacyQualities);
        var search = new TextBox { Text = selection.Search, Tag = "搜索名称或编号" };
        UiProps.SetIconData(search, UiProps.Search);
        AutomationProperties.SetName(search, "搜索" + itemType);
        var quality = MakeFilter("全部品质", qualityOptions, selection.Quality, itemType + "品质");
        var part = MakeFilter("全部部位", rows.Select(row => row.Part).Distinct().Order(StringComparer.CurrentCulture), selection.Part, "装备部位");
        var tools = feathers ? FormGrid([search, quality]) : FormGrid([search, quality, part], columns: 3);
        var visibleCount = MonoText("");
        visibleCount.Margin = new Thickness(0, 6, 0, 8);
        var includeVisible = Button("勾选筛选结果", () => { });
        includeVisible.Margin = new Thickness(0, 0, 8, 0);
        var excludeVisible = Button("取消筛选结果的勾选", () => { });
        var rebuildLegacy = Button("按品质生成清单", () => { });
        rebuildLegacy.Style = Resource<Style>("AccentTintButton");
        rebuildLegacy.ToolTip = $"用当前背包中符合 {legacyQualities} 且未锁定的条目替换本地清单。";
        rebuildLegacy.IsEnabled = rows.Any(row => row.CanInclude && row.MatchesLegacyQuality);
        var filterActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var action in new[] { includeVisible, excludeVisible, rebuildLegacy })
        {
            action.Padding = new Thickness(10, 5, 10, 5);
            action.FontSize = 12;
        }
        filterActions.Children.Add(includeVisible);
        filterActions.Children.Add(excludeVisible);
        filterActions.Children.Add(rebuildLegacy);
        var compare=Button("属性对比",()=>{});
        compare.Padding=new(10,5,10,5);
        compare.FontSize=12;
        filterActions.Children.Add(compare);
        EquipmentOrganizerRow[] visible = [];
        var list = new ListBox { Padding = new(0) };
        AutomationProperties.SetName(list, itemType + "列表");
        list.ItemTemplate = Resource<DataTemplate>("OrganizerRow");
        if(!feathers && !readOnlyUseBuild)
        {
            var menu=new ContextMenu();
            var title=new MenuItem {IsEnabled=false};
            var sellOne=new MenuItem {Header="出售此件…",IsEnabled=false};
            menu.Items.Add(title);
            menu.Items.Add(sellOne);
            EquipmentOrganizerRow? target=null;
            bool Eligible(EquipmentOrganizerRow entry)=>current && CanActInventory &&
                CurrentInventoryView is {SaleProtected:false} view && ReferenceEquals(bag,view.Equipment) &&
                ReferenceEquals(selection.Bag,bag) && ReferenceEquals(list.SelectedItem,entry) &&
                entry.Item is {Quantity:1,Locked:false,ActionKey:not null,InstanceToken:not null};
            AttachRowMenu(list,menu,selected=>{
                target=selected as EquipmentOrganizerRow;
                title.Header=target==null?"未选择装备":$"序号 {target.Index+1} · {target.Item.Name} · {target.Quality}";
                sellOne.IsEnabled=target!=null && Eligible(target);
            });
            sellOne.Click+=async (_,_)=>{
                if(target is {} entry && Eligible(entry))await SellSelectedAsync(bag,[entry.Item]);
            };
        }
        var tableHeader = Columns(new GridLength(34), new GridLength(1, GridUnitType.Star),
            new GridLength(96), new GridLength(86), new GridLength(90));
        tableHeader.SetResourceReference(Panel.BackgroundProperty, "ElevatedBrush");
        string[] labels = [itemType + "名称", "品质", feathers ? "数量" : "部位", "状态"];
        for (int i = 0; i < labels.Length; i++)
        {
            var label = Text(labels[i], 12, true, "MutedBrush");
            label.Margin = new Thickness(0, 7, 0, 7);
            if (i == 3) label.TextAlignment = TextAlignment.Right;
            Add(tableHeader, label, i + 1);
        }
        // Match the list viewport even when the vertical scrollbar appears.
        var headerRow = new Border { Child = tableHeader, Padding = new(0, 0, 10, 0) };
        headerRow.SetResourceReference(Border.BackgroundProperty, "ElevatedBrush");
        list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource is not ScrollViewer viewer ||
                viewer.Template.FindName("PART_ScrollContentPresenter", viewer) is not ScrollContentPresenter viewport) return;
            // OrganizerRow reserves 10 DIPs on the right inside the scrollable viewport.
            double left = viewport.TranslatePoint(new Point(), list).X;
            double right = Math.Max(0, list.ActualWidth - left - viewport.ActualWidth);
            tableHeader.Margin = new Thickness(left, 0, right, 0);
        }));

        var summary = new StackPanel();
        var heading = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var caption = Text("整理预览", 15, true);
        caption.VerticalAlignment = VerticalAlignment.Center;
        var clear = Button("清空清单", () => { });
        clear.Style = Resource<Style>("GhostButton");
        clear.Margin = new Thickness(0);
        clear.Padding = new Thickness(8, 4, 8, 4);
        clear.FontSize = 12;
        Add(heading, caption, 0);
        Add(heading, clear, 1);
        summary.Children.Add(heading);
        var total = MonoText("", 17, true, "AccentBrush");
        total.Margin = new Thickness(0, 6, 0, 4);
        summary.Children.Add(total);
        var expectedRemaining = MonoText("");
        summary.Children.Add(expectedRemaining);
        var excluded = Text("", 12, false, "WarningBrush");
        excluded.Margin = new Thickness(0, 4, 0, 0);
        summary.Children.Add(excluded);
        var chosen = new ListBox
        {
            MaxHeight = 116, Margin = new Thickness(0, 8, 0, 0),
            ItemTemplate = Resource<DataTemplate>("ChecklistRow")
        };
        chosen.SetResourceReference(Control.BackgroundProperty, "CardBrush");
        AutomationProperties.SetName(chosen, "待整理" + itemType + "清单");
        summary.Children.Add(chosen);
        var sell = Button(feathers ? "分解全部白、蓝、紫羽毛" : "出售清单中的装备", () => { });
        if (!readOnlyUseBuild)
        {
            sell.Margin = new Thickness(0, 8, 0, 0);
            sell.Click += async (_, _) =>
            {
                var items = rows.Where(r => r.CanInclude && selection.Selected.Contains(r.Index)).Select(r => r.Item).ToArray();
                if (feathers && CanDisassemble(items)) await ApplyInventoryActionAsync(items[0], false, items);
                else if (!feathers) await SellSelectedAsync(bag, items);
            };
            summary.Children.Add(sell);
        }
        var side = new StackPanel();
        side.Children.Add(Elevated(summary, 13));
        var details = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        side.Children.Add(details);

        var panel = new DockPanel();
        foreach (var row in new FrameworkElement[] { tools, visibleCount, filterActions, headerRow })
        {
            DockPanel.SetDock(row, Dock.Top);
            panel.Children.Add(row);
        }
        panel.Children.Add(list);

        bool CanDisassemble(GameInventoryItem[] items) => items.Length > 0 &&
            items.Length == rows.Count(r => r.MatchesLegacyQuality) &&
            items.All(i => i.QualityCode is 1 or 2 or 3 && i.ActionKey != null && i.ActionKey == items[0].ActionKey);

        void UpdatePreview()
        {
            var selected = rows.Where(row => row.CanInclude && selection.Selected.Contains(row.Index)).ToArray();
            updateFreed?.Invoke(selected.Length);
            long units = selected.Sum(row => (long)row.Item.Quantity);
            total.Text = current ? $"已选 {units:N0} 件 · 预计腾出 {selected.Length:N0} 格" : $"刷新背包后可勾选{itemType}。";
            if (selected.Length > 0 && bag.Remaining is int remaining)
            {
                expectedRemaining.Text = $"整理后预计剩余 {remaining + selected.Length:N0} 格";
                expectedRemaining.Visibility = Visibility.Visible;
            }
            else expectedRemaining.Visibility = Visibility.Collapsed;
            int withheld = current && selection.Quality == legacyQualities ? visible.Count(row => !row.CanInclude) : 0;
            excluded.Text = withheld > 0 ? $"当前有 {withheld:N0} 项已锁定或锁定状态未读取。" : "";
            excluded.Visibility = withheld > 0 ? Visibility.Visible : Visibility.Collapsed;
            chosen.ItemsSource = selected.Select(row => row.PreviewLabel).ToArray();
            chosen.Visibility = selected.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            clear.IsEnabled = selected.Length > 0;
            sell.IsEnabled = CanActInventory && selected.Length > 0 && (feathers ?
                CanDisassemble(selected.Select(r => r.Item).ToArray()) : selected.All(IsSaleCandidate));
            sell.ToolTip = feathers ? "仅支持整组分解。请按品质生成清单，确认没有锁定项或未知品质。" :
                sell.IsEnabled ? "确认清单后按顺序出售，逐件核对背包。" : "请选择当前存档中未锁定且可出售的装备。";
            ToolTipService.SetShowOnDisabled(sell, true);

            static bool IsSaleCandidate(EquipmentOrganizerRow row) =>
                row.Item is { Locked: false, Quantity: 1, ActionKey: not null, InstanceToken: not null };
            includeVisible.IsEnabled = visible.Any(row => row.CanInclude && !selection.Selected.Contains(row.Index));
            excludeVisible.IsEnabled = visible.Any(row => row.CanInclude && selection.Selected.Contains(row.Index));
        }

        void Populate()
        {
            selection.Search = search.Text;
            selection.Quality = (string?)quality.SelectedItem ?? "全部品质";
            selection.Part = (string?)part.SelectedItem ?? "全部部位";
            string query = selection.Search.Trim();
            var previous = list.SelectedItem as EquipmentOrganizerRow;
            foreach (var row in rows) row.Included = selection.Selected.Contains(row.Index);
            visible = rows.Where(row =>
                (selection.Quality == "全部品质" || row.Quality == selection.Quality ||
                    selection.Quality == legacyQualities && row.MatchesLegacyQuality) &&
                (selection.Part == "全部部位" || row.Part == selection.Part) &&
                (row.Item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    row.Item.ItemId.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal))).ToArray();
            compare.IsEnabled=visible.Length>0;
            list.ItemsSource = visible;
            list.SelectedItem = previous is not null && visible.Contains(previous) ? previous : visible.FirstOrDefault();
            visibleCount.Text = bag.Used == 0 ? "背包为空。" : visible.Length == 0 ? $"没有匹配的{itemType}。" :
                $"显示 {visible.Length:N0} 项" + (current ? $" · 可勾选 {visible.Count(row => row.CanInclude):N0} 项" : "");
            UpdatePreview();
        }

        void ChangeVisibleSelection(bool include)
        {
            var indices = visible.Where(row => row.CanInclude).Select(row => row.Index);
            if (include) selection.Selected.UnionWith(indices);
            else selection.Selected.ExceptWith(indices);
            Populate();
        }

        list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, args) =>
        {
            if (args.OriginalSource is not CheckBox { DataContext: EquipmentOrganizerRow entry } box || !entry.CanInclude) return;
            if (box.IsChecked == true) selection.Selected.Add(entry.Index);
            else selection.Selected.Remove(entry.Index);
            entry.Included = box.IsChecked == true;
            list.SelectedItem = entry;
            UpdatePreview();
        }));
        compare.Click+=(_,_)=>{
            var target=CompareGear(itemType,visible,list.SelectedItem as EquipmentOrganizerRow);
            if(target==null || !visible.Contains(target) || current && !ReferenceEquals(selection.Bag,bag))return;
            list.SelectedItem=target;
            list.ScrollIntoView(target);
        };
        includeVisible.Click += (_, _) => ChangeVisibleSelection(include: true);
        excludeVisible.Click += (_, _) => ChangeVisibleSelection(include: false);
        rebuildLegacy.Click += (_, _) =>
        {
            selection.Selected.Clear();
            selection.Selected.UnionWith(rows.Where(row => row.CanInclude && row.MatchesLegacyQuality).Select(row => row.Index));
            search.Clear();
            part.SelectedItem = "全部部位";
            quality.SelectedItem = legacyQualities;
            Populate();
        };
        clear.Click += (_, _) => { selection.Selected.Clear(); Populate(); };
        search.TextChanged += (_, _) => Populate();
        quality.SelectionChanged += (_, _) => Populate();
        part.SelectionChanged += (_, _) => Populate();
        list.SelectionChanged += (_, _) =>
        {
            details.Children.Clear();
            if (list.SelectedItem is EquipmentOrganizerRow row) ShowInventoryItemDetails(details, row.Item, equipment: true, feathers);
        };
        filterActions.Children.Add(GearPictureControls(()=>{
            list.Items.Refresh();
            details.Children.Clear();
            if(list.SelectedItem is EquipmentOrganizerRow selectedRow)ShowInventoryItemDetails(details,selectedRow.Item,true,feathers);
        }));
        Populate();
        return WorkbenchSplit(panel, side);

        static ComboBox MakeFilter(string all, IEnumerable<string> values, string preferred, string label)
        {
            var choices = new[] { all }.Concat(values).ToArray();
            var filter = new ComboBox { ItemsSource = choices, SelectedItem = choices.Contains(preferred) ? preferred : all };
            AutomationProperties.SetName(filter, label);
            return filter;
        }
    }

    private static string FeatherQualityName(uint? code) => code switch
    {
        1 => "白",
        2 => "蓝",
        3 => "紫",
        uint value => $"品质 {value}",
        _ => "品质未收录"
    };

    // Share the three brushes per quality so a live theme toggle preserves scroll position and selection.
    private readonly Dictionary<string, (SolidColorBrush Dot, SolidColorBrush Foreground, SolidColorBrush Background)> itemColors = [];

    private (SolidColorBrush Dot, SolidColorBrush Foreground, SolidColorBrush Background) ItemColors(string quality)
    {
        if (!itemColors.TryGetValue(quality, out var colors))
        {
            var palette = ThemePalette.RarityColors(state.Theme, quality);
            colors = ((SolidColorBrush)palette.Dot.Clone(), (SolidColorBrush)palette.Foreground.Clone(), (SolidColorBrush)palette.Background.Clone());
            itemColors.Add(quality, colors);
        }
        return colors;
    }

    private void RefreshItemColors(string theme)
    {
        foreach (var (quality, colors) in itemColors)
        {
            var palette = ThemePalette.RarityColors(theme, quality);
            colors.Dot.Color = ((SolidColorBrush)palette.Dot).Color;
            colors.Foreground.Color = ((SolidColorBrush)palette.Foreground).Color;
            colors.Background.Color = ((SolidColorBrush)palette.Background).Color;
        }
    }

    private sealed class EquipmentOrganizerRow(int index, GameInventoryItem item, bool current, bool feathers, MainWindow owner)
    {
        public int Index { get; } = index;
        public GameInventoryItem Item { get; } = item;
        public string Quality { get; } = feathers ? FeatherQualityName(item.QualityCode) : EquipmentOrganization.QualityName(item.QualityCode);
        public string Part { get; } = EquipmentOrganization.PartName(item.EquipmentPart);
        public Brush RarityDotBrush => owner.ItemColors(Quality).Dot;
        public Brush RarityFgBrush => owner.ItemColors(Quality).Foreground;
        public Brush RarityBgBrush => owner.ItemColors(Quality).Background;
        public ImageSource? GearPicture=>owner.gearPictures?.Gear(Item.ItemId,feathers);
        public uint? PictureNumber=>feathers ? ItemIconCatalog.Find(Item.ItemId) : ItemIconCatalog.Gear(Item.ItemId);
        public bool Feathers => feathers;
        public string PartLabel => feathers ? $"× {Item.Quantity:N0}" : Part;
        public string LevelLabel => Item.Level is int level ? $"Lv.{level}" : "";
        public bool CanInclude => current && Item.Locked == false && (!feathers || Item.QualityCode is > 0);
        public bool MatchesLegacyQuality => feathers ? Item.QualityCode is 1 or 2 or 3 : EquipmentOrganization.IsLegacyBulkQuality(Item.QualityCode);
        public bool Included { get; set; }
        public string SelectLabel => $"选择整理第 {Index + 1} 项 {Item.Name}";
        public string Label => feathers ? $"{Item.Name} · {Quality} · {Item.Quantity:N0} 件" : $"{Item.Name} · {Quality} · {Part}";
        public string LockLabel => Item.Locked switch { true => "已锁定", null => "锁定状态未读取", _ => CanInclude ? "可整理" : "—" };
        public string PreviewLabel => $"{Index + 1}. {Item.Name} × {Item.Quantity:N0}";
    }
}
