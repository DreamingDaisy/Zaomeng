using System.Collections.ObjectModel;

namespace DreamAssistant.Core;

// These are display/identity DTOs, never containers for passwords, cookies or bearer tokens.
public sealed record GameAccountIdentity(string ProviderId, string AccountId, string DisplayName);
public sealed record GameSaveKey(string ProviderId, string AccountId, string ServerId, string SaveId);
public sealed record UnavailableSaveSlot(int Slot,bool Empty);
public sealed record GameSaveDescriptor(GameSaveKey Key, int Slot, string CharacterName, int? Level = null, DateTimeOffset? LastLogout = null);
public sealed record GameAccountReadback(GameAccountIdentity Account, GameSaveDescriptor? SelectedSave);
public sealed record GameResourceContext(GameSaveKey Save, long Epoch);

public enum AccountSessionPhase
{
    Unavailable, SignedOut, SigningIn, SignedIn, LoadingSaves, SelectingSave,
    SaveSelected, Refreshing, SigningOut, Cancelled, Expired, Error
}

public enum AccountSaveListStatus { Unknown, Loaded, Failed }
public enum AccountSessionErrorCode { Unavailable, LoginFailed, SaveListFailed, SelectionFailed, RefreshFailed, LogoutFailed, InvalidResponse, SessionExpired, Cancelled, TimedOut }

public sealed record AccountSessionIssue(AccountSessionErrorCode Code)
{
    public string Message => Code switch
    {
        AccountSessionErrorCode.Unavailable => "账号适配器当前不可用。",
        AccountSessionErrorCode.LoginFailed => "未能完成登录，请在正常登录界面重试。",
        AccountSessionErrorCode.SaveListFailed => "未能读取存档列表，请重试。",
        AccountSessionErrorCode.SelectionFailed => "未能确认所选存档，请重新选择。",
        AccountSessionErrorCode.RefreshFailed => "未能确认当前游戏会话，请刷新或重新登录。",
        AccountSessionErrorCode.LogoutFailed => "助手已断开。游戏端退出结果未确认。",
        AccountSessionErrorCode.InvalidResponse => "游戏来源返回的账号或存档信息不一致，请重新读取。",
        AccountSessionErrorCode.SessionExpired => "游戏会话已失效，请重新登录。",
        AccountSessionErrorCode.TimedOut => "操作超时，当前存档需要重新确认。",
        _ => "操作已取消，当前存档需要重新确认。"
    };
}

public sealed class GameAccountSessionExpiredException() : Exception("Game session expired.");

public sealed class GameResourceSnapshot
{
    public GameResourceContext Context { get; }
    public IReadOnlyDictionary<string, ResourceObservation> Observations { get; }

    public GameResourceSnapshot(GameResourceContext context, IReadOnlyDictionary<string, ResourceObservation> observations)
    {
        Context = context;
        Observations = new ReadOnlyDictionary<string, ResourceObservation>(observations.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal));
    }
}

public sealed record AccountSessionSnapshot(
    long Revision,
    long Epoch,
    AccountSessionPhase Phase,
    GameAccountIdentity? Account,
    AccountSaveListStatus SavesStatus,
    IReadOnlyList<GameSaveDescriptor> Saves,
    GameSaveDescriptor? SelectedSave,
    GameSaveKey? PendingSave,
    DateTimeOffset? ObservedAt,
    AccountSessionIssue? Issue,
    GameResourceSnapshot? Resources)
{
    public bool Authenticated => Account is not null;
    public bool Busy => Phase is AccountSessionPhase.SigningIn or AccountSessionPhase.LoadingSaves
        or AccountSessionPhase.SelectingSave or AccountSessionPhase.Refreshing or AccountSessionPhase.SigningOut;
    public GameResourceContext? ResourceContext => Phase == AccountSessionPhase.SaveSelected && SelectedSave is not null
        ? new(SelectedSave.Key, Epoch) : null;
}

