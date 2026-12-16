using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private UpdatePreferences updates=new();
    private string updateStatus="";
    private Action? renderUpdateStatus;
    private CancellationTokenSource? updateOperation;
    private ReleaseUpdate? pendingUpdate;
    private string? pendingZip;
    private bool closingForUpdate;
    private bool promptOnReturn;

    private void InitializeUpdates()
    {
        try{updates=UpdatePreferences.Load(store.DirectoryPath,AppContext.BaseDirectory);}
        catch(Exception e) when(e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {updateStatus="更新设置无法读取，请重新保存。";}
        Closed+=(_,_)=>updateOperation?.Cancel();
        Activated+=(_,_)=>Dispatcher.BeginInvoke(new Action(OfferDownloadedUpdate));
        Closing+=(_,e)=>{
            if(!closingForUpdate || e.Cancel || pendingZip==null || pendingUpdate==null)return;
            if(!CanInstallUpdate()){e.Cancel=true;SetUpdateStatus("请先结束正在执行的操作。");return;}
            try{UpdateInstaller.Launch(pendingZip,pendingUpdate,store.DirectoryPath);}
            catch(Exception ex)
            {
                e.Cancel=true;
                SetUpdateStatus("安装未开始，请检查目录写入权限和更新包。");
                AppDialog.ShowMessage(this,"更新未开始",ex.Message);
            }
        };
    }

    private void SetUpdateStatus(string value)
    {
        updateStatus=value;
        renderUpdateStatus?.Invoke();
    }

    private FrameworkElement BuildUpdateSettings()
    {
        var body=new StackPanel();
        var top=new DockPanel();
        var check=Button("检查更新",()=>_ = CheckReleaseAsync(true),true);
        check.Margin=new(8,0,0,0);
        DockPanel.SetDock(check,Dock.Right);top.Children.Add(check);
        var news=Button("版本公告",()=>ShowReleaseNotice(false));
        DockPanel.SetDock(news,Dock.Right);top.Children.Add(news);
        var title=Text($"软件更新    v{ReleaseUpdate.Current}",16,true);
        title.VerticalAlignment=VerticalAlignment.Center;
        top.Children.Add(title);
        body.Children.Add(top);
        var status=Text("",13,false,"MutedBrush");
        status.Margin=new(0,10,0,6);
        AutomationProperties.SetName(status,"更新状态");
        body.Children.Add(status);
        var install=Button("重启并安装",ConfirmInstall,true);
        install.HorizontalAlignment=HorizontalAlignment.Left;
        body.Children.Add(install);
        var source=new DockPanel{Margin=new(0,8,0,10)};
        string DisplaySource()=>updates.Repository==UpdatePreferences.BuiltIn?"":updates.Repository;
        var repo=new TextBox {Text=DisplaySource(),Tag="自定义 GitHub 仓库，留空使用内置来源",MaxLength=160};
        AutomationProperties.SetName(repo,"GitHub 更新仓库");
        var save=Button("保存来源",()=>{});
        save.Margin=new(8,0,0,0);
        DockPanel.SetDock(save,Dock.Right);
        source.Children.Add(save);source.Children.Add(repo);
        body.Children.Add(source);
        var autoCheck=new CheckBox {Content="启动时检查并下载正式版，安装前询问",IsChecked=updates.Automatic};
        body.Children.Add(autoCheck);
        var hint=Text("仅填写你信任的公开 GitHub 仓库。清空并保存可恢复默认来源。取消勾选可关闭启动检查。",12,false,"MutedBrush");
        hint.Margin=new(0,6,0,0);
        body.Children.Add(hint);
        void Refresh()
        {
            bool busy=updateOperation!=null;
            bool edited=repo.Text.Trim()!=DisplaySource();
            repo.IsEnabled=save.IsEnabled=autoCheck.IsEnabled=!busy;
            check.IsEnabled=!busy && !edited && updates.Repository!="" && captureDirectory==null;
            install.Visibility=pendingUpdate!=null && !edited && !busy ? Visibility.Visible:Visibility.Collapsed;
            status.Text=edited?"来源有改动，保存后生效。":updateStatus!=""?updateStatus:
                updates.Repository==""?"尚未设置更新来源，不会联网检查。":updates.Repository==UpdatePreferences.BuiltIn?"已绑定内置更新源。":"更新来源  github.com/"+updates.Repository;
        }
        renderUpdateStatus=Refresh;
        void SavePreferences(bool changeSource)
        {
            try
            {
                string value=changeSource?UpdatePreferences.Normalize(repo.Text):updates.Repository;
                if(changeSource && value=="")value=UpdatePreferences.BuiltIn;
                var next=new UpdatePreferences(value,autoCheck.IsChecked==true);
                next.Save(store.DirectoryPath);
                if(value!=updates.Repository){pendingUpdate=null;pendingZip=null;promptOnReturn=false;}
                updates=next;
                if(changeSource)repo.Text=DisplaySource();
                SetUpdateStatus(value==""?"未设置更新来源，不会联网检查。":
                    next.Automatic?"已保存。启动时将检查更新，也可立即检查。":"已关闭启动检查，仍可手动检查。");
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                autoCheck.IsChecked=updates.Automatic;
                AppDialog.ShowMessage(this,"设置未保存",ex.Message);
            }
        }
        save.Click+=(_,_)=>SavePreferences(true);
        autoCheck.Click+=(_,_)=>SavePreferences(false);
        repo.TextChanged+=(_,_)=>Refresh();
        Refresh();
        var card=Card(body);card.Margin=new(0,0,0,16);
        return card;
    }

    private async Task CheckReleaseAsync(bool manual)
    {
        if(readOnlyUseBuild || captureDirectory!=null || updates.Repository=="" || updateOperation!=null ||
            !manual && !updates.Automatic)return;
        using var operation=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        updateOperation=operation;
        string? partial=null;
        try
        {
            pendingUpdate=null;pendingZip=null;promptOnReturn=false;
            SetUpdateStatus("正在检查 GitHub 正式版…");
            using var http=new HttpClient(new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false})
                {Timeout=TimeSpan.FromSeconds(25)};
            var client=new ReleaseClient(http);
            var update=await client.Check(updates.Repository,operation.Token);
            if(update==null){SetUpdateStatus($"当前已是最新正式版 · {DateTime.Now:MM-dd HH:mm} 检查");return;}
            SetUpdateStatus($"发现 v{update.Version}，正在下载并校验 · {update.Size/1048576d:N1} MB");
            var cache=Path.Combine(store.DirectoryPath,"UpdateCache");
            Directory.CreateDirectory(cache);
            string zip=Path.Combine(cache,"Zaomeng-Windows.zip");
            bool cached=false;
            if(File.Exists(zip) && new FileInfo(zip).Length==update.Size)
            {
                await using var file=File.OpenRead(zip);
                cached=Convert.ToHexString(await SHA256.HashDataAsync(file,operation.Token))==update.Sha256;
            }
            if(!cached)
            {
                partial=Path.Combine(cache,Guid.NewGuid().ToString("N")+".part");
                await client.Download(update,partial,operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                File.Move(partial,zip,true);
            }
            pendingZip=zip;pendingUpdate=update;promptOnReturn=true;
            SetUpdateStatus($"v{update.Version} 已下载并通过 SHA-256 校验，等待重启安装。");
        }
        catch(Exception e)
        {
            SetUpdateStatus(e switch {
                OperationCanceledException=>"检查或下载超时，稍后可重试。",
                InvalidDataException=>e.Message,
                IOException or UnauthorizedAccessException=>"无法写入更新缓存，请检查权限和磁盘空间。",
                HttpRequestException=>"暂时无法连接 GitHub，稍后可重试。",
                _=>"更新信息无法验证，已保留当前版本。"
            });
        }
        finally
        {
            if(partial!=null)try{File.Delete(partial);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            updateOperation=null;
            renderUpdateStatus?.Invoke();
        }
        if(IsVisible && (manual || IsActive))OfferDownloadedUpdate();
    }

    private bool CanInstallUpdate()=>!materialTrialActive && !readingResources && !inventoryOperationPending &&
        !AccountState.Busy && !accountUiClosed && !closingForUpdateDialog;
    private bool closingForUpdateDialog;
    private void OfferDownloadedUpdate()
    {
        if(!promptOnReturn || !IsVisible || !IsActive || !IsEnabled || releaseNotice!=null || !CanInstallUpdate())return;
        promptOnReturn=false;
        ConfirmInstall();
    }
    private void ConfirmInstall()
    {
        if(pendingUpdate is not {} release || closingForUpdate || captureDirectory!=null)return;
        if(!CanInstallUpdate()){SetUpdateStatus("更新已就绪，请在当前操作结束后重启安装。");return;}
        promptOnReturn=false;
        var dialog=new AppDialog(this,"软件更新",560);
        dialog.Body.Children.Add(Text($"v{ReleaseUpdate.Current}  →  v{release.Version}",19,true));
        dialog.Body.Children.Add(AppDialog.Label($"来源  {(release.Repository==UpdatePreferences.BuiltIn?"内置更新源":"github.com/"+release.Repository)}\n将退出当前会话并重启，保留本地档案、配置和记录。请仅安装可信仓库的程序。"));
        if(release.Notes!="")dialog.Body.Children.Add(AppDialog.Label(release.Notes));
        dialog.AddAction("稍后",DialogChoice.Cancel,isDefault:true);
        dialog.AddAction("重启并安装",DialogChoice.Primary,true);
        closingForUpdateDialog=true;
        try{dialog.ShowDialog();}finally{closingForUpdateDialog=false;}
        if(dialog.Choice!=DialogChoice.Primary || !CanInstallUpdate() || !ReferenceEquals(pendingUpdate,release))return;
        closingForUpdate=true;
        try{Close();}finally{closingForUpdate=false;}
    }
}
