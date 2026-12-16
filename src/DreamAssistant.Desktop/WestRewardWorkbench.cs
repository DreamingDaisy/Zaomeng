using System.IO;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private AppDialog WestDialog(WestReward? offer, string saveLabel, string? blocked)
    {
        var dialog = new AppDialog(this, "城西购买次数", 525);
        var body = dialog.Body.Children;
        body.Add(Text("守卫须弥山 · 城西", 18, true));
        body.Add(AppDialog.Label(saveLabel));
        body.Add(AppDialog.Label("每周基础奖励 1 次。购买只增加 1 次奖励机会，副本仍需另行挑战。"));
        static string Show(long? n) => n?.ToString("N0") ?? "未读取";
        body.Add(Divider(12,12));
        body.Add(MonoText($"本周剩余  {Show(offer?.Remaining)}    道具背包空格  {Show(offer?.Empty)}"));
        body.Add(MonoText($"当前点券  {Show(offer?.Points)}    配置价格  {WestReward.Cost} 点券",14,true));
        var reason = blocked ?? offer?.Blocker();
        if (reason==null && offer!=null)
        {
            body.Add(AppDialog.Label($"预计购买后剩余 {offer.Points-WestReward.Cost:N0} 点券。价格来自本地活动配置，未取得实时报价，请先在游戏内核对。已扣款无法撤销。"));
        }
        else body.Add(AppDialog.Label(reason ?? "未取得次数记录，请刷新后再试。"));
        dialog.AddAction("取消", DialogChoice.Cancel, isDefault:true);
        var buy=dialog.AddAction($"支付 {WestReward.Cost} 点券购买 1 次",DialogChoice.Primary,primary:true);
        buy.IsEnabled=reason==null && offer!=null && captureDirectory==null && !readOnlyUseBuild;
        return dialog;
    }

    private async Task ShowWestRewardAsync()
    {
        var context = AccountState.ResourceContext;
        var account = AccountState.Account;
        var save = AccountState.SelectedSave;
        if (context==null || account==null || save==null || captureDirectory!=null || readOnlyUseBuild)
        {
            WestDialog(null,"当前未连接存档","请登录并进入目标存档。需要主角色 80 级、通过不周山并预留 3 个背包空格。").ShowDialog();
            return;
        }
        if (!CanReadInventory || materialTrialNeedsReconnect)
        { Notice("请等待当前操作完成并同步存档资源。"); return; }
        var previous=inventoryReadback;
        await ReadInventoryAsync();
        if (accountUiClosed || AccountState.ResourceContext!=context || page!="farming") return;
        var snapshot=CurrentInventoryView;
        if (snapshot==null || ReferenceEquals(previous,snapshot) || snapshot.Save!=context.Save)
        { Notice("读取城西次数失败，未购买。"); return; }
        var offer=snapshot.WestReward;
        var dialog=WestDialog(offer,$"存档 {save.Slot} · {IdentityLabel(save.CharacterName)}",
            snapshot.SaleProtected ? "存档受保护，请在游戏内处理。" : null);
        dialog.ShowDialog();
        if (dialog.Choice!=DialogChoice.Primary || offer==null || offer.Blocker()!=null || snapshot.SaleProtected ||
            !CanActInventory || !ReferenceEquals(snapshot,CurrentInventoryView) || AccountState.ResourceContext!=context) return;
        readingResources=inventoryOperationPending=true;
        inventoryMessage=inventoryError=null;
        string message="结果未确认，请核对点券余额和剩余次数，切勿重复购买。";
        bool confirmed=false;
        try
        {
            RefreshMaterialIndicators();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var result=await accountAdapter.PurchaseWestRewardAsync(account,context.Save,offer,timeout.Token);
            if (accountUiClosed || AccountState.ResourceContext!=context) return;
            inventoryReadback=result.Inventory;
            confirmed=result.Status=="completed" && result.Inventory?.Save==context.Save &&
                offer.ConfirmedBy(result.Inventory.WestReward);
            if (result.Inventory is { WestReward.Points: long points } latest && latest.Save==context.Save)
            {
                var resources=AccountState.Resources?.Observations.ToDictionary(p=>p.Key,p=>p.Value) ?? [];
                resources["points"]=new(points,latest.ObservedAt);
                accountSession.TryUpdateResources(context,resources);
            }
            message=confirmed ? $"奖励次数已增至 1 次，扣款 {WestReward.Cost} 点券，剩余 {result.Inventory!.WestReward!.Points:N0} 点券。" :
                result.Status switch {
                    "stale" => "购买条件已变化或确认已超时，未提交。请重新读取。",
                    "not-sent" => "未提交，请重新进入存档。",
                    "rejected" => "游戏拒绝购买，请在游戏内查看次数及购买条件。",
                    _ => message
                };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
            OperationCanceledException or TimeoutException or GameAccountSessionExpiredException)
        {
            if (AccountState.ResourceContext==context) inventoryReadback=null;
        }
        finally
        {
            inventoryOperationPending=readingResources=false;
            if (!accountUiClosed && AccountState.ResourceContext==context)
            {
                inventoryRefreshNeeded=!confirmed;
                LogLocal("城西 · "+message,!confirmed);
                RefreshAccountIndicators();
                if (IsInventoryReadbackPage) RenderPage();
                Notice(message);
            }
        }
    }
}
