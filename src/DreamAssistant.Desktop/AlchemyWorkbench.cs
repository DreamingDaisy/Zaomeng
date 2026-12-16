using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private void OpenAlchemy(string mode)
    {
        bool local = mode == "local";
        var context = AccountState.ResourceContext;
        var account = AccountState.Account;
        if (!local && (context == null || account == null || captureDirectory != null || !CanReadInventory ||
            materialTrialNeedsReconnect || readOnlyUseBuild)) return;
        var title = mode switch { "local" => "计时练习", "practice" => "在线练习", "free" => "免费正式局", _ => "继续正式局" };
        var dialog = new AppDialog(this, $"九转炼丹 · {title}", 575);
        var info = MonoText("等待开始", 13, false, "AccentBrush");
        info.FontWeight = FontWeights.SemiBold;
        info.TextAlignment = TextAlignment.Center;
        var score = Callout(info, outline: "TopHighlightBrush");
        score.CornerRadius = new(18);
        dialog.Body.Children.Add(score);
        var board = new UniformGrid { Columns = 7, Rows = 6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0,10,0,10) };
        dialog.Body.Children.Add(board);
        var hint = HelpText(local ? "本地模拟相邻三合一与连锁，落渣和发药按历史配置估算。练习不发奖励。" :
            mode == "free" ? "开始将消耗一次免费活动机会。未核实免费次数时不启动，不购买次数。" :
            mode == "resume" ? "继续当前存档未结束的正式局。" : "在线练习不发奖励。");
        dialog.Body.Children.Add(hint);
        var options = new WrapPanel { Margin = new(0,8,0,0) };
        var goal = new ComboBox { ItemsSource = new[]{"手动结算","5,000 分","10,000 分","20,000 分","45,000 分"}, SelectedIndex = 4, Width = 145 };
        AutomationProperties.SetName(goal,"达标结算");
        options.Children.Add(goal);
        var goalHint = HelpText("默认 45,000 分自动结算，可改为手动");
        goalHint.Margin = new(10, 0, 0, 0);
        goalHint.VerticalAlignment = VerticalAlignment.Center;
        options.Children.Add(goalHint);
        dialog.Body.Children.Add(options);
        var advisor=new AlchemyAdvisor();
        var strategy = HelpText("正在等待棋盘。");
        strategy.Margin = new(0, 8, 0, 6);
        dialog.Body.Children.Add(strategy);
        var history=new TextBox {IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MaxHeight=135,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        AutomationProperties.SetName(history,"本局落子记录");
        var log=new Expander {Header="本局落子记录",Content=history};
        dialog.Body.Children.Add(log);
        int steps=0,automaticSteps=0;
        bool fast=false;
        void Record(string line)
        {
            if(history.Text.Length>0)history.AppendText(Environment.NewLine);
            history.AppendText(line);
            history.ScrollToEnd();
            if(!local)AppendOutput($"九转炼丹 · {title} · {line}",false);
        }
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(250) };
        var practice = new AlchemyPractice(Random.Shared);
        AlchemyTurn? turn = null;
        bool pending = false, automatic = false, closed = false, started = false, finished = false;
        int unchanged = 0;
        long? before=null;
        bool refreshed=false;
        var rewardCheck=Button("核对奖励到账",()=>{});
        rewardCheck.Visibility=Visibility.Collapsed;
        var receiptText=HelpText("");
        receiptText.Visibility=Visibility.Collapsed;
        dialog.Body.Children.Add(receiptText);
        dialog.Body.Children.Add(rewardCheck);
        rewardCheck.Click+=async (_,_)=>{
            if (pending || !finished || local || mode=="practice" || turn?.Status!="ended" ||
                account==null || context==null || AccountState.ResourceContext!=context || captureDirectory!=null) return;
            pending=true;rewardCheck.IsEnabled=false;
            receiptText.Visibility=Visibility.Visible;
            receiptText.Text="正在刷新背包…";
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
                var view=await accountAdapter.ReadInventoryAsync(account,context.Save,timeout.Token);
                if (accountUiClosed || AccountState.ResourceContext!=context || view.Save!=context.Save)
                { receiptText.Text="存档已变化，未核对奖励。";return; }
                inventoryContext=context;inventoryReadback=view;inventoryRefreshNeeded=false;refreshed=true;
                receiptText.Text=AlchemyTurn.RewardCheck(before,view.Items,turn.Reward);
                LogLocal(receiptText.Text,turn.Reward==null || before==null || view.Items==null ||
                    view.Items.Rows.Where(r=>r.ItemId==105200006).Sum(r=>(long)r.Quantity)-before!=turn.Reward);
            }
            catch(Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
                OperationCanceledException or TimeoutException or GameAccountSessionExpiredException)
            { receiptText.Text="未读取到奖励到账情况，请刷新背包核对。"; }
            finally {pending=false;rewardCheck.IsEnabled=!refreshed && AccountState.ResourceContext==context;}
        };
        var start = Button(mode == "free" ? "确认使用免费次数" : "开始", () => { },true);
        var auto = Button("自动落子", () => { });
        var finish = Button("结算本局", () => { });
        foreach (var b in new[] { start, auto, finish }) dialog.Actions.Children.Add(b);
        dialog.AddAction("关闭", DialogChoice.Cancel);
        int Remaining() => Math.Max(0,(turn?.RemainingMs ?? 300000) - (int)clock.ElapsedMilliseconds);
        void UpdateInfo()
        {
            if (turn == null || finished) return;
            if(!fast && AlchemyAdvisor.Fast(Remaining()))
            {
                fast=true;
                Record("剩余不超过 60 秒，切换为快速模式。");
            }
            strategy.Text=$"{(fast?"快速模式":"常规模式")} · {(local?"模拟规则":advisor.Detected==null?"推断中":"已识别")} · "+
                (local?"相邻连通 · 落子格":advisor.Description)+$" · 共 {steps} 步";
            info.Text = $"剩余 {(Remaining()+999)/1000} 秒 · 丹气 {turn.ScoreText} · 下颗 {turn.Next} 阶 · 净丹露 {turn.Water}";
        }
        void Draw()
        {
            start.IsEnabled = !started && !pending;
            auto.IsEnabled = started && !finished && automaticSteps<AlchemyAdvisor.MaxAutoSteps && (automatic || !pending);
            auto.Content = automatic ? "停止自动" : "自动落子";
            finish.IsEnabled = started && !finished && !pending;
            board.Children.Clear();
            int recommended = pending || finished || turn==null ? -1 : advisor.Recommend(turn,Remaining());
            for (int n=0; n<42; n++)
            {
                int pos = AlchemyTurn.DisplayIndex(n/7,n%7);
                if (!AlchemyTurn.Playable(pos)) { board.Children.Add(new Border()); continue; }
                int tier = turn?.Cells.ElementAtOrDefault(pos) ?? 0;
                var tile = AlchemyTile(tier);
                if (pos == recommended && !finished) { tile.SetResourceReference(Border.BorderBrushProperty,"AccentBrush"); tile.BorderThickness=new(2); }
                var cell = new Button { Content=tile, Width=52, Height=49, Padding=new(0), BorderThickness=new(0),
                    Background=System.Windows.Media.Brushes.Transparent,
                    IsEnabled=!finished && !pending && !automatic && turn?.CanPlay(pos)==true };
                // Occupied cells are read-only, but their tier colors still convey board state.
                if (tier > 0) cell.Opacity = 1;
                AutomationProperties.SetName(cell,$"丹炉位置 {pos}");
                cell.Click += async (_,_) => await Play("move",pos);
                board.Children.Add(cell);
            }
            UpdateInfo();
        }
        void End(string message)
        {
            finished=true; automatic=false; timer.Stop();
            info.Text = $"本局丹气 {turn?.ScoreText??"未确认"}";
            if (!local && mode!="practice" && turn?.Status=="ended")
                rewardCheck.Visibility=Visibility.Visible;
            hint.Text=message;
            Record($"结束 · 共 {steps} 步 · 丹气 {turn?.ScoreText??"未确认"} · {message}");
        }
        async Task Play(string operation,int pos=-1)
        {
            if (pending || finished || closed) return;
            pending=true; started=true; Draw();
            var old = turn;
            try
            {
                if (local)
                {
                    turn = operation switch {
                        "local" => practice.Current,
                        "finish" => practice.Current with { Status="ended" },
                        _ => practice.Play(pos,Remaining())
                    };
                }
                else
                {
                    if (AccountState.ResourceContext != context) { End("存档已切换，停止操作。"); return; }
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    turn = await accountAdapter.PlayAlchemyAsync(account!,context!.Save,operation,pos,timeout.Token);
                    if (operation is "free" or "resume") before=turn.RewardBefore;
                    if (AccountState.ResourceContext != context) { End("存档已切换，停止操作。"); return; }
                }
                clock.Restart();
                bool coherent=true;
                if(operation=="move" && old!=null && turn.Status is "playing" or "ended")
                {
                    steps++;
                    string action=old.Cells[pos]==-1 ? "清丹渣" : $"放 {old.Next} 阶丹";
                    var previous=advisor.Description;
                    if(!local)coherent=advisor.Observe(old,pos,turn);
                    Record($"第 {steps} 步 · {action} · 第 {6-pos%6} 行 {pos/6+1} 列 · 丹气 {turn.ScoreText}"+
                        (turn.Status=="playing"?$" · 最高 {turn.Cells.Max()} 阶 · 净丹露 {turn.Water}":""));
                    if(coherent && previous!=advisor.Description)Record($"规则推断 · {advisor.Description}");
                }
                else if(turn.Status=="playing")Record($"开局 · {title} · 丹气 {turn.ScoreText}");
                else if(operation=="finish")Record("已请求结算。");
                if (turn.Status != "playing")
                {
                    End(turn.Status switch {
                        "ended" when local || mode=="practice" => "练习结束，不发放奖励。",
                        "ended" when turn.Reward is int amount => $"结算回执 · 老君简令 × {amount}",
                        "ended" => "本局已结束，奖励数量未确认，请刷新背包。",
                        "no-free" => "未核实剩余免费次数，未开始或购买。",
                        "no-game" => "没有可继续的对局。",
                        "resume-required" => "已有未结束的正式局，请用「继续正式局」。",
                        "rejected" => "游戏未接受操作，请核对活动开放时间和次数。",
                        _ => "结果未确认，已停止。请在游戏内核对进度。"
                    });
                    return;
                }
                unchanged = old != null && old.Cells.SequenceEqual(turn.Cells) && old.Water == turn.Water ? unchanged+1 : 0;
                if(!coherent)
                {
                    automatic=false;
                    hint.Text="返回棋盘和预测不一致，自动落子已暂停，重新观察合成规则。";
                    Record(hint.Text);
                }
                else if(automaticSteps>=AlchemyAdvisor.MaxAutoSteps)
                {
                    automatic=false;
                    hint.Text="已达到本局 600 步自动上限，可手动落子或结算。";
                }
                else if (unchanged >= 3) { automatic=false; hint.Text="连续三次棋盘未变化，自动落子已暂停。"; }
                else hint.Text = "描边格为建议位置。点空格放药，点丹渣使用净丹露。关闭窗口不会主动结算。";
                if (!turn.ScoreKnown) hint.Text+=" 当前丹气未确认，暂停达标结算。";
                else if (!local && mode!="practice") hint.Text+=$" 按历史配置预计老君简令 × {AlchemyBoardPreview.RewardEstimate((uint)turn.Score)}。";
                timer.Start();
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
                OperationCanceledException or TimeoutException or GameAccountSessionExpiredException)
            { End("本轮结果未确认，已停止。请核对存档后再继续。"); }
            finally { pending=false; if (!closed) Draw(); }
        }
        timer.Tick += async (_,_) =>
        {
            if (closed || pending || finished || turn == null) return;
            UpdateInfo();
            int target = goal.SelectedIndex switch { 1=>5000,2=>10000,3=>20000,4=>45000,_=>0 };
            if (turn.ShouldFinish(Remaining(),target)) await Play("finish");
            else if (automatic && automaticSteps<AlchemyAdvisor.MaxAutoSteps && advisor.Recommend(turn,Remaining()) is int p && p>=0)
            {
                automaticSteps++;
                await Play("move",p);
            }
        };
        start.Click += async (_,_) => await Play(mode);
        finish.Click += async (_,_) => await Play("finish");
        auto.Click += (_,_) => { automatic = !automatic; Record(automatic?"已启用自动落子。":"已停止自动落子。"); Draw(); };
        dialog.Closing += (_,e) => { if (pending) { e.Cancel=true; automatic=false; } };
        dialog.Closed += (_,_) => { closed=true; timer.Stop(); };
        Draw();
        if (!local) readingResources = true;
        try { dialog.ShowDialog(); }
        finally
        {
            timer.Stop();
            if (!local)
            {
                readingResources=false;
                if (started && !refreshed && AccountState.ResourceContext==context) inventoryRefreshNeeded=true;
                RefreshAccountIndicators();
            }
        }
    }
}
