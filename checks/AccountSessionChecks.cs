using System.Text.Json;
using DreamAssistant.Core;

public static class AccountSessionChecks
{
    public static void Run(Catalog catalog, Action<string, Action> check)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        void AsyncCheck(string name, Func<Task> action) => check(name, () => action().GetAwaiter().GetResult());

        AsyncCheck("scene_failure_clears_only_selected_role_and_keeps_signed_in_save_list",async()=>
        {
            var adapter=new TestAdapter();using var session=new AccountSessionCoordinator(adapter);
            await session.LoginAsync();await session.SelectSaveAsync(adapter.Saves[0].Key);
            var context=session.Snapshot.ResourceContext!;var count=session.Snapshot.Saves.Count;
            Require(session.TryClearSelectedSave(context),"scene was not invalidated");
            Require(session.Snapshot.Authenticated && session.Snapshot.Phase==AccountSessionPhase.SignedIn && session.Snapshot.Saves.Count==count && session.Snapshot.ResourceContext is null,"scene failure signed out account");
            Require(!session.TryClearSelectedSave(context),"old scene context reused");
            await session.SelectSaveAsync(adapter.Saves[0].Key);
            Require(session.Snapshot.SelectedSave?.Key==adapter.Saves[0].Key,"could not reenter without login");
        });

        AsyncCheck("account_login_reads_true_list_and_distinguishes_same_names", async () =>
        {
            var adapter = new TestAdapter();
            var otherServer = Save(adapter.Account, "server-b", "save-a", 1);
            var source = new List<GameSaveDescriptor> { adapter.Saves[0], otherServer };
            adapter.ReadSaves = (_, _) => Task.FromResult<IReadOnlyList<GameSaveDescriptor>>(source);
            using var session = new AccountSessionCoordinator(adapter);
            Require(session.Snapshot.SavesStatus == AccountSaveListStatus.Unknown, "unknown list became empty success");
            await session.LoginAsync();
            Require(session.Snapshot.Phase == AccountSessionPhase.SignedIn && session.Snapshot.SavesStatus == AccountSaveListStatus.Loaded, "login/list chain incomplete");
            source.Clear();
            Require(session.Snapshot.Saves.Count == 2 && session.Snapshot.Saves.Select(save => save.CharacterName).Distinct().Count() == 1, "list was mutable or fixture names differ");
            GameSaveKey? invoked = null;
            adapter.Select = (_, key, _) => { invoked = key; return Task.FromResult(otherServer); };
            await session.SelectSaveAsync(otherServer.Key);
            Require(invoked == otherServer.Key && session.Snapshot.SelectedSave?.Key.ServerId == "server-b", "selection used character name or slot instead of full identity");
        });

        AsyncCheck("account_empty_list_is_distinct_from_unreadable_list", async () =>
        {
            var adapter = new TestAdapter { ReadSaves = (_, _) => Task.FromResult<IReadOnlyList<GameSaveDescriptor>>(Array.Empty<GameSaveDescriptor>()) };
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            Require(session.Snapshot.Authenticated && session.Snapshot.SavesStatus == AccountSaveListStatus.Loaded && session.Snapshot.Saves.Count == 0, "empty successful list rejected");
            adapter.ReadSaves = (_, _) => throw new IOException("secret-cookie=never-copy-this");
            await session.LoadSavesAsync();
            Require(session.Snapshot.Phase == AccountSessionPhase.Error && session.Snapshot.SavesStatus == AccountSaveListStatus.Failed, "failure presented as empty success");
            Require(!JsonSerializer.Serialize(session.Snapshot).Contains("never-copy-this", StringComparison.Ordinal), "adapter exception leaked into snapshot");
        });

        AsyncCheck("account_ignored_cancel_old_login_cannot_replace_new_account", async () =>
        {
            var adapter = new TestAdapter();
            var first = Pending<GameAccountIdentity>();
            var accountB = new GameAccountIdentity("official", "account-b", "B");
            int calls = 0;
            adapter.Login = _ => ++calls == 1 ? first.Task : Task.FromResult(accountB);
            adapter.ReadSaves = (account, _) => Task.FromResult<IReadOnlyList<GameSaveDescriptor>>([Save(account, "server-a", "save-a", 1)]);
            using var session = new AccountSessionCoordinator(adapter);
            var oldLogin = session.LoginAsync();
            await session.LoginAsync();
            await oldLogin.WaitAsync(TimeSpan.FromSeconds(2));
            var expected = session.Snapshot;
            first.SetResult(adapter.Account);
            Require(session.Snapshot.Account == accountB && session.Snapshot == expected, "late login replaced newer identity");
        });