/// <summary>
/// Implement against a normal supported game flow or its visible official GUI.
/// Login and selection must return verified readback, not just successful button invocation.
/// An empty list means a successful read with no saves; throw on an unreadable list.
/// A null refresh result means the game is no longer authenticated.
/// GUI adapters must serialize physical side effects and confirm actual account/save identity;
/// cancellation of a coordinator request cannot undo an input already sent to another process.
/// </summary>
public interface IGameAccountAdapter
{
    bool Available { get; }
    string DisplayName { get; }
    Task<GameAccountIdentity> LoginAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<GameSaveDescriptor>> GetSavesAsync(GameAccountIdentity account, CancellationToken cancellationToken);
    Task<GameSaveDescriptor> SelectSaveAsync(GameAccountIdentity account, GameSaveKey save, CancellationToken cancellationToken);
    Task<GameAccountReadback?> RefreshAsync(GameAccountIdentity account, CancellationToken cancellationToken);
    Task LogoutAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Owns runtime state only. Never put this object or its snapshots in WorkspaceState.
/// Notifications may arrive on a worker thread. UI consumers must marshal to their Dispatcher
/// and ignore revisions older than the last displayed revision.
/// </summary>
public sealed class AccountSessionCoordinator : IDisposable
{
    private sealed class Operation(long epoch, CancellationTokenSource source, CancellationToken callerToken) : IDisposable
    {
        public long Epoch { get; } = epoch;
        public CancellationTokenSource Source { get; } = source;
        public CancellationToken Token { get; } = source.Token;
        public CancellationToken CallerToken { get; } = callerToken;
        public CancellationTokenRegistration Registration { get; set; }
        public void Dispose() { Registration.Dispose(); Source.Dispose(); }
    }

    private readonly object sync = new();
    private readonly IGameAccountAdapter adapter;
    private readonly TimeSpan operationTimeout;
    private readonly TimeProvider timeProvider;
    private Operation? active;
    private bool disposed;
    private long epoch;
    private long revision;
    private AccountSessionSnapshot snapshot;

    public AccountSessionCoordinator(IGameAccountAdapter adapter, TimeSpan? operationTimeout = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        this.adapter = adapter;
        this.operationTimeout = operationTimeout ?? TimeSpan.FromMinutes(2);
        if (this.operationTimeout <= TimeSpan.Zero || this.operationTimeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(operationTimeout));
        this.timeProvider = timeProvider ?? TimeProvider.System;
        snapshot = Empty(adapter.Available ? AccountSessionPhase.SignedOut : AccountSessionPhase.Unavailable);
    }

    public bool Available => adapter.Available;
    public string AdapterDisplayName => adapter.DisplayName;
    public AccountSessionSnapshot Snapshot { get { lock (sync) return snapshot; } }
    public event Action<AccountSessionSnapshot>? SnapshotChanged;

    public async Task LoginAsync(CancellationToken cancellationToken = default)
    {
        var operation = Begin(AccountSessionPhase.SigningIn, clearAccount: true, cancellationToken);
        try
        {
            if (!IsCurrent(operation)) return;
            if (!adapter.Available) { Fail(operation, AccountSessionErrorCode.Unavailable); return; }
            var account = await adapter.LoginAsync(operation.Token).WaitAsync(operation.Token).ConfigureAwait(false);
            ValidateAccount(account);
            if (!Apply(operation, current => current with { Phase = AccountSessionPhase.LoadingSaves, Account = account, ObservedAt = Now })) return;
            var saves = FreezeSaves(await adapter.GetSavesAsync(account, operation.Token).WaitAsync(operation.Token).ConfigureAwait(false), account);
            Apply(operation, current => current with { Phase = AccountSessionPhase.SignedIn, SavesStatus = AccountSaveListStatus.Loaded, Saves = saves, ObservedAt = Now }, complete: true);
        }
        catch (Exception exception) { HandleFailure(operation, exception, Snapshot.Account is null ? AccountSessionErrorCode.LoginFailed : AccountSessionErrorCode.SaveListFailed); }
        finally { operation.Dispose(); }
    }

    public async Task LoadSavesAsync(CancellationToken cancellationToken = default)
    {
        var operation = BeginForAccount(AccountSessionPhase.LoadingSaves, cancellationToken, out var account);
        try
        {
            if (!IsCurrent(operation)) return;
            var saves = FreezeSaves(await adapter.GetSavesAsync(account, operation.Token).WaitAsync(operation.Token).ConfigureAwait(false), account);
            Apply(operation, current => current with { Phase = AccountSessionPhase.SignedIn, SavesStatus = AccountSaveListStatus.Loaded, Saves = saves, ObservedAt = Now }, complete: true);
        }
        catch (Exception exception) { HandleFailure(operation, exception, AccountSessionErrorCode.SaveListFailed); }
        finally { operation.Dispose(); }
    }

