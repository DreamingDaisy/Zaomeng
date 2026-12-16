using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private Guid comparisonProfileId;
    private GameInventoryReadback? inventoryBaseline;
    private InventoryComparisonRecord? unsavedComparison;

    private FrameworkElement BuildInventoryComparison()
    {
        var context = AccountState.ResourceContext;
        var profile = state.ActiveProfileId;
        var journal = new InventoryComparisonJournal(store.DirectoryPath, profile);
        if (comparisonProfileId != profile || inventoryBaseline is { } existing && !InventoryComparison.CanRetainBaseline(existing, context?.Save))
        {
            comparisonProfileId = profile;
            inventoryBaseline = null;
            unsavedComparison = null;
        }

        var panel = new StackPanel();
        var bar = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var title = Text("背包前后对账", 16, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        Add(bar, title, 0);
        var actions = new WrapPanel();
        var prepare = Button("保存对比基准", () => { });
        var compare = Button("对比背包", () => { });
        compare.Style = Resource<Style>("AccentTintButton");
        compare.Margin = new(0);
        prepare.IsEnabled = CanReadInventory;
        compare.IsEnabled = CanReadInventory && context?.Save == inventoryBaseline?.Save && inventoryBaseline is not null;
        actions.Children.Add(prepare);
        actions.Children.Add(compare);
        Add(bar, actions, 1);
        panel.Children.Add(bar);
        var hint = Text("先保存当前背包为基准，后续点击「对比背包」即可统计期间所有物品净增减；保持造梦行囊开启，重进同一存档仍可继续对账。", 12, false, "MutedBrush");
        hint.LineHeight = 20;
        hint.Margin = new(0, 7, 0, 4);
        panel.Children.Add(hint);
        if (inventoryBaseline is { } baseline)
            panel.Children.Add(MonoText($"对比基准读取于 {baseline.ObservedAt.ToLocalTime():HH:mm:ss}", 12, true, "AccentBrush"));
        var status = Text(context is null ? "进入存档后可读取背包。" : "", 12, false, "MutedBrush");
        panel.Children.Add(status);
        if (unsavedComparison is { } pending)
        {
            status.Text = "保存失败，可以再试一次。";
            panel.Children.Add(ComparisonChanges(pending));
        }
        try
        {
            var records = journal.Read();
            if (records.Count > 0)
            {
                var history = new StackPanel();
                var picker = new ComboBox { ItemsSource = records.Select(record =>
                    $"{record.BeforeAt.ToLocalTime():yyyy-MM-dd HH:mm:ss} → {record.AfterAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}").ToArray() };
                picker.FontFamily = Resource<System.Windows.Media.FontFamily>("MonoFont");
                picker.FontSize = 12;
                picker.Margin = new(0, 7, 0, 6);
                var changes = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
                picker.SelectionChanged += (_, _) =>
                {
                    if (picker.SelectedIndex >= 0) changes.Content = ComparisonChanges(records[picker.SelectedIndex]);
                };
                history.Children.Add(picker);
                history.Children.Add(changes);
                picker.SelectedIndex = 0;
                panel.Children.Add(Divider(12, 6));
                panel.Children.Add(new Expander { Header = "查看已保存的背包对账", Content = history, IsExpanded = true });
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            status.Text = "无法加载背包对比历史。";
        }
        prepare.Click += async (_, _) => await ReadComparisonAsync(baseline: true);
        compare.Click += async (_, _) => await ReadComparisonAsync(baseline: false);
        var card = Card(panel);
        card.Margin = new Thickness(0, 0, 0, 12);
        return card;

        async Task ReadComparisonAsync(bool baseline)
        {
            if (!CanReadInventory || AccountState.ResourceContext != context || state.ActiveProfileId != profile) return;
            var previous = CurrentInventoryView;
            prepare.IsEnabled = compare.IsEnabled = false;
            status.Text = "正在读取背包…";
            await ReadInventoryAsync();
            if (accountUiClosed || AccountState.ResourceContext != context || state.ActiveProfileId != profile) return;
            if (CurrentInventoryView is not { } latest || ReferenceEquals(latest, previous) || !InventoryComparison.IsComplete(latest) ||
                !baseline && (inventoryBaseline is not { } first || latest.Save != first.Save || latest.ObservedAt <= first.ObservedAt))
            {
                status.Text = "背包读取不完整，请刷新后再试。";
                prepare.IsEnabled = CanReadInventory;
                compare.IsEnabled = CanReadInventory && inventoryBaseline is not null;
                return;
            }
            if (baseline)
            {
                inventoryBaseline = latest;
            }
            else if (inventoryBaseline is { } before)
            {
                var record = new InventoryComparisonRecord(before.ObservedAt, latest.ObservedAt, InventoryComparison.Compare(before, latest));
                try { journal.Write(record); unsavedComparison = null; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                { unsavedComparison = record; }
            }
            if (page == "history") RenderPage();
        }
    }

    private FrameworkElement ComparisonChanges(InventoryComparisonRecord record) => record.Changes.Count == 0
        ? Text("两次读取之间没有数量变化。", 12)
        : new ListBox { MaxHeight = 180, ItemTemplate = Resource<DataTemplate>("ComparisonRow"), ItemsSource = record.Changes.Select(row =>
            $"{row.Bag} · {row.Name}（{row.ItemId}） · {row.Delta:+#,0;-#,0;0}").ToArray() };
}

// Split only the last field because saved item names can contain the same delimiter.
public sealed class ComparisonFieldsConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        if (value is not string row) return DependencyProperty.UnsetValue;
        const string separator = " · ";
        int end = row.LastIndexOf(separator, StringComparison.Ordinal);
        if (end < 0) return DependencyProperty.UnsetValue;
        var amount = row[(end + separator.Length)..];
        return new { Label = row[..end], Amount = amount, Sign = amount.FirstOrDefault().ToString() };
    }

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}
