using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace DreamAssistant.Desktop;

internal static class BrowserWindowShell
{
    public static DockPanel Create(Window window, FrameworkElement title)
    {
        var layout = new DockPanel();
        var shell = new Border { BorderThickness = new(1), Child = layout };
        shell.SetResourceReference(Border.BorderBrushProperty, "TopHighlightBrush");
        window.Content = shell;

        var header = new DockPanel { Margin = new(18, 12, 10, 12) };
        var close = new Button { ToolTip = "关闭" };
        AutomationProperties.SetName(close, "关闭");
        close.SetResourceReference(FrameworkElement.StyleProperty, "WindowCloseButton");
        close.Click += (_, _) => window.Close();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var seal = new ContentControl { Focusable = false, Margin = new(0, 0, 10, 0) };
        seal.SetResourceReference(Control.TemplateProperty, "BrandSeal");
        header.Children.Add(seal);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);

        var strip = new Border { Child = header };
        strip.SetResourceReference(Border.BackgroundProperty, "TitleBarBrush");
        strip.MouseLeftButtonDown += (_, e) =>
        {
            if (!close.IsMouseOver && e.LeftButton == MouseButtonState.Pressed) window.DragMove();
        };
        DockPanel.SetDock(strip, Dock.Top);
        layout.Children.Add(strip);
        return layout;
    }

    public static void AddFooter(DockPanel layout, UIElement content)
    {
        var footer = new Border { Child = content, BorderThickness = new(0, 1, 0, 0), Padding = new(22, 12, 22, 14) };
        footer.SetResourceReference(Border.BackgroundProperty, "TitleBarBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
    }
}
