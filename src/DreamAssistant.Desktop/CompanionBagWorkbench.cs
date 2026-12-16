using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private sealed class CompanionBagFilters
    {
        public string Query { get; set; } = "";
        public bool ShowIcons {get;set;}
        public string? IconFolder {get;set;}
        public Guid? ApplyProfile { get; set; }
        public string[] Minimums { get; } = ["", "", "", "", "", "", ""];
    }

    private sealed record CompanionBagRow(GameCompanion Companion, string Status,int Slot,string Change,ItemPictures? Images)
    {
        public ImageSource? Portrait=>Images?.Portrait(Companion.SpeciesId);
        public string Quality => Companion.IsBaby switch { true => "宝宝", false => "普通", null => "未知" };

    }

    private readonly CompanionBagFilters petBagFilters = new();
    private readonly CompanionBagFilters mountBagFilters = new();

    private UIElement BuildCompanionBagPane(bool mounts)
    {
        inventoryPageContext = AccountState.ResourceContext;
        RefreshInventoryAccess();
        var snapshot = CurrentInventoryView;
        var bag = mounts ? snapshot?.Mounts : snapshot?.Pets;
        string label = mounts ? "坐骑" : "宠物";
        string status = inventoryPageContext is null ? "进入存档后即可读取背包。" :
            readingResources ? "正在读取当前存档…" :
            inventoryError ?? (inventoryRefreshNeeded ? "背包可能已变更，请刷新后核对。" :
                snapshot is null ? "点击「刷新背包」读取当前存档。" :
                bag is null ? $"{label}背包数据未读取，请刷新后再试。" :
                inventoryMessage ?? $"当前存档 · 读取于 {snapshot.ObservedAt.ToLocalTime():HH:mm:ss}");

        var statusLine = MonoText(status, brush: inventoryError is null ? "MutedBrush" : "ErrorBrush");
        if (bag is null) return EmptyBag(statusLine);
        CaptureReport? comparison=null;
        if(snapshot!=null && captureBaselines.TryGetValue((state.ActiveProfileId,mounts),out var baseline) &&
            baseline.View.Save==snapshot.Save && baseline.View.ObservedAt<snapshot.ObservedAt)
        {
            try { comparison=CaptureReport.Compare(baseline.View,snapshot,baseline.Settings,mounts); }
            catch(System.IO.InvalidDataException) { statusLine.Text+=" · 捕捉基准无法核对"; }
        }
        return CompanionSurface(bag, label, mounts ? mountBagFilters : petBagFilters, statusLine,comparison);
    }

    private Border CompanionSurface(GameCompanionBag bag, string label, CompanionBagFilters filters, TextBlock statusLine,CaptureReport? comparison=null)
    {
        var header = BagHeader(bag.Used, bag.Capacity, statusLine, out _);
        if (bag.Used == 0)
        {
            var empty = BagPlaceholder($"{label}背包为空。", Text("刷新背包后可查看最新记录。", 12, false, "MutedBrush"));
            return InventorySurface(header, empty);
        }
        var browser = BuildCompanionBagBrowser(bag, label, filters,comparison);
        return InventorySurface(header, new Border { Child = browser, Padding = new Thickness(16, 12, 16, 12) });
    }

    private UIElement BuildCompanionBagBrowser(GameCompanionBag bag, string label, CompanionBagFilters filters,CaptureReport? comparison=null)
    {
        bool pets = label == "宠物";
        (string Label, Func<GameCompanion, uint?> Value)[] conditions =
        [
            ("最低等级", row => row.Level),
            ("最低生命资质", row => row.HealthAptitude),
            ("最低攻击资质", row => row.AttackAptitude),
            ("最低防御资质", row => row.DefenseAptitude)
        ];
        if (pets)
            conditions = [.. conditions, ("最低潜力", row => row.Potential), ("最低根骨", row => row.Bone), ("最低灵力", row => row.Spirit)];
        var search = new TextBox { Text = filters.Query, MaxLength = 96, Tag = "搜索名称、品种或编号" };
        UiProps.SetIconData(search, UiProps.Search);
        AutomationProperties.SetName(search, $"搜索{label}");
        var minimums = conditions.Select((condition, i) =>
        {
            var input = new TextBox { Text = filters.Minimums[i], MaxLength = 10, FontFamily = Resource<FontFamily>("MonoFont") };
            AutomationProperties.SetName(input, condition.Label);
            return input;
        }).ToArray();
        var overview = MonoText("");
        bool linked=comparison?.HasIdentity==true;
        var table = BuildCompanionBagTable(label, pets,linked);
        var delta=new ComboBox { ItemsSource=new[]{"全部个体","新增候选","新增达标","原有变化","重复待核"},SelectedIndex=0,
            Width=135,Margin=new(0,0,8,0),Visibility=linked?Visibility.Visible:Visibility.Collapsed };
        AutomationProperties.SetName(delta,"捕捉变化");
        var portraits=PicturesFor(filters.IconFolder??System.IO.Path.Combine(store.DirectoryPath,pets?"PetIcons":"MountIcons"));
        var pictures=new CheckBox {Content="显示图片",IsChecked=filters.ShowIcons,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,8,0),
            ToolTip=$"支持品种编号或配置文件名，可识别 petHeadIcon、challengeIcon 子目录。读取目录 {portraits.Folder}"};
        var choose=Button("图片目录",()=>{});
        choose.Padding=new(8,4,8,4);
        choose.IsEnabled=filters.ShowIcons;
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var profile = state.ActiveProfile;
        var rule = pets ? profile.PetCapture : profile.MountCapture;
        var apply = new CheckBox {
            Content = $"套用捕捉条件 · {rule?.Target ?? "不限品种"}" + (pets && rule?.BabyOnly == true ? " · 仅宝宝" : ""),
            IsChecked = rule != null && filters.ApplyProfile == profile.ProfileId,
            Visibility = rule == null ? Visibility.Collapsed : Visibility.Visible,
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
        };
        var clear = Button("清空筛选", () =>
        {
            delta.SelectedIndex=0;
            apply.IsChecked = false;
            search.Text = "";
            foreach (var input in minimums) input.Text = "";
        });
        apply.Checked += (_, _) => Populate();
        apply.Unchecked += (_, _) => Populate();
        clear.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(clear, Dock.Right);
        searchRow.Children.Add(clear);
        DockPanel.SetDock(choose,Dock.Right);searchRow.Children.Add(choose);
        DockPanel.SetDock(pictures,Dock.Right);searchRow.Children.Add(pictures);
        DockPanel.SetDock(apply, Dock.Right);
        searchRow.Children.Add(apply);
        DockPanel.SetDock(delta,Dock.Left);
        searchRow.Children.Add(delta);
        searchRow.Children.Add(search);
        var toolbar = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        toolbar.Children.Add(searchRow);
        toolbar.Children.Add(FormGrid(conditions.Select((condition, i) => Field(condition.Label, minimums[i])).ToArray(), columns: conditions.Length));
        toolbar.Children.Add(overview);
        if(!readOnlyUseBuild && bag.Actions!=null)
        {
            toolbar.Children.Add(Text("右键个体可选择角色出战或单只放生。放生不可撤销，请先核对序号、名称和资质。",12,false,"MutedBrush"));
            table.LoadingRow+=(_,args)=>{
                var row=args.Row;
                var menu=new ContextMenu();
                menu.Opened+=(_,_)=>{
                    if(row.Item is not CompanionBagRow selected){menu.IsOpen=false;return;}
                    row.IsSelected=true;
                    FillCompanionMenu(menu,bag,selected,pets);
                };
                row.ContextMenu=menu;
                if(row.Item is CompanionBagRow item)FillCompanionMenu(menu,bag,item,pets);
            };
        }
        if(linked)toolbar.Children.Add(Text("变化按捕捉前记录的条件核对。序号为本次背包读取顺序。重复标识无法确定具体个体。",12,false,"MutedBrush"));
        var browser = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        browser.Children.Add(toolbar);
        browser.Children.Add(table);
        delta.SelectionChanged+=(_,_)=>Populate();
        pictures.Click+=(_,_)=>{
            filters.ShowIcons=pictures.IsChecked==true;
            choose.IsEnabled=filters.ShowIcons;
            Populate();
        };
        choose.Click+=(_,_)=>{
            if(captureDirectory!=null)return;
            var pick=new Microsoft.Win32.OpenFolderDialog {Title=$"选择{label}图片目录（支持 assets/icon 目录结构，本次运行有效）"};
            if(pick.ShowDialog(this)!=true)return;
            if(!ItemPictures.Local(pick.FolderName)){Notice("请选择本机磁盘上的图片目录。");return;}
            filters.IconFolder=pick.FolderName;
            portraits=PicturesFor(pick.FolderName);
            pictures.ToolTip=$"支持品种编号或配置文件名，可识别 petHeadIcon、challengeIcon 子目录。读取目录 {portraits.Folder}";
            Populate();
        };
        search.TextChanged += (_, _) => Populate();
        foreach (var input in minimums) input.TextChanged += (_, _) => Populate();
        Populate();
        return browser;

        void Populate()
        {
            filters.Query = search.Text;
            for (int i = 0; i < minimums.Length; i++) filters.Minimums[i] = minimums[i].Text;
            var active = apply.IsChecked == true ? rule : null;
            filters.ApplyProfile = active == null ? null : profile.ProfileId;
            clear.IsEnabled = delta.SelectedIndex>0 || active != null || filters.Query.Length > 0 || filters.Minimums.Any(value => value.Length > 0);
            var thresholds = new uint?[conditions.Length];
            for (int i = 0; i < thresholds.Length; i++)
            {
                string input = filters.Minimums[i].Trim();
                if (input.Length == 0) continue;
                if (!uint.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out uint parsed))
                {
                    table.ItemsSource = Array.Empty<CompanionBagRow>();
                    overview.Text = $"{conditions[i].Label}请输入非负整数。";
                    overview.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
                    return;
                }
                thresholds[i] = parsed;
            }
            bool hasThresholds = thresholds.Any(value => value.HasValue);
            string query = filters.Query.Trim();
            var matches = new List<CompanionBagRow>();
            for(int iRow=0;iRow<bag.Rows.Count;iRow++)
            {
                var row=bag.Rows[iRow];
                string change=comparison?.Positions.GetValueOrDefault(iRow+1)??"—";
                if(delta.SelectedIndex==1 && !change.StartsWith("新增",StringComparison.Ordinal) ||
                    delta.SelectedIndex>=2 && change!=delta.SelectedItem?.ToString())continue;
                if (!row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !row.SpeciesName.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !row.SpeciesId.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal)) continue;
                bool below = false, needsReview = false;
                for (int i = 0; i < thresholds.Length; i++)
                {
                    if (thresholds[i] is not uint threshold) continue;
                    var value = conditions[i].Value(row);
                    if (value is null) needsReview = true;
                    else if (value.Value < threshold) { below = true; break; }
                }
                if (below) continue;
                bool missingAptitude = conditions.Skip(1).Any(condition => condition.Value(row) is null);
                string status = needsReview ? "资质缺失" : hasThresholds ? "达标" : missingAptitude ? "资质缺失" : "—";
                if (active != null)
                {
                    var verdict = active.Evaluate(row, !pets);
                    if (verdict == null) continue;
                    status = needsReview ? "资质缺失" : verdict;
                }
                if(row.ComparisonTag is {} tag && bag.Actions?.GetValueOrDefault(tag)?.Player is 1 or 2)
                    status=$"{bag.Actions[tag].Player}P 出战"+(status=="—"?"":" · "+status);
                matches.Add(new(row, status,iRow+1,change,filters.ShowIcons?portraits:null));
            }
            table.ItemsSource = matches;
            overview.Text = matches.Count == 0 ? "没有符合当前筛选的记录。" : active != null
                ? $"达标 {matches.Count(r => r.Status == "达标")} 项 · 资质缺失 {matches.Count(r => r.Status == "资质缺失")} 项 · 身份待核 {matches.Count(r => r.Status == "身份待核")} 项"
                : hasThresholds
                ? $"达标 {matches.Count(row => row.Status == "达标"):N0} 项 · 资质缺失 {matches.Count(row => row.Status == "资质缺失"):N0} 项"
                : $"显示 {matches.Count:N0} 项 · 资质缺失 {matches.Count(row => row.Status == "资质缺失"):N0} 项";
            overview.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        }
    }

    private DataGrid BuildCompanionBagTable(string label, bool pets,bool linked)
    {
        var table = new DataGrid
        {
            AutoGenerateColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            BorderThickness = new Thickness(0),
            ColumnHeaderHeight = 36,
            RowHeight = 36,
            IsReadOnly = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            SelectionMode = DataGridSelectionMode.Single
        };
        var textStyle = new Style(typeof(TextBlock));
        textStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(10, 0, 6, 0)));
        textStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        textStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        var numeric = new Style(typeof(TextBlock), textStyle);
        numeric.Setters.Add(new Setter(TextBlock.FontFamilyProperty, Resource<FontFamily>("MonoFont")));
        numeric.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
        numeric.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(4, 0, 12, 0)));
        var numericHeader = new Style(typeof(DataGridColumnHeader), (Style)FindResource(typeof(DataGridColumnHeader)));
        numericHeader.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Right));
        numericHeader.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(3, 0, 12, 0)));
        AutomationProperties.SetName(table, label + "背包列表");
        AddColumn("序号",nameof(CompanionBagRow.Slot),.55,57);
        table.Columns.Add(new DataGridTemplateColumn {
            Header="名称",SortMemberPath="Companion.Name",CellTemplate=Resource<DataTemplate>("CompanionName"),
            Width=new DataGridLength(1.6,DataGridLengthUnitType.Star),MinWidth=120
        });
        if(linked)AddColumn("捕捉变化",nameof(CompanionBagRow.Change),1,92,false);
        AddColumn("品种", "Companion.SpeciesName", 1.4, 102, number: false);
        if (pets) AddColumn("品质", nameof(CompanionBagRow.Quality), 0.65, 58, number: false);
        AddColumn("等级", "Companion.Level", 0.65, 58);
        AddColumn("生命资质", "Companion.HealthAptitude", 1, 80);
        AddColumn("攻击资质", "Companion.AttackAptitude", 1, 80);
        AddColumn("防御资质", "Companion.DefenseAptitude", 1, 80);
        if(pets)
        {
            AddColumn("潜力","Companion.Potential",.65,60);
            AddColumn("根骨","Companion.Bone",.65,60);
            AddColumn("灵力","Companion.Spirit",.65,60);
        }
        table.Columns.Add(new DataGridTemplateColumn
        {
            Header = "筛选状态", SortMemberPath = nameof(CompanionBagRow.Status),
            CellTemplate = Resource<DataTemplate>("CompanionStatus"),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 96
        });
        AddColumn("品种编号","Companion.SpeciesId",1,96);
        table.FrozenColumnCount=2;
        return table;

        void AddColumn(string title, string property, double width, double minWidth, bool number = true)
        {
            table.Columns.Add(new DataGridTextColumn
            {
                Header = title,
                Binding = new Binding(property) { TargetNullValue = "—" },
                ElementStyle = number ? numeric : textStyle,
                HeaderStyle = number ? numericHeader : (Style)FindResource(typeof(DataGridColumnHeader)),
                Width = new DataGridLength(width, DataGridLengthUnitType.Star),
                MinWidth = minWidth
            });
        }
    }
}