        AsyncCheck("account_ignored_cancel_old_list_cannot_replace_new_list", async () =>
        {
            var adapter = new TestAdapter();
            var delayed = Pending<IReadOnlyList<GameSaveDescriptor>>();
            var accountB = new GameAccountIdentity("official", "account-b", "B");
            int logins = 0;
            adapter.Login = _ => Task.FromResult(++logins == 1 ? adapter.Account : accountB);
            adapter.ReadSaves = (account, _) => account == adapter.Account ? delayed.Task : Task.FromResult<IReadOnlyList<GameSaveDescriptor>>([Save(account, "server-b", "save-b", 2)]);
            using var session = new AccountSessionCoordinator(adapter);
            var old = session.LoginAsync();
            await session.LoginAsync();
            await old.WaitAsync(TimeSpan.FromSeconds(2));
            delayed.SetResult(adapter.Saves);
            Require(session.Snapshot.Account == accountB && session.Snapshot.Saves.Single().Key.SaveId == "save-b", "old list crossed account boundary");
        });

        AsyncCheck("account_ignored_cancel_old_selection_cannot_replace_new_save", async () =>
        {
            var adapter = new TestAdapter();
            var delayed = Pending<GameSaveDescriptor>();
            adapter.Select = (_, key, _) => key == adapter.Saves[0].Key ? delayed.Task : Task.FromResult(adapter.Saves[1]);
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            var old = session.SelectSaveAsync(adapter.Saves[0].Key);
            await session.SelectSaveAsync(adapter.Saves[1].Key);
            await old.WaitAsync(TimeSpan.FromSeconds(2));
            var expectedContext = session.Snapshot.ResourceContext;
            delayed.SetResult(adapter.Saves[0]);
            Require(session.Snapshot.SelectedSave == adapter.Saves[1] && session.Snapshot.ResourceContext == expectedContext, "late selection overwrote newer save");
        });

        AsyncCheck("account_failed_switch_clears_old_save_and_resource_scope", async () =>
        {
            var adapter = new TestAdapter();
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            await session.SelectSaveAsync(adapter.Saves[0].Key);
            var context = session.Snapshot.ResourceContext!;
            Require(session.TryUpdateResources(context, Balances(100)), "current resources rejected");
            adapter.Select = (_, _, _) => throw new IOException("selection failure");
            await session.SelectSaveAsync(adapter.Saves[1].Key);
            Require(session.Snapshot.SelectedSave is null && session.Snapshot.ResourceContext is null && session.Snapshot.Resources is null, "failed switch retained previous game save");
            Require(session.Snapshot.Issue?.Code == AccountSessionErrorCode.SelectionFailed && !session.TryUpdateResources(context, Balances(200)), "old resources were accepted after failed switch");
        });

        AsyncCheck("account_external_cancel_completes_when_adapter_ignores_token", async () =>
        {
            var adapter = new TestAdapter();
            var delayed = Pending<GameSaveDescriptor>();
            adapter.Select = (_, _, _) => delayed.Task;
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            using var cancellation = new CancellationTokenSource();
            var selection = session.SelectSaveAsync(adapter.Saves[0].Key, cancellation.Token);
            cancellation.Cancel();
            await selection.WaitAsync(TimeSpan.FromSeconds(2));
            Require(session.Snapshot.Phase == AccountSessionPhase.Cancelled && session.Snapshot.Issue?.Code == AccountSessionErrorCode.Cancelled && session.Snapshot.SelectedSave is null, "cancel did not end UI operation");
            delayed.SetResult(adapter.Saves[0]);
            Require(session.Snapshot.SelectedSave is null, "cancelled adapter result authenticated a save");
        });

        AsyncCheck("account_explicit_cancel_invalidates_selected_context", async () =>
        {
            var adapter = new TestAdapter();
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            await session.SelectSaveAsync(adapter.Saves[0].Key);
            var context = session.Snapshot.ResourceContext!;
            session.Cancel();
            Require(session.Snapshot.Phase == AccountSessionPhase.Cancelled && session.Snapshot.SelectedSave is null && !session.TryUpdateResources(context, Balances(100)), "cancel retained execution context");
        });

