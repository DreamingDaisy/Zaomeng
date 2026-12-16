using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private UIElement BuildLegacyMigrationPane(Action<RoutinePlan>? save)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(Text("粘贴同一个存档的日常设置，每行一项，填写等号两边的名称和值。", 12, false, "MutedBrush"));
        var example = MonoText("例如 .自动周末双倍.是否开启=1");
        example.Margin = new(0, 6, 0, 14);
        panel.Children.Add(example);
        var input = MonoInput();
        input.AcceptsReturn = true;
        input.MaxLength = LegacyDailyMigration.MaxInputLength;
        input.Height = 124;
        input.VerticalContentAlignment = VerticalAlignment.Top;
        input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        AutomationProperties.SetName(input, "旧版 日常键值");
        panel.Children.Add(Field("旧版日常设置", input));
        var actions = new WrapPanel { Margin = new Thickness(0, 2, 0, 8) };
        var report = MonoText("", 12, true, "TextBrush");
        var entries = new ListBox { ItemTemplate = Resource<DataTemplate>("AuditRow"), MaxHeight = 240, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(entries, "旧配置迁移结果");
        RoutinePlan? candidate = null;
        var apply = Button("另存本地方案", () =>
        {
            if (save is not null && candidate is not null) save(candidate);
        });
        apply.IsEnabled = false;
        var preview = Button("预览迁移", () =>
        {
            var outcome = LegacyDailyMigration.Preview(catalog, input.Text);
            candidate = outcome.Plan;
            apply.IsEnabled = save is not null && candidate is not null;
            var rows = outcome.Rows;
            report.Text = $"可迁移 {rows.Count(row => row.Status == LegacySettingStatus.Ready)} 项 · 冲突 {rows.Count(row => row.Status == LegacySettingStatus.Conflict)} 行 · " +
                $"无效 {rows.Count(row => row.Status == LegacySettingStatus.Invalid)} 行 · 未识别 {rows.Count(row => row.Status == LegacySettingStatus.Unrecognized)} 行 · " +
                $"未提供 {outcome.MissingFields} 项";
            if (outcome.ValidationIssues.Count > 0) report.Text += "\n" + outcome.ValidationIssues[0].Message;
            entries.ItemsSource = rows.Select(RowText).ToArray();
            entries.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }, true);
        preview.Style = Resource<Style>("AccentTintButton");
        preview.Margin = new Thickness(0, 0, 8, 0);
        actions.Children.Add(preview);
        if (save is not null) actions.Children.Add(apply);
        panel.Children.Add(actions);
        panel.Children.Add(report);
        panel.Children.Add(entries);
        input.TextChanged += (_, _) =>
        {
            candidate = null;
            apply.IsEnabled = false;
            report.Text = "";
            entries.ItemsSource = null;
            entries.Visibility = Visibility.Collapsed;
        };
        return panel;

        static string RowText(LegacySettingResult row)
        {
            string status = row.Status switch
            {
                LegacySettingStatus.Ready => "可迁移",
                LegacySettingStatus.Duplicate => "重复值已合并",
                LegacySettingStatus.Conflict => "键值冲突",
                LegacySettingStatus.Invalid => "值无效",
                _ => "跳过"
            };
            return $"第 {row.Line} 行 · {status} · {row.Label}" + (row.Value is null ? "" : $" · {row.Value}");
        }
    }

    private void SaveLegacyLocalPlan(RoutinePlan plan)
    {
        if (!readOnlyUseBuild || !EditsValid()) return;
        var profile = state.ActiveProfile;
        if (profile.Plans.Count >= 100) { Notice("当前档案已达到 100 个方案上限。"); return; }
        if (dirty && !TrySave()) return;
        string name = "旧版 迁移方案";
        int suffix = 2;
        while (profile.Plans.Any(existing => existing.Name == name)) name = "旧版 迁移方案 " + suffix++;
        plan.Name = name;
        Guid previous = profile.ActivePlanId;
        profile.Plans.Add(plan);
        profile.ActivePlanId = plan.PlanId;
        if (!TrySave())
        {
            profile.Plans.Remove(plan);
            profile.ActivePlanId = previous;
            return;
        }
        selectedTask = null;
        dailyQuery = "";
        onlyEnabled = false;
        planFacet = "全部";
        Go("daily");
    }
}
