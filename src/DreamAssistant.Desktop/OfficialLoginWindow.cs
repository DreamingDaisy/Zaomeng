using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DreamAssistant.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DreamAssistant.Desktop;

/// <summary>
/// The official site owns all account, captcha, QR and provider authentication.
/// This window uses its own browser profile and only transfers the explicit,
/// game-scoped authorization response to the in-memory account coordinator.
/// </summary>
public sealed class OfficialLoginWindow : Window
{
    private readonly OfficialWebLoginSession session;
    private readonly string profileDirectory;
    private readonly WebLoginSlot? quickSlot;
    private readonly bool hideAccountDetails;
    private readonly WebView2 browser = new();
    private readonly TextBlock status = Label("正在打开官方页面…", 14);
    private readonly TextBlock location = Label("https://www.4399.com", 11);
    private readonly Button login;
    private readonly Button read;
    private readonly Button authorize;
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HashSet<Window> popups = [];
    private readonly DispatcherTimer bridgeRetry = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private CoreWebView2Environment? environment;
    private CancellationTokenRegistration cancellation;
    private string nonce = "";
    private long generation;
    private ulong navigationId;
    private int bridgeAttempts;
    private bool closed;
    private bool authorized;
    private bool injecting;

    private OfficialLoginWindow(Window owner, OfficialWebLoginSession session, string profileDirectory,WebLoginSlot slot,bool quick,bool hideAccountDetails)
    {
        this.session = session;
        quickSlot=quick ? slot : null;
        this.hideAccountDetails=hideAccountDetails;
        this.profileDirectory = Path.GetFullPath(profileDirectory);
        if (owner is { IsLoaded: true, IsVisible: true }) Owner = owner;
        Title = "官方账号登录 · 造梦行囊";
        Width = 1120; Height = 800; MinWidth = 800; MinHeight = 600;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.CanResizeWithGrip;
        // WebView2 is an HWND child; transparent/layered WPF windows cannot host it.
        AllowsTransparency = false;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        SetResourceReference(BackgroundProperty, "CardBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");

        Icon = owner.Icon;
        var titles = new StackPanel();
        titles.Children.Add(Label(hideAccountDetails?"官方账号登录 · 网页内容仍可见":"官方账号登录 · "+slot.Label, 16, true));
        var subtitle = Label(quick ? "核对账号后点击「授权并读取存档」。快捷登录仅接受已记住的账号。" : "登录后点击「授权并读取存档」。", 12);
        subtitle.Margin = new Thickness(0, 4, 0, 0);
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        titles.Children.Add(subtitle);
        var layout = BrowserWindowShell.Create(this, titles);
        var toolbar = new WrapPanel { Margin = new Thickness(22, 12, 22, 12) };
        login = ActionButton("账号登录", OpenOfficialLoginAsync);
        login.SetResourceReference(StyleProperty, "AccentTintButton");
        read = ActionButton("读取登录状态", ReadProfileAsync);
        authorize = ActionButton("授权并读取存档", AuthorizeAsync, true);
        toolbar.Children.Add(login); toolbar.Children.Add(read); toolbar.Children.Add(authorize);
        toolbar.Children.Add(ActionButton("返回官方首页", () => { browser.CoreWebView2?.Navigate(OfficialWebLoginSession.OfficialPage); return Task.CompletedTask; }));
        DockPanel.SetDock(toolbar, Dock.Top); layout.Children.Add(toolbar);

        var footerContent = new StackPanel();
        footerContent.Children.Add(status);
        location.Margin = new Thickness(0, 5, 0, 0); location.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        footerContent.Children.Add(location);
        BrowserWindowShell.AddFooter(layout, footerContent);
        browser.Margin = new Thickness(1, 0, 1, 0); layout.Children.Add(browser);
        session.StateChanged += SessionChanged;
        bridgeRetry.Tick += async (_, _) => await TryInstallBridgeAsync();
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) => Cleanup();
        UpdateStatus(session.Snapshot);
    }

    public static async Task ShowAuthorizationAsync(Window owner, OfficialWebLoginSession session,
        string profileDirectory, CancellationToken cancellationToken,WebLoginSlot slot,bool quick,bool hideAccountDetails)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var window = new OfficialLoginWindow(owner, session, profileDirectory,slot,quick,hideAccountDetails);
        window.cancellation = cancellationToken.Register(() => window.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!window.closed) window.Close();
        })));
        window.Show();
        await window.completion.Task;
    }

    private async Task InitializeAsync()
    {
        try
        {
            Directory.CreateDirectory(profileDirectory);
            environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profileDirectory);
            if (closed) return;
            await browser.EnsureCoreWebView2Async(environment);
            if (closed) return;
            var core = browser.CoreWebView2;
            ConfigureBrowser(core, true);
            core.NavigationStarting += (_, e) =>
            {
                if (!AllowedNavigation(e.Uri)) { e.Cancel = true; return; }
                bridgeRetry.Stop(); bridgeAttempts = 0;
                nonce = OfficialWebLoginSession.CreateNonce();
                generation = session.BeginNavigation(nonce);
                navigationId = e.NavigationId;
                location.Text = DisplayOrigin(e.Uri);
            };
            core.NavigationCompleted += async (_, e) =>
            {
                if (closed || e.NavigationId != navigationId) return;
                if (!e.IsSuccess)
                {
                    session.ReportHostError(OfficialLoginErrorCode.NavigationFailed);
                    return;
                }
                if (!IsOfficialPage(core.Source))
                {
                    status.Text = "请完成官方页面的操作后，返回官方首页读取登录状态。";
                    return;
                }
                bridgeAttempts = 0;
                await TryInstallBridgeAsync();
                if (!closed && !session.Snapshot.BridgeReady) bridgeRetry.Start();
            };
            core.WebMessageReceived += (_, e) =>
            {
                if (closed || !IsOfficialPage(core.Source) || !IsOfficialPage(e.Source)) return;
                try { session.TryHandleMessage(e.Source, e.WebMessageAsJson, generation); }
                catch (Exception ex) when (ex is InvalidOperationException or COMException) { }
            };
            core.NewWindowRequested += OpenPopup;
            core.Navigate(OfficialWebLoginSession.OfficialPage);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!closed) session.ReportHostError(OfficialLoginErrorCode.WebViewUnavailable);
        }
    }

    private static void ConfigureBrowser(CoreWebView2 core, bool messages)
    {
        core.Settings.IsWebMessageEnabled = messages;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        // Browser HTTPS certificate validation stays at its normal default.
    }

    private async Task TryInstallBridgeAsync()
    {
        if (closed || injecting || browser.CoreWebView2 is not { } core || !IsOfficialPage(core.Source)) return;
        var expectedGeneration = generation;
        injecting = true;
        try
        {
            bridgeAttempts++;
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DreamAssistant.Auth.OfficialPageBridge.js")
                ?? throw new InvalidOperationException("Official bridge resource unavailable.");
            using var reader = new StreamReader(stream);
            var script = (await reader.ReadToEndAsync()).Replace("__REPLACE_WITH_HOST_GENERATED_NONCE__", nonce, StringComparison.Ordinal);
            var installed = await core.ExecuteScriptAsync(script);
            if (closed || expectedGeneration != generation) return;
            if (installed == "true") bridgeRetry.Stop();
            else if (bridgeAttempts >= 40)
            {
                bridgeRetry.Stop(); session.ReportHostError(OfficialLoginErrorCode.BridgeUnavailable);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or IOException)
        {
            if (!closed && expectedGeneration == generation)
            { bridgeRetry.Stop(); session.ReportHostError(OfficialLoginErrorCode.BridgeUnavailable); }
        }
        finally { injecting = false; }
    }

    private async Task OpenOfficialLoginAsync()
    {
        if (browser.CoreWebView2 is not { } core || !IsOfficialPage(core.Source)) return;
        // This method is called only by the native user-click handler.
        await core.ExecuteScriptAsync("(() => { if (typeof window.UniLogin?.showPopupLogin !== 'function') return false; window.UniLogin.showPopupLogin(); return true; })()");
    }

    private async Task ReadProfileAsync()
    {
        await TryInstallBridgeAsync();
        if (browser.CoreWebView2 is { } core && IsOfficialPage(core.Source))
            await core.ExecuteScriptAsync("window.Zm4OfficialGameBridge?.readProfile(null) ?? false");
    }

    private async Task AuthorizeAsync()
    {
        if (browser.CoreWebView2 is not { } core || !IsOfficialPage(core.Source)) return;
        if (quickSlot!=null && !QuickWebConsent.CanAuthorize(quickSlot,session.Snapshot,generation)) return;
        var requestId = Guid.NewGuid().ToString("N");
        if (!session.BeginAuthorization(requestId)) return;
        // Do not await the page's Promise: WebMessageReceived carries the
        // correlated result and the token never becomes an ExecuteScript result.
        var started = await core.ExecuteScriptAsync("(() => { if (typeof window.Zm4OfficialGameBridge?.authorizeGame !== 'function') return false; void window.Zm4OfficialGameBridge.authorizeGame(" + JsonSerializer.Serialize(requestId) + "); return true; })()");
        if (!closed && started != "true") session.ReportHostError(OfficialLoginErrorCode.BridgeUnavailable);
    }

    private async void OpenPopup(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (closed || environment is null || !e.IsUserInitiated || !AllowedNavigation(e.Uri)) return;
        using var deferral = e.GetDeferral();
        var popupBrowser = new WebView2();
        var popup = new Window
        {
            Title = "官方登录页面", Icon = Icon, Owner = this, Width = 940, Height = 760,
            MinWidth = 620, MinHeight = 500, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.CanResizeWithGrip, AllowsTransparency = false,
            FontFamily = FontFamily
        };
        popup.SetResourceReference(BackgroundProperty, "CardBrush");
        var origin = Label(DisplayOrigin(e.Uri), 13, true);
        var layout = BrowserWindowShell.Create(popup, origin);
        layout.Children.Add(popupBrowser);
        popups.Add(popup);
        popup.Closed += (_, _) => { popups.Remove(popup); popupBrowser.Dispose(); };
        popup.Show();
        try
        {
            await popupBrowser.EnsureCoreWebView2Async(environment);
            if (closed || !popup.IsVisible) return;
            var popupCore = popupBrowser.CoreWebView2;
            ConfigureBrowser(popupCore, false);
            popupCore.NavigationStarting += (_, args) =>
            {
                if (!AllowedNavigation(args.Uri)) { args.Cancel = true; return; }
                origin.Text = DisplayOrigin(args.Uri);
            };
            popupCore.NewWindowRequested += OpenPopup;
            popupCore.WindowCloseRequested += (_, _) => popup.Close();
            // Supplying the same environment preserves normal window.opener
            // and official provider callbacks. No bridge is injected here.
            e.NewWindow = popupCore;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        { if (popup.IsVisible) popup.Close(); }
    }

    private void SessionChanged(OfficialLoginSnapshot snapshot)
    {
        if (closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => SessionChanged(snapshot))); return; }
        UpdateStatus(snapshot);
        if (snapshot.GameAuthorizationResponseReceived && snapshot.Phase == OfficialLoginPhase.AuthorizationResponseReceived)
        {
            authorized = true;
            Close();
        }
    }

    private void UpdateStatus(OfficialLoginSnapshot snapshot)
    {
        login.IsEnabled = browser.CoreWebView2 is not null && !snapshot.Busy;
        read.IsEnabled = browser.CoreWebView2 is not null && !snapshot.Busy;
        authorize.IsEnabled = snapshot.BridgeReady && snapshot.PlatformLoggedIn && !snapshot.Busy &&
            (quickSlot==null || QuickWebConsent.CanAuthorize(quickSlot,snapshot,generation));
        status.SetResourceReference(TextBlock.ForegroundProperty, snapshot.ErrorCode is null ? "TextBrush" : "ErrorBrush");
        if (quickSlot!=null && snapshot.Profile is {} profile && !quickSlot.Matches(profile.Uid))
        {
            status.SetResourceReference(TextBlock.ForegroundProperty,"ErrorBrush");
            status.Text="网页账号与记住的账号不一致。请在官网切换账号，或关闭后使用普通登录。";
            return;
        }
        status.Text = snapshot.ErrorCode is { } error ? ErrorText(error) : snapshot.Phase switch
        {
            OfficialLoginPhase.AwaitingOfficialPage => "正在加载官方页面…",
            OfficialLoginPhase.AwaitingManualLogin => "请在下方的官方网页登录。",
            OfficialLoginPhase.PlatformSignedIn => hideAccountDetails ? "平台账号已登录，账号信息已隐藏。点击「授权并读取存档」继续。" : "平台账号已登录：" + (snapshot.Profile?.DisplayName is { Length: > 0 } name ? name : snapshot.Profile?.UserName) + "。点击「授权并读取存档」继续。",
            OfficialLoginPhase.AuthorizingGame => "正在获取游戏授权…",
            OfficialLoginPhase.AuthorizationResponseReceived => "已收到游戏授权，正在连接游戏服务器…",
            _ => "请登录官方账号。"
        };
    }

    private static string ErrorText(OfficialLoginErrorCode error) => error switch
    {
        OfficialLoginErrorCode.ManualLoginRequired => "请先在官方网页登录，再点击「读取登录状态」。",
        OfficialLoginErrorCode.OfficialPageNotVisible => "请保持官方页面可见后重试。",
        OfficialLoginErrorCode.AuthorizationRejected => "授权失败。请确认官方账号已登录，再试一次。",
        OfficialLoginErrorCode.AccountChanged => "账号发生变化，请重新读取登录状态并授权。",
        OfficialLoginErrorCode.TimedOut => "官方请求超时，可以再次点击授权。",
        OfficialLoginErrorCode.NavigationFailed => "官方页面未能加载，请点击「返回官方首页」重试。",
        OfficialLoginErrorCode.WebViewUnavailable => "无法启动 WebView2，请确认已安装 Microsoft Edge WebView2 Runtime。",
        OfficialLoginErrorCode.BridgeUnavailable => "暂时无法读取登录状态。请稍后再试。",
        _ => "登录操作未完成，请核对官方页面后重试。"
    };

    private void Cleanup()
    {
        if (closed) return;
        closed = true; bridgeRetry.Stop(); cancellation.Dispose();
        session.StateChanged -= SessionChanged;
        foreach (var popup in popups.ToArray()) popup.Close();
        browser.Dispose();
        if (authorized) completion.TrySetResult();
        else
        {
            try { session.ReportHostError(OfficialLoginErrorCode.Cancelled); }
            catch (ObjectDisposedException) { /* The owning workbench is closing. */ }
            completion.TrySetCanceled();
        }
    }

    private Button ActionButton(string title, Func<Task> action, bool primary = false)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 0, 9, 0) };
        if (primary) button.SetResourceReference(StyleProperty, "PrimaryButton");
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception ex) when (ex is InvalidOperationException or COMException or IOException)
            { if (!closed) session.ReportHostError(OfficialLoginErrorCode.BridgeUnavailable); }
        };
        return button;
    }

    private static TextBlock Label(string text, double size, bool bold = false)
    {
        var label = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush"); return label;
    }
    private static bool IsOfficialPage(string source) => string.Equals(source, OfficialWebLoginSession.OfficialPage, StringComparison.Ordinal);

    // Used only by the developer's local UI checks. This initializes an isolated
    // blank document and never opens an account page or invokes authentication.
    internal static async Task<bool> VerifyBrowserInitializationAsync(string scratchProfileDirectory)
    {
        var probeBrowser = new WebView2();
        var probeWindow = new Window
        {
            Width = 320, Height = 240, Left = -32000, Top = -32000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, Content = probeBrowser
        };
        try
        {
            Directory.CreateDirectory(scratchProfileDirectory);
            probeWindow.Show();
            var probeEnvironment = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.GetFullPath(scratchProfileDirectory));
            await probeBrowser.EnsureCoreWebView2Async(probeEnvironment);
            var probeCore = probeBrowser.CoreWebView2;
            ConfigureBrowser(probeCore, false);
            // EnsureCoreWebView2Async only creates the browser controller; the
            // initial blank document may not have a JavaScript context yet.
            // Observe an explicit navigation before evaluating that context.
            var navigation = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            ulong probeNavigationId = 0;
            void Starting(object? sender, CoreWebView2NavigationStartingEventArgs args)
            { if (args.Uri == "about:blank") probeNavigationId = args.NavigationId; }
            void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs args)
            { if (probeNavigationId != 0 && args.NavigationId == probeNavigationId) navigation.TrySetResult(args); }
            probeCore.NavigationStarting += Starting;
            probeCore.NavigationCompleted += Completed;
            CoreWebView2NavigationCompletedEventArgs finished;
            try
            {
                probeCore.Navigate("about:blank");
                finished = await navigation.Task.WaitAsync(TimeSpan.FromSeconds(20));
            }
            finally { probeCore.NavigationStarting -= Starting; probeCore.NavigationCompleted -= Completed; }
            var result = await probeCore.ExecuteScriptAsync("location.href").WaitAsync(TimeSpan.FromSeconds(10));
            var page = JsonSerializer.Deserialize<string>(result);
            var messages = probeCore.Settings.IsWebMessageEnabled;
            var passwordSave = probeCore.Settings.IsPasswordAutosaveEnabled;
            var autofill = probeCore.Settings.IsGeneralAutofillEnabled;
            var passed = finished.IsSuccess && page == "about:blank" && !messages && !passwordSave && !autofill;
            await File.WriteAllTextAsync(Path.Combine(scratchProfileDirectory, "browser-probe.json"), JsonSerializer.Serialize(new
            {
                passed, navigationCompleted = true, navigationSucceeded = finished.IsSuccess, webErrorStatus = finished.WebErrorStatus.ToString(),
                page, webMessagesEnabled = messages, passwordAutosaveEnabled = passwordSave,
                generalAutofillEnabled = autofill, authenticationInvoked = false
            }));
            return passed;
        }
        finally { probeBrowser.Dispose(); probeWindow.Close(); }
    }

    internal static bool AllowedNavigation(string uri) => uri == "about:blank" ||
        Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(parsed.UserInfo);
    private static string DisplayOrigin(string uri) => Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps
        ? parsed.GetLeftPart(UriPartial.Authority) : "官方登录窗口";
}
