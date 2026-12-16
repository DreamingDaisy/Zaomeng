using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private TextBlock HelpText(string message, double lineHeight = 19)
    {
        var note = Text(message, 12, false, "MutedBrush");
        note.LineHeight = lineHeight;
        return note;
    }

    private static Border Callout(UIElement child, string fill = "ElevatedBrush", string outline = "LineBrush")
    {
        var surface = new Border
        {
            Child = child, Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1)
        };
        surface.SetResourceReference(Border.BackgroundProperty, fill);
        surface.SetResourceReference(Border.BorderBrushProperty, outline);
        return surface;
    }

    private StackPanel VersionHeader(string title, string version, double size = 15)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var heading = Text(title, size, true);
        heading.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(heading);
        var badge = Pill(MonoText($"v{version}", 12, false, "AccentBrush"));
        badge.Margin = new(10, 0, 0, 0);
        badge.Padding = new(8, 2, 8, 2);
        badge.CornerRadius = new(5);
        badge.BorderThickness = new(1);
        badge.SetResourceReference(Border.BorderBrushProperty, "TintBorderBrush");
        row.Children.Add(badge);
        return row;
    }

    private TextBlock MonoText(string value, double size = 12, bool bold = false, string brush = "MutedBrush")
    {
        var label = Text(value, size, bold, brush);
        label.FontFamily = Resource<FontFamily>("MonoFont");
        if (bold) label.FontWeight = FontWeights.Bold;
        return label;
    }

    private Border Pill(TextBlock label, string fill = "TintBrush")
    {
        var pill = new Border { Style = Resource<Style>("TagPill"), Child = label };
        pill.SetResourceReference(Border.BackgroundProperty, fill);
        return pill;
    }

    private static Border Divider(double before = 12, double after = 12)
    {
        var line = new Border { Height = 1, Margin = new Thickness(0, before, 0, after) };
        line.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        return line;
    }

    private Border NeutralPill(TextBlock label)
    {
        var badge = Pill(label, "ElevatedBrush");
        badge.BorderThickness = new Thickness(1);
        badge.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return badge;
    }

    private TextBox MonoInput(string value = "") => new()
    {
        Text = value, FontFamily = Resource<FontFamily>("MonoFont"), FontSize = 13
    };

    private Border Elevated(UIElement child, double padding = 16)
    {
        var card = Card(child, new Thickness(padding));
        card.SetResourceReference(Border.BackgroundProperty, "ElevatedBrush");
        return card;
    }

    private static Border Tile(UIElement child)
    {
        var tile = new Border
        {
            Child = child, CornerRadius = new CornerRadius(6), Padding = new Thickness(11, 8, 11, 8),
            BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8)
        };
        tile.SetResourceReference(Border.BackgroundProperty, "ElevatedBrush");
        tile.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return tile;
    }

    private static Grid WorkbenchSplit(UIElement browser, UIElement details, GridLength? browserWidth = null)
    {
        var columns = Columns(browserWidth ?? new GridLength(3, GridUnitType.Star), new GridLength(1),
            new GridLength(browserWidth.HasValue ? 1 : 2, GridUnitType.Star));
        var divider = new Border();
        divider.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        var master = new Border { Padding = new Thickness(14), Child = browser, CornerRadius = new CornerRadius(0, 0, 0, 8) };
        master.SetResourceReference(Border.BackgroundProperty, "NavBrush");
        Add(columns, master, 0);
        Add(columns, divider, 1);
        var inspector = new Border { Padding = new Thickness(18, 16, 14, 16), Child = Scroll(details), CornerRadius = new CornerRadius(0, 0, 8, 0) };
        inspector.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        Add(columns, inspector, 2);
        return columns;
    }

    private Border InventorySurface(FrameworkElement header, UIElement body)
    {
        var panel = new DockPanel();
        var bar = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        header.VerticalAlignment = VerticalAlignment.Center;
        Add(bar, header, 0);
        Add(bar, BuildInventoryRefreshActions(), 1);
        var strip = new Border { Child = bar, Padding = new Thickness(16, 10, 12, 10), BorderThickness = new Thickness(0, 0, 0, 1) };
        strip.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        DockPanel.SetDock(strip, Dock.Top);
        panel.Children.Add(strip);
        panel.Children.Add(body);
        return Card(panel, new Thickness(0));
    }

    private StackPanel BagHeader(int used, int? capacity, TextBlock status, out Action<int>? updateFreed)
    {
        var header = new StackPanel();
        string slots = capacity is int total
            ? $"已用 {used:N0} / {total:N0} 格 · 剩余 {total - used:N0} 格"
            : $"已用 {used:N0} 格 · 总容量未知";
        header.Children.Add(MonoText(slots, 15, true, "TextBrush"));
        updateFreed = null;
        if (capacity is int cap && cap > 0)
        {
            int occupied = Math.Clamp(used, 0, cap);
            var track = Columns(new GridLength(occupied, GridUnitType.Star), new GridLength(0, GridUnitType.Star),
                new GridLength(cap - occupied, GridUnitType.Star));
            track.Height = 5;
            track.HorizontalAlignment = HorizontalAlignment.Left;
            track.Width = 360;
            track.Margin = new Thickness(0, 6, 0, 6);
            track.SetResourceReference(Panel.BackgroundProperty, "StrongLineBrush");
            track.SizeChanged += (_, _) => track.Clip = new RectangleGeometry(new Rect(track.RenderSize), 2.5, 2.5);
            double ratio = (double)used / cap;
            var fill = new Border();
            fill.SetResourceReference(Border.BackgroundProperty, ratio >= .95 ? "ErrorBrush" : ratio > .85 ? "WarningBrush" : "AccentBrush");
            var preview = new Border { Opacity = .75 };
            preview.SetResourceReference(Border.BackgroundProperty, "SuccessBrush");
            Add(track, fill, 0);
            Add(track, preview, 1);
            updateFreed = slotsToFree =>
            {
                int freed = Math.Clamp(slotsToFree, 0, occupied);
                track.ColumnDefinitions[0].Width = new GridLength(occupied - freed, GridUnitType.Star);
                track.ColumnDefinitions[1].Width = new GridLength(freed, GridUnitType.Star);
                track.ToolTip = freed > 0 ? $"预计腾出 {freed:N0} 格" : slots;
            };
            header.Children.Add(track);
        }
        header.Children.Add(status);
        return header;
    }

    private StackPanel Placeholder(string title, TextBlock status, string glyph)
    {
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var icon = new System.Windows.Shapes.Path
        {
            Style = Resource<Style>("Glyph"), Width = 36, Height = 36, Margin = new Thickness(0, 0, 0, 14),
            Data = Geometry.Parse(glyph)
        };
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "DimBrush");
        body.Children.Add(icon);
        var heading = Text(title, 17, true);
        heading.TextAlignment = status.TextAlignment = TextAlignment.Center;
        body.Children.Add(heading);
        status.Margin = new Thickness(0, 7, 0, 18);
        body.Children.Add(status);
        return body;
    }

    private StackPanel BagPlaceholder(string title, TextBlock status) =>
        Placeholder(title, status, "M4 8H20L22 22H2Z M8 10V6 A4 4 0 0 1 16 6V10 M8 15H16");

    private Border EmptyBag(TextBlock status)
    {
        var body = BagPlaceholder("尚未读取当前存档背包", status);
        var actions = BuildInventoryRefreshActions();
        actions.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(actions);
        return Card(body);
    }
}
