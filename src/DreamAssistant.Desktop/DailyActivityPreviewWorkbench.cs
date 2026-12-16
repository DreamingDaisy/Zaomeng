using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private static readonly string[] SurvivalStatLabels = ["生命", "力量", "智慧", "魅力", "幸运", "机敏"];
    private string alchemyPreviewInput = "1 . . 2\n. 1 X .\n2 . . .\n. . 3 .";
    private string survivalPreviewIds = "";
    private int survivalPreviewStarterIndex;
    private string[]? survivalPreviewValues;
    private SurvivalRoute? survivalPreviewRoute;
    private int survivalPreviewQuestionCount;

    private UIElement BuildAlchemyPreviewPane()
    {
        var panel = Columns(new GridLength(2, GridUnitType.Star), new GridLength(14), new GridLength(3, GridUnitType.Star));
        var editor = new StackPanel();
        editor.Children.Add(Text("九转炼丹", 16, true));
        var games = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        games.Children.Add(Button("计时练习", () => OpenAlchemy("local"), true));
        if (!readOnlyUseBuild)
        {
            var entryStatus=Text("",12,false,"MutedBrush");
            var check=Button("核对对局",()=>{});
            check.IsEnabled=CanReadInventory && !materialTrialNeedsReconnect && captureDirectory==null;
            check.Click+=async (_,_)=>{
                if (captureDirectory!=null || !CanReadInventory || materialTrialNeedsReconnect) return;
                var context=AccountState.ResourceContext;
                var previous=CurrentInventoryView;
                check.IsEnabled=false;
                entryStatus.Text="正在核对当前存档…";
                await ReadInventoryAsync();
                check.IsEnabled=CanReadInventory && !materialTrialNeedsReconnect;
                var latest=CurrentInventoryView;
                entryStatus.Text=latest==null || ReferenceEquals(latest,previous) || context!=AccountState.ResourceContext
                    ? "本次读取未确认，请检查当前存档。" : AlchemyTurn.EntryHint(latest.AlchemyEntry);
            };
            games.Children.Add(check);
            editor.Children.Add(entryStatus);
            foreach (var (name, mode) in new[] { ("在线练习","practice"), ("免费正式局","free"), ("继续正式局","resume") })
            {
                var launch = Button(name, () => { entryStatus.Text=""; OpenAlchemy(mode); });
                launch.IsEnabled = CanReadInventory && !materialTrialNeedsReconnect && captureDirectory == null;
                launch.ToolTip = launch.IsEnabled ? "需活动开放，不购买额外次数。" : "请先进入存档并同步资源。";
                ToolTipService.SetShowOnDisabled(launch, true);
                games.Children.Add(launch);
            }
        }
        editor.Children.Add(games);
        editor.Children.Add(Text("缓存活动已于 2026-11-11 截止，在线开放情况以游戏为准。", 12, false, "MutedBrush"));
        var hint = Text("按行输入棋盘格局，实时统计空格、丹渣与各品阶分布", 12, false, "MutedBrush");
        hint.Margin = new(0, 7, 0, 16);
        editor.Children.Add(hint);
        var input = MonoInput(alchemyPreviewInput);
        input.AcceptsReturn = true;
        input.FontSize = 16;
        input.Height = 135;
        input.MaxLength = 800;
        input.VerticalContentAlignment = VerticalAlignment.Top;
        input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        input.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        AutomationProperties.SetName(input, "炼丹棋盘输入");
        editor.Children.Add(Field("数字代表品阶，. 代表空格，X 代表丹渣", input));
        var score = MonoInput("");
        score.MaxLength = 10;
        AutomationProperties.SetName(score, "丹气值");
        editor.Children.Add(Field("正式局丹气值（手动核算）", score));
        var reward = Text("本地练习不发放奖励。", 12, false, "MutedBrush");
        editor.Children.Add(reward);
        score.TextChanged += (_, _) => reward.Text = uint.TryParse(score.Text.Trim(), NumberStyles.None,
            CultureInfo.InvariantCulture, out uint value) ? $"按活动规则预计 {AlchemyBoardPreview.RewardEstimate(value)} 个老君简令" :
            score.Text.Length == 0 ? "本地练习不发放奖励。" : "请输入非负整数。";
        Add(panel, Elevated(editor), 0);
        var previewPanel = new StackPanel();
        var summary = MonoText("", 14, true, "TextBrush");
        previewPanel.Children.Add(summary);
        var tiers = new WrapPanel { Margin = new(0, 9, 0, 0) };
        previewPanel.Children.Add(tiers);
        previewPanel.Children.Add(Divider(7, 14));
        var board = new UniformGrid();
        var selectedCells = new List<int>();
        var operation = MonoText("");
        var next = new ComboBox { ItemsSource = Enumerable.Range(1, 9).Select(i => $"放置 {i} 阶").ToArray(), SelectedIndex = 0, Width = 120 };
        var actions = new WrapPanel();
        actions.Children.Add(next);
        actions.Children.Add(Button("撤销", () => { if (input.CanUndo) input.Undo(); else Refresh(); }));
        actions.Children.Add(Button("取消选择", Refresh));
        previewPanel.Children.Add(actions);
        previewPanel.Children.Add(Text("手动沙盘 · 点空格放药，点丹渣模拟净丹露。选三颗同阶丹药，在最后一格合成。计时练习另开棋盘。", 12, false, "MutedBrush"));
        previewPanel.Children.Add(operation);
        previewPanel.Children.Add(new Viewbox { Child = board, StretchDirection = StretchDirection.DownOnly });
        Add(panel, Card(previewPanel), 2);
        input.TextChanged += (_, _) => Refresh();
        Refresh();
        return panel;

        void Refresh()
        {
            alchemyPreviewInput = input.Text;
            board.Children.Clear();
            tiers.Children.Clear();
            selectedCells.Clear();
            operation.Text = "";
            try
            {
                var preview = AlchemyBoardPreview.Parse(input.Text);
                board.Columns = preview.Rows[0].Length;
                summary.Text = $"{preview.Rows.Length} 行 × {board.Columns} 列 · 空格 {preview.Empty} · 丹渣 {preview.Residue}";
                summary.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
                if (preview.Tiers.Count == 0) tiers.Children.Add(Text("当前棋盘暂无丹药", 12, false, "MutedBrush"));
                foreach (var tier in preview.Tiers)
                {
                    var badge = NeutralPill(MonoText($"{tier.Key} 阶 × {tier.Value}"));
                    badge.Margin = new(0, 0, 6, 6);
                    tiers.Children.Add(badge);
                }
                operation.Text = preview.Empty == 0 ? "棋盘已满" : "请选择格子";
                foreach (var cell in preview.Rows.SelectMany(row => row))
                {
                    int index = board.Children.Count;
                    var tile = AlchemyTile(cell);
                    var button = new Button { Content = tile, Padding = new(0), BorderThickness = new(0),
                        Background = Brushes.Transparent, MinWidth = 0, MinHeight = 0, Height = 48, Width = 48 };
                    AutomationProperties.SetName(button, $"炼丹格 {index + 1}");
                    button.Click += (_, _) =>
                    {
                        if (cell <= 0)
                        {
                            input.Text = preview.Practice([index], next.SelectedIndex + 1);
                            return;
                        }
                        if (selectedCells.Remove(index)) tile.BorderThickness = new(1);
                        else
                        {
                            if (selectedCells.Count > 0 && preview.Rows[selectedCells[0] / board.Columns][selectedCells[0] % board.Columns] != cell)
                            { operation.Text = "请选择相同品阶，或取消选择。"; return; }
                            if (cell >= 99) { operation.Text = "已达练习品阶上限。"; return; }
                            selectedCells.Add(index);
                            tile.BorderThickness = new(4);
                        }
                        operation.Text = $"已选 {selectedCells.Count}/3 颗";
                        if (selectedCells.Count == 3) input.Text = preview.Practice(selectedCells.ToArray());
                    };
                    board.Children.Add(button);
                }
            }
            catch (FormatException error)
            {
                summary.Text = error.Message;
                summary.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
            }
        }
    }

    private Border AlchemyTile(int tier)
    {
        var (fill, line, ink) = tier switch
        {
            -1 => ("ErrorTintBrush", "ErrorBrush", "ErrorBrush"),
            0 => ("CanvasBrush", "LineBrush", "DimBrush"),
            <= 2 => ("ElevatedBrush", "StrongLineBrush", "TextBrush"),
            <= 4 => ("SuccessTintBrush", "SuccessBrush", "SuccessBrush"),
            <= 6 => ("PurpleTierFill", "PurpleTierLine", "PurpleTierText"),
            _ => ("TintBrush", "TintBorderBrush", "AccentBrush")
        };
        var glyph = MonoText(tier switch { -1 => "渣", 0 => "·", _ => tier.ToString(CultureInfo.InvariantCulture) }, 16, true, ink);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var tile = new Border
        {
            Width = 40, Height = 40, Margin = new(3), CornerRadius = new(7), BorderThickness = new(1), Child = glyph
        };
        tile.SetResourceReference(Border.BackgroundProperty, fill);
        tile.SetResourceReference(Border.BorderBrushProperty, line);
        return tile;
    }

    // TextBlock.Text must contain the full route even before WPF measures the styled runs.
    private TextBlock RouteLine(string prefix, string value, string suffix, string ink, bool heading = false)
    {
        var line = MonoText(prefix + value + suffix, heading ? 14 : 13, heading, "TextBrush");
        line.Inlines.Clear();
        line.Inlines.Add(prefix);
        var number = new Run(value) { FontSize = heading ? 16 : 13, FontWeight = FontWeights.Bold };
        number.SetResourceReference(TextElement.ForegroundProperty, ink);
        line.Inlines.Add(number);
        if (suffix.Length > 0) line.Inlines.Add(suffix);
        return line;
    }

    private UIElement BuildSurvivalPreviewPane()
    {
        var panel = new StackPanel();
        var form = new StackPanel();
        var heading = Text("生存大冒险", 16, true);
        heading.Margin = new(0, 0, 0, 12);
        form.Children.Add(heading);
        panel.Children.Add(Elevated(form));
        var questions = MonoInput(survivalPreviewIds);
        questions.MaxLength = 100;
        AutomationProperties.SetName(questions, "推衍题目编号");
        questions.TextChanged += (_, _) => survivalPreviewIds = questions.Text;
        var questionList = new ComboBox { Tag = "按顺序选择要加入的题目…", ItemsSource = SurvivalPreview.QuestionReferences,
            DisplayMemberPath = nameof(SurvivalQuestionReference.Display), MaxDropDownHeight = 300 };
        AutomationProperties.SetName(questionList, "题目索引");
        var picker = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Add(picker, questionList, 0);
        var append = Button("加入题目", () =>
        {
            if (questionList.SelectedItem is not SurvivalQuestionReference reference) return;
            if (ReadQuestionIds().Length >= 10) return;
            string id = reference.Id.ToString(CultureInfo.InvariantCulture);
            questions.Text = string.IsNullOrWhiteSpace(questions.Text) ? id : questions.Text.TrimEnd() + ", " + id;
            questionList.SelectedIndex = -1;
        });
        append.Margin = new Thickness(8, 0, 0, 0);
        append.IsEnabled = false;
        Add(picker, append, 1);
        form.Children.Add(FormGrid([Field("题目索引", picker),
            Field("剩余题目编号 · 1 到 10 题，可以直接粘贴", questions)]));
        questionList.SelectionChanged += (_, _) => UpdateAppend();
        questions.TextChanged += (_, _) => UpdateAppend();

        string[] ReadQuestionIds() => questions.Text.Split([',', '，', ' ', '\t', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        void UpdateAppend() => append.IsEnabled = questionList.SelectedItem is not null && ReadQuestionIds().Length < 10;
        var starter = new ComboBox { ItemsSource = SurvivalPreview.Starters, DisplayMemberPath = nameof(SurvivalStarter.Id),
            SelectedIndex = survivalPreviewStarterIndex };
        AutomationProperties.SetName(starter, "初始属性模板");
        survivalPreviewValues ??= SurvivalPreview.Starters[0].Values.Select(value => value.ToString(CultureInfo.InvariantCulture)).ToArray();
        var attributes = SurvivalStatLabels.Select((label, index) =>
        {
            var input = MonoInput(survivalPreviewValues[index]);
            input.MaxLength = 4;
            AutomationProperties.SetName(input, "推衍" + label);
            input.TextChanged += (_, _) => survivalPreviewValues[index] = input.Text;
            return input;
        }).ToArray();
        starter.SelectionChanged += (_, _) =>
        {
            if (starter.SelectedItem is not SurvivalStarter sample) return;
            survivalPreviewStarterIndex = starter.SelectedIndex;
            for (int i = 0; i < attributes.Length; i++) attributes[i].Text = sample.Values[i].ToString(CultureInfo.InvariantCulture);
        };
        var stats = Columns(new GridLength(2, GridUnitType.Star), new GridLength(12), new GridLength(5, GridUnitType.Star));
        Add(stats, Field("初始属性模板", starter), 0);
        Add(stats, FormGrid(SurvivalStatLabels.Select((label, index) => Field(label, attributes[index])), columns: 6), 2);
        form.Children.Add(stats);
        var actions = Columns(GridLength.Auto, new GridLength(1, GridUnitType.Star));
        var calculate = Button("开始本地推衍", () => { });
        calculate.Style = Resource<Style>("PrimaryButton");
        calculate.Padding = new(18, 9, 18, 9);
        Add(actions, calculate, 0);
        var status = Text("", 12, false, "MutedBrush");
        status.Margin = new(6, 0, 0, 0);
        status.VerticalAlignment = VerticalAlignment.Center;
        Add(actions, status, 1);
        form.Children.Add(actions);

        var results = new StackPanel();
        panel.Children.Add(results);
        questions.TextChanged += (_, _) => ClearRoute();
        foreach (var attribute in attributes) attribute.TextChanged += (_, _) => ClearRoute();
        calculate.Click += async (_, _) => await CalculateAsync();
        ShowRoute();
        return panel;

        void ClearRoute()
        {
            survivalPreviewRoute = null;
            status.Text = "";
            results.Children.Clear();
        }

        void ShowRoute()
        {
            results.Children.Clear();
            if (survivalPreviewRoute is not { } route) return;

            string answers = string.Join(" → ", route.Steps.Select(step => step.Answer));
            var hero = new StackPanel { Margin = new(14, 0, 0, 0) };
            hero.Children.Add(RouteLine($"最高分路线 · {answers} · ",
                $"预计 {route.Score:N0} 分 · 剩余生命 {route.FinalAttributes.Health:N0}", "", "AccentBrush", true));
            if (route.FinalAttributes.Health == 0)
                hero.Children.Add(Text($"这条路线在第 {route.Steps.Count} 题后生命归零，共输入 {survivalPreviewQuestionCount} 题。", 12, false, "MutedBrush"));
            var accent = new Border { BorderThickness = new(3, 0, 0, 0), Padding = new(0, 4, 0, 4), Child = hero };
            accent.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            var highlight = Elevated(accent);
            highlight.Margin = new(0, 12, 0, 0);
            results.Children.Add(highlight);

            var details = new StackPanel();
            int cumulative = 0;
            foreach (var step in route.Steps)
            {
                cumulative += step.Score;
                var outcome = step.Succeeded ? "成功" : "失败";
                var changes = SurvivalStatLabels.Select((label, index) =>
                    (Label: label, Before: step.Before[index], After: step.After[index]))
                    .Where(stat => stat.Before != stat.After)
                    .Select(stat => $"{stat.Label} {stat.Before} → {stat.After}")
                    .ToArray();
                var row = Columns(new GridLength(46), new GridLength(1, GridUnitType.Star));
                row.Margin = new(4, 8, 4, 8);
                Add(row, NeutralPill(MonoText((details.Children.Count + 1).ToString("00"), 12, true)), 0);
                var content = new StackPanel();
                content.Children.Add(RouteLine($"题目 {step.QuestionId} · 选项 {step.Answer} · {outcome} · ",
                    $"+{step.Score} 分", $" · 累计 {cumulative} 分", step.Succeeded ? "SuccessBrush" : "AccentBrush"));
                if (changes.Length > 0)
                {
                    var change = MonoText(string.Join(" · ", changes));
                    change.Margin = new(0, 4, 0, 0);
                    content.Children.Add(change);
                }
                Add(row, content, 1);
                var stepRow = new Border { Child = row, BorderThickness = new(0, 1, 0, 0) };
                stepRow.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
                details.Children.Add(stepRow);
            }
            var expander = new Expander { Header = "逐题推衍明细", Content = details, Padding = new(0, 6, 0, 0) };
            var detailCard = Card(expander, new(14, 8, 14, 8));
            detailCard.Margin = new(0, 10, 0, 0);
            results.Children.Add(detailCard);
        }

        async Task CalculateAsync()
        {
            ClearRoute();
            var input = ReadQuestionIds();
            var ids = new int[input.Length];
            if (input.Length is < 1 or > 10 || input.Where((entry, index) =>
                !int.TryParse(entry, NumberStyles.None, CultureInfo.InvariantCulture, out ids[index]) || !SurvivalPreview.HasQuestion(ids[index])).Any())
            {
                status.Text = "请填写 1 到 10 个本地规则表中的题目编号。";
                return;
            }
            var values = new int[attributes.Length];
            if (attributes.Where((entry, index) => !int.TryParse(entry.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture,
                out values[index]) || values[index] is < 0 or > 1000).Any())
            {
                status.Text = "属性请输入 0 到 1,000 之间的整数。";
                return;
            }

            form.IsEnabled = false;
            status.Text = "正在计算最高分路线…";
            try
            {
                var route = await Task.Run(() => SurvivalPreview.Solve(ids, SurvivalAttributes.From(values)));
                if (!panel.IsLoaded) return;
                survivalPreviewRoute = route;
                survivalPreviewQuestionCount = ids.Length;
                status.Text = route is null ? "当前生命为 0，本轮已结束。" : "";
                ShowRoute();
            }
            finally { form.IsEnabled = true; }
        }
    }
}
