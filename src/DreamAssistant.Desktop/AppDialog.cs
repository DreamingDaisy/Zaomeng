using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DreamAssistant.Desktop;

public enum DialogChoice { Cancel, Primary, Secondary }

public sealed class AppDialog : Window
{
    public StackPanel Body { get; } = new();
    public WrapPanel Actions { get; } = new() { HorizontalAlignment = HorizontalAlignment.Right };
    public DialogChoice Choice { get; private set; } = DialogChoice.Cancel;

    public AppDialog(Window? owner, string title, double width = 500, UIElement? footerStatus = null)
    {
        Icon = owner?.Icon ?? new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/app.ico"));
        if (owner is { IsLoaded: true, IsVisible: true }) Owner = owner;
        Title = title; Width = width; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
        SetResourceReference(ForegroundProperty, "TextBrush");
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        var shell = new Border
        {
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(16),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 15, ShadowDepth = 3, Opacity = 0.22 }
        };
        shell.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        shell.SetResourceReference(Border.BorderBrushProperty, "TopHighlightBrush");
        var layout = new DockPanel();
        var header = new Grid { Margin = new Thickness(20, 11, 10, 12) };
        header.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var heading = Label(title, 16); heading.FontWeight = FontWeights.SemiBold; heading.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(heading);
        var escape = new TextBlock { Text = "Esc", FontSize = 10 };
        escape.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
        escape.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var keycap = new Border
        {
            Child = escape, Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(8, 0, 5, 0),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center
        };
        keycap.SetResourceReference(Border.BorderBrushProperty, "StrongLineBrush");
        Grid.SetColumn(keycap, 1);
        header.Children.Add(keycap);
        var close = new Button { Content = "×", Width = 32, Height = 30, ToolTip = "关闭 (Esc)" };
        close.SetResourceReference(StyleProperty, "WindowCloseButton");
        System.Windows.Automation.AutomationProperties.SetName(close, "关闭");
        close.Click += (_, _) => Finish(DialogChoice.Cancel); Grid.SetColumn(close, 2); header.Children.Add(close);
        header.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed && !e.Handled) DragMove(); };
        DockPanel.SetDock(header, Dock.Top); layout.Children.Add(header);
        UIElement footerContent = Actions;
        if (footerStatus != null)
        {
            var bar = new DockPanel();
            DockPanel.SetDock(Actions, Dock.Right);
            bar.Children.Add(Actions);
            bar.Children.Add(footerStatus);
            footerContent = bar;
        }
        var footer = new Border { Padding = new Thickness(20, 12, 20, 14), BorderThickness = new Thickness(0, 1, 0, 0), Child = footerContent };
        footer.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer);
        var scroll = new ScrollViewer { Content = Body, MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height - 230), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(20, 2, 20, 20) };
        layout.Children.Add(scroll); shell.Child = layout; Content = shell;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Finish(DialogChoice.Cancel); } };
    }

    public Button AddAction(string label, DialogChoice choice, bool primary = false, bool isDefault = false)
    {
        var button = new Button { Content = label, Margin = new Thickness(8, 0, 0, 0), IsDefault = isDefault };
        if (primary) button.SetResourceReference(StyleProperty, "PrimaryButton");
        button.Click += (_, _) => Finish(choice); Actions.Children.Add(button); return button;
    }
    public void Finish(DialogChoice choice) { Choice = choice; Close(); }

    public static TextBlock Label(string message, double size = 13)
    {
        var text = new TextBlock { Text = message, FontSize = size, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.6 };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush"); return text;
    }
    public static AppDialog Message(Window? owner, string title, string message, string primary = "知道了", string? secondary = null, string? cancel = null)
    {
        var dialog = new AppDialog(owner, title);
        dialog.Body.Children.Add(Label(message));
        if (cancel is not null) dialog.AddAction(cancel, DialogChoice.Cancel);
        if (secondary is not null) dialog.AddAction(secondary, DialogChoice.Secondary);
        dialog.AddAction(primary, DialogChoice.Primary, true, true); return dialog;
    }
    public static DialogChoice ShowMessage(Window? owner, string title, string message, string primary = "知道了", string? secondary = null, string? cancel = null)
    {
        var dialog = Message(owner, title, message, primary, secondary, cancel); dialog.ShowDialog(); return dialog.Choice;
    }
}
