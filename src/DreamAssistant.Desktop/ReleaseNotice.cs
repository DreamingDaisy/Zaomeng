using System.IO;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private AppDialog? releaseNotice;
    private const string LocalNews = """
        软件更新已支持内置来源。可在设置中关闭启动检查或指定其他公开仓库。

        「执行方案」新增全选和取消全选。只调整当前筛选结果中的可选任务，不会启动任务。

        神秘商店结果不明时不会重买。符合条件时会重新读取同一存档，再继续无关任务。任务摘要会显示失败原因。

        航海宝箱每周最多 3 次，仅在活动期的周六、周日尝试。部分限时活动将先核对官方档期。

        前台放生增加本次捕获、确认框和回执核对。画面不明确时请回背包手动检查。

        勾选下方选项可在下次更新前隐藏这条公告，之后仍可从设置中打开。

        自动放生仍有误判风险，建议保持关闭，使用同存档名单手动核对。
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
        var window=new AppDialog(this,"版本公告",560){ShowActivated=captureDirectory==null};
        releaseNotice=window;
        window.Body.Children.Add(Text($"造梦行囊  v{noticeVersion}",16,true));
        window.Body.Children.Add(AppDialog.Label(text,14));
        window.Body.Children.Add(Text("可在「设置 → 软件更新 → 版本公告」中再次查看。",12,false,"MutedBrush"));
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
