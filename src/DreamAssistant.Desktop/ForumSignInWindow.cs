using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DreamAssistant.Desktop;

/// <summary>One explicit forum operation in the official browser session.</summary>
internal sealed class ForumSignInWindow : Window
{
    private readonly WebView2 browser=new();
    private readonly TaskCompletionSource<(string Status,int? Code,string? Outcome)> result=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly TextBlock status=new() { Text="在官方页面登录后，点击签到。首次论坛登录与游戏授权分开完成。",TextWrapping=TextWrapping.Wrap };
    private readonly Button send=new() { Content="使用当前官方会话签到" };
    private bool sent,closed;
    private ForumSignInWindow(Window owner,string profile,CancellationToken token)
    {
        if(owner.IsVisible)Owner=owner;
        Title="论坛签到 · 造梦行囊";Width=1050;Height=760;MinWidth=800;MinHeight=550;
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.CanResizeWithGrip;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        FontFamily=owner.FontFamily;SetResourceReference(BackgroundProperty,"CardBrush");SetResourceReference(ForegroundProperty,"TextBrush");
        Icon = owner.Icon;
        var layout = BrowserWindowShell.Create(this, new TextBlock
        {
            Text = "官方论坛签到", FontSize = 16, FontWeight = FontWeights.SemiBold
        });
        send.SetResourceReference(StyleProperty, "PrimaryButton");
        send.HorizontalAlignment = HorizontalAlignment.Left;
        send.Margin = new(22, 12, 22, 12);
        DockPanel.SetDock(send, Dock.Top);
        layout.Children.Add(send);
        BrowserWindowShell.AddFooter(layout, status);
        layout.Children.Add(browser);
        var cancellation=token.Register(()=>Dispatcher.BeginInvoke(new Action(()=>{if(!closed)Close();})));
        Closed+=(_,_)=>{closed=true;cancellation.Dispose();browser.Dispose();result.TrySetResult(sent?("uncertain",null,"StateUnverified"):("rejected",0,"PermissionRequired"));};
        Loaded+=async(_,_)=>{
            try
            {
                var env=await CoreWebView2Environment.CreateAsync(userDataFolder:Path.GetFullPath(profile));
                if(closed)return;await browser.EnsureCoreWebView2Async(env);if(closed)return;
                var core=browser.CoreWebView2;
                core.Settings.AreDevToolsEnabled=false;core.Settings.AreHostObjectsAllowed=false;core.Settings.IsPasswordAutosaveEnabled=false;core.Settings.AreDefaultScriptDialogsEnabled=false;
                core.NavigationStarting+=(_,e)=>{if(!OfficialLoginWindow.AllowedNavigation(e.Uri))e.Cancel=true;};
                core.NewWindowRequested+=(_,e)=>{e.Handled=true;if(e.IsUserInitiated && OfficialLoginWindow.AllowedNavigation(e.Uri))core.Navigate(e.Uri);};
                core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
                core.DownloadStarting+=(_,e)=>e.Cancel=true;
                core.WebMessageReceived+=(_,e)=>{
                    if(closed || !sent || !Uri.TryCreate(e.Source,UriKind.Absolute,out var origin) || origin.Scheme!="https" || origin.Host!="my.4399.com")return;
                    try
                    {
                        using var message=JsonDocument.Parse(e.TryGetWebMessageAsString());var root=message.RootElement;
                        if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("nonce",out var marker) || marker.ValueKind!=JsonValueKind.String || marker.GetString()!=nonce)return;
                        var state=root.TryGetProperty("state",out var value) && value.ValueKind==JsonValueKind.String?value.GetString():null;
                        if(state=="confirmed"){result.TrySetResult(("confirmed",200,null));Close();}
                        else if(state=="already"){result.TrySetResult(("rejected",0,"AlreadyCompleted"));Close();}
                        else
                        {
                            // Do not put account HTML, usernames or raw server
                            // content in logs. Unknown replies are not success.
                            status.Text="签到结果未确认。请在论坛页面查看签到状态。";
                            result.TrySetResult(("uncertain",null,"StateUnverified"));send.IsEnabled=false;
                        }
                    }
                    catch(Exception ex) when(ex is JsonException or InvalidOperationException){result.TrySetResult(("uncertain",null,"StateUnverified"));}
                };
                core.Navigate("https://my.4399.com/");
            }
            catch(Exception ex) when(ex is IOException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {result.TrySetResult(("rejected",0,"StateUnverified"));Close();}
        };
        send.Click+=async(_,_)=>{
            var core=browser.CoreWebView2;
            if(sent || core is null)return;
            if(!Uri.TryCreate(core.Source,UriKind.Absolute,out var origin) || origin.Scheme!="https" || origin.Host!="my.4399.com")
            {status.Text="请先回到 my.4399.com 官方个人中心并完成登录。";core.Navigate("https://my.4399.com/");return;}
            sent=true;send.IsEnabled=false;status.Text="正在提交论坛签到…";
            // Same-origin browser fetch uses only this browser's cookies. It
            // never exports cookies or reads/reuses the game access token.
            string script="""
                (()=>{const nonce=NONCE;fetch('/forums/grade-signIn',{method:'POST',credentials:'same-origin',redirect:'error',headers:{'Content-Type':'application/x-www-form-urlencoded;charset=UTF-8'},body:'sign=1&tagid=82186&_AJAX_=1'}).then(async r=>{const text=await r.text();let state='unknown';if(r.ok && text.length<65536){let msg='';try{const data=JSON.parse(text);msg=typeof data.msg==='string'?data.msg:typeof data.message==='string'?data.message:typeof data.data?.msg==='string'?data.data.msg:'';}catch{if(text.length<160 && !/[<>]/.test(text))msg=text;}if(/(?:今日|今天|已经|已)\s*(?:已)?签到|重复签到|签过到/.test(msg))state='already';else if(/^签到成功[!！。]?\s*$/.test(msg))state='confirmed';}window.chrome.webview.postMessage(JSON.stringify({nonce,state}));}).catch(()=>window.chrome.webview.postMessage(JSON.stringify({nonce,state:'unknown'})));})()
                """.Replace("NONCE",JsonSerializer.Serialize(nonce));
            try{await core.ExecuteScriptAsync(script);}
            catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException){result.TrySetResult(("uncertain",null,"StateUnverified"));}
        };
    }
    internal static async Task<DailyStepReply> RunAsync(Window owner,string profile,DailyWorkflow flow,int step,Guid runId,CancellationToken token)
    {
        var window=new ForumSignInWindow(owner,profile,token);window.Show();var response=await window.result.Task;
        if(!window.closed)window.Close();
        return new(runId,flow.Key,step,response.Status,response.Code,response.Status=="confirmed"?[]:null,response.Outcome);
    }
}