        AsyncCheck("account_logout_revokes_local_identity_before_remote_completion", async () =>
        {
            var adapter = new TestAdapter();
            var delayed = Pending<bool>();
            adapter.Logout = async _ => { await delayed.Task; };
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            await session.SelectSaveAsync(adapter.Saves[0].Key);
            var context = session.Snapshot.ResourceContext!;
            var logout = session.LogoutAsync();
            Require(session.Snapshot.Phase == AccountSessionPhase.SigningOut && !session.Snapshot.Authenticated && session.Snapshot.Saves.Count == 0 && !session.TryUpdateResources(context, Balances(100)), "logout did not revoke context immediately");
            delayed.SetResult(true);
            await logout;
            Require(session.Snapshot.Phase == AccountSessionPhase.SignedOut && session.Snapshot.ResourceContext is null, "logout result restored session");
        });

        AsyncCheck("account_logout_rejects_ignored_cancel_refresh_result", async () =>
        {
            var adapter = new TestAdapter();
            var delayed = Pending<GameAccountReadback?>();
            adapter.Refresh = (_, _) => delayed.Task;
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            var old = session.RefreshAsync();
            await session.LogoutAsync();
            await old.WaitAsync(TimeSpan.FromSeconds(2));
            delayed.SetResult(new(adapter.Account, adapter.Saves[0]));
            Require(!session.Snapshot.Authenticated && session.Snapshot.Phase == AccountSessionPhase.SignedOut, "late refresh resurrected logged-out identity");
        });

        AsyncCheck("account_refresh_expiration_clears_list_save_and_resources", async () =>
        {
            var adapter = new TestAdapter { Refresh = (_, _) => Task.FromResult<GameAccountReadback?>(null) };
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            await session.SelectSaveAsync(adapter.Saves[0].Key);
            var context = session.Snapshot.ResourceContext!;
            await session.RefreshAsync();
            Require(session.Snapshot.Phase == AccountSessionPhase.Expired && !session.Snapshot.Authenticated && session.Snapshot.SavesStatus == AccountSaveListStatus.Unknown && !session.TryUpdateResources(context, Balances(100)), "expired session retained verified context");
        });

        AsyncCheck("account_refresh_tracks_actual_account_and_never_reuses_old_balances", async () =>
        {
            var adapter = new TestAdapter();
            var accountB = new GameAccountIdentity("official", "account-b", "B");
            var saveB = Save(accountB, "server-a", "save-a", 1);
            adapter.Refresh = (_, _) => Task.FromResult<GameAccountReadback?>(new(accountB, saveB));
            adapter.ReadSaves = (account, _) => Task.FromResult<IReadOnlyList<GameSaveDescriptor>>(account == accountB ? [saveB] : adapter.Saves);
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            await session.SelectSaveAsync(adapter.Saves[0].Key);
            var oldContext = session.Snapshot.ResourceContext!;
            await session.RefreshAsync();
            Require(session.Snapshot.Account == accountB && session.Snapshot.SelectedSave == saveB && session.Snapshot.Resources is null, "refresh reused previous account");
            Require(session.Snapshot.ResourceContext?.Epoch != oldContext.Epoch && !session.TryUpdateResources(oldContext, Balances(100)), "resource context crossed account refresh");
        });

        AsyncCheck("account_same_save_new_epoch_rejects_old_resource_read_and_copies_balances", async () =>
        {
            var adapter = new TestAdapter();
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            await session.SelectSaveAsync(adapter.Saves[0].Key);
            var oldContext = session.Snapshot.ResourceContext!;
            await session.SelectSaveAsync(adapter.Saves[0].Key);
            var context = session.Snapshot.ResourceContext!;
            Require(context.Save == oldContext.Save && context.Epoch != oldContext.Epoch && !session.TryUpdateResources(oldContext, Balances(300)), "same save reused stale epoch");
            var balances = Balances(100);
            Require(session.TryUpdateResources(context, balances), "valid resource read rejected");
            balances["stamina"] = new(900, DateTimeOffset.UtcNow);
            Require(session.Snapshot.Resources?.Observations["stamina"].Available == 100, "caller mutated captured resource snapshot");
        });