    public async Task SelectSaveAsync(GameSaveKey save, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(save);
        Operation operation;
        Operation? previous;
        GameAccountIdentity account;
        lock (sync)
        {
            RequireNotDisposed();
            account = snapshot.Account ?? throw new InvalidOperationException("需要先登录游戏账号。");
            if (snapshot.SavesStatus != AccountSaveListStatus.Loaded || !snapshot.Saves.Any(candidate => candidate.Key == save) || !BelongsTo(save, account))
                throw new InvalidOperationException("请从当前账号已读取的存档列表中选择。");
            operation = BeginLocked(AccountSessionPhase.SelectingSave, clearAccount: false, cancellationToken, out previous);
            snapshot = snapshot with { PendingSave = save };
        }
        CancelSource(previous);
        Start(operation);
        try
        {
            if (!IsCurrent(operation)) return;
            var selected = await adapter.SelectSaveAsync(account, save, operation.Token).WaitAsync(operation.Token).ConfigureAwait(false);
            ValidateSave(selected, account);
            if (selected.Key != save) throw new InvalidDataException("Selection readback mismatch.");
            Apply(operation, current => current with { Phase = AccountSessionPhase.SaveSelected, SelectedSave = selected, PendingSave = null, ObservedAt = Now }, complete: true);
        }
        catch (Exception exception) { HandleFailure(operation, exception, AccountSessionErrorCode.SelectionFailed); }
        finally { operation.Dispose(); }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var operation = BeginForAccount(AccountSessionPhase.Refreshing, cancellationToken, out var account);
        try
        {
            if (!IsCurrent(operation)) return;
            var readback = await adapter.RefreshAsync(account, operation.Token).WaitAsync(operation.Token).ConfigureAwait(false);
            if (!IsCurrent(operation)) return;
            if (readback is null) { Expire(operation); return; }
            var observedAt = Now;
            ValidateAccount(readback.Account);
            if (readback.SelectedSave is not null) ValidateSave(readback.SelectedSave, readback.Account);
            if (!Apply(operation, current => current with { Account = readback.Account, Saves = Array.Empty<GameSaveDescriptor>(), SavesStatus = AccountSaveListStatus.Unknown })) return;
            var saves = FreezeSaves(await adapter.GetSavesAsync(readback.Account, operation.Token).WaitAsync(operation.Token).ConfigureAwait(false), readback.Account);
            if (readback.SelectedSave is not null && !saves.Any(candidate => candidate.Key == readback.SelectedSave.Key))
                throw new InvalidDataException("Current save absent from verified list.");
            Apply(operation, current => current with
            {
                Phase = readback.SelectedSave is null ? AccountSessionPhase.SignedIn : AccountSessionPhase.SaveSelected,
                SavesStatus = AccountSaveListStatus.Loaded, Saves = saves, SelectedSave = readback.SelectedSave, ObservedAt = observedAt
            }, complete: true);
        }
        catch (Exception exception) { HandleFailure(operation, exception, AccountSessionErrorCode.RefreshFailed); }
        finally { operation.Dispose(); }
    }

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        var operation = Begin(AccountSessionPhase.SigningOut, clearAccount: true, cancellationToken);
        try
        {
            if (!IsCurrent(operation)) return;
            await adapter.LogoutAsync(operation.Token).WaitAsync(operation.Token).ConfigureAwait(false);
            Apply(operation, _ => Empty(AccountSessionPhase.SignedOut), complete: true);
        }
        catch (Exception exception) { HandleFailure(operation, exception, AccountSessionErrorCode.LogoutFailed); }
        finally { operation.Dispose(); }
    }

    public void Cancel()
    {
        Operation? previous;
        AccountSessionSnapshot changed;
        lock (sync)
        {
            RequireNotDisposed();
            previous = active;
            active = null;
            changed = snapshot = snapshot with
            {
                Revision = ++revision, Epoch = ++epoch, Phase = AccountSessionPhase.Cancelled,
                SelectedSave = null, PendingSave = null, Resources = null,
                Issue = new(AccountSessionErrorCode.Cancelled)
            };
        }
        CancelSource(previous);
        Publish(changed);
    }

