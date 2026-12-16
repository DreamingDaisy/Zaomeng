using System.IO;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private AppDialog? releaseNotice;

    private sealed record PastReleaseNotice(string Version, string Date, string Title, string Body);

    private const string LocalNews = """
        本次更新重点优化了「执行方案」的模板导入体验，并升级为可回看历史版本的累计式公告：

        · 新增「导入日常方案」：一键新建包含 9 项非战斗任务的轻量方案（自动学艺、群组签到、周末双倍、联盟贡献、神秘商店、4399 冒险领骰子、造梦寻宝、每日点赞、活跃宝箱），适合只想快速收菜、不刷战斗副本的玩家。
        · 保留「导入全部活动」：完整导入 35 项日常与副本活动模板，方便按需自由编排。
        · 两种导入方式都会自动新建独立方案并顺延编号，不会覆盖原有配置，也不会自动开始执行；涉及消耗的选项仍需手动勾选确认。
        · 累计式版本公告：往下滚动即可随时回看以往版本的更新记录与开源防骗说明。
        """;

    private static readonly PastReleaseNotice[] PreviousNotices =
    [
        new(
            "0.76.2",
            "2026-12-16",
            "首个公开发布版本",
            """
            我们开发并开源「造梦行囊」的初心很简单：希望能帮热爱《造梦西游4》的玩家们省下每天机械重复的日常时间，把精力留给真正有趣的游戏体验。

            本软件永久免费、代码公开透明（GPL-3.0 协议），没有任何收费项目、卡密或会员门槛。请务必仅通过官方 GitHub 仓库免费下载，切勿轻信任何收费群、倒卖包或来路不明的闭源工具，谨防上当受骗或造成账号损失。

            核心能力概览：
            · 日常与副本：一键日常、执行方案编排（支持按当前筛选全选/取消全选）、快捷副本 3 槽位、悬赏检索与官方档期核对
            · 物资与推算：道具/装备/羽毛整理、属性对比、打造与法宝合成预算、商城兑换核对
            · 辅助与工具：宠物坐骑资质筛选、九转炼丹练习与辅助、独立运行输出与 GitHub 正式版安全更新

            安全提醒：出售、分解、放生、兑换等不可逆操作请在确认弹窗中仔细核对账号、存档与数量；实验性「前台自动放生」默认关闭，建议保持关闭并使用背包回读手动核对。
            """)
    ];

    private void ShowUnreadNotice(object? sender,EventArgs args)
    {
        ContentRendered-=ShowUnreadNotice;
        if(!IsVisible)return;
        ShowReleaseNotice(true);
        _=CheckReleaseAsync(false);
    }

    private void ShowReleaseNotice(bool onlyUnread,string? text=null,Version? version=null)
    {
        if(text==null)
        {
            text=LocalNews;
            var notes=new FileInfo(Path.Combine(store.DirectoryPath,$"notice-{ReleaseUpdate.Current}.txt"));
            try
            {
                if(notes.Exists && notes.Length is >0 and <32768)text=File.ReadAllText(notes.FullName);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
        if(readOnlyUseBuild || string.IsNullOrWhiteSpace(text))return;
        if(releaseNotice is {} existing){existing.Activate();return;}
        var path=Path.Combine(store.DirectoryPath,"hidden-notice-version.txt");
        string noticeVersion=(version??ReleaseUpdate.Current).ToString();
        bool hidden=false;
        try
        {
            if(File.Exists(path) && new FileInfo(path).Length<40 && File.ReadAllText(path)==noticeVersion)hidden=true;
            if(onlyUnread && hidden)return;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
        var window=new AppDialog(this,"版本公告",Math.Min(728, SystemParameters.WorkArea.Width)){ShowActivated=captureDirectory==null};
        releaseNotice=window;
        var header = VersionHeader("造梦行囊", noticeVersion, 18);
        header.Margin = new(0, 0, 0, 12);
        var latestTag = Pill(Text("最新版本", 11, true, "AccentBrush"), "TintBrush");
        latestTag.BorderThickness = new(1);
        latestTag.SetResourceReference(Border.BorderBrushProperty, "TintBorderBrush");
        latestTag.Margin = new(8, 0, 0, 0);
        header.Children.Add(latestTag);
        var openSource = Pill(Text("免费开源", 11, true, "SuccessBrush"), "SuccessTintBrush");
        openSource.Margin = new(6, 0, 0, 0);
        header.Children.Add(openSource);
        window.Body.Children.Add(header);

        var timeline = new StackPanel();
        var announcement = AppDialog.Label(text, 13);
        announcement.LineHeight = 22;
        var currentCard = Callout(announcement);
        currentCard.CornerRadius = new(8);
        currentCard.Padding = new(16, 14, 16, 14);
        timeline.Children.Add(currentCard);

        var pastEntries = PreviousNotices.Where(p => !string.Equals(p.Version, noticeVersion, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (pastEntries.Length > 0)
        {
            var dividerRow = Columns(GridLength.Auto, new GridLength(1, GridUnitType.Star));
            dividerRow.Margin = new(0, 18, 0, 10);
            var historyLabel = Text("历史版本更新记录", 12, true, "MutedBrush");
            historyLabel.Margin = new(0, 0, 10, 0);
            historyLabel.VerticalAlignment = VerticalAlignment.Center;
            Add(dividerRow, historyLabel, 0);
            var rule = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Center };
            rule.SetResourceReference(Border.BackgroundProperty, "LineBrush");
            Add(dividerRow, rule, 1);
            timeline.Children.Add(dividerRow);

            foreach (var past in pastEntries)
            {
                var pastStack = new StackPanel();
                var pastHeader = new DockPanel { Margin = new(0, 0, 0, 10) };
                var pastDate = MonoText(past.Date, 11, false, "DimBrush");
                pastDate.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(pastDate, Dock.Right);
                pastHeader.Children.Add(pastDate);

                var pastLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var pastVer = Pill(MonoText("v" + past.Version, 11, true, "MutedBrush"), "ElevatedBrush");
                pastVer.BorderThickness = new(1);
                pastVer.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                pastVer.Margin = new(0, 0, 8, 0);
                pastLeft.Children.Add(pastVer);
                var pastTitle = Text(past.Title, 13, true, "TextBrush");
                pastTitle.VerticalAlignment = VerticalAlignment.Center;
                pastLeft.Children.Add(pastTitle);
                pastHeader.Children.Add(pastLeft);
                pastStack.Children.Add(pastHeader);

                var pastBody = Text(past.Body, 12.5, false, "MutedBrush");
                pastBody.LineHeight = 20;
                pastStack.Children.Add(pastBody);

                var pastCard = new Border { Child = pastStack, CornerRadius = new(8), BorderThickness = new(1), Padding = new(14, 12, 14, 12), Margin = new(0, 0, 0, 10) };
                pastCard.SetResourceReference(Border.BackgroundProperty, "CardBrush");
                pastCard.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                timeline.Children.Add(pastCard);
            }
        }

        var timelineScroll = Scroll(timeline);
        timelineScroll.MaxHeight = Math.Max(240, Math.Min(420, SystemParameters.WorkArea.Height - 420));
        timelineScroll.Padding = new(0, 0, 4, 0);
        window.Body.Children.Add(timelineScroll);

        var tip = HelpText("向下滚动可查看历次版本公告；随时可在「设置 → 软件更新 → 版本公告」中重新打开。");
        tip.Margin = new(0, 12, 0, 0);
        window.Body.Children.Add(tip);
        var mute=new CheckBox{Content="下次更新前不再显示",IsChecked=hidden,Margin=new(0,12,0,0)};
        window.Body.Children.Add(mute);
        window.AddAction("我知道了",DialogChoice.Primary,true,true);
        window.Closed+=(_,_)=>{
            releaseNotice=null;
            if(promptOnReturn)Dispatcher.BeginInvoke(new Action(OfferDownloadedUpdate));
            if((mute.IsChecked==true)==hidden)return;
            try{File.WriteAllText(path,mute.IsChecked==true?noticeVersion:"");}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {AppendOutput("无法保存消息已读状态，下次启动可能再次显示。",true);}
        };
        window.Show();
    }
}