        AsyncCheck("account_foreign_or_mismatched_selection_readback_is_rejected", async () =>
        {
            var adapter = new TestAdapter();
            adapter.Select = (_, _, _) => Task.FromResult(adapter.Saves[1]);
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            await session.SelectSaveAsync(adapter.Saves[0].Key);
            Require(session.Snapshot.Issue?.Code == AccountSessionErrorCode.InvalidResponse && session.Snapshot.SelectedSave is null, "unconfirmed selection accepted");
            var foreign = Save(new("official", "foreign", "Foreign"), "server-a", "save-a", 1);
            adapter.ReadSaves = (_, _) => Task.FromResult<IReadOnlyList<GameSaveDescriptor>>([foreign]);
            await session.LoadSavesAsync();
            Require(session.Snapshot.SavesStatus == AccountSaveListStatus.Failed && session.Snapshot.Saves.Count == 0, "foreign save entered current account list");
        });

        AsyncCheck("account_duplicate_identity_is_invalid_but_duplicate_name_is_supported", async () =>
        {
            var adapter = new TestAdapter();
            adapter.ReadSaves = (_, _) => Task.FromResult<IReadOnlyList<GameSaveDescriptor>>([adapter.Saves[0], adapter.Saves[0]]);
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            Require(session.Snapshot.Issue?.Code == AccountSessionErrorCode.InvalidResponse && session.Snapshot.SavesStatus == AccountSaveListStatus.Failed, "duplicate save identity accepted");
        });

        AsyncCheck("account_dispose_invalidates_pending_adapter_response", async () =>
        {
            var adapter = new TestAdapter();
            var delayed = Pending<GameAccountIdentity>();
            adapter.Login = _ => delayed.Task;
            var session = new AccountSessionCoordinator(adapter);
            var login = session.LoginAsync();
            session.Dispose();
            await login.WaitAsync(TimeSpan.FromSeconds(2));
            delayed.SetResult(adapter.Account);
            Require(!session.Snapshot.Authenticated && session.Snapshot.Phase == AccountSessionPhase.SignedOut, "disposed session received late identity");
        });

        AsyncCheck("account_observer_failures_do_not_interrupt_login_cancel_or_dispose", async () =>
        {
            var adapter = new TestAdapter();
            var delayed = Pending<GameSaveDescriptor>();
            var session = new AccountSessionCoordinator(adapter);
            var observed = new List<AccountSessionSnapshot>();
            session.SnapshotChanged += _ => throw new InvalidOperationException("synthetic observer failure");
            session.SnapshotChanged += observed.Add;
            try
            {
                await session.LoginAsync();
                Require(session.Snapshot.Phase == AccountSessionPhase.SignedIn
                    && observed.Last().Phase == AccountSessionPhase.SignedIn, "observer broke login or blocked later subscribers");
                adapter.Select = (_, _, _) => delayed.Task;
                using var cancellation = new CancellationTokenSource();
                var selection = session.SelectSaveAsync(adapter.Saves[0].Key, cancellation.Token);
                cancellation.Cancel();
                await selection.WaitAsync(TimeSpan.FromSeconds(2));
                Require(session.Snapshot.Phase == AccountSessionPhase.Cancelled
                    && observed.Last().Phase == AccountSessionPhase.Cancelled, "observer escaped the cancellation callback");
                session.Dispose();
                Require(!session.Snapshot.Authenticated && observed.Last().Phase == AccountSessionPhase.SignedOut,
                    "observer prevented disposal or its remaining notifications");
                delayed.SetResult(adapter.Saves[0]);
                Require(!session.Snapshot.Authenticated, "late result restored disposed state");
            }
            finally { session.Dispose(); }
        });

        AsyncCheck("account_adapter_timeouts_are_reported_for_every_operation", async () =>
        {
            var adapter = new TestAdapter { Login = _ => throw new TimeoutException("private login diagnostic") };
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            Require(session.Snapshot.Issue?.Code == AccountSessionErrorCode.TimedOut && !session.Snapshot.Authenticated,
                "login timeout became a generic login failure");
            adapter.Login = null;
            await session.LoginAsync();
            adapter.ReadSaves = (_, _) => throw new TimeoutException("private list diagnostic");
            await session.LoadSavesAsync();
            Require(session.Snapshot.Issue?.Code == AccountSessionErrorCode.TimedOut
                && session.Snapshot.SavesStatus == AccountSaveListStatus.Failed, "list timeout became empty success or generic failure");
            adapter.ReadSaves = null;
            await session.LoadSavesAsync();
            adapter.Select = (_, _, _) => throw new TimeoutException("private selection diagnostic");
            await session.SelectSaveAsync(adapter.Saves[0].Key);
            Require(session.Snapshot.Issue?.Code == AccountSessionErrorCode.TimedOut && session.Snapshot.SelectedSave is null,
                "selection timeout retained a save or lost its error code");
            adapter.Refresh = (_, _) => throw new TimeoutException("private refresh diagnostic");
            await session.RefreshAsync();
            Require(session.Snapshot.Issue?.Code == AccountSessionErrorCode.TimedOut && session.Snapshot.Authenticated
                && session.Snapshot.SavesStatus == AccountSaveListStatus.Failed, "refresh timeout expired the account or lost its error code");
            adapter.Logout = _ => throw new TimeoutException("private logout diagnostic");
            await session.LogoutAsync();
            Require(session.Snapshot.Issue?.Code == AccountSessionErrorCode.TimedOut && !session.Snapshot.Authenticated,
                "logout timeout retained local identity or lost its error code");
            Require(!JsonSerializer.Serialize(session.Snapshot).Contains("private", StringComparison.Ordinal), "timeout diagnostic leaked into public snapshot");
        });

