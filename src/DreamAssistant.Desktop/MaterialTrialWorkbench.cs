using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private bool materialTrialActive, materialStopRequested, materialTrialNeedsReconnect;
    private MaterialRunRecord? materialRun;
    private GameResourceContext? materialLastContext;
    private Button? materialStopButton, materialStartButton;
    private string materialStage = "";
    private DungeonPlanRunner? planRunner;
    private DungeonExecutionRecord? executionRun;
    private MaterialRunJournal MaterialJournal => new(store.DirectoryPath);
    private DungeonExecutionJournal ExecutionJournal => new(store.DirectoryPath);
    private void RequestExecutionStop()
    {
        materialStopRequested = true; planRunner?.RequestStop();
        LogLocal("正在停止，当前操作完成后将结束。");
    }
    private void BuildMaterialMonitorControls(StackPanel parent)
    {
        materialStopButton = Button("停止运行", RequestExecutionStop);
        materialStopButton.Margin = new Thickness(0);
        materialStopButton.Padding = new Thickness(8, 5, 8, 5);
        materialStopButton.FontSize = 12;
        materialStopButton.SetResourceReference(Control.BackgroundProperty, "ErrorTintBrush");
        materialStopButton.SetResourceReference(Control.ForegroundProperty, "ErrorBrush");
        parent.Children.Add(materialStopButton);
    }
    private string? CurrentPlanBlocker(RoutinePlan plan)
    {
        if (readOnlyUseBuild) return "本版本提供背包查看和本地工具。";
        if (materialTrialActive || readingResources || AccountState.Busy) return "当前正在执行或同步，请等待。";
        if (DailyExecutionCatalog.PlanBlocker(plan) is { } reason) return reason;
        if (AccountState.ResourceContext is null || AccountState.Account is null) return "请先登录并进入目标存档。";
        if (materialTrialNeedsReconnect) return "请在账号页同步存档资源，再安排下一次运行。";
        return null;
    }
    private void RefreshMaterialIndicators()
    {
        RefreshMonitorDrawer();
        RefreshInventoryAccess();
        refreshCaptureActions?.Invoke();
        if (materialStartButton is not null)
        {
            var blocker = readOnlyUseBuild ? "本版本提供背包查看和本地工具。" : DungeonExecutionCatalog.Blocker(Draft());
            materialStartButton.IsEnabled = !materialTrialActive && !readingResources && !AccountState.Busy && AccountState.SelectedSave is not null && blocker is null;
            materialStartButton.ToolTip = blocker ?? "按当前地图、次数和间隔执行。";
        }
        if (StartPlanButton is not null)
        {
            var blocker = CurrentPlanBlocker(Plan);
            StartPlanButton.IsEnabled = blocker is null;
            StartPlanButton.ToolTip = blocker ?? "按方案顺序执行已勾选的日常和副本任务。";
        }
        if (materialStopButton is not null)
        {
            materialStopButton.Visibility = materialTrialActive ? Visibility.Visible : Visibility.Collapsed;
            materialStopButton.IsEnabled = !materialStopRequested;
            materialStopButton.Content = materialStopRequested ? "正在停止 · 等待当前轮" : "停止运行";
        }
        if (executionRun is null || materialLastContext != AccountState.ResourceContext) return;
        var run=executionRun;
        if (monitorStage is not null) monitorStage.Text = materialStopRequested && materialTrialActive ? "正在停止 · "+ExecutionPresentation.Progress(run) : ExecutionPresentation.Progress(run);
        if (monitorIdentity is not null) monitorIdentity.Text=MonitorOwner(AccountState);
        FooterSummary.Text = materialTrialActive ? state.ActiveProfile.Name+"  /  "+run.Name : $"{state.ActiveProfile.Name}  /  {Plan.Name}  ·  已选 {Plan.Tasks.Count(t=>t.Enabled)} 项";
        FooterStatus.Text = materialTrialActive ? $"正在执行 · 第 {run.TaskIndex+1} / {run.Tasks.Count} 项" : materialStage;
    }
    private Task StartMaterialTrialAsync(TaskInstance source)
    {
        var task=source.Copy();task.Enabled=true;
        return StartDungeonPlanAsync(new RoutinePlan { Name="副本刷取",Tasks=[task] });
    }
    private async void StartPlanClicked(object sender,RoutedEventArgs e) => await StartDungeonPlanAsync(Plan);
    private async Task<QuickCompletion?> StartDungeonPlanAsync(RoutinePlan plan,QuickOrigin? source=null)
    {
        if (captureDirectory is not null || !EditsValid()) return null;
        validator.RequireValid(plan);
        if (CurrentPlanBlocker(plan) is { } blocker) { AppDialog.ShowMessage(this,"暂时无法启动",blocker);return null; }
        var context=AccountState.ResourceContext!;var account=AccountState.Account!;
        materialLastContext=context;materialTrialActive=true;materialStopRequested=false;materialTrialNeedsReconnect=true;
        RefreshMonitorDrawer();
        inventoryRefreshNeeded = inventoryReadback is not null;
        inventoryMessage = null;
        if (IsInventoryReadbackPage) RenderPage();
        var stages=new DungeonOutput();var rewards=new TaskRewardTracker();var outputSteps=new HashSet<Guid>();
        planRunner=new(new LiveDungeonBackend(accountAdapter,account,context.Save,() => AccountState.ResourceContext==context, result => { resourceReadback=result;shownResourceContext=context;accountSession.TryUpdateResources(context,result.Values);RefreshResourceIndicators(); }),
            record => {
                MaterialJournal.Write(record);
                materialRun=record;
                if(stages.Observe(record) is {} line)LogLocal(line.Text,line.Warning);
            },record=>ExecutionJournal.Write(record with { QuickSource=source,QuestScope=record.Tasks.Any(t=>t.DailySteps?.Any(s=>s.QuestReceipt!=null)==true) ? QuestReceipt.Scope(context.Save) : null }),dailyBackend:new LiveDailyBackend(accountAdapter,account,context.Save,()=>AccountState.ResourceContext==context,(flow,step,id,ct)=>ForumSignInWindow.RunAsync(this,BrowserFolder,flow,step,id,ct)));
        planRunner.Changed += run =>
        {
            executionRun=run;materialStage=run.Stage;
            var active=run.Tasks[run.TaskIndex];
            if (active.DailySteps?.LastOrDefault() is {Status:not "pending"} latest && outputSteps.Add(latest.RunId))
                AppendOutput($"{active.Name} · 第 {active.Attempts}/{active.Planned} 步 · "+ExecutionPresentation.StepLine(latest),
                    latest.Status!="confirmed" && latest.Outcome is not ("AlreadyCompleted" or "NoAvailableAttempts") ||
                    latest.PointStatus is "unknown" or "mismatch");
            if(active.Kind=="dungeon" && stages.Summary(run) is {} recap)
                LogLocal(recap.Text,recap.Warning);
            if(rewards.Observe(run) is {} summary)
                LogLocal(summary.Text,active.Status is "uncertain" or "not-eligible" or "rejected");
            RefreshMaterialIndicators();
        };
        try
        {
            LogLocal($"开始执行：{plan.Name}，共 {plan.Tasks.Count(t=>t.Enabled)} 项任务。");
            var result=await planRunner.RunAsync(plan);
            if(result.Tasks.Count>1 || result.Reason!=null || source?.Slot is 0 or -1)
                LogLocal($"{result.Name} · {ExecutionPresentation.Progress(result)} · 确认 {result.Confirmed} / 尝试 {result.Attempts} · {QuickCompletion.Duration(result)}。"+(result.Reason??""),result.Status is "uncertain" or "rejected" or "partial");
            var final=AccountState.ResourceContext==context ? await ReadGameResourcesAsync(true,quiet:true) : null;
            if(AccountState.ResourceContext==context && final?.Save==context.Save && result.EndedAt is {} end &&
                final.ObservedAt.ToUnixTimeMilliseconds()>=end.ToUnixTimeMilliseconds())materialTrialNeedsReconnect=false;
            return new(result,final);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        { LogLocal("执行已停止，运行记录未能完整保存；请核对本次结果。",true); return null; }
        finally
        {
            materialTrialActive=false;planRunner=null;RefreshMonitor();
            if (IsInventoryReadbackPage || page is ("farming" or "account" or "history" or "daily" or "routine")) RenderPage();
        }
    }
    private sealed class LiveDailyBackend(OfficialGameAccountAdapter adapter,GameAccountIdentity account,GameSaveKey save,Func<bool> current,Func<DailyWorkflow,int,Guid,CancellationToken,Task<DailyStepReply>> forum):IDailyStepBackend
    {
        private bool isForum;
        public async Task<bool> RefreshSameSaveAsync(CancellationToken token)
        {
            if(!current() || isForum)return false;
            var fresh=await adapter.ReadResourcesAsync(account,save,true,token);
            return current() && fresh.Save==save;
        }
        public async Task<DailyWorkflow> PrepareAsync(TaskInstance task,Guid executionId,CancellationToken token)
        {
            if(!current())throw new InvalidOperationException("存档已改变，停止执行。");
            isForum=DailyExecutionCatalog.Definition(task)?.Operation=="forum";
            var flow=DailyExecutionCatalog.IsPrepared(task)?await adapter.PrepareDailyAsync(account,save,task,executionId,token):DailyExecutionCatalog.Find(task)!;
            if(!current())throw new InvalidOperationException("存档已改变，停止执行。");return flow;
        }
        public async Task<DailyStepReply> ExecuteAsync(DailyWorkflow workflow,int step,Guid executionId,Guid runId,CancellationToken token)
        {
            if(!current())throw new InvalidOperationException("存档已改变，停止执行。");
            var reply=isForum?await forum(workflow,step,runId,token):await adapter.DailyStepAsync(account,save,workflow,step,executionId,runId,token);
            if(!current())throw new InvalidOperationException("存档已改变，停止执行。");
            return reply;
        }
    }
    private sealed class LiveDungeonBackend(OfficialGameAccountAdapter adapter,GameAccountIdentity account,GameSaveKey save,Func<bool> current, Action<GameResourceReadback> observed) : IDungeonRoundBackend
    {
        private GameResourceReadback? latest;
        public async Task<DungeonRoundPermit> PreflightAsync(ExecutableDungeon map,ExecutionSettings settings,CancellationToken token)
        {
            if (!current()) throw new InvalidOperationException("存档已改变，停止执行。");
            if (map.StaminaCost==0 && map.QuotaLimit==0 && map.ActivityOperation=="") return DungeonRoundPermit.Free;
            var resources=await adapter.ReadResourcesAsync(account,save,true,token);
            if (!current() || resources.Save!=save) throw new InvalidOperationException("存档已改变，停止执行。");
            latest=resources;observed(resources);
            if (map.ActivityOperation is "pan-tao-normal" or "pan-tao-nightmare")
            {
                var resolved=await adapter.ResolveActivityAsync(account,save,map,token);
                if (!current()) throw new InvalidOperationException("存档已改变，停止执行。");
                var permit=DungeonRoundPermit.Check(resolved,settings,resources,DateTimeOffset.UtcNow);
                return permit with { ResolvedMap=resolved };
            }
            return DungeonRoundPermit.Check(map,settings,resources,DateTimeOffset.UtcNow);
        }
        public Task<MaterialTrialReply> BeginAsync(ExecutableDungeon map,Guid id,CancellationToken token) => Send(map,id,true,token);
        public Task<MaterialTrialReply> SettleAsync(ExecutableDungeon map,Guid id,CancellationToken token) => Send(map,id,false,token);
        private async Task<MaterialTrialReply> Send(ExecutableDungeon map,Guid id,bool begin,CancellationToken token)
        {
            if (!current()) throw new InvalidOperationException("存档已改变，停止执行。");
            var reply=await adapter.MaterialTrialAsync(account,save,id,begin,token,map.MapId,map.DoNotClear,map.ReserveStamina,map.SpecialEntranceId,map.AllowActivityItems,map.AllowPointCurrency,map.PointBudgetRemaining,map.ExpectedPointCost);
            if(!current()) throw new InvalidOperationException("存档已改变，停止执行。");
            if(begin && reply.PointsSpent is { } spent && latest?.Values.TryGetValue("points",out var old)==true && old.Available>=spent)
            {
                var values=latest.Values.ToDictionary(v=>v.Key,v=>v.Value);values["points"]=new(old.Available-spent,DateTimeOffset.UtcNow);
                latest=latest with { Values=values };observed(latest);
            }
            return reply;
        }
    }
    private void AddHistoryHeader(StackPanel body, string title, string status, DateTimeOffset started, string metrics)
    {
        var (fill, ink) = status switch
        {
            "已完成" or "结算已确认" => ("SuccessTintBrush", "SuccessBrush"),
            "未执行完成" or "结果未确认" => ("ErrorTintBrush", "ErrorBrush"),
            "部分完成" => ("TintBrush", "WarningBrush"),
            "已停止" or "已跳过" => ("ElevatedBrush", "MutedBrush"),
            _ => ("TintBrush", "AccentBrush")
        };
        var header = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var heading = new WrapPanel();
        var name = Text(title, 15, true);
        name.Margin = new(0, 0, 10, 0);
        name.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(name);
        heading.Children.Add(Pill(Text(status, 12, true, ink), fill));
        Add(header, heading, 0);
        var time = MonoText(started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        time.VerticalAlignment = VerticalAlignment.Center;
        Add(header, time, 1);
        body.Children.Add(header);
        var strip = Tile(MonoText(metrics, 12, false, "TextBrush"));
        strip.Margin = new(0, 10, 0, 8);
        body.Children.Add(strip);
    }

    private void AddRewards(StackPanel body, string title, IEnumerable<string> rewards, string empty)
    {
        var section = new WrapPanel { Margin = new(0, 6, 0, 0) };
        var label = Text(title, 13, true);
        label.Margin = new(0, 0, 14, 6);
        label.VerticalAlignment = VerticalAlignment.Center;
        section.Children.Add(label);
        foreach (var reward in rewards)
        {
            var chip = Pill(MonoText(reward, 12, true, "AccentBrush"));
            chip.Margin = new(0, 0, 7, 6);
            chip.Padding = new(9, 4, 9, 4);
            section.Children.Add(chip);
        }
        if (section.Children.Count == 1)
        {
            var message = Text(empty, 12, false, "MutedBrush");
            message.Margin = new(0, 0, 0, 6);
            message.VerticalAlignment = VerticalAlignment.Center;
            section.Children.Add(message);
        }
        body.Children.Add(section);
    }

    private TextBlock HistoryDetail(string value)
    {
        var line = MonoText(value, 12, false, "TextBrush");
        line.LineHeight = 20;
        line.Margin = new(18, 4, 0, 5);
        return line;
    }

    private void RenderMaterialHistory(Grid root)
    {
        IReadOnlyList<MaterialRunRecord> records;
        IReadOnlyList<DungeonExecutionRecord> executions;
        try { records = MaterialJournal.Read(); executions = ExecutionJournal.Read(); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
        { Add(root,Text("运行记录未能读取，原文件已保留。",14),0,1); return; }
        var rows = new StackPanel();
        rows.Children.Add(BuildInventoryComparison());
        if (records.Count == 0 && executions.Count == 0)
            rows.Children.Add(Card(Text("暂无游戏运行记录。副本刷取的结果会保存在这里。",14)));
        foreach (var saved in executions)
        {
            var run = materialTrialActive && executionRun?.BatchId == saved.BatchId ? executionRun : saved;
            var roundDetails = records.Where(round => round.BatchId == run.BatchId).ToArray();
            var stack = new StackPanel();
            var status = run.Status switch { "completed"=>"已完成","partial"=>"部分完成","stopped"=>"已停止","running"=>"正在执行","rejected"=>"未执行完成",_=>"结果未确认" };
            bool skipped=run.Tasks.All(ExecutionPresentation.IsSkipped);
            if(skipped)status="已跳过";
            var unit = run.Tasks.Any(t => t.Kind == "daily") ? "次操作" : "轮";
            AddHistoryHeader(stack, run.Name, status, run.StartedAt, skipped
                ? $"已检查 {run.Tasks.Count} 项，未开始操作"
                : $"共 {run.Tasks.Count} 项 · 尝试 {run.Attempts} {unit} · 确认成功 {run.Confirmed} {unit}");
            if(run.EndedAt!=null)stack.Children.Add(MonoText(QuickCompletion.Duration(run),12));
            if(run.PointsSpent>0 || run.UnknownPointCharges>0)stack.Children.Add(MonoText($"已确认点券支出：{run.PointsSpent:N0}"+(run.UnknownPointCharges>0?$"；另有 {run.UnknownPointCharges} 次扣费未确认":""),12,false,run.UnknownPointCharges>0?"WarningBrush":"TextBrush"));
            foreach (var task in run.Tasks.Where(t=>run.Tasks.Count>1 || t.Name!=run.Name || t.Status!="completed" || t.Confirmed<t.Planned))
                stack.Children.Add(MonoText(ExecutionPresentation.TaskLine(task),12));
            if (run.Reason is not null && !run.Tasks.Any(t=>t.EndReason==run.Reason)) stack.Children.Add(Text(run.Reason,12,false,"MutedBrush"));
            var gains=ExecutionPresentation.Gains(run.Tasks.SelectMany(t=>t.DailySteps??[]));
            var earnings=run.Drops.Select(d=>$"{d.DisplayName} × {d.Quantity:N0}").Concat(gains.Select(g=>$"{ExecutionPresentation.GainName(g.Resource)} +{g.Amount:N0}")).ToArray();
            AddRewards(stack, "累计收益", earnings, "暂无已确认的物品或积分明细。");
            int unreadRounds = Math.Max(run.UnknownDropRounds,
                roundDetails.Count(round => round.Confirmed && (round.Drops is null || round.PartialDropDetails)));
            if (unreadRounds > 0) stack.Children.Add(Text($"有 {unreadRounds} 次奖励缺少明细，汇总按已读取的数量计算。",12,false,"WarningBrush"));
            foreach(var task in run.Tasks.Where(t=>t.DailySteps is { Count:>0 }))
            {
                var steps=new StackPanel();
                foreach(var step in ExecutionPresentation.VisibleDailySteps(task))
                {
                    steps.Children.Add(HistoryDetail(ExecutionPresentation.StepLine(step)));
                }
                stack.Children.Add(new Expander { Header=task.Name+" · 查看执行步骤",Content=steps,Margin=new Thickness(0,10,0,0) });
            }
            var detail = new StackPanel();
            foreach (var round in roundDetails)
                detail.Children.Add(HistoryDetail(DungeonOutput.Describe(round).Text));
            if (detail.Children.Count>0) stack.Children.Add(new Expander { Header="查看逐轮明细（保留最近 100 条阶段记录）",Content=detail,Margin=new Thickness(0,12,0,0) });
            var card=Card(stack);card.Margin=new Thickness(0,0,0,12);rows.Children.Add(card);
        }
        foreach (var r in records.Where(r=>r.BatchId is null))
        {
            var stack = new StackPanel();
            var status = materialTrialActive && materialRun?.RunId == r.RunId ? "正在运行 · " + materialStage :
                r.Status switch { "completed" => "结算已确认", "rejected" => "未执行完成", _ => "结果未确认" };
            AddHistoryHeader(stack, "主线 · " + r.MapName, status, r.StartedAt,
                $"计划 1 次 · 尝试 {(r.Attempted ? 1 : 0)} · 确认成功 {(r.Confirmed ? 1 : 0)}");
            stack.Children.Add(MonoText((r.DoNotClear ? "不通关" : "通关") + " · " + DungeonOutput.PointChargeText(r) +
                (r.Reason is null ? "" : "\n" + r.Reason)));
            if (r.Confirmed)
            {
                AddRewards(stack, "本次拾取", r.Drops?.Select(drop => $"{drop.DisplayName} × {drop.Quantity}") ?? [],
                    r.Drops is null ? "此记录未保存掉落明细。" : "本次无物品掉落。");
                if (r.PartialDropDetails && r.Drops is { Count: > 0 })
                    stack.Children.Add(Text("另有掉落明细未读取。", 12, false, "WarningBrush"));
            }
            var card = Card(stack); card.Margin = new Thickness(0,0,0,12); rows.Children.Add(card);
        }
        Add(root,Scroll(rows),0,1);
    }
}
