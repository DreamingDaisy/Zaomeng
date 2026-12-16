using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private bool quickLoginPending;
    private ComboBox? webLoginPicker;
    private string BrowserFolder=>state.WebLogins.Current.DirectoryUnder(store.DirectoryPath);
    private bool CanChangeLogin=>!accountUiClosed && !AccountState.Busy && !AccountState.Authenticated &&
        !quickLoginPending && !materialTrialActive && !readingResources && !pollingConnection;

    private bool SaveLoginSlot(WebLoginSlot slot)
    {
        if (!EditsValid() || accountUiClosed || AccountState.Busy || quickLoginPending ||
            materialTrialActive || readingResources || AccountState.Authenticated && slot.Id!=state.WebLogins.CurrentId) return false;
        var before=state.WebLogins;
        try { state.WebLogins=before.Select(slot); }
        catch(InvalidDataException ex) { Notice(ex.Message);return false; }
        if (captureDirectory==null && !TrySave()) { state.WebLogins=before;return false; }
        if (before.CurrentId!=slot.Id) officialLogin.Clear();
        if (page=="account") RenderPage();
        return true;
    }

    private async Task QuickLoginAsync()
    {
        if(captureDirectory!=null || !CanChangeLogin || state.WebLogins.Current.IdentityCheck==null) return;
        quickLoginPending=true;
        try { await LoginOfficialAsync(); }
        finally { quickLoginPending=false; }
    }

    private FrameworkElement WebLoginControls(AccountSessionSnapshot snapshot)
    {
        var slots=state.WebLogins;
        var slot=slots.Current;
        bool idle=!snapshot.Busy && !quickLoginPending && !readingResources && !materialTrialActive;
        var panel=new StackPanel {Margin=new(0,0,0,10)};
        var row=new WrapPanel();
        var displaySlots=hideAccountDetails ? slots.Entries.Select((entry,i)=>entry with {Label=$"登录位置 {i+1}"}).ToList() : slots.Entries;
        var displayed=displaySlots.Single(s=>s.Id==slot.Id);
        var picker=new ComboBox {ItemsSource=displaySlots,SelectedItem=displayed,Width=206,Margin=new(0,0,8,0),
            IsEnabled=idle && !snapshot.Authenticated,ToolTip="不同登录位置分别保留官网网页状态。"};
        webLoginPicker=picker;
        AutomationProperties.SetName(picker,"网页登录位置");
        picker.SelectionChanged+=(_,_)=>{
            if (!ReferenceEquals(webLoginPicker,picker) || picker.SelectedItem is not WebLoginSlot next || next.Id==slot.Id) return;
            if (!CanChangeLogin || !SaveLoginSlot(slots.Entries.Single(s=>s.Id==next.Id))) picker.SelectedItem=displayed;
        };
        row.Children.Add(picker);
        var create=Button("新增位置",()=>{
            if(!CanChangeLogin) return;
            var name=AskName("新增网页登录位置","本地标签，请勿输入账号密码","登录位置 "+(slots.Entries.Count+1));
            if (name!=null && CanChangeLogin) SaveLoginSlot(new(Guid.NewGuid(),name));
        });
        create.IsEnabled=picker.IsEnabled && slots.Entries.Count<100;
        row.Children.Add(create);
        var rename=Button("重命名",()=>{
            var name=AskName("重命名网页登录位置","本地标签，请勿输入账号密码",slot.Label);
            if (name!=null && state.WebLogins.CurrentId==slot.Id) SaveLoginSlot(slot with {Label=name});
        });
        rename.IsEnabled=idle && !hideAccountDetails;
        if(hideAccountDetails)rename.ToolTip="请先显示账号信息，再修改原位置标签。";
        row.Children.Add(rename);
        if (snapshot.Account is {} account && snapshot.Authenticated && !slot.Matches(account.AccountId))
        {
            var remember=Button("记住当前账号",()=>{
                var confirm=AppDialog.Message(this,"记住当前账号",
                    $"将「{displayed.Label}」绑定到当前账号 {IdentityLabel(account.DisplayName)}。本地配置只保存账号校验值。网页登录状态由 WebView2 管理。共享电脑请勿使用此功能。",
                    "确认绑定",cancel:"取消");
                confirm.ShowDialog();
                if (confirm.Choice==DialogChoice.Primary && AccountState.Account==account && state.WebLogins.CurrentId==slot.Id)
                    SaveLoginSlot(slot.Remember(account.AccountId));
            });
            remember.IsEnabled=idle;row.Children.Add(remember);
        }
        if (slot.IdentityCheck!=null)
        {
            var quick=AccountAction("快捷登录",QuickLoginAsync);
            quick.IsEnabled=picker.IsEnabled && captureDirectory==null;
            row.Children.Add(quick);
            var forget=Button("解除绑定",()=>{
                if (!CanChangeLogin) return;
                var confirm=AppDialog.Message(this,"解除快捷登录绑定",
                    "只移除此位置的账号校验值。官网可能仍保持登录，需要退出网页账号请在官网操作。","解除绑定",cancel:"取消");
                confirm.ShowDialog();
                if (confirm.Choice==DialogChoice.Primary && CanChangeLogin && slot.Id==state.WebLogins.CurrentId)
                    SaveLoginSlot(slot with {IdentityCheck=null});
            });
            forget.IsEnabled=picker.IsEnabled;row.Children.Add(forget);
        }
        panel.Children.Add(row);
        var note=Text(snapshot.Authenticated ?
            "请先断开游戏连接再切换位置。论坛签到使用当前登录位置。" :
            slot.IdentityCheck!=null ? "此位置已绑定。快捷登录会核对官网账号，匹配后请在官方页面点击授权。":"每个位置单独保留网页状态。成功登录后可记住当前账号。",12,false,"MutedBrush");
        note.Margin=new(0,6,0,0);panel.Children.Add(note);
        return panel;
    }
}
