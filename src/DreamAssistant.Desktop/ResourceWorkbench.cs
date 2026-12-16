using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private GameResourceReadback? resourceReadback;
    private GameResourceContext? shownResourceContext;
    private TextBlock? monitorBalances;
    private bool readingResources;

    private void InvalidateResourceReadback()
    {
        if (AccountState.ResourceContext != shownResourceContext)
        { resourceReadback = null; shownResourceContext = null; }
    }
    private string ResourceValue(string key)
    {
        var resources = AccountState.Resources;
        if (resources is null || !resources.Observations.TryGetValue(key, out var value)) return "未读取";
        return value.Available.ToString("N0", CultureInfo.CurrentCulture) +
            (DateTimeOffset.UtcNow - value.ObservedAt > TimeSpan.FromMinutes(2) ? "（已过期）" : "");
    }
    private void OpenResources(object sender, RoutedEventArgs e) => ShowResourceDetails();

    private void RefreshResourceIndicators()
    {
        InvalidateResourceReadback();
        string Balance(string key) => AccountState.Resources?.Observations.TryGetValue(key, out var value) == true
            ? value.Available.ToString("N0", CultureInfo.CurrentCulture) : "—";
        SoulValue.Text = Balance("souls");
        StaminaValue.Text = Balance("stamina");
        PointValue.Text = Balance("points");
        ResourcePill.ToolTip = $"灵魂 {ResourceValue("souls")} · 体力 {ResourceValue("stamina")} · 点券 {ResourceValue("points")}\n查看资源详情";
        if (monitorBalances is null) return;
        monitorBalances.Text = "灵魂数    " + ResourceValue("souls") + "\n体力值    " + ResourceValue("stamina") +
            "\n点券余额  " + ResourceValue("points");
    }
    private async Task<GameResourceReadback?> ReadGameResourcesAsync(bool refresh, bool quiet = false)
    {
        if (readingResources || AccountState.ResourceContext is not { } context || AccountState.Account is not { } account) return null;
        readingResources = true;
        if (refresh && !quiet) LogLocal("正在同步当前存档资源，请稍候…");
        if (page == "account" || IsInventoryReadbackPage) RenderPage();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var result = await accountAdapter.ReadResourcesAsync(account, context.Save, refresh, timeout.Token);
            if (accountUiClosed || AccountState.ResourceContext != context) return null;
            resourceReadback = result; shownResourceContext = context;
            accountSession.TryUpdateResources(context, result.Values);
            if (refresh && !materialTrialActive) materialTrialNeedsReconnect = false;
            if (!quiet) LogLocal($"已读取当前存档资源：{result.Values.Count(v=>v.Key is "souls" or "stamina" or "points")} 项余额、{result.Quotas.Count(q => q.UsageRecorded)} 条副本次数记录。");
            return result;
        }
        catch (GameAccountSessionExpiredException)
        {
            if (!accountUiClosed && AccountState.ResourceContext == context)
            {
                await accountSession.LogoutAsync();
                LogLocal("同步未完成：游戏会话已失效，请重新登录。", true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or TimeoutException or OperationCanceledException)
        {
            if (!accountUiClosed && AccountState.ResourceContext == context)
            {
                // Keep the last successful observation with its original time.
                // Account invalidation still clears it if the connection is lost.
                LogLocal("资源同步失败，请查看「登录诊断」。", true);
            }
        }
        finally
        {
            readingResources = false;
            if (!accountUiClosed)
            {
                RefreshResourceIndicators(); WriteConnectionDiagnostic();
                if (page == "account" || IsInventoryReadbackPage) RenderPage();
            }
        }
        return null;
    }
    private void ShowResourceDetails()
    {
        var dialog = new AppDialog(this, "资源状态", 720);
        dialog.Body.Children.Add(Text("灵魂数：" + ResourceValue("souls") + "    点券：" + ResourceValue("points"), 14, true));
        var stamina = Text("体力值：" + ResourceValue("stamina"), 13);
        stamina.Margin = new Thickness(0, 10, 0, 12); dialog.Body.Children.Add(stamina);
        var note = Text(resourceReadback is null ? "进入存档后可查看余额和副本次数。" :
            "读取时间：" + resourceReadback.ObservedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") +
            "\n副本剩余次数根据当前存档记录和挑战上限估算。", 11, false, "MutedBrush");
        note.Margin = new Thickness(0, 0, 0, 15); dialog.Body.Children.Add(note);
        var search = new TextBox { Tag = "搜索副本名称或分类", Margin = new Thickness(0, 0, 0, 12) }; dialog.Body.Children.Add(search);
        UiProps.SetIconData(search, UiProps.Search);
        var references = new CheckBox { Content = "也显示次数未读取的副本", Margin = new Thickness(0, 0, 0, 12) };
        dialog.Body.Children.Add(references);
        var rows = new StackPanel();
        void Populate()
        {
            rows.Children.Clear();
            var visible = (resourceReadback?.Quotas ?? []).Where(q => q.Limit != 999 && (q.UsageRecorded || references.IsChecked == true))
                .Where(q => string.IsNullOrWhiteSpace(search.Text) || (q.Name + q.Family).Contains(search.Text, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(q => q.UsageRecorded).ThenBy(q => q.GameId).ToList();
            foreach (var quota in visible)
            {
                var row = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
                var title = Text(quota.Name + " · " + quota.Family, 12);
                var shared = (resourceReadback?.Quotas ?? []).Where(q => q.PoolId == quota.PoolId && q.GameId != quota.GameId).Select(q => q.Name).Distinct().ToList();
                title.ToolTip = "副本编号：" + quota.GameId + "\n" + (shared.Count == 0 ? "配置中单独计次" : "配置中与以下副本共用次数：" + string.Join("、", shared)); Add(row, title, 0);
                var period = quota.Period == "daily" ? "日" : "周";
                Add(row, Text(quota.UsageRecorded ? $"预计剩余 {quota.Remaining} / {quota.Limit} · 每{period}" :
                    $"每{period}上限 {quota.Limit} 次 · 剩余次数未读取", 12, true), 1);
                var card = Card(row, new Thickness(10)); card.Margin = new Thickness(0, 0, 0, 6); rows.Children.Add(card);
            }
            if (visible.Count == 0) rows.Children.Add(Text("没有符合条件的副本次数记录。", 12, false, "MutedBrush"));
        }
        search.TextChanged += (_, _) => Populate(); references.Checked += (_, _) => Populate(); references.Unchecked += (_, _) => Populate(); Populate();
        var scroll = Scroll(rows); scroll.MaxHeight = 300; dialog.Body.Children.Add(scroll);
        dialog.AddAction("关闭", DialogChoice.Cancel);
        dialog.ShowDialog();
    }
}
