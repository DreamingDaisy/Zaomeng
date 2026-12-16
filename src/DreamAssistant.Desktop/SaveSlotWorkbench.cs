using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private bool CanEditSlot(AccountSessionSnapshot view)=>captureDirectory==null && !readOnlyUseBuild &&
        !hideAccountDetails && !accountUiClosed && !readingResources && !materialTrialActive && !view.Busy &&
        view.SavesStatus==AccountSaveListStatus.Loaded && view.Authenticated && view.SelectedSave==null &&
        AccountState.Revision==view.Revision && AccountState.Account==view.Account;

    private AppDialog NewSlotDialog(string account,int slot,List<int> roles)
    {
        var dialog=new AppDialog(this,"创建存档");
        var heading = Text($"{account} · 空槽位 {slot}", 15, true);
        heading.Margin = new(0, 0, 0, 12);
        dialog.Body.Children.Add(heading);
        var first=new ComboBox {ItemsSource=StartingRole.All,SelectedIndex=-1};
        var second=new ComboBox {ItemsSource=StartingRole.All,SelectedIndex=-1,IsEnabled=false};
        AutomationProperties.SetName(first,"1P 角色");
        AutomationProperties.SetName(second,"2P 角色");
        var dual=new CheckBox {Content="双人存档",Margin=new(0,0,0,10)};
        dialog.Body.Children.Add(Field("1P 角色",first));
        dialog.Body.Children.Add(dual);
        dialog.Body.Children.Add(Field("2P 角色",second));
        var note = Text("", 13, true);
        var preview = Callout(note);
        preview.Margin = new(0, 0, 0, 10);
        dialog.Body.Children.Add(preview);
        dialog.Body.Children.Add(HelpText("仅在重新读取仍为空位时创建。原槽位的本地方案与记录会保留，使用前请重新核对。"));
        dialog.AddAction("取消",DialogChoice.Cancel,isDefault:true);
        var submit=dialog.AddAction("确认创建",DialogChoice.Primary,primary:true);
        void Update()
        {
            roles.Clear();
            bool two=second.IsEnabled=dual.IsChecked==true;
            submit.IsEnabled=false;
            if(first.SelectedItem is not StartingRole one){note.Text="请选择 1P 角色。";return;}
            if(two && second.SelectedItem==null){note.Text="请选择 2P 角色。";return;}
            roles.Add(one.Id);
            note.Text=$"1P · {one.Name}";
            if(two && second.SelectedItem is StartingRole other)
            {
                roles.Add(other.Id);
                note.Text+=$"    2P · {other.Name}";
            }
            submit.IsEnabled=true;
        }
        first.SelectionChanged+=(_,_)=>Update();
        second.SelectionChanged+=(_,_)=>Update();
        dual.Checked+=(_,_)=>Update();dual.Unchecked+=(_,_)=>Update();
        Update();
        return dialog;
    }

    private AppDialog DeleteSlotDialog(string account,GameSaveDescriptor save,TextBox confirmation)
    {
        var dialog=new AppDialog(this,"删除游戏存档");
        dialog.Body.Children.Add(Text($"{account} · 槽位 {save.Slot} · 存档 ID {save.Key.SaveId}", 15, true));
        var character = AppDialog.Label(save.CharacterName);
        character.Margin = new(0, 4, 0, 10);
        dialog.Body.Children.Add(character);
        var warning = Text("此操作将删除整个游戏存档，无法撤销。双人存档的两位角色都会被删除。", 12, true, "ErrorBrush");
        warning.LineHeight = 19;
        dialog.Body.Children.Add(Callout(warning, "ErrorTintBrush", "ErrorTintBrush"));
        var hint = HelpText("请核对账号与槽位，输入「确认删除」。本地档案和执行记录保留。");
        hint.Margin = new(0, 10, 0, 8);
        dialog.Body.Children.Add(hint);
        AutomationProperties.SetName(confirmation,"删除确认文字");
        dialog.Body.Children.Add(confirmation);
        dialog.AddAction("取消",DialogChoice.Cancel,isDefault:true);
        var submit=dialog.AddAction("删除整个存档",DialogChoice.Primary);
        submit.IsEnabled=false;
        confirmation.TextChanged+=(_,_)=>submit.IsEnabled=confirmation.Text=="确认删除";
        return dialog;
    }

    private async Task EditSlotAsync(AccountSessionSnapshot snapshot,int slot,GameSaveDescriptor? existing,string? ticket)
    {
        if(!CanEditSlot(snapshot) || snapshot.Account is not {} account || ticket==null ||
            accountAdapter.SlotTicket(account,slot,existing==null)!=ticket ||
            existing!=snapshot.Saves.SingleOrDefault(s=>s.Slot==slot))return;
        var roles=new List<int>();
        var confirmation=new TextBox();
        bool create=existing==null;
        var dialog=existing==null?NewSlotDialog(account.DisplayName,slot,roles):DeleteSlotDialog(account.DisplayName,existing,confirmation);
        dialog.ShowDialog();
        if(dialog.Choice!=DialogChoice.Primary || !CanEditSlot(snapshot) || create!=(roles.Count>0) ||
            !create && confirmation.Text!="确认删除")return;
        readingResources=true;
        string action=create?"创建":"删除";
        string message="未确认结果，请更新账号信息核对，不要重复提交。";
        try
        {
            if(page=="account")RenderPage();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
            string result=await accountAdapter.ChangeSlotAsync(account,slot,ticket,roles.ToArray(),create?"确认创建":confirmation.Text,timeout.Token);
            if(accountUiClosed || AccountState.Account!=account)return;
            await accountSession.LoadSavesAsync(timeout.Token);
            message=result switch {
                "completed"=>$"已重新读取槽位 {slot}，{action}成功。",
                "stale"=>"槽位、身份或保护状态已变化，未提交，请核对最新列表。",
                "rejected"=>"游戏未接受操作，请在游戏内核对存档条件。",
                _=>message};
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or GameAccountSessionExpiredException or
            InvalidOperationException or OperationCanceledException or TimeoutException)
        {
            if(!accountUiClosed && AccountState.Account==account)await accountSession.LogoutAsync();
        }
        finally
        {
            readingResources=false;
            if(!accountUiClosed){RefreshAccountIndicators();if(page=="account")RenderPage();}
        }
        if(!accountUiClosed){LogLocal(message);Notice(message);}
    }
}
