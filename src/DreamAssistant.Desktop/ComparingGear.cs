using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private static readonly string[] OriginalStats=[
        "hpMax","mpMax","atk","phyDef","magRes","hit","dodge","critical",
        "reHP","reMP","suckBlood","backLash","lucky","reduceMagDef","guardian","toughness"
    ];
    private sealed record GearStat(string Key,string Title)
    {
        public override string ToString()=>Title;
    }
    private sealed class GearComparisonRow(EquipmentOrganizerRow row)
    {
        public EquipmentOrganizerRow Source=>row;
        public int Slot=>row.Index+1;
        public string State=>row.Included?"已勾选":row.Item.Locked switch {true=>"已锁定",false=>"—",_=>"锁定未知"};
        public Dictionary<string,double?> Stats {get;}=GameInventoryItem.AttributeNames.Keys.ToDictionary(k=>k,
            k=>row.Item.Attributes.TryGetValue(k,out var value)?(double?)value:null);
    }

    private EquipmentOrganizerRow? CompareGear(string kind,EquipmentOrganizerRow[] visible,EquipmentOrganizerRow? initial)
    {
        var dialog=new AppDialog(this,kind+"属性对比",Math.Min(1220,SystemParameters.WorkArea.Width-36));
        var all=visible.Select(row=>new GearComparisonRow(row)).ToArray();
        var stats=OriginalStats.Concat(GameInventoryItem.AttributeNames.Keys.Except(OriginalStats)
                .Where(k=>visible.Any(row=>row.Item.Attributes.ContainsKey(k))))
            .Select(k=>new GearStat(k,k=="reduceMagDef"?"破魔":GameInventoryItem.AttributeNames[k])).ToArray();
        var sort=new ComboBox { ItemsSource=stats.Prepend(new GearStat("","背包原序")).ToArray(),
            Width=145,SelectedIndex=0,Margin=new(0,0,10,0) };
        AutomationProperties.SetName(sort,"优先比较属性");
        var selected=new CheckBox {Content="只看已勾选",VerticalAlignment=VerticalAlignment.Center,Margin=new(10,0,12,0)};
        var summary=Text("",12,true,"AccentBrush");
        summary.VerticalAlignment=VerticalAlignment.Center;
        var tools=new WrapPanel {Margin=new(0,0,0,10)};
        tools.Children.Add(sort);
        tools.Children.Add(selected);
        tools.Children.Add(summary);
        dialog.Body.Children.Add(tools);
        var table=new DataGrid {
            Height=Math.Clamp(100+all.Length*36,220,Math.Max(220,Math.Min(540,SystemParameters.WorkArea.Height-380))),
            HeadersVisibility=DataGridHeadersVisibility.Column,ColumnHeaderHeight=36,RowHeight=36,
            IsReadOnly=true,SelectionUnit=DataGridSelectionUnit.FullRow,SelectionMode=DataGridSelectionMode.Single,
            CanUserAddRows=false,CanUserDeleteRows=false,CanUserReorderColumns=false,CanUserResizeRows=false,
            EnableRowVirtualization=true,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto
        };
        AutomationProperties.SetName(table,kind+"属性对比表");
        DataGridTextColumn AddColumn(string label,string path,int width,bool numeric=false,int minimum=68)
        {
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(8,0,numeric ? 12 : 8,0)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            if(numeric)
            {
                style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty,TextAlignment.Right));
                style.Setters.Add(new Setter(TextBlock.FontFamilyProperty,Resource<FontFamily>("MonoFont")));
            }
            var column=new DataGridTextColumn {Header=label,Width=width,MinWidth=numeric ? minimum : 54,ElementStyle=style,
                SortMemberPath=path,Binding=new Binding(path){Mode=BindingMode.OneWay,TargetNullValue="—"}};
            table.Columns.Add(column);
            return column;
        }
        var original=AddColumn("序号","Slot",68,true);
        AddColumn("名称","Source.Item.Name",160);
        AddColumn("状态","State",92);
        AddColumn("类型","Source.Item.Category",88);
        AddColumn("品质","Source.Quality",105);
        AddColumn("等级","Source.Item.Level",68,true);
        AddColumn("数量","Source.Item.Quantity",68,true);
        var columns = stats.ToDictionary(s => s.Key, s =>
        {
            bool integer = s.Key is "hpMax" or "mpMax" or "atk" or "phyDef" or "magRes";
            int width = s.Title.Length > 2 ? 110 : integer ? 80 : 84;
            return AddColumn(s.Title, $"Stats[{s.Key}]", width, true, integer ? 68 : 74);
        });
        AddColumn("物品编号","Source.Item.ItemId",122,true);
        AddColumn("图片资源","Source.PictureNumber",108,true);
        table.FrozenColumnCount=2;
        dialog.Body.Children.Add(table);
        var line=Text("",13,true,"AccentBrush");
        line.Margin=new(0,12,0,6);
        var preview=new WrapPanel();
        dialog.Body.Children.Add(preview);
        var legend = HelpText("范围为打开时的筛选结果。选择属性可将该列移到名称后，默认从高到低。点击表头切换排序。— 表示未读取。定位不改变整理清单。", 18);
        legend.Margin = new(0, 6, 0, 0);
        dialog.Body.Children.Add(legend);
        dialog.AddAction("关闭",DialogChoice.Cancel);
        var locate=dialog.AddAction("定位到背包",DialogChoice.Primary,primary:true);
        void ShowRow()
        {
            var row=table.SelectedItem as GearComparisonRow;
            locate.IsEnabled=row!=null;
            preview.Children.Clear();
            if(row!=null)AddGearPicture(preview,row.Source.Item.ItemId,row.Source.Feathers);
            preview.Children.Add(line);
            line.Text=row==null?"没有符合条件的条目。":
                $"序号 {row.Slot} · {row.Source.Item.Name} · #{row.Source.Item.ItemId} · {row.Source.Quality} · {row.State}";
        }
        table.SelectionChanged+=(_,_)=>ShowRow();
        bool arranging=false;
        var focus=original;
        bool descending=false;
        void Refresh()
        {
            var prior=(table.SelectedItem as GearComparisonRow)?.Source??initial;
            var rows=all.Where(r=>selected.IsChecked!=true || r.Source.Included).ToArray();
            var key=columns.FirstOrDefault(kv=>kv.Value==focus).Key;
            if(key!=null)
                rows=rows.OrderBy(r=>!r.Stats[key].HasValue).ThenBy(r=>descending?-r.Stats[key]:r.Stats[key]).ThenBy(r=>r.Slot).ToArray();
            else if(descending)Array.Reverse(rows);
            table.ItemsSource=rows;
            foreach(var column in table.Columns) column.SortDirection=null;
            focus.SortDirection=descending?ListSortDirection.Descending:ListSortDirection.Ascending;
            table.SelectedItem=rows.FirstOrDefault(r=>r.Source==prior)??rows.FirstOrDefault();
            summary.Text=$"显示 {rows.Length} / {all.Length} 项"+(key==null?"":$" · {focus.Header}已读取 {rows.Count(r=>r.Stats[key]!=null)} 项");
            ShowRow();
        }
        void Choose(GearStat stat,bool reverse)
        {
            focus=stat.Key.Length==0?original:columns[stat.Key];
            descending=reverse;
            if(focus!=original)focus.DisplayIndex=2;
            Refresh();
            if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem,focus);
        }
        sort.SelectionChanged+=(_,_)=>{
            if(!arranging && sort.SelectedItem is GearStat stat)Choose(stat,stat.Key.Length>0);
        };
        table.Sorting+=(_,e)=>{
            var stat=stats.FirstOrDefault(s=>columns[s.Key]==e.Column);
            if(stat==null && e.Column!=original)return;
            e.Handled=true;
            bool reverse=e.Column.SortDirection==ListSortDirection.Ascending ||
                stat!=null && e.Column.SortDirection==null;
            arranging=true;
            sort.SelectedIndex=stat==null?0:Array.IndexOf(stats,stat)+1;
            arranging=false;
            Choose((GearStat)sort.SelectedItem,reverse);
        };
        selected.Checked+=(_,_)=>Refresh();
        selected.Unchecked+=(_,_)=>Refresh();
        Refresh();
        dialog.ShowDialog();
        return dialog.Choice==DialogChoice.Primary?(table.SelectedItem as GearComparisonRow)?.Source:null;
    }
}