    // The caller must supply the context captured before its resource read began.
    public bool TryUpdateResources(GameResourceContext context, IReadOnlyDictionary<string, ResourceObservation> observations)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(observations);
        var resources = new GameResourceSnapshot(context, observations);
        AccountSessionSnapshot changed;
        lock (sync)
        {
            if (disposed || snapshot.ResourceContext != context) return false;
            changed = snapshot = snapshot with { Revision = ++revision, Resources = resources };
        }
        Publish(changed);
        return true;
    }

    // A scene-entry rejection invalidates the selected role, not a still
    // authenticated account. Keep its verified save list for another entry.
    public bool TryClearSelectedSave(GameResourceContext context)
    {
        AccountSessionSnapshot changed;
        lock(sync)
        {
            if(disposed || active is not null || snapshot.ResourceContext!=context)return false;
            changed=snapshot=snapshot with { Revision=++revision,Epoch=++epoch,Phase=AccountSessionPhase.SignedIn,
                SelectedSave=null,PendingSave=null,Resources=null,Issue=null };
        }
        Publish(changed);return true;
    }

    private DateTimeOffset Now => timeProvider.GetUtcNow();
    private AccountSessionSnapshot Empty(AccountSessionPhase phase) => new(revision, epoch, phase, null, AccountSaveListStatus.Unknown, Array.Empty<GameSaveDescriptor>(), null, null, null, null, null);

    private Operation Begin(AccountSessionPhase phase, bool clearAccount, CancellationToken cancellationToken)
    {
        Operation operation;
        Operation? previous;
        lock (sync) operation = BeginLocked(phase, clearAccount, cancellationToken, out previous);
        CancelSource(previous);
        Start(operation);
        return operation;
    }

    private Operation BeginForAccount(AccountSessionPhase phase, CancellationToken cancellationToken, out GameAccountIdentity account)
    {
        Operation operation;
        Operation? previous;
        lock (sync)
        {
            RequireNotDisposed();
            account = snapshot.Account ?? throw new InvalidOperationException("需要先登录游戏账号。");
            operation = BeginLocked(phase, clearAccount: false, cancellationToken, out previous);
        }
        CancelSource(previous);
        Start(operation);
        return operation;
    }

    private Operation BeginLocked(AccountSessionPhase phase, bool clearAccount, CancellationToken cancellationToken, out Operation? previous)
    {
        RequireNotDisposed();
        previous = active;
        var operation = new Operation(++epoch, CancellationTokenSource.CreateLinkedTokenSource(cancellationToken), cancellationToken);
        active = operation;
        var basis = clearAccount ? Empty(phase) : snapshot;
        snapshot = basis with
        {
            Revision = ++revision, Epoch = epoch, Phase = phase,
            SelectedSave = null, PendingSave = null, Resources = null, Issue = null,
            SavesStatus = phase is AccountSessionPhase.LoadingSaves or AccountSessionPhase.Refreshing ? AccountSaveListStatus.Unknown : basis.SavesStatus,
            Saves = phase is AccountSessionPhase.LoadingSaves or AccountSessionPhase.Refreshing ? Array.Empty<GameSaveDescriptor>() : basis.Saves
        };
        return operation;
    }

    private void Start(Operation operation)
    {
        operation.Registration = operation.Token.Register(() => Cancelled(operation));
        operation.Source.CancelAfter(operationTimeout);
        Publish(Snapshot);
    }

    private bool IsCurrent(Operation operation)
    {
        lock (sync) return !disposed && ReferenceEquals(active, operation) && !operation.Token.IsCancellationRequested;
    }

    private bool Apply(Operation operation, Func<AccountSessionSnapshot, AccountSessionSnapshot> update, bool complete = false)
    {
        AccountSessionSnapshot changed;
        lock (sync)
        {
            if (disposed || !ReferenceEquals(active, operation) || operation.Token.IsCancellationRequested) return false;
            changed = snapshot = update(snapshot) with { Revision = ++revision, Epoch = operation.Epoch };
            if (complete) active = null;
        }
        Publish(changed);
        return complete || IsCurrent(operation);
    }

    private void Cancelled(Operation operation)
    {
        AccountSessionSnapshot changed;
        lock (sync)
        {
            if (disposed || !ReferenceEquals(active, operation)) return;
            active = null;
            changed = snapshot = snapshot with
            {
                Revision = ++revision, Epoch = ++epoch, Phase = AccountSessionPhase.Cancelled,
                SelectedSave = null, PendingSave = null, Resources = null,
                Issue = new(operation.Token.IsCancellationRequested && !operation.CallerToken.IsCancellationRequested
                    ? AccountSessionErrorCode.TimedOut : AccountSessionErrorCode.Cancelled)
            };
        }
        Publish(changed);
    }

    private void HandleFailure(Operation operation, Exception exception, AccountSessionErrorCode code)
    {
        if (exception is OperationCanceledException)
        {
            Cancelled(operation);
            return;
        }
        if (!IsCurrent(operation)) return;
        if (exception is GameAccountSessionExpiredException) { Expire(operation); return; }
        // Never copy exception messages, URLs, request headers or adapter diagnostics into DTOs.
        Fail(operation, exception switch
        {
            TimeoutException => AccountSessionErrorCode.TimedOut,
            InvalidDataException => AccountSessionErrorCode.InvalidResponse,
            _ => code
        });
    }

    private void Fail(Operation operation, AccountSessionErrorCode code)
        => Apply(operation, current => current with
        {
            Phase = code == AccountSessionErrorCode.Unavailable ? AccountSessionPhase.Unavailable : AccountSessionPhase.Error,
            SelectedSave = null, PendingSave = null, Resources = null, Issue = new(code),
            SavesStatus = current.Phase is AccountSessionPhase.LoadingSaves or AccountSessionPhase.Refreshing ? AccountSaveListStatus.Failed : current.SavesStatus
        }, complete: true);

    private void Expire(Operation operation)
        => Apply(operation, _ => Empty(AccountSessionPhase.Expired) with { Issue = new(AccountSessionErrorCode.SessionExpired) }, complete: true);

    private void Publish(AccountSessionSnapshot changed)
    {
        lock (sync) { if (!ReferenceEquals(snapshot, changed)) return; }
        var subscribers = SnapshotChanged;
        if (subscribers is null) return;
        foreach (Action<AccountSessionSnapshot> subscriber in subscribers.GetInvocationList())
        {
            try { subscriber(changed); }
            catch (Exception) { /* An observer cannot interrupt cancellation or session cleanup. */ }
        }
    }

    private static void CancelSource(Operation? operation)
    {
        if (operation is null) return;
        try { operation.Source.Cancel(); }
        catch (ObjectDisposedException) { }
        // A faulty cancellation callback in the previous adapter must not break the new operation.
        catch (AggregateException) { }
    }

    private void RequireNotDisposed() => ObjectDisposedException.ThrowIf(disposed, this);
    private static bool BelongsTo(GameSaveKey key, GameAccountIdentity account) => key.ProviderId == account.ProviderId && key.AccountId == account.AccountId;

    private static void ValidateAccount(GameAccountIdentity? account)
    {
        if (account is null || string.IsNullOrWhiteSpace(account.ProviderId) || string.IsNullOrWhiteSpace(account.AccountId))
            throw new InvalidDataException("Missing account identity.");
    }

    private static void ValidateSave(GameSaveDescriptor? save, GameAccountIdentity account)
    {
        if (save is null || save.Key is null || !BelongsTo(save.Key, account) || string.IsNullOrWhiteSpace(save.Key.ServerId)
            || string.IsNullOrWhiteSpace(save.Key.SaveId) || save.Slot < 0 || save.Level < 0)
            throw new InvalidDataException("Invalid save identity.");
    }

    private static IReadOnlyList<GameSaveDescriptor> FreezeSaves(IReadOnlyList<GameSaveDescriptor>? saves, GameAccountIdentity account)
    {
        if (saves is null) throw new InvalidDataException("Unreadable save list.");
        var copy = saves.ToArray();
        foreach (var save in copy) ValidateSave(save, account);
        if (copy.Select(save => save.Key).Distinct().Count() != copy.Length) throw new InvalidDataException("Duplicate save identities.");
        return Array.AsReadOnly(copy);
    }

    public void Dispose()
    {
        Operation? previous;
        AccountSessionSnapshot changed;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            previous = active;
            active = null;
            ++epoch;
            changed = snapshot = Empty(AccountSessionPhase.SignedOut) with { Revision = ++revision };
        }
        CancelSource(previous);
        Publish(changed);
    }
}
