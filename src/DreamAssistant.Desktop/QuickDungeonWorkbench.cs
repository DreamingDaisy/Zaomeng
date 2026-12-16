using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private async void ShowQuickDungeon(int slot,WantedGroup? palaceSample=null)
    {
        if (!EditsValid() || palaceSample!=null && captureDirectory==null) return;
        var profile = state.ActiveProfile;
        var context = AccountState.ResourceContext;
        bool range = slot == 0, souls = slot == -1;
        string title = range ? "一键通关" : souls ? "刷灵魂" : $"快捷副本 {slot}";
        var options = slot > 0 ? QuickStage.SlotOptions(catalog) : QuickStage.Mainline(catalog);
        var saved = profile.QuickSlots?.GetValueOrDefault(slot);
        var draft=Draft().Dungeon;
        var initial = options.FirstOrDefault(s => s.Map.ControlId == (saved?.StageId ?? draft?.StageId) &&
            s.VariantId==(saved?.VariantId ?? draft?.VariantId ?? "default")) ?? options.First();
        if(slot>0 && saved==null && initial.Details==null)initial=options.First(s=>s.Details!=null);
        var dialog = new AppDialog(this, title, Math.Min(640, SystemParameters.WorkArea.Width));
        var first = new ComboBox { ItemsSource = options, SelectedItem = initial, IsTextSearchEnabled = true };
        var last = new ComboBox { ItemsSource = options, SelectedItem = options.Last() };
        var count = MonoInput((saved?.Count ?? 1).ToString());
        var delay=MonoInput((saved?.DelayMs??1000).ToString());
        var gap=MonoInput((saved?.GapMs??1000).ToString());
        count.MaxLength=delay.MaxLength=gap.MaxLength=5;
        System.Windows.Automation.AutomationProperties.SetName(count,"快捷次数");
        System.Windows.Automation.AutomationProperties.SetName(delay,"快捷结算间隔");
        System.Windows.Automation.AutomationProperties.SetName(gap,"快捷轮间等待");
        var clear = new CheckBox { Content = "推进通关进度", IsChecked = saved?.Clear ?? false, Margin = new Thickness(0, 8, 0, 8) };
        var mode=new ComboBox {ItemsSource=new[]{PalaceSouls.Title,"自选主线 · 不推进进度"},SelectedIndex=souls && saved==null ? 0 : 1};
        TextBlock Guidance(string message)
        {
            var note = HelpText(message);
            note.Margin = new(0, 8, 0, 10);
            return note;
        }
        if(souls)dialog.Body.Children.Add(Field("刷灵魂路线",mode));
        var mainOptions=new StackPanel();
        dialog.Body.Children.Add(mainOptions);
        var search=new TextBox {Tag="关卡、编号、BOSS 或副本奖励",MaxLength=72};
        System.Windows.Automation.AutomationProperties.SetName(search,"查找关卡和奖励");
        var extra=new CheckBox {Content="含扩展副本",IsChecked=slot>0 && initial.Details==null,
            Margin=new(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        var details=HelpText("");
        System.Windows.Automation.AutomationProperties.SetName(details,"关卡奖励预览");
        if(!range)
        {
            var filters=new DockPanel {Margin=new(0,0,0,8)};
            if(slot>0){DockPanel.SetDock(extra,Dock.Right);filters.Children.Add(extra);}
            filters.Children.Add(search);
            mainOptions.Children.Add(filters);
        }
        mainOptions.Children.Add(Field(range ? "起始关卡" : "目标关卡", first));
        if(!range)
        {
            var card=Callout(details);
            card.Margin=new(0,0,0,8);
            card.ToolTip="游戏配置中的副本奖励仅供参考，不保证本轮掉落。";
            mainOptions.Children.Add(card);
        }
        if (range)
        {
            mainOptions.Children.Add(Field("结束关卡", last));
            mainOptions.Children.Add(Field("结算间隔 ms（1 至 60000，遵守关卡最低时长）", delay));
        }
        else
        {
            mainOptions.Children.Add(FormGrid([
                Field("次数（1 至 10000）", count),
                Field("结算间隔 ms（1 至 60000）", delay),
                Field("轮间等待 ms（0 至 60000）", gap)
            ], columns: 3));
            mainOptions.Children.Add(HelpText("结算间隔遵守关卡最低时长。"));
        }
        if (slot > 0) mainOptions.Children.Add(clear);
        var description = Guidance(range ? "逐关结算，每关一次。会改变存档通关进度，原版提示新号存在封号风险。请先核对起止关卡，结算确认不保证下一关已解锁。" :
            souls ? "重复刷取所选主线，不推进通关进度。按运行前后两次灵魂余额计算净变化，收益以实际结算为准。" :
            "配置奖励不保证实际掉落。下方为当前档案该位置上次执行的结果。");
        mainOptions.Children.Add(description);
        var palace=new StackPanel();
        var query=Button("查询守卫太宗悬赏",()=>{});
        query.HorizontalAlignment = HorizontalAlignment.Left;
        query.Style = Resource<Style>("AccentTintButton");
        var offers=new StackPanel();
        var info=Guidance("请进入存档后查询。查询可能更新游戏中的悬赏列表。");
        var selectedRows=new List<WantedRow>();
        var group=palaceSample;
        bool busy=false;
        bool Palace()=>souls && mode.SelectedIndex==0;
        if(souls)
        {
            dialog.Body.Children.Add(palace);
            palace.Children.Add(Guidance("原版使用皇宫 3006。此处通过普通悬赏进入，每条仅执行一次，会接取、完成并交付所选任务，消耗悬赏次数。没有对应任务时不会改刷其他关卡。"));
            palace.Children.Add(query);
            palace.Children.Add(info);
            palace.Children.Add(offers);
        }
        var summary = Guidance("");
        dialog.Body.Children.Add(summary);
        QuickOrigin? source=slot>0 ? new(profile.ProfileId,slot) :
            context==null ? null : new(profile.ProfileId,slot,QuestReceipt.Scope(context.Save));
        var routePreview=new TextBox {IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MaxHeight=190,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        if(range)
        {
            System.Windows.Automation.AutomationProperties.SetName(routePreview,"主线执行顺序");
            dialog.Body.Children.Add(Field("主线执行顺序 · 关联区域仅供核对，不另行进入",routePreview));
            if(source!=null)
            {
                try
                {
                    if(QuickCompletion.Unconfirmed(source,options,ExecutionJournal.Read()) is {} resume)
                    {
                        var restore=Button($"填入上次未确认范围 · {options[resume.First].Map.Name} 至 {options[resume.Last].Map.Name}",()=>{
                            first.SelectedIndex=resume.First;last.SelectedIndex=resume.Last;
                        });
                        dialog.Body.Children.Add(restore);
                        dialog.Body.Children.Add(Guidance("上次未确认的关卡可能已完成，请先在游戏内核对进度。填入范围不会自动运行。"));
                    }
                }
                catch(Exception ex) when(ex is System.IO.IOException or System.IO.InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
                { dialog.Body.Children.Add(Guidance("上次执行记录未能读取，请手动选择范围。")); }
            }
        }
        if (slot>0 && source!=null)
        {
            string report;
            try { report=QuickDrops.Describe(source,ExecutionJournal.Read(),MaterialJournal.Read()); }
            catch(Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            { report="掉落记录暂时无法读取。"; }
            var output=new TextBox { Text=report,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MaxHeight=160,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
            var drops = new StackPanel();
            drops.Children.Add(Text($"位置 {slot} · 上次掉落信息", 12, true, "MutedBrush"));
            output.Margin = new(0, 6, 0, 0);
            drops.Children.Add(output);
            dialog.Body.Children.Add(Callout(drops));
        }
        dialog.AddAction("取消", DialogChoice.Cancel);
        var save = dialog.AddAction(range ? "加入当前方案" : "仅保存", DialogChoice.Secondary);
        var run = dialog.AddAction("确认并运行", DialogChoice.Primary, primary: true);
        RoutinePlan? plan = null;
        void DrawOffers()
        {
            selectedRows.Clear();
            offers.Children.Clear();
            if(group==null)return;
            var rows=PalaceSouls.Available(group);
            info.Text=$"普通悬赏剩余 {group.Remaining} 次，可选 {rows.Length} 条。"+
                (rows.Length==0?"当前没有可执行的守卫太宗任务。":"配置奖励仅供参考，净变化以执行后余额为准。");
            foreach(var row in rows)
            {
                var prize=QuestReward.For(row,"normal")!;
                var check=new CheckBox {Content=$"#{row.Id} · {row.StateText} · 配置灵魂 {prize.Souls:N0}",Margin=new(0,5,0,5)};
                check.Checked+=(_,_)=>{selectedRows.Add(row);Update();};
                check.Unchecked+=(_,_)=>{selectedRows.Remove(row);Update();};
                offers.Children.Add(check);
            }
        }
        void Update()
        {
            plan = null;
            if(souls)
            {
                mainOptions.Visibility=save.Visibility=Palace()?Visibility.Collapsed:Visibility.Visible;
                palace.Visibility=Palace()?Visibility.Visible:Visibility.Collapsed;
                mode.IsEnabled=!busy;
                query.IsEnabled=!busy && context!=null && captureDirectory==null && !readOnlyUseBuild;
                run.Content=Palace()?"确认完成并交付":"确认并运行";
                if(Palace())
                {
                    run.IsEnabled=save.IsEnabled=false;
                    if(group!=null && !busy)plan=PalaceSouls.Plan(group,selectedRows);
                    if(plan==null)
                    {
                        summary.Text=selectedRows.Count==0?"请查询并勾选需要执行的任务。":"超出可用次数或任务已变化。";
                        return;
                    }
                    var blocker=CurrentPlanBlocker(plan);
                    summary.Text=$"已选 {plan.Tasks.Count} 条，按勾选顺序执行。不追加点券。"+(blocker==null?"":"\n"+blocker);
                    run.IsEnabled=blocker==null && context!=null && captureDirectory==null;
                    return;
                }
            }
            routePreview.Clear();
            save.IsEnabled = run.IsEnabled = false;
            if (first.SelectedItem is not QuickStage start || last.SelectedItem is not QuickStage end)
            {
                details.Text=first.Items.Count==0 ? "未找到关卡，请更换关键词。" : $"匹配 {first.Items.Count} 项，请选择关卡。";
                summary.Text="";
                return;
            }
            details.Text=start.Description;
            if (!int.TryParse(delay.Text.Trim(),out int ms) || ms is <1 or >60000 ||
                !int.TryParse(gap.Text.Trim(),out int wait) || wait is <0 or >60000)
            { summary.Text="结算间隔须为 1 至 60000 毫秒，轮间等待须为 0 至 60000 毫秒。"; return; }
            if (range)
            {
                if (start.Map.MapId > end.Map.MapId) { summary.Text = "结束关卡不能早于起始关卡。"; return; }
                plan = QuickStage.ClearRange(catalog, start.Map.MapId, end.Map.MapId,ms);
                routePreview.Text=QuickStage.Preview(options.Where(s=>s.Map.MapId>=start.Map.MapId && s.Map.MapId<=end.Map.MapId));
            }
            else
            {
                if (!int.TryParse(count.Text.Trim(), out int n) || n is < 1 or > 10000)
                { summary.Text = "请输入 1 至 10000 的整数次数。"; return; }
                plan = new() { Name = $"{title} · {start.Map.Name}", Tasks = [start.TaskFor(n, slot > 0 && clear.IsChecked == true,ms,wait)] };
            }
            if (DungeonExecutionCatalog.PlanBlocker(plan) is { } error) { summary.Text = error; return; }
            save.IsEnabled = !range || Plan.Tasks.Count + plan.Tasks.Count <= 500;
            var reason = CurrentPlanBlocker(plan);
            run.IsEnabled = reason == null && context != null;
            summary.Text = (range ? $"共 {plan.Tasks.Count} 关，按主线顺序运行。" :
                $"共 {plan.Tasks[0].Settings.RepeatCount} 次。{start.Map.RouteLabel ?? start.Map.Name}") +
                " 不追加点券，资源不足时停止。" + (reason == null ? "" : "\n" + reason);
        }
        mode.SelectionChanged+=(_,_)=>Update();
        query.Click+=async (_,_)=>{
            if(busy || captureDirectory!=null || readOnlyUseBuild || materialTrialActive || readingResources ||
               AccountState.Busy || context==null || context!=AccountState.ResourceContext || AccountState.Account is not {} account)return;
            busy=readingResources=true;
            group=null;DrawOffers();info.Text="正在查询普通悬赏…";Update();
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                var groups=await accountAdapter.ReadWantedAsync(account,context.Save,timeout.Token);
                if(!dialog.IsVisible || accountUiClosed)return;
                if(context!=AccountState.ResourceContext || !ReferenceEquals(profile,state.ActiveProfile))
                {info.Text="存档或档案已变化，请重新打开。";return;}
                group=groups.Single(g=>g.Group=="normal");
                DrawOffers();
            }
            catch(Exception ex) when(ex is System.IO.IOException or System.IO.InvalidDataException or InvalidOperationException
                or OperationCanceledException or TimeoutException or GameAccountSessionExpiredException)
            {info.Text="未能核对悬赏，请重新同步存档。";}
            finally
            {
                busy=readingResources=false;
                if(!accountUiClosed)RefreshMaterialIndicators();
                if(dialog.IsVisible)Update();
            }
        };
        DrawOffers();
        void FilterStages()
        {
            var prior=first.SelectedItem as QuickStage;
            var found=options.Where(s=>(extra.IsChecked==true || s.Details!=null) && s.Matches(search.Text))
                .OrderBy(s=>s.Details==null).ThenBy(s=>s.Details==null ? 0 : s.Map.MapId).ToArray();
            first.ItemsSource=found;
            first.SelectedItem=prior!=null && found.Contains(prior) ? prior :
                found.Length==1 ? found[0] : string.IsNullOrWhiteSpace(search.Text) && found.Contains(initial) ? initial : null;
            Update();
        }
        first.SelectionChanged += (_, _) => Update();
        if(!range)
        {
            search.TextChanged+=(_,_)=>FilterStages();
            extra.Checked+=(_,_)=>FilterStages();
            extra.Unchecked+=(_,_)=>FilterStages();
            FilterStages();
        }
        last.SelectionChanged += (_, _) => Update();
        delay.TextChanged+=(_,_)=>Update();
        gap.TextChanged+=(_,_)=>Update();
        count.TextChanged += (_, _) => Update();
        clear.Click += (_, _) => Update();
        Update();
        dialog.ShowDialog();
        if (dialog.Choice == DialogChoice.Cancel || plan == null || !ReferenceEquals(profile, state.ActiveProfile)) return;
        validator.RequireValid(plan);
        if (!range && !Palace())
        {
            var task = plan.Tasks.Single();
            profile.QuickSlots ??= [];
            profile.QuickSlots[slot] = new(task.Dungeon!.StageId, task.Settings.RepeatCount, !task.Settings.DoNotClear,
                task.Dungeon.VariantId,task.Settings.SettlementDelayMs,task.Settings.BetweenRoundsMs);
            if (!TrySave())
            {
                if (saved == null) profile.QuickSlots.Remove(slot); else profile.QuickSlots[slot] = saved;
                return;
            }
            RenderPage();
        }
        if (dialog.Choice == DialogChoice.Secondary)
        {
            if (range && Plan.Tasks.Count + plan.Tasks.Count <= 500)
            {
                Plan.Tasks.AddRange(plan.Tasks);
                selectedTask = plan.Tasks[0];
                planFacet = "全部"; dailyQuery = ""; onlyEnabled = false;
                MarkDirty();
                LogLocal($"已将 {plan.Tasks.Count} 个主线关卡加入当前方案。");
                Go("daily");
            }
            return;
        }
        if (context == null || context != AccountState.ResourceContext || CurrentPlanBlocker(plan) != null) return;
        if (!souls) { await StartDungeonPlanAsync(plan,source); return; }
        var baseline = await ReadGameResourcesAsync(true, quiet: true);
        if (accountUiClosed || AccountState.ResourceContext != context) return;
        if (baseline == null || baseline.Save != context.Save || !ReferenceEquals(profile,state.ActiveProfile) ||
            baseline.Values.GetValueOrDefault("souls") is not { Confirmed: true } before)
        { Notice("未能读取灵魂余额，本次未开始。请重新同步存档。"); return; }
        var completed=await StartDungeonPlanAsync(plan,source);
        if(accountUiClosed || AccountState.ResourceContext!=context || completed==null)return;
        if(completed.SoulDelta(baseline) is long delta)
        {
            var result=completed.Run;
            int planned=Palace()?plan.Tasks.Count:plan.Tasks[0].Settings.RepeatCount;
            var message=$"{result.Name} · 已确认 {result.Confirmed}/{planned} 次 · {QuickCompletion.Duration(result)}。"+
                $"灵魂 {before.Available:N0} → {before.Available+delta:N0}，净变化 {delta:+#,0;-#,0;0}。";
            LogLocal(message);
            Notice(message);
        }
        else
        {
            const string warning="结束后的灵魂余额未确认，请同步存档后核对。";
            LogLocal(warning,true);Notice(warning);
        }
    }
}
