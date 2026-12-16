using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private OfficialWebLoginSession officialLogin = null!;
    private OfficialGameAccountAdapter accountAdapter = null!;
    private AccountSessionCoordinator accountSession = null!;
    private long shownAccountRevision = -1;
    private bool accountUiClosed;
    // Display only. Account IDs, slot bindings and per-save keys never use the masked text.
    private bool hideAccountDetails;
    private string IdentityLabel(string? value,string fallback="")=>
        string.IsNullOrWhiteSpace(value)?fallback:hideAccountDetails?"已隐藏信息":value;
    private string SaveCaption(string saveId)=>!hideAccountDetails ? $"存档 {saveId}" :
        AccountState.SelectedSave is {} selected && selected.Key.SaveId==saveId ? $"存档槽位 {selected.Slot}" : "存档已隐藏";
    private string MonitorOwner(AccountSessionSnapshot snapshot)=>
        "账号："+IdentityLabel(snapshot.Account?.DisplayName,"未登录")+"\n存档："+(snapshot.SelectedSave is {} current
            ? hideAccountDetails ? $"槽位 {current.Slot}" : current.CharacterName : "未进入");
    private void ToggleAccountDetails()
    {
        hideAccountDetails=!hideAccountDetails;
        if(monitorIdentity!=null)monitorIdentity.Text=MonitorOwner(AccountState);
        if(page=="account")RenderPage();
    }
    private void IdentityShortcut(TextBlock text)
    {
        text.Cursor=System.Windows.Input.Cursors.Hand;
        text.ToolTip="左键隐藏或显示账号、角色与存档编号。仅影响助手界面，官方网页内容仍可见。";
        text.MouseLeftButtonUp+=(_,e)=>{e.Handled=true;ToggleAccountDetails();};
    }
    private TextBlock? monitorConnection, monitorStage, monitorIdentity;
    private System.Windows.Threading.DispatcherTimer? connectionPoll;
    private bool pollingConnection;
    private AccountSessionSnapshot AccountState => accountSession.Snapshot;
    private string ConnectionDiagnosticPath => Path.Combine(store.DirectoryPath, "Diagnostics", "official-login.json");
    private void InitializeAccountBridge()
    {
        officialLogin = new();
        var backend = Path.Combine(AppContext.BaseDirectory, "backend");
        var python = Path.Combine(backend, "runtime", "python.exe");
        if (!File.Exists(python)) python = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "codex-runtimes", "codex-primary-runtime", "dependencies", "python", "python.exe");
        accountAdapter = new(officialLogin, ShowOfficialAuthorizationAsync, backend, python);
        accountSession = new(accountAdapter, TimeSpan.FromMinutes(10));
        accountSession.SnapshotChanged += AccountChanged;
        officialLogin.StateChanged += OfficialLoginChanged;
        accountAdapter.DiagnosticsChanged += ConnectionDiagnosticsChanged;
        connectionPoll = new() { Interval = TimeSpan.FromSeconds(10) };
        connectionPoll.Tick += async (_, _) => await PollGameConnectionAsync();
        connectionPoll.Start();
        Closed += (_, _) =>
        {
            accountUiClosed = true;
            accountSession.SnapshotChanged -= AccountChanged;
            officialLogin.StateChanged -= OfficialLoginChanged;
            accountAdapter.DiagnosticsChanged -= ConnectionDiagnosticsChanged;
            connectionPoll.Stop();
            accountSession.Dispose(); accountAdapter.Dispose(); officialLogin.Dispose();
        };
    }
    private Task ShowOfficialAuthorizationAsync(CancellationToken ct) => Dispatcher.InvokeAsync(() =>
        OfficialLoginWindow.ShowAuthorizationAsync(this, officialLogin, BrowserFolder, ct,state.WebLogins.Current,quickLoginPending,hideAccountDetails)).Task.Unwrap();
    private void OfficialLoginChanged(OfficialLoginSnapshot snapshot) => OnAccountUi(() =>
    { RefreshAccountIndicators(); if (page == "account") RenderPage(); });
    private void ConnectionDiagnosticsChanged(OfficialGameConnectionDiagnostics snapshot) => OnAccountUi(() =>
    { RefreshAccountIndicators(); WriteConnectionDiagnostic(); if (page == "account") RenderPage(); });
    private async Task PollGameConnectionAsync()
    {
        if (accountUiClosed || pollingConnection || readingResources || materialTrialActive || AccountState.Busy || AccountState.Account is not { } account) return;
        pollingConnection = true;
        var observedEpoch = AccountState.Epoch;
        try
        {
            bool connected=await accountAdapter.CheckConnectionAsync(account, CancellationToken.None);
            if (!accountUiClosed && !AccountState.Busy && AccountState.Epoch == observedEpoch && AccountState.Account == account)
            {
                if(!connected)
                {
                    await accountSession.LogoutAsync();
                    LogLocal("游戏连接已断开，请重新登录。", true);
                }
                else if(!accountAdapter.DiagnosticsSnapshot.SelectedConfirmed && AccountState.ResourceContext is {} context && accountSession.TryClearSelectedSave(context))
                    LogLocal("当前存档未确认，账号仍已登录，请重新进入存档。",true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or ObjectDisposedException) { }
        finally { pollingConnection = false; }
    }
    private void AccountChanged(AccountSessionSnapshot snapshot) => OnAccountUi(() =>
    {
        if (snapshot.Revision < shownAccountRevision) return;
        shownAccountRevision = snapshot.Revision;
        RefreshAccountIndicators(); WriteConnectionDiagnostic();
        if (page == "account") RenderPage();
        if (IsInventoryReadbackPage && inventoryPageContext != snapshot.ResourceContext)
            RenderPage();
    });
    private void OnAccountUi(Action update)
    {
        if (accountUiClosed || Dispatcher.HasShutdownStarted) return;
        if (Dispatcher.CheckAccess()) { update(); return; }
        try { Dispatcher.BeginInvoke(new Action(() => { if (!accountUiClosed) update(); })); }
        catch (InvalidOperationException) { }
    }
    private string ConnectionStatusText() => AccountState.SelectedSave is not null ? "已进入存档" : AccountState.Authenticated ? "已登录 · 请选择存档" : "游戏未连接";
    private static string AccountPhaseText(AccountSessionPhase phase) => phase switch
    {
        AccountSessionPhase.SigningIn => "正在登录…", AccountSessionPhase.LoadingSaves => "正在读取存档…",
        AccountSessionPhase.SignedIn => "已登录 · 请选择存档", AccountSessionPhase.SelectingSave => "正在进入存档…",
        AccountSessionPhase.SaveSelected => "已进入存档", AccountSessionPhase.Refreshing => "正在检查连接…",
        AccountSessionPhase.SigningOut => "正在断开游戏连接", AccountSessionPhase.Cancelled => "已取消登录",
        AccountSessionPhase.Expired => "游戏连接已失效", AccountSessionPhase.Error => "登录未完成",
        AccountSessionPhase.Unavailable => "暂时无法登录", _ => "未登录"
    };
    private static string PlatformPhaseText(OfficialLoginSnapshot s) => s.Phase switch
    {
        OfficialLoginPhase.AuthorizingGame => "正在获取游戏授权…",
        OfficialLoginPhase.AuthorizationResponseReceived => "已授权，正在连接游戏…",
        OfficialLoginPhase.PlatformSignedIn => "官方网页已登录",
        OfficialLoginPhase.AwaitingManualLogin => "请在官方网页登录",
        OfficialLoginPhase.Error => "登录未完成，请查看登录窗口", _ => "官方登录页未打开"
    };
    private void RefreshAccountIndicators()
    {
        var s = AccountState;
        RefreshResourceIndicators();
        AccountDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, ConnectionInk(s));
        AccountButton.Content = s.SelectedSave is not null ? "管理存档" : s.Authenticated ? "选择存档" : "登录游戏";
        if (monitorConnection is not null) monitorConnection.Text = s.Authenticated ? "游戏已连接" : "游戏未连接";
        if (monitorStage is not null) monitorStage.Text = s.Phase == AccountSessionPhase.SigningIn && !officialLogin.Snapshot.GameAuthorizationResponseReceived ? PlatformPhaseText(officialLogin.Snapshot) : AccountPhaseText(s.Phase);
        if (monitorIdentity is not null) monitorIdentity.Text=MonitorOwner(s);
        RefreshMaterialIndicators();
    }
    private Button AccountAction(string label, Func<Task> action, bool primary = false)
    {
        var button = Button(label, () => { }, primary);
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or OperationCanceledException)
            { if (!accountUiClosed) Notice("账号操作未完成，请重新登录或刷新状态。"); }
            if (!accountUiClosed) { RefreshAccountIndicators(); WriteConnectionDiagnostic(); if (page == "account") RenderPage(); }
        };
        return button;
    }
    private async Task LoginOfficialAsync()
    {
        if (captureDirectory!=null || !EditsValid()) return;
        await accountSession.LoginAsync();
        var s = AccountState;
        LogLocal(s.SavesStatus == AccountSaveListStatus.Loaded ? $"已登录，找到 {s.Saves.Count} 个存档。" : "登录未完成：" + accountAdapter.Hint, s.Issue is not null);
    }
    private async Task LeaveCurrentSaveAsync()
    {
        if (!CanReadInventory || AccountState.ResourceContext is not { } context ||
            AccountState.Account is not { } account || !EditsValid()) return;
        if (materialTrialNeedsReconnect) { Notice("请先同步当前存档资源，核对上次操作的结果。"); return; }
        readingResources=true;
        try
        {
            RefreshMaterialIndicators();
            if (page=="account") RenderPage();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await accountAdapter.LeaveSaveAsync(account,context.Save,timeout.Token);
            if (accountUiClosed || !accountSession.TryClearSelectedSave(context)) return;
            InvalidateResourceReadback();
            RefreshInventoryAccess();
            LogLocal("已退出存档，账号保持登录，可重新选择存档。");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
            OperationCanceledException or TimeoutException or GameAccountSessionExpiredException)
        {
            if (!accountUiClosed && AccountState.ResourceContext==context)
            {
                await accountSession.LogoutAsync();
                LogLocal("退出存档未获确认，已断开连接，请重新登录。",true);
            }
        }
        finally
        {
            readingResources=false;
            if (!accountUiClosed && IsInventoryReadbackPage) RenderPage();
        }
    }
    private AppDialog ConfirmSaveEntry(GameSaveDescriptor save)
    {
        var dialog=new AppDialog(this,"进入存档");
        dialog.Body.Children.Add(AppDialog.Label($"是否进入槽位 {save.Slot} 的存档？",15));
        dialog.Body.Children.Add(AppDialog.Label((hideAccountDetails?"角色与存档编号已隐藏":$"{save.CharacterName} · 存档 ID {save.Key.SaveId}")+
            (save.Level is int level?$" · 等级 {level}":"")));
        dialog.AddAction("取消",DialogChoice.Cancel,isDefault:true);
        dialog.AddAction("确认进入",DialogChoice.Primary,primary:true);
        return dialog;
    }

    private async Task SelectOfficialSaveAsync(GameSaveKey key)
    {
        if (!EditsValid()) return;
        var displayed=AccountState;
        if(displayed.Busy || displayed.SelectedSave?.Key==key ||
           displayed.Saves.FirstOrDefault(s=>s.Key==key) is not {} save)return;
        var dialog=ConfirmSaveEntry(save);
        dialog.ShowDialog();
        if(dialog.Choice!=DialogChoice.Primary || accountUiClosed || readingResources || materialTrialActive ||
           AccountState.Revision!=displayed.Revision || AccountState.Epoch!=displayed.Epoch)return;
        var before=displayed.Epoch;
        await accountSession.SelectSaveAsync(key);
        var entered=AccountState;
        if(entered.Epoch!=before && entered.ResourceContext?.Save==key && entered.ObservedAt is {} stamp)
        {
            if(!SaveEntryHistory.Record(store.DirectoryPath,key,stamp))
                LogLocal("无法保存本机进入时间，本次存档连接不受影响。",true);
            if(page=="account" && !accountUiClosed)RenderPage();
        }
        if (AccountState.SelectedSave is not null) await ReadGameResourcesAsync(false);
        if (AccountState.SelectedSave is null)
        {
            string hint = accountAdapter.Hint;
            LogLocal(hint, true);
            AppDialog.ShowMessage(this, "进入存档失败", hint);
            return;
        }
        LogLocal("已进入所选存档。");
    }
    private static string ConnectionInk(AccountSessionSnapshot s) =>
        s.Phase == AccountSessionPhase.SaveSelected ? "SuccessBrush" :
        s.Authenticated || s.Busy ? "AccentBrush" : "DimBrush";

    private void RenderAccount() => RenderAccount(AccountState, accountAdapter.Hint);

    private void RenderAccount(AccountSessionSnapshot s, string connectionHint,IReadOnlyList<UnavailableSaveSlot>? sampleSlots=null)
    {
        var root = PageLayout("账号存档", "登录 4399 官方账号并选定游戏存档，随时同步资源与背包");
        var stack = new StackPanel();
        var connection = new StackPanel();
        var header = new WrapPanel { Margin = new(0, 0, 0, 12) };
        var dot = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, ConnectionInk(s));
        header.Children.Add(dot);
        var name = Text(IdentityLabel(s.Account?.DisplayName,"官方账号"), 17, true);
        IdentityShortcut(name);
        name.Margin = new(10, 0, 12, 0);
        header.Children.Add(name);
        bool connected = s.Phase == AccountSessionPhase.SaveSelected;
        var phase = Text(AccountPhaseText(s.Phase), 12, true, connected ? "SuccessBrush" : s.Authenticated || s.Busy ? "AccentBrush" : "MutedBrush");
        header.Children.Add(Pill(phase, connected ? "SuccessTintBrush" : s.Authenticated || s.Busy ? "TintBrush" : "ElevatedBrush"));
        var privacy=Button(hideAccountDetails?"显示账号信息":"隐藏账号信息",ToggleAccountDetails);
        privacy.Margin=new(12,0,0,0);
        privacy.Padding=new(10,4,10,4);
        privacy.FontSize=12;
        privacy.ToolTip=name.ToolTip;
        header.Children.Add(privacy);
        var bar = Columns(new GridLength(1, GridUnitType.Star), GridLength.Auto);
        Add(bar, header, 0);
        var platform = Text(s.Authenticated ? "授权已完成" : PlatformPhaseText(officialLogin.Snapshot), 12, false, "MutedBrush");
        platform.Margin = new(12, 3, 0, 0);
        Add(bar, platform, 1);
        connection.Children.Add(bar);
        if(hideAccountDetails)connection.Children.Add(Text("已隐藏账号、登录位置标签、角色与存档编号。官方网页和本地档案名仍可见。",12,false,"MutedBrush"));
        connection.Children.Add(WebLoginControls(s));
        if (!s.Authenticated) connection.Children.Add(Text("在 4399 官方网页完成登录，点击「授权并读取存档」即可获取角色列表。", 12, false, "MutedBrush"));
        if (s.Issue is not null || s.Authenticated || s.Busy || connectionHint != "登录后可查看游戏存档。")
        {
            var hint = Text(connectionHint, 12, false, s.Issue is null ? "MutedBrush" : "ErrorBrush");
            if (!s.Authenticated) hint.Margin = new(0, 6, 0, 0);
            connection.Children.Add(hint);
        }
        var actions = new WrapPanel { Margin = new(0, 18, 0, 0) };
        var connect = AccountAction(s.Authenticated ? "重新登录" : "登录官方账号", LoginOfficialAsync);
        connect.Style = Resource<Style>("PrimaryButton");
        connect.IsEnabled = !s.Busy && !readingResources && !materialTrialActive; actions.Children.Add(connect);
        var refresh = AccountAction("刷新存档列表", () => accountSession.LoadSavesAsync()); refresh.IsEnabled = s.Authenticated && !s.Busy && !readingResources && !materialTrialActive && s.SelectedSave==null; actions.Children.Add(refresh);
        var update = AccountAction("更新账号信息", () => accountSession.RefreshAsync());
        update.IsEnabled=refresh.IsEnabled;
        update.ToolTip="在选档页重新连接并读取账号和最新存档列表。进入存档后请先退出存档。";
        ToolTipService.SetShowOnDisabled(update,true);
        actions.Children.Add(update);
        if (s.Busy) actions.Children.Add(Button("取消", accountSession.Cancel));
        else if (s.Authenticated) { var logout = AccountAction("断开游戏连接", () => accountSession.LogoutAsync()); logout.IsEnabled = !materialTrialActive && !readingResources; actions.Children.Add(logout); }
        if (s.SelectedSave is not null)
        {
            var sync = AccountAction(readingResources ? "正在同步资源…" : "同步存档资源", () => ReadGameResourcesAsync(true)); sync.IsEnabled = !s.Busy && !readingResources && !materialTrialActive; actions.Children.Add(sync);
            var leave=AccountAction("退出存档",LeaveCurrentSaveAsync);
            leave.IsEnabled=sync.IsEnabled;
            if (!readOnlyUseBuild) actions.Children.Add(leave);
        }
        connection.Children.Add(actions);
        var card = Card(connection); card.Margin = new(0, 0, 0, 16); stack.Children.Add(card);
        var saves = new StackPanel();
        var savesTitle = Text("游戏存档", 16, true);
        savesTitle.Margin = new Thickness(0, 0, 0, 5);
        saves.Children.Add(savesTitle);
        var syncNote = Text("进入存档后自动同步资源。创建或删除前请退出存档并显示账号信息。", 12, false, "MutedBrush");
        syncNote.Margin = new(0, 0, 0, 14);
        saves.Children.Add(syncNote);
        var inactive=s.SavesStatus==AccountSaveListStatus.Loaded
            ? (sampleSlots??accountAdapter.UnavailableSlots(s.Account)) : Array.Empty<UnavailableSaveSlot>();
        if(s.Saves.Count>0 || inactive.Count>0)saves.Children.Add(Divider(0,4));
        if (s.SavesStatus == AccountSaveListStatus.Loaded && s.Saves.Count == 0) saves.Children.Add(Text("当前账号下未发现可进入的游戏存档。", 13, false, "MutedBrush"));
        else if (s.Saves.Count == 0) saves.Children.Add(Text(s.Busy ? "正在读取，请稍候…" : s.Authenticated ? "请刷新存档列表。" : "尚未连接账号，登录后将在此列出可选角色与槽位。", 13, false, "MutedBrush"));
        var choices=s.Saves.ToDictionary(entry=>entry.Slot);
        var unavailable=inactive.ToDictionary(entry=>entry.Slot);
        foreach(int number in choices.Keys.Union(unavailable.Keys).Order())
        {
            if(!choices.TryGetValue(number,out var save))
            {
                var missing=unavailable[number];
                var line=new WrapPanel {Margin=new(12,10,12,10)};
                line.Children.Add(NeutralPill(MonoText($"槽位 {number}",12,true)));
                var note=Text(missing.Empty ? "此位置无存档数据" : "此存档暂不可进入",13,false,"MutedBrush");
                note.Margin=new(14,0,0,0);
                note.VerticalAlignment=VerticalAlignment.Center;
                line.Children.Add(note);
                if(missing.Empty && !readOnlyUseBuild)
                {
                    var create=Button("创建存档…",()=>{});
                    create.Margin=new(18,0,0,0);
                    create.Padding=new(10,4,10,4);
                    var ticket=accountAdapter.SlotTicket(s.Account,number,true);
                    create.IsEnabled=CanEditSlot(s) && ticket!=null;
                    create.Click+=async (_,_)=>await EditSlotAsync(s,number,null,ticket);
                    line.Children.Add(create);
                    var menu=new ContextMenu();
                    var add=new MenuItem {Header="创建存档…",IsEnabled=create.IsEnabled};
                    add.Click+=async (_,_)=>await EditSlotAsync(s,number,null,ticket);
                    menu.Items.Add(add);
                    line.ContextMenu=menu;
                }
                saves.Children.Add(line);
                continue;
            }
            bool current = s.SelectedSave?.Key == save.Key;
            var row = Columns(GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto);
            var slot = NeutralPill(MonoText("槽位 " + save.Slot, 12, true));
            slot.Margin = new(0, 0, 14, 0);
            Add(row, slot, 0);
            var labels = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            var character = Text(IdentityLabel(save.CharacterName), 15, true);
            IdentityShortcut(character);
            character.Margin = new(0, 0, 12, 0);
            labels.Children.Add(character);
            if (save.Level is int level) labels.Children.Add(Pill(MonoText("等级 " + level, 12, true, "AccentBrush")));
            var identity=new StackPanel {VerticalAlignment=VerticalAlignment.Center};
            identity.Children.Add(labels);
            identity.ToolTip=hideAccountDetails?null:"原版「最后登陆时间」取自此存档的上次退出记录。本机最近进入只统计本助手确认进入的时间。";
            string last=save.LastLogout is {} time ? time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "未读取";
            identity.Children.Add(MonoText(hideAccountDetails?"存档 ID 已隐藏":$"存档 ID {save.Key.SaveId} · 上次退出 {last}",12,false,"MutedBrush"));
            string entry=SaveEntryHistory.Last(store.DirectoryPath,save.Key)?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "暂无记录";
            if(!hideAccountDetails)identity.Children.Add(MonoText($"本机最近进入 {entry}",12,false,"MutedBrush"));
            Add(row, identity, 1);
            var select = AccountAction(current ? "已进入" : s.PendingSave == save.Key ? "正在进入…" : "进入此存档", () => SelectOfficialSaveAsync(save.Key));
            select.IsEnabled = !s.Busy && !readingResources && !materialTrialActive && s.SavesStatus == AccountSaveListStatus.Loaded && !current;
            select.VerticalAlignment = VerticalAlignment.Center;
            select.Style = Resource<Style>("AccentTintButton");
            if (current)
            {
                select.Opacity = 1;
                select.SetResourceReference(Control.BackgroundProperty, "SuccessTintBrush");
                select.SetResourceReference(Control.ForegroundProperty, "SuccessBrush");
                select.BorderThickness = new(0);
            }
            select.MinWidth = 100;
            select.Margin = new(0);
            Add(row, select, 2);
            var saveCard = new Border { Child = row, CornerRadius = new(6), Padding = new(12, 10, 12, 10), Margin = new(0, 5, 0, 0) };
            saveCard.SetResourceReference(Border.BackgroundProperty, current ? "SelectedBrush" : "CanvasBrush");
            if(!readOnlyUseBuild)
            {
                var menu=new ContextMenu();
                var ticket=accountAdapter.SlotTicket(s.Account,number,false);
                var remove=new MenuItem {Header="删除存档…",IsEnabled=CanEditSlot(s) && ticket!=null};
                remove.Click+=async (_,_)=>await EditSlotAsync(s,number,save,ticket);
                menu.Items.Add(remove);
                if(!remove.IsEnabled)menu.Items.Add(new MenuItem {IsEnabled=false,Header=hideAccountDetails ?
                    "请先显示账号信息" : s.SelectedSave!=null ? "请先退出当前存档" : "请刷新列表或在游戏中核对存档保护"});
                saveCard.ContextMenu=menu;
            }
            saves.Children.Add(saveCard);
        }
        stack.Children.Add(Card(saves));
        var diagnostic = new StackPanel { Margin = new(0, 12, 0, 0) };
        diagnostic.Children.Add(Text("网页阶段：" + officialLogin.Snapshot.Phase + "\n游戏阶段：" + s.Phase + "\n诊断代码：" + accountAdapter.DiagnosticCode + "\n连接错误代码：" + (accountAdapter.BackendErrorCode ?? "—") + "\n可用存档数：" + s.Saves.Count, 11, false, "MutedBrush"));
        var path = MonoInput(ConnectionDiagnosticPath);
        path.IsReadOnly = true;
        path.Margin = new(0, 10, 0, 0);
        diagnostic.Children.Add(path);
        stack.Children.Add(new Expander { Header = "登录诊断", Content = diagnostic, Margin = new(0, 18, 0, 0) });
        Add(root, Scroll(stack), 0, 1);
    }
    private void WriteConnectionDiagnostic()
    {
        var value = new { version = "0.16-pet-mount", observedAt = DateTimeOffset.UtcNow, code = accountAdapter.DiagnosticCode, backendCode = accountAdapter.BackendErrorCode,
            platformPhase = officialLogin.Snapshot.Phase.ToString(), platformError = officialLogin.Snapshot.ErrorCode?.ToString(),
            platformLoggedIn = officialLogin.Snapshot.PlatformLoggedIn, phase = AccountState.Phase.ToString(),
            savesStatus = AccountState.SavesStatus.ToString(), saveCount = AccountState.Saves.Count,
            selectedConfirmed = AccountState.SelectedSave is not null, realTaskExecutionAvailable = AccountState.SelectedSave is not null, dailyClaimBindings = 7,
            singleMaterialTrialImplemented = true, materialTrialActive,
            resourceFieldCount = AccountState.Resources?.Observations.Count ?? 0, quotaCount = resourceReadback?.Quotas.Count ?? 0,
            resourceObservedAt = resourceReadback?.ObservedAt };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConnectionDiagnosticPath)!);
            File.WriteAllText(ConnectionDiagnosticPath + ".tmp", JsonSerializer.Serialize(value, JsonFormat.Options));
            File.Move(ConnectionDiagnosticPath + ".tmp", ConnectionDiagnosticPath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}


