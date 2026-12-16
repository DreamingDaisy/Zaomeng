using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private void EditQuickDailyOptions(AppDialog owner,TaskInstance task)
    {
        var draft=task.Copy();
        var dialog=new AppDialog(owner,TaskLabel(task)+" · 执行设置",640);
        BuildDailyOptions(dialog.Body,draft,()=>{});
        dialog.AddAction("取消",DialogChoice.Cancel);
        dialog.Actions.Children.Add(Button("应用设置",()=>{
            if (!EditsValid()) return;
            var issue=validator.Validate(new RoutinePlan{Tasks=[draft]}).FirstOrDefault();
            if (issue!=null) { Notice(issue.Message);return; }
            task.Settings=draft.Settings;
            task.Daily=draft.Daily;
            dialog.Finish(DialogChoice.Primary);
        },true));
        try { dialog.ShowDialog(); }
        finally { inputErrors.RemoveWhere(k=>k.StartsWith(draft.InstanceId.ToString(),StringComparison.Ordinal)); }
    }

    private async void ShowQuickDaily()
    {
        if (!EditsValid()) return;
        var profile=state.ActiveProfile;
        var context=AccountState.ResourceContext;
        var plan=QuickDailyPlan.Draft(catalog,profile,context?.Save);
        bool SameContext()=>ReferenceEquals(profile,state.ActiveProfile) && AccountState.ResourceContext==context;
        var dialog=new AppDialog(this,"一键日常 · "+profile.Name,Math.Min(950,SystemParameters.WorkArea.Width-20));
        string scope=context==null ? "离线模板 · 首次进入的存档可沿用任务选择和次数，执行需进入存档。" :
            $"当前存档 · {IdentityLabel(AccountState.SelectedSave?.CharacterName)} · 槽位 {AccountState.SelectedSave?.Slot} · "+
            (QuickDailyPlan.HasSave(profile,context.Save)?"已读取专属配置":profile.QuickDaily==null?
                "首次设置，保存后单独使用":"沿用离线模板，未带入额外授权和宠物队伍");
        var location = Callout(Text(scope, 12, true, "AccentBrush"), "TintBrush", "TintBorderBrush");
        location.Margin = new(0, 0, 0, 12);
        dialog.Body.Children.Add(location);
        var toolbar=new DockPanel {Margin=new(0,0,0,10)};
        var selected=new CheckBox {Content="只看已选",VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,12,0)};
        var help=Button("说明必看",()=>AppDialog.ShowMessage(dialog,"一键日常说明",
            "每个本地档案按账号、区服和游戏存档分别保存日常，不改动当前执行方案。未进入存档时编辑离线模板，不覆盖已保存的存档配置。新存档从模板沿用任务和参数，需重新核对道具、贡献、点券、分解和出战队伍。按列表从上到下执行。点击设置可检查消耗权限、出战宠物和等待时间。\n\n"+
            "执行可能消耗体力、灵魂、道具、挑战次数或已授权的点券。守卫须弥山可另行勾选分解羽毛。请核对存档与各项设置，执行中可在运行监视器请求停止。"));
        var search=new TextBox {Tag="搜索任务名称",MaxLength=64};
        AutomationProperties.SetName(search,"一键日常搜索");
        DockPanel.SetDock(help,Dock.Right);toolbar.Children.Add(help);
        DockPanel.SetDock(selected,Dock.Right);toolbar.Children.Add(selected);
        toolbar.Children.Add(search);dialog.Body.Children.Add(toolbar);
        var status=HelpText("");
        status.Margin=new(0,0,0,8);
        dialog.Body.Children.Add(status);
        var list=new StackPanel();
        var scroll=Scroll(list);
        scroll.Height=Math.Min(528,Math.Max(180,SystemParameters.WorkArea.Height-390));
        dialog.Body.Children.Add(scroll);
        var rows=new List<(TaskInstance Task,FrameworkElement Row)>();
        var invalid=new HashSet<TaskInstance>();
        var countFields=new Dictionary<TaskInstance,TextBox>();
        var roundLabels=new Dictionary<TaskInstance,TextBlock>();
        dialog.AddAction("取消",DialogChoice.Cancel);
        var save=Button("保存配置",()=>{});
        var start=Button("开始执行",()=>{},true);
        save.Margin=new(8,0,0,0);start.Margin=new(8,0,0,0);
        dialog.Actions.Children.Add(save);
        dialog.Actions.Children.Add(start);
        string? Reason()=>invalid.Count>0 ? "请修正次数，允许 1 至 10000。" :
            QuickDailyPlan.Unavailable(plan)??CurrentPlanBlocker(plan);
        void Refresh()
        {
            int enabled=plan.Tasks.Count(t=>t.Enabled);
            foreach(var (item,row) in rows)
                row.Visibility=(!selected.IsChecked.GetValueOrDefault() || item.Enabled) &&
                    TaskLabel(item).Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase) || invalid.Contains(item)
                    ? Visibility.Visible : Visibility.Collapsed;
            foreach(var (task,box) in countFields)
            {
                var hint=DailyExecutionCatalog.RoundHint(task);
                box.IsEnabled=invalid.Contains(task) || !DailyExecutionCatalog.FixedRounds(task);
                box.ToolTip=hint??"次数（1 至 10000）";
                roundLabels[task].Text=hint??"";
                roundLabels[task].Visibility=hint==null ? Visibility.Collapsed : Visibility.Visible;
            }
            var reason=Reason();
            status.Text=$"已选 {enabled}/{plan.Tasks.Count} 项  ·  "+(reason??"按下列顺序执行，开始前请核对消耗。");
            save.IsEnabled=invalid.Count==0 && SameContext();
            start.IsEnabled=captureDirectory==null && context!=null && reason==null && context==AccountState.ResourceContext;
        }
        foreach(var task in plan.Tasks)
        {
            var line=Columns(new GridLength(198),new GridLength(1,GridUnitType.Star),new GridLength(92),new GridLength(78));
            var check=new CheckBox {Content=TaskLabel(task),IsChecked=task.Enabled,VerticalAlignment=VerticalAlignment.Center};
            AutomationProperties.SetName(check,task.DefinitionId);
            var numbered=Columns(new GridLength(33),new GridLength(1,GridUnitType.Star));
            var number=MonoText($"{rows.Count+1:00}");
            number.VerticalAlignment=VerticalAlignment.Center;
            Add(numbered,number,0);Add(numbered,check,1);Add(line,numbered,0);
            check.Checked+=(_,_)=>{ task.Enabled=true; Refresh(); };
            check.Unchecked+=(_,_)=>{ task.Enabled=false; Refresh(); };
            var choices=new List<FrameworkElement>();
            ComboBox? tier=null,rohanTarget=null;
            bool adjustingTier=false;
            if (task.Kind=="daily")
            foreach(var field in catalog.Task(task.DefinitionId).Fields.Where(f=>f.Key!="enabled"))
            {
                if (field.Type=="choice")
                {
                    var picker=new ComboBox { ItemsSource=DailyExecutionCatalog.DisplayChoices(task,field),SelectedValuePath="Index",
                        SelectedValue=task.Values[field.Key],MaxDropDownHeight=330,ItemContainerStyle=Resource<Style>("ChoiceItemStyle") };
                    AutomationProperties.SetName(picker,task.DefinitionId+"."+field.Key);
                    picker.ToolTip=DailyExecutionCatalog.RouteHint(task)??field.Label;
                    if (task.DefinitionId=="RCP-020" && field.Key=="mode") tier=picker;
                    if (task.DefinitionId=="RCP-020" && field.Key=="target") rohanTarget=picker;
                    picker.SelectionChanged+=(_,_)=>{
                        if (adjustingTier) return;
                        if (picker.SelectedItem is not ChoiceOption { IsSelectable:true } value)
                        { picker.SelectedValue=task.Values[field.Key];return; }
                        task.Values[field.Key]=value.Index;
                        if (tier!=null && field.Key=="target")
                        {
                            adjustingTier=true;
                            tier.ItemsSource=DailyExecutionCatalog.DisplayChoices(task,catalog.Task(task.DefinitionId).Fields.Single(f=>f.Key=="mode"));
                            tier.SelectedValue=task.Values["mode"];
                            adjustingTier=false;
                        }
                        foreach(var c in choices) c.ToolTip=DailyExecutionCatalog.RouteHint(task)??field.Label;
                        Refresh();
                    };
                    choices.Add(picker);
                }
                else
                {
                    var input=MonoInput(task.Values[field.Key].ToString(CultureInfo.InvariantCulture));
                    input.MaxLength=5;input.Margin=new(6,0,6,0);
                    input.ToolTip="次数（1 至 10000）";
                    AutomationProperties.SetName(input,task.DefinitionId+"."+field.Key);
                    input.TextChanged+=(_,_)=>{
                        bool ok=int.TryParse(input.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var count) && count is >=1 and <=10000;
                        if (ok) { task.Values[field.Key]=count;invalid.Remove(task); } else invalid.Add(task);
                        input.SetResourceReference(Control.BorderBrushProperty,ok?"LineBrush":"ErrorBrush");
                        Refresh();
                    };
                    countFields[task]=input;
                    Add(line,input,2);
                }
            }
            if (choices.Count>0) Add(line,FormGrid(choices,choices.Count),1);
            else
            {
                var note=HelpText(DailyExecutionCatalog.IsPrepared(task) ? DailyHint(task) : "按顺序领取免费奖励。");
                note.VerticalAlignment=VerticalAlignment.Center;
                Add(line,note,1);
            }
            if (DailyExecutionCatalog.IsPrepared(task))
            {
                var settings=Button("设置",()=>{ EditQuickDailyOptions(dialog,task); Refresh(); });
                settings.Padding=new(6,4,6,4);
                Add(line,settings,3);
            }
            var section=new StackPanel();
            section.Children.Add(line);
            if(rohanTarget!=null && tier!=null)
            {
                var strip=RohanPicker(rohanTarget,tier);
                strip.Margin=new(198,4,0,5);
                section.Children.Add(strip);
            }
            if (countFields.ContainsKey(task))
            {
                var hint=HelpText("");
                hint.Margin=new(198,4,0,0);
                roundLabels[task]=hint;
                section.Children.Add(hint);
            }
            var row = new Border { Child = section, Padding = new(0, 6, 0, 6), BorderThickness = new(0, 0, 0, 1) };
            row.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            rows.Add((task, row));
            list.Children.Add(row);
        }
        search.TextChanged+=(_,_)=>Refresh();
        selected.Checked+=(_,_)=>Refresh();selected.Unchecked+=(_,_)=>Refresh();
        bool Commit()
        {
            if (!SameContext()) { Notice("当前存档或档案已改变，请重新打开一键日常。");return false; }
            if (invalid.Count>0)return false;
            var issue=validator.Validate(plan).FirstOrDefault();
            if (issue!=null) { Notice(issue.Message); return false; }
            return QuickDailyPlan.Commit(profile,context?.Save,plan,()=>{
                if(captureDirectory==null)return TrySave();
                validator.RequireValid(state);
                return true;
            });
        }
        save.Click+=(_,_)=>{ if (Commit()) dialog.Finish(DialogChoice.Primary); };
        start.Click+=(_,_)=>{
            if (captureDirectory!=null || context==null || context!=AccountState.ResourceContext || Reason()!=null) return;
            var tasks=plan.Tasks.Where(t=>t.Enabled).ToList();
            if (!tasks.All(CheckDailyTeam)) return;
            var warnings=tasks.Where(t=>QuickDailyPlan.ExtraCosts(t)!=null)
                .Select(t=>TaskLabel(t)+" · "+QuickDailyPlan.ExtraCosts(t)).ToList();
            var confirm=AppDialog.Message(dialog,"确认执行一键日常",
                $"本地档案 {profile.Name} · {IdentityLabel(AccountState.Account?.DisplayName)} · {IdentityLabel(AccountState.SelectedSave?.CharacterName)}\n"+
                string.Join(" → ",tasks.Select(t=>t.DefinitionId=="RCP-020" || DailyExecutionCatalog.RoundHint(t)!=null ? TaskLabel(t)+"（"+Summary(t)+"）" : TaskLabel(t)))+"\n\n将保存本次配置并执行，可能消耗体力、灵魂和挑战次数。"+
                (warnings.Count==0?"":"\n额外授权与设置\n"+string.Join("\n",warnings)),
                "保存并执行",cancel:"取消");
            confirm.ShowDialog();
            if (confirm.Choice==DialogChoice.Primary && context==AccountState.ResourceContext && Reason()==null && Commit())
                dialog.Finish(DialogChoice.Secondary);
        };
        Refresh();dialog.ShowDialog();
        if (dialog.Choice==DialogChoice.Secondary && context!=null && SameContext())
            await StartDungeonPlanAsync(plan);
    }
}
