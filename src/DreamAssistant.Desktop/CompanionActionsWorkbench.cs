using System.IO;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private bool CanChangeCompanion(GameCompanionBag bag,CompanionBagRow row,bool pet,int role,string? key)
    {
        var view=CurrentInventoryView;
        return captureDirectory==null && CanActInventory && view!=null && (role!=0 || !view.SaleProtected) &&
            ReferenceEquals(pet?view.Pets:view.Mounts,bag) && row.Slot>0 && row.Slot<=bag.Rows.Count &&
            ReferenceEquals(bag.Rows[row.Slot-1],row.Companion) && key!=null && row.Companion.ComparisonTag is {} tag &&
            bag.Actions?.GetValueOrDefault(tag)?.Key(role)==key;
    }

    private void FillCompanionMenu(ContextMenu menu,GameCompanionBag bag,CompanionBagRow row,bool pet)
    {
        menu.Items.Clear();
        var options=bag.Actions?.GetValueOrDefault(row.Companion.ComparisonTag??"");
        menu.Items.Add(new MenuItem {Header=$"序号 {row.Slot} · {row.Companion.Name}",IsEnabled=false});
        foreach(int role in new[]{1,2,0})
        {
            var key=options?.Key(role);
            string label=role==0?"放生…":$"为 {role}P 出战…";
            var item=new MenuItem {Header=label,IsEnabled=CanChangeCompanion(bag,row,pet,role,key)};
            if(key!=null)item.Click+=async (_,_)=>await ChangeCompanionAsync(bag,row,pet,role,key);
            menu.Items.Add(item);
        }
        if(options?.Player is 1 or 2 || options?.Release==null)
            menu.Items.Add(new MenuItem {IsEnabled=false,Header=options?.Player is 1 or 2
                ? $"已为 {options.Player}P 出战，请先在游戏中休息"
                : "请核对锁定、穿戴、存档保护和个体标识"});
    }

    private AppDialog CompanionConfirmation(CompanionBagRow row,bool pet,int role,string saveId)
    {
        var unit=row.Companion;
        string kind=pet?"宠物":"坐骑";
        string verb=role==0?"放生":$"为 {role}P 出战";
        var dialog=new AppDialog(this,verb+" · "+kind);
        dialog.Body.Children.Add(AppDialog.Label($"{SaveCaption(saveId)} · 序号 {row.Slot} · {unit.Name}（{unit.SpeciesName}）"));
        static string N(uint? n)=>n?.ToString()??"未读取";
        dialog.Body.Children.Add(AppDialog.Label($"等级 {N(unit.Level)} · 生命资质 {N(unit.HealthAptitude)} · 攻击资质 {N(unit.AttackAptitude)} · 防御资质 {N(unit.DefenseAptitude)}"));
        if(pet)dialog.Body.Children.Add(AppDialog.Label($"潜力 {N(unit.Potential)} · 根骨 {N(unit.Bone)} · 灵力 {N(unit.Spirit)} · {row.Quality}"));
        dialog.AddAction("取消",DialogChoice.Cancel,isDefault:true);
        var confirm=dialog.AddAction("确认"+verb,DialogChoice.Primary);
        if(role==0)
        {
            string phrase=$"放生{row.Slot}";
            dialog.Body.Children.Add(AppDialog.Label($"放生不可撤销。请对照游戏中的个体信息，确认后输入「{phrase}」。"));
            var input=new TextBox {MaxLength=phrase.Length};
            confirm.IsEnabled=false;
            input.TextChanged+=(_,_)=>confirm.IsEnabled=input.Text==phrase;
            dialog.Body.Children.Add(input);
        }
        else dialog.Body.Children.Add(AppDialog.Label($"将更换 {role}P 当前出战的{kind}，请确认角色和个体。"));
        return dialog;
    }

    private async Task ChangeCompanionAsync(GameCompanionBag bag,CompanionBagRow row,bool pet,int role,string key)
    {
        if(!CanChangeCompanion(bag,row,pet,role,key) || AccountState.ResourceContext is not {} context ||
            AccountState.Account is not {} account)return;
        var dialog=CompanionConfirmation(row,pet,role,context.Save.SaveId);
        dialog.ShowDialog();
        if(dialog.Choice!=DialogChoice.Primary || AccountState.ResourceContext!=context ||
            !CanChangeCompanion(bag,row,pet,role,key))return;
        readingResources=inventoryOperationPending=true;
        inventoryError=inventoryMessage=null;
        RefreshMaterialIndicators();
        if(IsInventoryReadbackPage)RenderPage();
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var result=await accountAdapter.ApplyInventoryActionAsync(account,context.Save,key,timeout.Token);
            if(accountUiClosed || AccountState.ResourceContext!=context)return;
            inventoryReadback=result.Inventory;
            var after=pet?result.Inventory?.Pets:result.Inventory?.Mounts;
            var tag=row.Companion.ComparisonTag!;
            bool confirmed=result.Status=="completed" && result.Inventory?.Save==context.Save && after!=null &&
                after.ComparisonScope==bag.ComparisonScope && (role==0
                    ? after.Used==bag.Used-1 && after.Rows.All(r=>r.ComparisonTag!=tag)
                    : after.Actions?.GetValueOrDefault(tag)?.Player==role);
            inventoryRefreshNeeded=!confirmed;
            if(confirmed)inventoryMessage=role==0?$"{row.Companion.Name} 已放生，背包已更新。":$"{row.Companion.Name} 已为 {role}P 出战。";
            else inventoryError=result.Status switch {
                "stale"=>"存档或个体信息已变化，未提交。请刷新背包。",
                "not-sent"=>"未提交，请重新读取背包。",
                "rejected"=>"游戏拒绝操作，请刷新后查看个体状态。",
                _=>"结果未确认，请先刷新背包核对，勿重复提交。"};
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or InvalidOperationException or
            GameAccountSessionExpiredException or OperationCanceledException or TimeoutException)
        {
            if(!accountUiClosed && AccountState.ResourceContext==context)
            {inventoryReadback=null;inventoryRefreshNeeded=true;inventoryError="结果未确认，请刷新背包核对。";}
        }
        finally
        {
            readingResources=inventoryOperationPending=false;
            if(!accountUiClosed){RefreshAccountIndicators();WriteConnectionDiagnostic();if(IsInventoryReadbackPage)RenderPage();}
        }
    }
}
