using System.IO;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private AppDialog? releaseNotice;
    private const string LocalNews = """
        欢迎使用「造梦行囊」首个免费开源版本！

        我们开发并开源这款工具的初心很简单：希望能帮热爱《造梦西游4》的玩家们省下每天机械重复的日常时间，把精力留给真正有趣的游戏体验。

        本软件永久免费、代码公开透明，没有任何收费项目、会员门槛或暗箱操作。请务必仅通过官方开源仓库免费下载，切勿轻信任何收费群、倒卖包或来路不明的闭源工具，谨防上当受骗或造成账号损失。

        本版核心能力涵盖：
        · 日常与副本：一键日常、执行方案编排（支持全选/取消全选）、快捷副本、悬赏检索与官方档期核对
        · 物资与推算：道具/装备/羽毛整理、属性对比、打造与法宝合成预算、商城兑换核对
        · 辅助与工具：宠物坐骑资质筛选、九转炼丹练习与辅助、独立运行输出与 GitHub 正式版安全更新

        安全提醒：部分写入与不可逆操作（出售、分解、放生、兑换等）请在确认弹窗中仔细核对账号、存档与数量；实验性「前台自动放生」默认关闭，建议保持关闭并使用背包回读手动核对。
        """;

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
        header.Margin = new(0, 0, 0, 14);
        var openSource = Pill(Text("免费开源", 12, true, "SuccessBrush"), "SuccessTintBrush");
        openSource.Margin = new(8, 0, 0, 0);
        header.Children.Add(openSource);
        window.Body.Children.Add(header);

        var announcement = AppDialog.Label(text, 13);
        announcement.LineHeight = 22;
        var card = Callout(announcement);
        card.CornerRadius = new(8);
        card.Padding = new(16, 14, 16, 14);
        window.Body.Children.Add(card);
        var tip = HelpText("可在「设置 → 软件更新 → 版本公告」中再次查看。");
        tip.Margin = new(0, 12, 0, 0);
        window.Body.Children.Add(tip);
        var mute=new CheckBox{Content="下次更新前不再显示",IsChecked=hidden,Margin=new(0,14,0,0)};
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