        AsyncCheck("account_refresh_read_failure_is_not_expiration", async () =>
        {
            var adapter = new TestAdapter();
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            await session.SelectSaveAsync(adapter.Saves[0].Key);
            var previousContext = session.Snapshot.ResourceContext!;
            adapter.Refresh = (_, _) => throw new InvalidOperationException("synthetic temporary read failure");
            await session.RefreshAsync();
            Require(session.Snapshot.Account == adapter.Account && session.Snapshot.Phase == AccountSessionPhase.Error
                && session.Snapshot.Issue?.Code == AccountSessionErrorCode.RefreshFailed,
                "temporary refresh read failure became an expired or signed-out account");
            Require(session.Snapshot.SelectedSave is null && session.Snapshot.SavesStatus == AccountSaveListStatus.Failed
                && !session.TryUpdateResources(previousContext, Balances(100)), "failed refresh retained verified save context");
        });

        AsyncCheck("account_runtime_session_does_not_enter_configuration_export", async () =>
        {
            var adapter = new TestAdapter { Account = new("official", "runtime-account-marker", "Runtime") };
            adapter.ReadSaves = (account, _) => Task.FromResult<IReadOnlyList<GameSaveDescriptor>>([Save(account, "server-a", "runtime-save-marker", 1)]);
            using var session = new AccountSessionCoordinator(adapter);
            await session.LoginAsync();
            await session.SelectSaveAsync(session.Snapshot.Saves[0].Key);
            var state = WorkspaceState.Create(catalog);
            var workspace = JsonSerializer.Serialize(state, JsonFormat.Options);
            var plan = JsonSerializer.Serialize(state.ActivePlan, JsonFormat.Options);
            Require(!workspace.Contains("runtime-account-marker", StringComparison.Ordinal) && !plan.Contains("runtime-save-marker", StringComparison.Ordinal), "runtime identity entered serializable configuration");
        });
    }

    // Bind only the adapter's pure validator. These checks never construct the adapter,
    // enumerate a window, invoke the application entry point, or send native messages.
    public static void RunLegacyWindowSnapshotValidation(
        Func<LegacyUiProjectionInput, LegacyUiProjectionInput, LegacyUiProjectionResult> validate,
        Action<string, Action> check)
    {
        ArgumentNullException.ThrowIfNull(validate);
        ArgumentNullException.ThrowIfNull(check);
        LegacyUiSaveRow Row(int index, string id, string title) => new(index, [id, title, "2026-10-26 10:00:00"]);
        LegacyUiProjectionInput Input(params LegacyUiSaveRow[] rows) => new("synthetic-window",
            "当前登录4399UID：123", ["ID", "存档标题", "最后登录时间"], rows);
        void Reject(LegacyUiProjectionInput first, LegacyUiProjectionInput second, string expectedCode = "SaveListUnreadable")
        {
            try { validate(first, second); }
            catch (Exception exception) when (exception.GetType().Name == "BridgeReadException")
            {
                Require(exception.GetType().GetProperty("Code")?.GetValue(exception)?.ToString() == expectedCode,
                    "bridge rejected synthetic evidence with the wrong diagnostic");
                return;
            }
            throw new InvalidOperationException("Bridge accepted incomplete or changing synthetic list evidence.");
        }

        check("legacy_window_stable_rows_and_explicit_empty_slots_are_accepted", () =>
        {
            var input = Input(Row(0, "1", "同名角色"), Row(1, "2", "此位置无存档数据"), Row(2, "3", "同名角色"));
            var result = validate(input, input);
            Require(result.Saves.Count == 2 && result.Saves[0].Key != result.Saves[1].Key,
                "stable nonempty rows were lost or same-name saves merged");
            input = Input(Row(0, "1", "此位置无存档数据"), Row(1, "2", "空槽"));
            Require(validate(input, input).Saves.Count == 0, "explicitly empty slots were rejected");
        });
        check("legacy_window_same_count_reorder_or_cell_change_is_rejected", () =>
        {
            var first = Input(Row(0, "1", "悟空"), Row(1, "2", "三藏"));
            Reject(first, Input(Row(0, "2", "三藏"), Row(1, "1", "悟空")));
            Reject(first, Input(Row(0, "1", "新角色"), Row(1, "2", "三藏")));
        });
        check("legacy_window_header_and_account_changes_are_rejected", () =>
        {
            var first = Input(Row(0, "1", "悟空"));
            Reject(first, first with { Headers = ["存档标题", "ID", "最后登录时间"] });
            Reject(first, first with { PublicAccountLabel = "当前登录4399UID：456" }, "AccountChanged");
        });
        check("legacy_window_unanchored_zero_rows_are_not_empty_success", () =>
        {
            var input = Input();
            Reject(input, input);
        });
        check("legacy_window_loading_invalid_and_ambiguous_rows_are_not_partial_success", () =>
        {
            foreach (var input in new[]
            {
                Input(Row(0, "1", "加载中...")),
                Input(Row(0, "-1", "悟空")),
                Input(Row(0, "1", "")),
                Input(Row(0, "1", "--")),
                Input(Row(0, "1", "悟空"), Row(1, "2", "正在获取...")),
                Input(Row(0, "1", "悟空"), Row(1, "1", "三藏")),
                Input(new LegacyUiSaveRow(0, ["1", "悟空"]))
            }) Reject(input, input);
        });
    }

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static TaskCompletionSource<T> Pending<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Dictionary<string, ResourceObservation> Balances(int amount) => new() { ["stamina"] = new(amount, DateTimeOffset.UtcNow) };
    private static GameSaveDescriptor Save(GameAccountIdentity account, string server, string id, int slot)
        => new(new(account.ProviderId, account.AccountId, server, id), slot, "同名角色", 50);

    // This synthetic adapter is private to the test assembly and never contacts a game.
    private sealed class TestAdapter : IGameAccountAdapter
    {
        public bool Available => true;
        public string DisplayName => "Synthetic test adapter";
        public GameAccountIdentity Account { get; set; } = new("official", "account-a", "A");
        public IReadOnlyList<GameSaveDescriptor> Saves { get; }
        public Func<CancellationToken, Task<GameAccountIdentity>>? Login { get; set; }
        public Func<GameAccountIdentity, CancellationToken, Task<IReadOnlyList<GameSaveDescriptor>>>? ReadSaves { get; set; }
        public Func<GameAccountIdentity, GameSaveKey, CancellationToken, Task<GameSaveDescriptor>>? Select { get; set; }
        public Func<GameAccountIdentity, CancellationToken, Task<GameAccountReadback?>>? Refresh { get; set; }
        public Func<CancellationToken, Task>? Logout { get; set; }

        public TestAdapter() { Saves = [Save(Account, "server-a", "save-a", 1), Save(Account, "server-a", "save-b", 2)]; }
        public Task<GameAccountIdentity> LoginAsync(CancellationToken cancellationToken) => Login?.Invoke(cancellationToken) ?? Task.FromResult(Account);
        public Task<IReadOnlyList<GameSaveDescriptor>> GetSavesAsync(GameAccountIdentity account, CancellationToken cancellationToken) => ReadSaves?.Invoke(account, cancellationToken) ?? Task.FromResult(Saves);
        public Task<GameSaveDescriptor> SelectSaveAsync(GameAccountIdentity account, GameSaveKey save, CancellationToken cancellationToken) => Select?.Invoke(account, save, cancellationToken) ?? Task.FromResult(Saves.Single(candidate => candidate.Key == save));
        public Task<GameAccountReadback?> RefreshAsync(GameAccountIdentity account, CancellationToken cancellationToken) => Refresh?.Invoke(account, cancellationToken) ?? Task.FromResult<GameAccountReadback?>(new(Account, null));
        public Task LogoutAsync(CancellationToken cancellationToken) => Logout?.Invoke(cancellationToken) ?? Task.CompletedTask;
    }
}
