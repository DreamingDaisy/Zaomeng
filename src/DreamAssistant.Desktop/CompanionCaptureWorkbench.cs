using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Threading;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private sealed record CaptureBaseline(GameInventoryReadback View, CompanionCaptureSettings Settings)
    {
        public int? Remaining {get;set;}=(View.Pets??View.Mounts)?.Remaining;
        public int PriorAttempts {get;private init;}
        public int TotalSent=>PriorAttempts+Sent;
        public bool ReleaseOnReview {get;set;}
        public int Released=>Attempts.Count(a=>a is {Settled:true,Verdict:"已放生"});
        public int Retained=>Successes-Released;
        public bool CanAutoRelease=>Sent==0 && Remaining is >0 && !View.SaleProtected &&
            (View.Pets??View.Mounts) is {} bag && bag.Rows.Count==bag.Used &&
            bag.Rows.All(row=>!string.IsNullOrWhiteSpace(row.ComparisonTag)) &&
            bag.Rows.Select(row=>row.ComparisonTag).Distinct().Count()==bag.Used &&
            !string.IsNullOrEmpty((View.Pets??View.Mounts)?.ComparisonScope) &&
            (Settings.Health is >0 || Settings.Attack is >0 || Settings.Defense is >0 ||
             View.Pets!=null && (Settings.BabyOnly || Settings.Potential is >0 || Settings.Bone is >0 || Settings.Spirit is >0));
        public bool CanReleaseAllMisses(CaptureRelease? plan)=>ReleaseOnReview && plan!=null &&
            Attempts.All(a=>a.Settled) && plan.Candidates.Count==Attempts.Count(a=>a.Verdict=="未达标");
        public bool GoalReached=>Attempts.Any(a=>a is {Settled:true,Verdict:"达标",Observed:not null});
        public string StartCaption=>GoalReached ? "已达标，本批已停止" :
            PriorAttempts>0 && Left>0 ? $"继续前台捕捉（余 {Left} 次）" : "开始前台捕捉";
        public int Left=>Math.Max(0,(Settings.Attempts??1)-TotalSent);
        public CaptureBaseline? AfterRelease(GameInventoryReadback before,GameInventoryReadback? after,
            IReadOnlyList<CaptureMiss> selected,bool mount)
        {
            if(Left==0 || Retained==0 || selected.Count!=Retained || after==null || after.SaleProtected ||
                before.Save!=View.Save || after.Save!=View.Save || after.ObservedAt<=before.ObservedAt ||
                !Matches(before,mount) || Attempts.Any(a=>a.Verdict is not ("失败" or "未达标" or "已放生")))return null;
            var plan=CaptureRelease.Prepare(View,before,Settings,mount,Retained);
            if(plan==null || plan.Candidates.Count!=Retained || !plan.Candidates.ToHashSet().SetEquals(selected))return null;
            var old=mount?View.Mounts:View.Pets;
            var bag=mount?after.Mounts:after.Pets;
            if(old==null || bag==null || bag.Remaining is not >0 || old.ComparisonScope!=bag.ComparisonScope ||
                bag.Used!=old.Used || bag.Rows.Count!=old.Rows.Count || !old.Rows.ToHashSet().SetEquals(bag.Rows))return null;
            return new(CaptureReport.Snapshot(after,mount),Settings){PriorAttempts=TotalSent};
        }
        public int Sent {get;private set;}
        public int Successes {get;private set;}
        public int Failures {get;private set;}
        private GameInventoryBag? tools=View.Items;
        private readonly Dictionary<uint,int> reserved=[];
        public long? Stock(uint id)=>tools==null ? null :
            Math.Max(0,tools.Rows.Where(i=>i.ItemId==id).Sum(i=>(long)i.Quantity)-reserved.GetValueOrDefault(id));
        public void Refresh(GameInventoryReadback view,int? slots)
        {
            Remaining=slots;
            if(view.Items==null)return;
            tools=CaptureReport.Snapshot(view,true).Items;
            reserved.Clear();
        }
        public List<CaptureAttempt> Attempts {get;}=[];
        public bool Matches(GameInventoryReadback current,bool mount)=>
            Sent==Attempts.Count && Sent==Successes+Failures && CaptureAttempt.Agrees(Attempts,
                mount?View.Mounts:View.Pets,mount?current.Mounts:current.Pets,Settings,mount);
        public void Record(int sent,int success,int failure,uint tool=0,IReadOnlyList<CaptureAttempt>? attempts=null)
        {
            for(int i=0;i<sent && Attempts.Count<2000;i++)
                Attempts.Add(attempts!=null && i<attempts.Count ? attempts[i] with { Number=TotalSent+i+1 }
                    : new(TotalSent+i+1,"手动按键",null,false));
            if(tool!=0) reserved[tool]=reserved.GetValueOrDefault(tool)+sent;
            Sent+=sent;Successes+=success;Failures+=failure;
            int freed=attempts?.Count(a=>a is {Settled:true,Verdict:"已放生"})??0;
            if (Remaining is int free) Remaining=Math.Max(0,free-(sent-failure-freed));
        }
    }

    private AppDialog CaptureResults(CaptureReport report,CaptureBaseline baseline,string summary,CaptureRelease? release=null,bool matched=false)
    {
        var dialog=new AppDialog(this,"捕捉结果核对",680);
        dialog.Body.Children.Add(AppDialog.Label(summary,15));
        if(baseline.Released>0)dialog.Body.Children.Add(AppDialog.Label($"前台放生成功提示 {baseline.Released} 次 · 应新增 {baseline.Retained} 只"));
        if(baseline.GoalReached)
            dialog.Body.Children.Add(AppDialog.Label("前台识别到达标个体，已停止本批捕捉。请核对背包，下一批需重新记录基准。"));
        else if(baseline.PriorAttempts>0)
            dialog.Body.Children.Add(AppDialog.Label($"放生前已尝试 {baseline.PriorAttempts} 次 · 累计 {baseline.TotalSent} 次 · 剩余 {baseline.Left} 次"));
        if (baseline.Sent>0)
            dialog.Body.Children.Add(AppDialog.Label($"基准后发送 {baseline.Sent} 次 · 成功提示 {baseline.Successes} · 失败提示 {baseline.Failures} · 未确认 {baseline.Sent-baseline.Successes-baseline.Failures}"));
        if(baseline.Attempts.Count>0 && CaptureSpecies.Find(baseline.Settings.Target,baseline.View.Mounts!=null) is {} target)
        {
            var log=new TextBox { IsReadOnly=true,MaxHeight=155,TextWrapping=TextWrapping.Wrap,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                Text=string.Join("\n",baseline.Attempts.Select(a=>a.Describe(target))) };
            dialog.Body.Children.Add(new Expander { Header="逐次捕捉记录 · 来自前台画面和按键",Content=log,IsExpanded=true });
            dialog.Body.Children.Add(AppDialog.Label(baseline.Sent>baseline.Attempts.Count ?
                "仅保留前 2000 条，无法核齐。请重新记录基准。" : matched ?
                "成功提示与新增个体的品种、已识别属性和判定逐一吻合。" :
                "未能逐一核对成功提示与新增个体，本次不生成放生名单。"));
        }
        dialog.Body.Children.Add(AppDialog.Label(report.HasIdentity ?
            "优先按同一存档的个体标识核对。重复标识按属性与数量比较，新增候选需人工核对。" :
            "本次没有可用个体标识。按品种、品质和资质比较，进化或重置可能被计入。"));
        dialog.Body.Children.Add(Divider());
        dialog.Body.Children.Add(Text("道具净变化",14,true));
        dialog.Body.Children.Add(AppDialog.Label(string.Join("\n",report.ToolChanges)));
        dialog.Body.Children.Add(AppDialog.Label("净变化也会受到其他消耗和获得的影响。"));
        foreach (string detail in report.Details)
        {
            var card=Card(AppDialog.Label(detail),new Thickness(12,8,12,8));
            card.Margin=new(0,8,0,0);
            dialog.Body.Children.Add(card);
        }
        if(release!=null)
            dialog.AddAction($"核对未达标放生名单（{release.Candidates.Count}）",DialogChoice.Secondary);
        else if(baseline.Sent>0 && report.Added>0)
            dialog.Body.Children.Add(AppDialog.Label("没有可自动处理的名单。仅在新增数量与成功提示一致、身份唯一且资质完整时筛选本次新增的未达标个体。"));
        dialog.AddAction("关闭",DialogChoice.Cancel,isDefault:true);
        return dialog;
    }
    private Action? refreshCaptureActions;
    private readonly Dictionary<(Guid Profile,bool Mount), CaptureBaseline> captureBaselines = [];
    private readonly Dictionary<(Guid Profile,bool Mount), string> captureFeedback = [];

    private UIElement BuildCaptureActions(bool mount, Func<CompanionCaptureSettings?> save)
    {
        var id = (state.ActiveProfileId,mount);
        var panel = new StackPanel { Margin=new(0,16,0,0) };
        panel.Children.Add(Divider());
        panel.Children.Add(Text("前台捕捉与结果核对",15,true));
        panel.Children.Add(Text("先记录背包，再断开行囊连接。在游戏中对准目标后触发按键。结束后退出游戏，重新进入同一存档核对新增记录。",12,false,"MutedBrush"));
        var bar = new WrapPanel { Margin=new(0,10,0,7) };
        var remember = Button("记录捕捉前背包",()=>{});
        var start = Button("开始前台捕捉",()=>{});
        var compare = Button("核对捕捉结果",()=>{});
        var feedback = Text(captureFeedback.GetValueOrDefault(id,""),12,false,"MutedBrush");
        void Set(string value) { feedback.Text=value; captureFeedback[id]=value; }
        var cancelAuto=Button("取消自动放生",()=>{
            if(captureBaselines.TryGetValue(id,out var b))b.ReleaseOnReview=false;
            Set("已取消自动放生，仍可手动核对。");refreshCaptureActions?.Invoke();
        });
        var clear=Button("清除基准",()=>{captureBaselines.Remove(id);Set("基准已清除。");refreshCaptureActions?.Invoke();});
        void UpdateAccess()
        {
            var previous=captureBaselines.GetValueOrDefault(id);
            start.Content=previous?.StartCaption??"开始前台捕捉";
            start.ToolTip=previous?.GoalReached==true ? "请核对捕捉结果。开始新一批前请重新记录背包。" :
                "请先在账号存档断开连接。仅在标题符合要求且焦点未变的前台游戏窗口中操作。";
            cancelAuto.Visibility=previous?.ReleaseOnReview==true ? Visibility.Visible : Visibility.Collapsed;
            cancelAuto.IsEnabled=!readingResources;
            compare.Content=previous?.ReleaseOnReview==true ? "核对并自动放生未达标个体" : "核对捕捉结果";
            remember.IsEnabled=CanReadInventory;
            clear.IsEnabled=previous!=null && !readingResources;
            compare.IsEnabled=CanReadInventory && previous!=null && previous.View.Save==AccountState.ResourceContext?.Save;
            start.IsEnabled=previous?.ReleaseOnReview!=true && previous?.GoalReached!=true && !AccountState.Authenticated && !AccountState.Busy && !materialTrialActive && !readingResources &&
                !readOnlyUseBuild && captureDirectory==null;
            feedback.Text=previous!=null && AccountState.ResourceContext is {} context && previous.View.Save!=context.Save
                ? "当前存档与捕捉基准不同。请切回原存档核对，或重新记录。"
                : captureFeedback.GetValueOrDefault(id,"");
        }
        refreshCaptureActions=UpdateAccess;
        UpdateAccess();
        ToolTipService.SetShowOnDisabled(start,true);
        async Task Read(bool baseline)
        {
            var context=AccountState.ResourceContext;
            if (!CanReadInventory || context==null) return;
            var rule=baseline ? save() : captureBaselines.GetValueOrDefault(id)?.Settings;
            if (rule==null) return;
            var old=CurrentInventoryView;
            remember.IsEnabled=compare.IsEnabled=false;
            Set("正在读取背包…");
            await ReadInventoryAsync();
            if (AccountState.ResourceContext!=context || id.Item1!=state.ActiveProfileId)
            {
                Set("当前存档或档案已改变，请重新读取背包。");
                refreshCaptureActions?.Invoke();
                return;
            }
            var view=CurrentInventoryView;
            var bag=mount ? view?.Mounts : view?.Pets;
            if (view==null || bag==null || ReferenceEquals(view,old)) Set("未读取完整背包，请重新读取。");
            else if (baseline)
            {
                captureBaselines[id]=new(CaptureReport.Snapshot(view,mount) with {SaleProtected=view.SaleProtected},rule);
                var tools=CaptureReport.Tools(mount);
                string counts=view.Items==null ? "道具未读取" : string.Join(" · ",tools.Select(t=>
                    $"{t.Name} {view.Items.Rows.Where(i=>i.ItemId==t.Id).Sum(i=>(long)i.Quantity)}"));
                Set($"已记录 {rule.Target ?? "不限品种"} · 已用 {bag.Used}/{bag.Capacity?.ToString() ?? "未知"} 格\n{counts}" +
                    (bag.Capacity==bag.Used ? "\n背包已满，请先腾出空格。" : ""));
            }
            else if (captureBaselines.TryGetValue(id,out var b) && b.View.Save==context.Save)
            {
                try
                {
                    var report=CaptureReport.Compare(b.View,view,b.Settings,mount);
                    b.Refresh(view,bag.Remaining);
                    string summary=$"{b.Settings.Target??"不限品种"} · 新增候选 {report.Added} · 达标 {report.Matches} · 待核 {report.Pending} · 减少 {report.Removed} · 原有变化 {report.Changed}";
                    Set(summary);
                    if (panel.IsVisible)
                    {
                        var matched=b.Matches(view,mount);
                        var release=CanActInventory && captureDirectory==null && matched
                            ? CaptureRelease.Prepare(b.View,view,b.Settings,mount,b.Retained) : null;
                        bool automatic=b.CanReleaseAllMisses(release);
                        b.ReleaseOnReview=false;
                        bool approved=automatic;
                        var selected=new List<CaptureMiss>();
                        if(automatic)selected.AddRange(release!.Candidates);
                        else
                        {
                            var review=CaptureResults(report,b,summary,release,matched);
                            review.ShowDialog();
                            if(review.Choice==DialogChoice.Secondary && release!=null)
                            {
                                var confirm=CaptureReleaseDialog(release,selected,context.Save.SaveId,mount);
                                confirm.ShowDialog();
                                approved=confirm.Choice==DialogChoice.Primary;
                            }
                        }
                        if(release!=null && approved)
                        {
                            if(selected.Count>0 && CanActInventory &&
                                AccountState.ResourceContext==context && ReferenceEquals(CurrentInventoryView,view) &&
                                state.ActiveProfileId==id.Item1 && ReferenceEquals(captureBaselines.GetValueOrDefault(id),b) &&
                                AccountState.Account is {} account)
                            {
                                var (outcome,verified)=RunCaptureRelease(release,selected,account,context);
                                AppendOutput(outcome,verified==null);
                                if(!ReferenceEquals(captureBaselines.GetValueOrDefault(id),b))return;
                                if(AccountState.ResourceContext==context && state.ActiveProfileId==id.Item1 &&
                                    ReferenceEquals(CurrentInventoryView,verified) &&
                                    b.AfterRelease(view,verified,selected,mount) is {} next)
                                {
                                    captureBaselines[id]=next;
                                    Set(outcome+$" 已更新背包基准，累计尝试 {next.TotalSent} 次，余 {next.Left} 次。断开行囊连接后可继续前台捕捉。");
                                }
                                else
                                {
                                    captureBaselines.Remove(id);
                                    Set(outcome+(b.GoalReached?" 已达标，本批结束。":" 下批捕捉前请重新记录背包。"));
                                }
                            }
                        }
                    }
                }
                catch (System.IO.InvalidDataException ex) { Set(ex.Message); }
            }
            refreshCaptureActions?.Invoke();
        }
        remember.Click+=async (_,_)=>await Read(true);
        compare.Click+=async (_,_)=>await Read(false);
        start.Click+=(_,_)=>{
            if (!start.IsEnabled || AccountState.Authenticated || captureDirectory!=null || save() is not { } rule) return;
            if (CaptureSpecies.Find(rule.Target,mount) is not { } species) { Notice("请先选择目标品种。"); return; }
            if (species.ExceedsRange(rule)) { Notice("条件超过该目标的初始资质上限，请先核对。"); return; }
            if (rule.Attempts>100) { Notice("前台每批支持 1 至 100 次，请调整次数。"); return; }
            if (captureBaselines.TryGetValue(id,out var baseline) && baseline.Settings!=rule)
            { Notice("当前捕捉条件与基准不同。请恢复记录时的条件，或重记基准。"); return; }
            if (baseline is {Left:0})
            { Notice("本次基准的捕捉次数已用完。请先核对结果，开启新一批前重新记录背包。");return; }
            if (baseline?.Remaining is <=0)
            { Notice("记录中的空位已满或有未确认结果。请先核对捕捉结果，再按实际空位继续。");return; }
            RunForegroundCapture(species,rule,Set,baseline);
            UpdateAccess();
        };
        bar.Children.Add(remember); bar.Children.Add(start); bar.Children.Add(compare);
        bar.Children.Add(cancelAuto);bar.Children.Add(clear);
        panel.Children.Add(bar); panel.Children.Add(feedback);
        return panel;
    }

    private void RunForegroundCapture(CaptureSpecies species, CompanionCaptureSettings rule, Action<string> result,CaptureBaseline? baseline=null)
    {
        if (AccountState.Authenticated || AccountState.Busy || readOnlyUseBuild) return;
        if(baseline?.GoalReached==true)return;
        int configured=baseline?.Left??rule.Attempts??1;
        int limit=configured;
        long? stock=species.Mount && species.ToolId!=0 ? baseline?.Stock(species.ToolId) : null;
        int? free=baseline?.Remaining;
        if (free is <=0) return;
        int manualLimit=Math.Min(limit,free??limit);
        var status = Text("尚未开始。", 12, false, "AccentBrush");
        status.LineHeight = 19;
        var strip = Callout(status, "TintBrush", "TintBorderBrush");
        strip.Margin = new(0, 0, 12, 0);
        var dialog = new AppDialog(this, $"前台捕捉 · {species.Name}", Math.Min(720, SystemParameters.WorkArea.Width), strip);
        dialog.Actions.VerticalAlignment = VerticalAlignment.Center;
        void Section(string title)
        {
            var heading = Text(title, 12, true, "MutedBrush");
            heading.Margin = new(0, 0, 0, 9);
            dialog.Body.Children.Add(heading);
        }
        void Option(CheckBox check)
        {
            check.Margin = new(0, 0, 0, 7);
            dialog.Body.Children.Add(check);
        }
        Section("识别与入口");
        if (baseline is { TotalSent: > 0 })
        {
            var progress = HelpText($"已尝试 {baseline.TotalSent}/{rule.Attempts??1} 次 · 剩余 {configured} 次。");
            progress.Margin = new(0, 0, 0, 6);
            dialog.Body.Children.Add(progress);
        }
        var reader=CaptureReader.Create();
        var vision=new CheckBox { Content="画面识别 · 识别目标并等待捕捉反馈", IsChecked=reader!=null, IsEnabled=reader!=null };
        Option(vision);
        if (free.HasValue)
        {
            var capacity = HelpText($"按背包记录最多还能保留 {free} 只。未确认的尝试暂占空位。");
            capacity.Margin = new(0, 0, 0, 6);
            dialog.Body.Children.Add(capacity);
        }
        var entry=new ComboBox { ItemsSource=new[]{"已在场景中，不点击入口"}.Concat(species.Entrances).ToArray(),SelectedIndex=0,IsEnabled=reader!=null };
        System.Windows.Automation.AutomationProperties.SetName(entry,"捕捉场景入口");
        var location = NeutralPill(Text($"原版地点  {species.OriginalLocation}", 12, false, "MutedBrush"));
        var entrance = Columns(new GridLength(1, GridUnitType.Star), new GridLength(1, GridUnitType.Star));
        location.Margin = new(12, 0, 0, 0);
        Add(entrance, entry, 0);
        Add(entrance, location, 1);
        dialog.Body.Children.Add(Field("可选 · 在地图上自动点击一次", entrance));
        var entryNote = HelpText("请将地图入口移到窗口中部。按 F8 后会移动鼠标并点击同名入口，不代点确认或购买。隐藏关需自行解锁。");
        entryNote.Margin = new(0, 0, 0, 10);
        dialog.Body.Children.Add(entryNote);

        Section("捕捉与移动策略");
        var resume=new CheckBox { Content="保留未达标个体，继续等待下一个目标",IsChecked=false,IsEnabled=reader!=null && limit>1 };
        Option(resume);
        var auto=new CheckBox { Content="未达标自动放生并继续捕捉（不可撤销）",IsChecked=false,
            ToolTip="需先记录同存档背包，设置有效筛选条件，开启画面识别。本次授权只对本批有效。" };
        ToolTipService.SetShowOnDisabled(auto,true);
        Option(auto);
        var consent=new TextBox {MaxLength=20,Tag="输入 自动放生 确认本批"};
        System.Windows.Automation.AutomationProperties.SetName(consent,"自动放生确认");
        var consentPanel=new StackPanel { Margin=new(0, 0, 0, 10) };
        var warning=new StackPanel();
        consent.Margin=new(0, 8, 0, 0);
        var targets=new List<string>();
        void AddTarget(string name,int? value){if(value is >0)targets.Add($"{name} ≥ {value}");}
        AddTarget("生命",rule.Health);AddTarget("攻击",rule.Attack);AddTarget("防御",rule.Defense);
        if(!species.Mount)
        {
            AddTarget("潜力",rule.Potential);AddTarget("根骨",rule.Bone);AddTarget("灵力",rule.Spirit);
            if(rule.BabyOnly)targets.Add("仅宝宝");
        }
        warning.Children.Add(HelpText($"本批目标  {species.Name} · {string.Join("、",targets)}。任一条件不满足时放生。"));
        warning.Children.Add(HelpText($"仅处理本批新捕获的{species.Name}。仅在明确标有本次捕获时自动点击放生及对应确认。没有明确标识时，回同一存档点「核对并自动放生未达标个体」后逐只处理。误识别可能导致永久损失。输入「自动放生」开启。"));
        consentPanel.Children.Add(Callout(warning));
        consentPanel.Children.Add(consent);
        dialog.Body.Children.Add(consentPanel);
        var approach=new CheckBox { Content="自动靠近可见目标（A 向左、D 向右）", IsEnabled=reader!=null, IsChecked=false };
        var playerBox=new TextBox { MaxLength=24 };
        System.Windows.Automation.AutomationProperties.SetName(playerBox,"画面中的角色名");
        var playerField=Field("输入画面中角色头顶的完整名称，仅本次使用",playerBox);
        var movementNote=HelpText("短步靠近最多 12 步。请先核对游戏按键，确保两个名称可见。跳跃只根据距离判断，无法识别地形。");
        Option(approach);
        var patrol=new CheckBox { Content="未见目标时水平巡查（最多额外 12 步）", IsChecked=false };
        Option(patrol);
        var jump=new CheckBox { Content="目标在近处上方时向上跳（K，最多 3 次）", IsChecked=false };
        var attack=new CheckBox { Content="近身且未见捕捉提示时普攻（J，最多 12 次）", IsChecked=false };
        Option(jump);
        var hop=new CheckBox { Content="同层目标连续三步未靠近时短跳一次（A 或 D 配合 K）",IsChecked=false };
        Option(hop);
        var descend=new CheckBox {Content="已核对 S+K 可下跳，宠物在近处下方时尝试一次（实验）",IsChecked=false,
            ToolTip="仅用于可下穿的平台，先在游戏中核对按键。坐骑和密道不支持。"};
        var align=new CheckBox {Content="宠物在斜下方时，先左右移动到它上方再下跳",IsChecked=false,
            ToolTip="每步重新定位，走到同层后不再下跳。距离不缩短时停止。无法识别平台边缘。"};
        if(!species.Mount){Option(descend);Option(align);}
        if (species.CanFight) Option(attack);
        var routeOption=new CheckBox { Content="密道图样路线（实验 · J 普攻，W 进门）",IsChecked=false };
        var routePanel=new StackPanel();
        var marks=new List<RouteStep>();
        if (species.CanFight)
        {
            Option(routeOption);
            dialog.Body.Children.Add(routePanel);
            var routeHelp = new StackPanel();
            routeHelp.Children.Add(HelpText(species.Name switch {
                "熊山君"=>"朱雀街第三屏 · 打灭二楼灯笼，再打窗户。进门后留意地刺。",
                "金毛吼"=>"九龙宝殿 · 依次打亮龙珠，进门后击碎寒冰。",
                _=>"五台山口第三屏 · 击碎坡路下的突起石块，再进门。"
            }));
            routeHelp.Children.Add(HelpText("按顺序选择原尺寸 PNG 局部截图（宽高各 24–200 像素）。门前可插入路标，靠近后直接找下一图，不普攻。小怪或机关用普攻图，必须有一个门。门后可加门内路标。连续两帧确认隐藏关名和角色后可继续找目标。图样要唯一、接近角色名高度。若启用巡查，路线内共巡查至多 12 步，仍找不到时需手动走近。每张普攻图最多 12 次 J，门只按一次 W。勾选同层短跳后每张图最多尝试一次，跳后需重新定位。"));
            var buttons=new WrapPanel();
            var summary=HelpText("未添加图样");
            var list=new StackPanel();
            var archive=new CaptureRouteStore(captureDirectory ?? store.DirectoryPath,species);
            void Redraw(string message)
            {
                list.Children.Clear();
                for(int i=0;i<marks.Count;i++)
                {
                    int index=i;
                    var step=marks[i];
                    var mark=step.Mark;
                    var row=new StackPanel {Orientation=Orientation.Horizontal};
                    row.Children.Add(new Image { Source=BitmapSource.Create(mark.Width,mark.Height,96,96,PixelFormats.Bgra32,null,
                        mark.CopyPixels(),mark.Width*4),Width=36,Height=36 });
                    row.Children.Add(Button("上移",()=>{
                        if(index==0)return;
                        (marks[index-1],marks[index])=(marks[index],marks[index-1]);
                        Redraw("顺序已调整，尚未保存。");
                    }));
                    row.Children.Add(Button("移除",()=>{marks.RemoveAt(index);Redraw("已移除，尚未保存。");}));
                    var caption=AppDialog.Label($"  {i+1}. {step.Label}");
                    caption.MaxWidth=255;
                    row.Children.Add(caption);
                    list.Children.Add(row);
                }
                summary.Text=$"{species.Name} · {marks.Count}/12 张。{message}";
            }
            void Restore()
            {
                try
                {
                    var saved=archive.Load();
                    if(saved.Length==0){summary.Text="暂无保存路线。";return;}
                    marks.Clear();marks.AddRange(saved);
                    Redraw("已恢复，请核对顺序与窗口缩放。");
                }
                catch(Exception ex) when(ex is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or ArgumentException)
                {summary.Text="保存的路线不可用，请重新添加图样并保存。";}
            }
            void AddMark(RouteTask task)
            {
                if (captureDirectory!=null || marks.Count>=12) return;
                var picker=new Microsoft.Win32.OpenFileDialog { Filter="PNG 局部截图|*.png",CheckFileExists=true };
                if (picker.ShowDialog(dialog)!=true) return;
                try
                {
                    using var stream=System.IO.File.OpenRead(picker.FileName);
                    if (stream.Length>1024*1024) throw new ArgumentException("请选择小于 1 MB 的 PNG 局部截图。");
                    var png=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnDemand).Frames[0];
                    int w=png.PixelWidth,h=png.PixelHeight;
                    if (w is <24 or >200 || h is <24 or >200) throw new ArgumentException("请裁剪为宽高各 24–200 像素。");
                    var image=new FormatConvertedBitmap(png,PixelFormats.Bgra32,null,0);
                    var pixels=new byte[w*h*4];
                    image.CopyPixels(pixels,4*w,0);
                    var label=(task==RouteTask.Interior ? "门内路标" : task==RouteTask.Waypoint ? "路标" : task==RouteTask.Door ? "进门 W" : task==RouteTask.Ice ? "破冰 J" : "普攻 J")+" · "+System.IO.Path.GetFileName(picker.FileName);
                    var marker=new RouteMark(pixels,w,h);
                    marks.Add(new(task,marker,label));
                    Redraw("当前改动尚未保存。");
                }
                catch(Exception ex) when (ex is not OutOfMemoryException)
                { summary.Text=ex is ArgumentException ? ex.Message : "无法读取图样，请重新选择 PNG。"; }
            }
            buttons.Children.Add(Button("加路标",()=>AddMark(RouteTask.Waypoint)));
            buttons.Children.Add(Button("加普攻图",()=>AddMark(RouteTask.Strike)));
            buttons.Children.Add(Button("加门图",()=>AddMark(RouteTask.Door)));
            buttons.Children.Add(Button("加门内路标",()=>AddMark(RouteTask.Interior)));
            if (species.Name=="金毛吼") buttons.Children.Add(Button("加冰封图",()=>AddMark(RouteTask.Ice)));
            buttons.Children.Add(Button("撤回",()=>{
                if (marks.Count==0) return;
                marks.RemoveAt(marks.Count-1);
                Redraw("当前改动尚未保存。");
            }));
            routeHelp.Children.Add(HelpText("保存会覆盖此坐骑的本机路线，保留图样和顺序。恢复会替换当前列表。删除已存路线后仍可在本窗口重新保存。"));
            buttons.Children.Add(Button("保存路线",()=>{
                try{archive.Save(marks);Redraw("已保存，下次勾选密道路线时自动恢复。");}
                catch(ArgumentException ex){summary.Text=ex.Message;}
                catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException){summary.Text="无法写入本机路线。";}
            }));
            buttons.Children.Add(Button("恢复路线",Restore));
            buttons.Children.Add(Button("删除已存路线",()=>{
                try{archive.Forget();Redraw("已删除本机路线，当前列表仅本次有效。");}
                catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException){summary.Text="无法删除本机路线。";}
            }));
            var routeCard = Callout(routeHelp);
            routeCard.Margin = new(0, 0, 0, 8);
            routePanel.Children.Add(routeCard);
            bool loaded=false;
            routeOption.Checked+=(_,_)=>{if(!loaded){loaded=true;Restore();}};
            routePanel.Children.Add(buttons); routePanel.Children.Add(summary); routePanel.Children.Add(list);
        }
        playerField.Margin = new(0, 4, 0, 6);
        dialog.Body.Children.Add(playerField);
        dialog.Body.Children.Add(Divider(5, 10));
        Section("键位与间隔");
        var guidance = new StackPanel();
        guidance.Children.Add(movementNote);
        guidance.Children.Add(HelpText(reader==null ? "本机缺少简体中文 OCR，仅可使用手动对准模式。" :
            "按 F8 后仅读取前台游戏窗口中部，画面仅在本机处理，不保存。需看清目标名称，坐骑还需捕捉提示。"));
        var key=new ComboBox { ItemsSource=species.Mount ?
            (species.ToolId==0 ? new[]{"W · 普通捕捉"} : new[]{"W · 普通捕捉",$"S · 消耗{species.Tool}"}) :
            new[]{"U · 游戏内已装备的捕宠葫芦"},SelectedIndex=0 };
        var interval=new ComboBox { ItemsSource=new[]{"每 3 秒","每 5 秒","每 8 秒","每 10 秒"},SelectedIndex=1 };
        var keyField = Field("捕捉键", key);
        dialog.Body.Children.Add(species.Mount ? keyField :
            FormGrid([keyField, Field("尝试间隔", interval)], columns: 2));

        var batchLabel = HelpText("");
        guidance.Children.Add(batchLabel);
        guidance.Children.Add(HelpText("点击准备后，请在 60 秒内切到标题以「造梦西游4」或「造梦西游四」开头的游戏窗口，点入游戏画面，按 F8 开始。再按 F8 或切换窗口停止。"));
        var instructions = HelpText("");
        guidance.Children.Add(instructions);
        foreach (TextBlock note in guidance.Children) note.Margin = new(0, 2, 0, 2);
        dialog.Body.Children.Add(Callout(guidance));
        var ready=Button("准备捕捉",()=>{},true);
        void Explain()
        {
            var item=species.Mount && key.SelectedIndex==1;
            limit=item && stock.HasValue ? (int)Math.Min(configured,stock.Value) : configured;
            int batchLimit=vision.IsChecked==true ? limit : Math.Min(manualLimit,limit);
            batchLabel.Text=$"{species.Area} · 本批最多 {batchLimit} 次。请在游戏内核对按键和消耗，勿打开聊天或其他输入框。";
            auto.IsEnabled=vision.IsChecked==true && baseline?.CanAutoRelease==true && limit>0;
            bool autoMode=auto.IsEnabled && auto.IsChecked==true;
            consentPanel.Visibility=autoMode ? Visibility.Visible : Visibility.Collapsed;
            ready.IsEnabled=captureDirectory==null && limit>0 && (!autoMode || consent.Text=="自动放生");
            resume.IsEnabled=!autoMode && vision.IsChecked==true && limit>1 && (free==null || free>1);
            approach.IsEnabled=vision.IsChecked==true;
            entry.IsEnabled=vision.IsChecked==true;
            entryNote.Visibility=entry.IsEnabled && entry.SelectedIndex>0 ? Visibility.Visible : Visibility.Collapsed;
            patrol.IsEnabled=approach.IsEnabled && approach.IsChecked==true;
            routeOption.IsEnabled=species.CanFight && patrol.IsEnabled;
            routeOption.Visibility=routeOption.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            routePanel.Visibility=routeOption.IsEnabled && routeOption.IsChecked==true ? Visibility.Visible : Visibility.Collapsed;
            jump.IsEnabled=hop.IsEnabled=patrol.IsEnabled;
            descend.IsEnabled=!species.Mount && patrol.IsEnabled;
            align.IsEnabled=descend.IsEnabled && descend.IsChecked==true;
            align.Visibility=align.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            attack.IsEnabled=species.CanFight && patrol.IsEnabled;
            descend.Visibility=jump.Visibility=hop.Visibility=attack.Visibility=playerField.Visibility=movementNote.Visibility=approach.IsEnabled && approach.IsChecked==true ?
                Visibility.Visible : Visibility.Collapsed;
            instructions.Text=vision.IsChecked==true ?
                (species.Mount ? key.SelectedIndex==1 ? $"连续两帧看到目标和道具捕捉才按 S，消耗{species.Tool}。" :
                    "连续两帧看到目标和普通捕捉才按 W。" : "连续两帧识别目标才发键。") +
                (item ? "道具捕捉失败或结果不明时停止。" : "失败后可重试，缺道具或结果不明时停止。") +
                (autoMode ? "连续核实未达标后放生，收到放生成功提示并回到场景后继续，达标即停。" : resume.IsEnabled && resume.IsChecked==true ? "连续两帧确认未达标且结果画面消失后继续，达标即停。" : "捕捉成功后停止。") +
                "识别可能有误，请回读背包确认。":
                (species.Mount ? "手动模式每次出现捕捉提示时按一次 F8。" : "手动模式按间隔连续发送 U，成功后请立即按 F8 停止。");
            if(item)
                instructions.Text+="\n"+(stock==null ? "未记录道具数量，请先在游戏中确认库存。" :
                    limit==0 ? $"记录中没有可用的{species.Tool}，请回读背包或改用普通捕捉。" :
                    $"按记录可用{species.Tool} {stock} 个，本批最多 {batchLimit} 次。");
        }
        auto.Checked+=(_,_)=>{resume.IsChecked=false;Explain();};
        auto.Unchecked+=(_,_)=>{consent.Clear();Explain();};
        vision.Unchecked+=(_,_)=>{auto.IsChecked=false;Explain();};
        consent.TextChanged+=(_,_)=>Explain();
        key.SelectionChanged+=(_,_)=>Explain();
        vision.Click+=(_,_)=>Explain(); resume.Click+=(_,_)=>Explain(); entry.SelectionChanged+=(_,_)=>Explain();
        approach.Checked+=(_,_)=>Explain(); approach.Unchecked+=(_,_)=>Explain();
        descend.Checked+=(_,_)=>Explain(); descend.Unchecked+=(_,_)=>Explain();
        routeOption.Checked+=(_,_)=>Explain(); routeOption.Unchecked+=(_,_)=>Explain();
        Explain();
        dialog.Actions.Children.Add(ready);
        dialog.AddAction("停止并关闭",DialogChoice.Cancel);
        var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(75) };
        CaptureInput? input=null;
        CaptureSequence? run=null;
        CaptureWatcher? watcher=null;
        CaptureEntry? navigation=null;
        CaptureRoute? route=null;
        string? destination=null;
        string? player=null;
        bool busy=false;
        nint locked=0;
        long lastFrame=0;
        var action=CaptureInput.ActionKey.Pet;
        long armed=0;
        int emitted=0;
        void Publish(bool final)
        {
            while(emitted<(watcher?.Sent??run?.Sent??0))
            {
                var attempt=watcher?.Attempts[emitted]??new CaptureAttempt(emitted+1,"手动按键",null,false);
                if(watcher!=null && !attempt.Settled && !final)break;
                AppendOutput((attempt with {Number=attempt.Number+(baseline?.TotalSent??0)}).Describe(species),!attempt.Settled || attempt.Verdict=="失败");
                emitted++;
            }
        }
        void ShowStatus()
        {
            Publish(false);
            if (watcher!=null)
            {
                if (navigation!=null && watcher.Running) { status.Text=$"{destination} · {navigation.Status}"; return; }
                if (route!=null && watcher.Running) { status.Text=route.Status; return; }
                status.Text=$"已发送 {watcher.Sent}/{limit} 次 · 成功提示 {watcher.Successes} · 已放生 {watcher.Released} · 失败提示 {watcher.Failures} · 移动 {watcher.Steps} 步 · 跳 {watcher.Jumps} · 普攻 {watcher.Attacks} · {watcher.Status}";
                if (watcher.Ended) { timer.Stop(); input?.Dispose(); input=null; }
                return;
            }
            if (run==null) return;
            status.Text=$"已发送 {run.Sent}/{run.Limit} 次 · {run.Status}";
            if (run.Ended) { timer.Stop(); input?.Dispose(); input=null; }
        }
        ready.Click+=(_,_)=>{
            if (limit<=0 || captureDirectory!=null || AccountState.Authenticated || AccountState.Busy) return;
            bool automatic=auto.IsEnabled && auto.IsChecked==true;
            if(automatic && (consent.Text!="自动放生" || baseline?.CanAutoRelease!=true))return;
            player=vision.IsChecked==true && approach.IsChecked==true ? playerBox.Text.Trim() : null;
            if (player!=null && !CaptureDistance.ValidPlayer(player))
            { status.Text="角色名需要 2 至 24 个字符，且不能包含目标品种名。"; return; }
            try { route=routeOption.IsEnabled && routeOption.IsChecked==true ? new CaptureRoute(species,marks,jump.IsChecked==true,patrol.IsChecked==true,hop.IsEnabled && hop.IsChecked==true) : null; }
            catch (ArgumentException ex) { status.Text=ex.Message; return; }
            var delay=new[]{3,5,8,10}[interval.SelectedIndex];
            destination=entry.IsEnabled && entry.SelectedIndex>0 ? entry.SelectedItem as string : null;
            navigation=destination!=null ? new CaptureEntry() : null;
            watcher=vision.IsChecked==true ? new CaptureWatcher(species,rule with {Attempts=limit},delay,resume.IsEnabled && resume.IsChecked==true,player!=null)
                { AutoRelease=automatic,AvailableSlots=free,PatrolEnabled=player!=null && patrol.IsChecked==true,
                  UseItem=species.Mount && key.SelectedIndex==1,
                  AlignBeforeDrop=align.IsEnabled && align.IsChecked==true,
                  DescendEnabled=descend.IsEnabled && descend.IsChecked==true,
                  HopEnabled=hop.IsEnabled && hop.IsChecked==true,
                  JumpEnabled=jump.IsEnabled && jump.IsChecked==true,
                  AttackEnabled=attack.IsEnabled && attack.IsChecked==true } : null;
            run=new(watcher==null ? Math.Min(manualLimit,limit) : limit,species.Mount,delay);
            action=!species.Mount ? CaptureInput.ActionKey.Pet : key.SelectedIndex==1 ?
                CaptureInput.ActionKey.WithItem : CaptureInput.ActionKey.Ordinary;
            input=new CaptureInput(dialog,()=>{
                if (input==null || run.Ended) return;
                if (watcher!=null)
                {
                    if (watcher.Running) watcher.Stop("已手动停止。");
                    else if ((locked=input.Game(true))!=0) watcher.Begin(Environment.TickCount64);
                    else { status.Text="未识别游戏窗口，请检查标题和焦点后再按 F8。"; return; }
                }
                else run.Toggle(input.Game(true),Environment.TickCount64);
                ShowStatus();
            });
            if (!input.Registered) { status.Text="F8 已被占用，请关闭相关快捷键后重试。"; return; }
            armed=Environment.TickCount64;
            auto.IsEnabled=consent.IsEnabled=false;
            ready.IsEnabled=key.IsEnabled=interval.IsEnabled=vision.IsEnabled=resume.IsEnabled=approach.IsEnabled=playerBox.IsEnabled=
                align.IsEnabled=descend.IsEnabled=jump.IsEnabled=hop.IsEnabled=attack.IsEnabled=patrol.IsEnabled=entry.IsEnabled=false;
            routePanel.IsEnabled=routeOption.IsEnabled=false;
            timer.Start(); ShowStatus();
        };
        timer.Tick+=async (_,_)=>{
            if (run==null || input==null) return;
            var current=input.Game();
            var now=Environment.TickCount64;
            if (watcher!=null)
            {
                if (!watcher.Running)
                {
                    if (now-armed>=60000) { watcher.Stop("等待游戏超时。"); ShowStatus(); }
                    return;
                }
                if (current!=locked) { watcher.Stop("窗口或焦点已改变。"); ShowStatus(); return; }
                if (busy || now-lastFrame<200) return;
                busy=true; lastFrame=now;
                try
                {
                    var frame=await reader!.Read(locked,species,rule,watcher.Inspecting,player,destination,navigation==null ? route : null,watcher.AutoRelease && navigation==null && route==null);
                    if (input==null || watcher.Ended) return;
                    if (input.Game()!=locked) watcher.Stop("窗口或焦点已改变。");
                    else if (Environment.TickCount64-now>(navigation!=null ? 500 : player==null ? 1500 : 650)) watcher.Stop("画面识别耗时过长，已停止。");
                    else if (navigation!=null)
                    {
                        navigation.Observe(frame,Environment.TickCount64,point=>input.Enter(locked,point));
                        if (navigation.Failure is string failure) watcher.Stop(failure);
                        else if (navigation.Finished) { navigation=null; destination=null; watcher.SceneReady(Environment.TickCount64); }
                    }
                    else if (route!=null)
                    {
                        route.Observe(frame,Environment.TickCount64,move=>move switch {
                            RouteMove.Left=>input.Step(locked,-1), RouteMove.Right=>input.Step(locked,1),
                            RouteMove.HopLeft=>input.Step(locked,-1,hop:true),RouteMove.HopRight=>input.Step(locked,1,hop:true),
                            RouteMove.Jump=>input.Press(locked,CaptureInput.ActionKey.Jump),
                            RouteMove.Hit=>input.Press(locked,CaptureInput.ActionKey.Attack),
                            RouteMove.Enter=>input.Press(locked,CaptureInput.ActionKey.Ordinary),
                            _=>false
                        });
                        if (route.Failure is string reason) watcher.Stop(reason);
                        else if (route.Finished) { route=null; watcher.SceneReady(Environment.TickCount64); }
                    }
                    else watcher.Observe(frame,Environment.TickCount64,()=>input.Press(locked,action),direction=>input.Step(locked,direction),
                        ()=>input.Press(locked,CaptureInput.ActionKey.Jump),()=>input.Press(locked,CaptureInput.ActionKey.Attack),
                        direction=>input.Step(locked,direction,hop:true),()=>input.Descend(locked,species),point=>input.Enter(locked,point));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                { watcher.Stop("无法读取游戏画面，已停止。"); }
                finally { busy=false; if (input!=null) ShowStatus(); }
                return;
            }
            if (!run.Active && now-armed>=60000) run.Stop("等待游戏超时");
            if (run.Active) armed=now;
            if (run.Sent>0 && current==0) run.Stop("已离开原游戏窗口");
            run.Tick(current,now,()=>input.Press(current,action));
            ShowStatus();
        };
        dialog.Closing+=(_,_)=>{timer.Stop();input?.Dispose();input=null;};
        try { dialog.ShowDialog(); }
        finally { timer.Stop();input?.Dispose(); }
        Publish(true);
        baseline?.Record(watcher?.Sent??run?.Sent??0,watcher?.Successes??0,watcher?.Failures??0,action==CaptureInput.ActionKey.WithItem ? species.ToolId : 0,watcher?.Attempts);
        if(baseline!=null && watcher is {AutoRelease:true,Sent:>0})
            baseline.ReleaseOnReview=watcher.AllowReviewRelease && watcher.Attempts.All(a=>a.Settled) && watcher.Attempts.Any(a=>a.Verdict=="未达标");
        if (watcher!=null) result($"{status.Text} 实际捕获情况以背包为准。"+
            (baseline?.ReleaseOnReview==true?" 回同一存档点核对后将自动放生未达标个体。":""));
        else if (run!=null) result($"本次发送 {run.Sent} 次按键，实际捕获数量以背包为准。");
    }
}
