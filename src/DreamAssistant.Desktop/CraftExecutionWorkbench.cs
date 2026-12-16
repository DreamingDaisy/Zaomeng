using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private bool crafting, stopCraft;
    private string craftProgress = "";

    private async Task RunCraftAsync(CraftingRecipe recipe, CraftingSelection selection, GameInventoryReadback? initial)
    {
        if (initial == null || !CanActInventory || !ReferenceEquals(initial, CurrentInventoryView) ||
            AccountState.ResourceContext is not { } context || AccountState.Account is not { } account ||
            initial.Save != context.Save) return;
        if (!int.TryParse(selection.PlannedAttempts, NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
            count is < 1 or > CraftingRecipeCatalog.MaxPlannedAttempts)
        { Notice("计划次数需为 1 至 10000。"); return; }
        var targets = new Dictionary<string, decimal>();
        bool treasure = recipe.Kind == "treasure";
        if (!treasure)
            foreach (var (key, input) in selection.TargetsFor(recipe.ResultItemId))
            {
                if (string.IsNullOrWhiteSpace(input)) continue;
                if (!TryParseTarget(input, out var floor)) { Notice("请检查装备属性下限。"); return; }
                if(floor!=GearLimits.Ignore)targets.Add(key, floor);
            }
        var goal=selection.TreasureFor(recipe.Id);
        decimal? growth = null;
        if (treasure && !string.IsNullOrWhiteSpace(goal.MinimumGrowth))
        {
            if (!TryParseTarget(goal.MinimumGrowth, out var value)) { Notice("请检查成长率下限。"); return; }
            growth = value;
        }
        bool elements = recipe.TreasureRange?.HasAllFiveElements == true;
        if (treasure && selection.PreferredFormula is string preferred &&
            preferred!=recipe.Variants[selection.VariantIndex].Label)
        { Notice("当前法宝没有所选心法。请在「对比合成公式」中明确选择要使用的配方。"); return; }
        var run = new CraftRun(recipe, selection.VariantIndex, count, targets,
            elements ? goal.TargetElements.Order().ToArray() : [], growth, elements && goal.ExactElements,
            !treasure && recipe.ResultItemId is uint gearId && selection.RequireAll.Contains(gearId));
        if (run.Blocker(initial) is string blocker) { Notice(blocker); return; }
        var sets = run.Materials(initial);
        var dialog = new AppDialog(this, treasure ? "确认法宝合成" : "确认装备打造", 610);
        var requirements = string.Join("、", run.Formula.Requirements.Select(r => $"{r.Name} × {r.Quantity}"));
        dialog.Body.Children.Add(AppDialog.Label($"{recipe.Name} · {run.Formula.Label} · 最多 {count} 次\n" +
            $"每次消耗 {requirements}，另需 {run.Formula.SoulCost:N0} 灵魂。\n计划灵魂上限 {run.Formula.SoulCost * (decimal)count:N0}。材料不足时停止。"));
        var goals = targets.Select(p => $"{GameInventoryItem.AttributeNames[p.Key]} ≥ {p.Value}").ToList();
        if (growth != null) goals.Add($"成长率 ≥ {growth}");
        if (run.Elements.Length > 0) goals.Add((run.Exact ? "五行完全匹配 " : "五行包含任一 ") +
            string.Join("、", run.Elements.Select(e => "金木水火土"[(int)e-1])));
        string condition=treasure?(run.Exact?"全部条件达标即停":"任一条件达标即停"):run.RequireAll?"全部词条达标即停":"任一词条达标即停";
        dialog.Body.Children.Add(AppDialog.Label(run.HasTarget ? condition+" · "+string.Join("，", goals) : "未设目标，保留所有产物。"));
        if (treasure)
        {
            dialog.Body.Children.Add(AppDialog.Label($"原版建议至少预留 4 个背包空位，当前装备背包空位 {initial.Equipment!.Remaining} 格。仅选取未锁定且强化等级为 0 的装备。将按以下次序消耗最多 {sets.Count} 组，无法撤销。请先锁定需要保留的装备。"));
            var slots = initial.Equipment!.Rows.Select((item, index) => (item.InstanceToken, index))
                .Where(p => p.InstanceToken != null).ToDictionary(p => p.InstanceToken!, p => p.index + 1);
            var materials = sets.SelectMany((set, index) => set.Select(i =>
                $"第 {index + 1} 组 · 背包第 {slots[i.InstanceToken!]} 项 · {i.Name} · " +
                string.Join("、", i.Attributes.Select(a => $"{GameInventoryItem.AttributeNames.GetValueOrDefault(a.Key, a.Key)} {a.Value}"))));
            var review = Scroll(AppDialog.Label(string.Join("\n", materials), 12));
            review.MaxHeight = 180;
            dialog.Body.Children.Add(review);
        }
        var dispose = new CheckBox { IsChecked = false, Margin = new Thickness(0, 10, 0, 5),
            Content = treasure ? "自动分解本次未达标法宝（不用保护道具，材料可能损失）" : "自动出售本次未达标装备（无法撤销）" };
        if (run.HasTarget) dialog.Body.Children.Add(dispose);
        dialog.AddAction("取消", DialogChoice.Cancel, isDefault: true);
        dialog.AddAction("确认制作", DialogChoice.Primary, primary: true);
        dialog.ShowDialog();
        if (dialog.Choice != DialogChoice.Primary || !CanActInventory || AccountState.ResourceContext != context ||
            !ReferenceEquals(CurrentInventoryView, initial)) return;
        stopCraft = false;
        crafting = readingResources = inventoryOperationPending = true;
        inventoryError = inventoryMessage = null;
        bool Stopped() => stopCraft || accountUiClosed || AccountState.ResourceContext != context;
        async Task<GameInventoryActionResult> Send(string key)
        {
            if (Stopped()) return new("not-sent", null);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var result = await accountAdapter.ApplyInventoryActionAsync(account, context.Save, key, timeout.Token);
            if (accountUiClosed || AccountState.ResourceContext != context) return new("uncertain", null);
            inventoryReadback = result.Inventory;
            if (result.Inventory is { Souls: long balance } current && current.Save == context.Save)
            {
                var resources = AccountState.Resources?.Observations.ToDictionary(p => p.Key, p => p.Value) ?? [];
                resources["souls"] = new(balance, current.ObservedAt);
                accountSession.TryUpdateResources(context, resources);
            }
            return result;
        }
        try
        {
            RefreshMaterialIndicators();
            var outcome = await run.ExecuteAsync(initial, dispose.IsChecked == true, Send, Stopped, message =>
            {
                craftProgress = message;
                AppendOutput(message,false);
                if (IsInventoryReadbackPage) RenderPage();
            });
            if (accountUiClosed || AccountState.ResourceContext != context) return;
            inventoryRefreshNeeded = outcome.NeedsRefresh;
            inventoryMessage = $"{recipe.Name} · 制作 {outcome.Produced}/{count} · {(treasure ? "分解" : "出售")} {outcome.Removed} · {outcome.Reason}";
            LogLocal(inventoryMessage, outcome.NeedsRefresh);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
            or GameAccountSessionExpiredException or OperationCanceledException or TimeoutException)
        {
            if (AccountState.ResourceContext == context)
            {
                inventoryRefreshNeeded = true;
                inventoryError = "本轮结果未确认，已停止制作，请刷新背包。";
                LogLocal(inventoryError, true);
            }
        }
        finally
        {
            crafting = readingResources = inventoryOperationPending = false;
            if (!accountUiClosed) { RefreshAccountIndicators(); if (IsInventoryReadbackPage) RenderPage(); }
        }
    }
}
