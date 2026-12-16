using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DreamAssistant.Core;

public enum OfficialGameConnectionCode
{
    Ready, RuntimeUnavailable, AwaitingManualAuthorization, Connecting, Connected,
    ReadingSaves, EnteringSave, SaveEntered, Cancelled, TimedOut,
    CertificateRejected, NetworkUnavailable, AuthenticationRejected,
    SessionEnded, InvalidResponse, BackendUnavailable, SelectionRejected,
    ProtocolUnavailable, TlsUnavailable, EndpointRejected, Closed, EntryClientVersionRejected, EntryVersionUnavailable
}

// Only operational facts belong in diagnostics. Identity, browser messages and
// authorization material are deliberately absent.
public sealed record OfficialGameConnectionDiagnostics(
    OfficialGameConnectionCode Code, DateTimeOffset ObservedAt, bool WorkerRunning,
    int AvailableSaveCount, bool SelectedConfirmed, bool PinnedGameCertificateCompatibility);

/// <summary>
/// Uses the user's explicit official-page authorization and the normal game's
/// socket login flow. The worker receives its grant through redirected stdin;
/// no credential is put in a command line, configuration file or diagnostics.
/// </summary>
public sealed partial class OfficialGameAccountAdapter : IGameAccountAdapter, IDisposable
{
    public const string Provider = "official-4399";
    public const string Server = "zm4";
    private const int MaximumReplyCharacters = 1024 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(120);
    private static readonly HashSet<string> SafeBackendErrors = new(StringComparer.Ordinal)
    {
        "GatewayUnreachable", "TlsUnavailable", "CertificatePinMismatch", "HandshakeRejected",
        "ProtocolInvalid", "TimedOut", "Disconnected", "SessionKicked", "HeartbeatTimeout",
        "GameAuthorizationRejected", "GatewayRejected", "RecordsUnavailable", "SaveUnavailable",
        "EntryRejected", "EntryClientVersionRejected", "EntryVersionUnavailable", "SceneRejected", "SceneIdentityUnverified", "EndpointRejected",
        "RouteRejected", "InvalidRequest", "NotConnected", "InternalError", "ResponseTooLarge", "OperationInProgress"
    };
    private readonly object sync = new();
    private readonly SemaphoreSlim operations = new(1, 1);
    private readonly OfficialWebLoginSession loginSession;
    private readonly Func<CancellationToken, Task> showAuthorization;
    private readonly string backendDirectory;
    private readonly string pythonExecutable;
    private Worker? worker;
    private PublicState? state;
    private bool disposed;
    private long nextRequestId;
    private string? backendErrorCode;
    private OfficialGameConnectionDiagnostics diagnostics;

    private sealed class Worker(Process process)
    {
        public Process Process { get; } = process;
    }

    private sealed record PublicState(GameAccountIdentity Account,
        IReadOnlyList<GameSaveDescriptor> Saves, GameSaveDescriptor? Selected,IReadOnlyList<UnavailableSaveSlot> Inactive,IReadOnlyDictionary<int,string> SlotActions);

    public IReadOnlyList<UnavailableSaveSlot> UnavailableSlots(GameAccountIdentity? account)
    {
        lock(sync)return account!=null && state?.Account==account ? state.Inactive : [];
    }

    public OfficialGameAccountAdapter(OfficialWebLoginSession session,
        Func<CancellationToken, Task> showAuthorization, string backendDirectory, string pythonExecutable)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(showAuthorization);
        ArgumentException.ThrowIfNullOrWhiteSpace(backendDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(pythonExecutable);
        loginSession = session;
        this.showAuthorization = showAuthorization;
        this.backendDirectory = Path.GetFullPath(backendDirectory);
        this.pythonExecutable = Path.GetFullPath(pythonExecutable);
        diagnostics = new(Available ? OfficialGameConnectionCode.Ready : OfficialGameConnectionCode.RuntimeUnavailable,
            DateTimeOffset.UtcNow, false, 0, false, true);
    }

    public bool Available => !disposed && File.Exists(pythonExecutable) &&
        File.Exists(Path.Combine(backendDirectory, "official_game_backend.py"));
    public string DisplayName => "官方网页登录 · 独立游戏连接";
    public OfficialGameConnectionDiagnostics DiagnosticsSnapshot { get { lock (sync) return diagnostics; } }
    public string DiagnosticCode => DiagnosticsSnapshot.Code.ToString();
    public string? BackendErrorCode { get { lock (sync) return backendErrorCode; } }
    public event Action<OfficialGameConnectionDiagnostics>? DiagnosticsChanged;
    public string Hint => DiagnosticsSnapshot.Code switch
    {
        OfficialGameConnectionCode.RuntimeUnavailable => "无法启动游戏连接。请将整个使用包解压到同一目录，再打开助手。",
        OfficialGameConnectionCode.AwaitingManualAuthorization => "请在官方网页登录，然后点击「授权并读取存档」。",
        OfficialGameConnectionCode.Connecting => "正在连接游戏…",
        OfficialGameConnectionCode.Connected => "登录成功。请选择要进入的存档。",
        OfficialGameConnectionCode.ReadingSaves => "正在读取存档列表…",
        OfficialGameConnectionCode.EnteringSave => "正在进入存档…",
        OfficialGameConnectionCode.SaveEntered => "已进入存档。",
        OfficialGameConnectionCode.CertificateRejected => "游戏服务器的证书验证失败。请稍后重试。",
        OfficialGameConnectionCode.NetworkUnavailable => "无法连接游戏服务器。请检查网络后重试。",
        OfficialGameConnectionCode.AuthenticationRejected => "游戏授权失败。请重新登录官方账号。",
        OfficialGameConnectionCode.SelectionRejected => "进入存档失败。请重新选择存档，或查看登录诊断。",
        OfficialGameConnectionCode.EntryClientVersionRejected => "游戏版本验证失败。请重新登录后再试。",
        OfficialGameConnectionCode.EntryVersionUnavailable => "暂时无法读取官方客户端版本。请检查网络，稍后重新选择存档。",
        OfficialGameConnectionCode.ProtocolUnavailable => "暂时无法与游戏服务器通信。请稍后重试。",
        OfficialGameConnectionCode.TlsUnavailable => "无法建立加密连接。请查看登录诊断。",
        OfficialGameConnectionCode.EndpointRejected => "无法验证游戏服务器地址。请稍后重试。",
        OfficialGameConnectionCode.SessionEnded => "游戏连接已断开，请重新登录。",
        OfficialGameConnectionCode.InvalidResponse => "无法读取游戏状态。请重新登录或选择存档。",
        OfficialGameConnectionCode.BackendUnavailable => "游戏连接启动失败。请重新解压使用包后再试。",
        OfficialGameConnectionCode.TimedOut => "连接超时，请重试。",
        OfficialGameConnectionCode.Cancelled => "已取消连接。",
        OfficialGameConnectionCode.Closed => "已断开游戏连接。",
        _ => "登录后可查看游戏存档。"
    };

    public async Task<GameAccountIdentity> LoginAsync(CancellationToken cancellationToken)
    {
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireActive();
            StopWorker();
            lock (sync) backendErrorCode = null;
            if (!Available)
            {
                SetCode(OfficialGameConnectionCode.RuntimeUnavailable);
                throw new InvalidOperationException("Game connection runtime unavailable.");
            }
            SetCode(OfficialGameConnectionCode.AwaitingManualAuthorization);
            await showAuthorization(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            using var authorization = loginSession.ConsumeAuthorization();
            if (authorization is null)
            {
                SetCode(OfficialGameConnectionCode.AuthenticationRejected);
                throw new InvalidOperationException("Official game authorization required.");
            }
            var profile = authorization.Profile;
            if (loginSession.Snapshot.PageGeneration != authorization.PageGeneration ||
                loginSession.Snapshot.Profile?.Uid != profile.Uid ||
                loginSession.Snapshot.Profile?.UserName != profile.UserName)
                throw InvalidResponse();
            var current = StartWorker();
            SetCode(OfficialGameConnectionCode.Connecting);
            var request = new Dictionary<string, object?>
            {
                ["uid"] = profile.Uid, ["userName"] = profile.UserName,
                ["displayName"] = profile.DisplayName, ["userAgent"] = authorization.UserAgent
            };
            try
            {
                authorization.UseToken(token => request["token"] = token);
                var reply = await RequestAsync(current, "connect", request, cancellationToken).ConfigureAwait(false);
                var verified = ParseState(reply, profile.Uid);
                if (verified.Selected is not null) throw InvalidResponse();
                SetState(current, verified, OfficialGameConnectionCode.Connected);
                return verified.Account;
            }
            finally { request.Remove("token"); }
        }
        catch (OperationCanceledException) { StopWorker(); SetCode(OfficialGameConnectionCode.Cancelled); throw; }
        catch { StopWorker(); throw; }
        finally { operations.Release(); }
    }

    public async Task<IReadOnlyList<GameSaveDescriptor>> GetSavesAsync(GameAccountIdentity account, CancellationToken cancellationToken)
    {
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = RequireWorker(account);
            SetCode(OfficialGameConnectionCode.ReadingSaves);
            var result = ParseState(await RequestAsync(current, "list", null, cancellationToken).ConfigureAwait(false), account.AccountId);
            SetState(current, result, result.Selected is null ? OfficialGameConnectionCode.Connected : OfficialGameConnectionCode.SaveEntered);
            return result.Saves;
        }
        catch (OperationCanceledException) { StopWorker(); SetCode(OfficialGameConnectionCode.Cancelled); throw; }
        catch { StopWorker(); throw; }
        finally { operations.Release(); }
    }

    public async Task LeaveSaveAsync(GameAccountIdentity account, GameSaveKey save, CancellationToken cancellationToken)
    {
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var worker=RequireWorker(account);
            if (ReadState().Selected?.Key != save || !int.TryParse(save.SaveId,out var rid))
                throw new InvalidOperationException("当前存档已变化。");
            var result=ParseState(await RequestAsync(worker,"leave-save",new() { ["rid"]=rid },cancellationToken)
                .ConfigureAwait(false),account.AccountId);
            if (result.Selected!=null || result.Account.AccountId!=account.AccountId) throw InvalidResponse();
            SetState(worker,result,OfficialGameConnectionCode.Connected);
        }
        catch { StopWorker(); throw; }
        finally { operations.Release(); }
    }

    public async Task<GameSaveDescriptor> SelectSaveAsync(GameAccountIdentity account, GameSaveKey save, CancellationToken cancellationToken)
    {
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = RequireWorker(account);
            if (save.ProviderId != Provider || save.AccountId != account.AccountId || save.ServerId != Server ||
                !int.TryParse(save.SaveId, NumberStyles.None, CultureInfo.InvariantCulture, out var rid) || rid < 0 ||
                !ReadState().Saves.Any(candidate => candidate.Key == save))
                throw new InvalidOperationException("Select a verified save belonging to the current account.");
            lock (sync) backendErrorCode = null;
            SetCode(OfficialGameConnectionCode.EnteringSave);
            var result = ParseState(await RequestAsync(current, "select", new Dictionary<string, object?> { ["rid"] = rid }, cancellationToken).ConfigureAwait(false), account.AccountId);
            // The worker sets selectedRid only after both entry and enterScene
            // succeed. A sent request alone is never a selection readback.
            if (result.Selected?.Key != save) throw InvalidResponse();
            SetState(current, result, OfficialGameConnectionCode.SaveEntered);
            return result.Selected;
        }
        catch (InvalidOperationException) when (BackendErrorCode == "EntryVersionUnavailable") { throw; }
        catch (OperationCanceledException) { StopWorker(); SetCode(OfficialGameConnectionCode.Cancelled); throw; }
        catch { StopWorker(); throw; }
        finally { operations.Release(); }
    }

    public async Task<GameAccountReadback?> RefreshAsync(GameAccountIdentity account, CancellationToken cancellationToken)
    {
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = RequireWorker(account);
            SetCode(OfficialGameConnectionCode.ReadingSaves);
            // Refresh re-authenticates normally. Its new connection clears the
            // previous scene confirmation instead of carrying it across sockets.
            var result = ParseState(await RequestAsync(current, "refresh", null, cancellationToken).ConfigureAwait(false), account.AccountId);
            SetState(current, result, result.Selected is null ? OfficialGameConnectionCode.Connected : OfficialGameConnectionCode.SaveEntered);
            return new(result.Account, result.Selected);
        }
        catch (GameAccountSessionExpiredException) { StopWorker(); return null; }
        catch (OperationCanceledException) { StopWorker(); SetCode(OfficialGameConnectionCode.Cancelled); throw; }
        catch { StopWorker(); throw; }
        finally { operations.Release(); }
    }

    /// <summary>
    /// Reads only the existing worker's connection state. It never launches a
    /// worker, re-authorizes, reconnects or sends a game RPC. A lost connection
    /// invalidates cached identity and scene confirmation immediately.
    /// </summary>
    public async Task<bool> CheckConnectionAsync(GameAccountIdentity account, CancellationToken cancellationToken)
    {
        Worker? expected;
        lock (sync) expected = worker;
        if (expected is null) return false;
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (sync) if (!ReferenceEquals(worker, expected)) return false;
            var current = RequireWorker(account);
            var previous = ReadState();
            var observed = ParseState(await RequestAsync(current, "state", null, cancellationToken).ConfigureAwait(false), account.AccountId);
            if (observed.Selected is not null && observed.Selected.Key != previous.Selected?.Key) throw InvalidResponse();
            SetState(current, observed, observed.Selected is null ? OfficialGameConnectionCode.Connected : OfficialGameConnectionCode.SaveEntered);
            return true;
        }
        catch (OperationCanceledException)
        {
            StopWorker(expected);
            SetCode(OfficialGameConnectionCode.Cancelled);
            throw;
        }
        catch (Exception exception) when (exception is GameAccountSessionExpiredException or InvalidDataException or
            InvalidOperationException or IOException or TimeoutException or ObjectDisposedException)
        {
            StopWorker(expected);
            SetCode(OfficialGameConnectionCode.SessionEnded);
            return false;
        }
        finally { operations.Release(); }
    }

    public async Task<GameResourceReadback> ReadResourcesAsync(GameAccountIdentity account, GameSaveKey save,
        bool refresh, CancellationToken cancellationToken)
    {
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = RequireWorker(account);
            if (ReadState().Selected?.Key != save) throw new InvalidOperationException("A confirmed selected save is required.");
            var result = await RequestAsync(current, "resources", new Dictionary<string, object?> { ["refresh"] = refresh }, cancellationToken).ConfigureAwait(false);
            var observed = ParseState(result, account.AccountId);
            if (observed.Selected?.Key != save) throw InvalidResponse();
            if (!result.TryGetProperty("resources", out var resources) || resources.ValueKind != JsonValueKind.Object ||
                !resources.TryGetProperty("rid", out var rid) || !rid.TryGetInt32(out var resourceRid) || resourceRid.ToString(CultureInfo.InvariantCulture) != save.SaveId ||
                !resources.TryGetProperty("observedAt", out var time) || !time.TryGetInt64(out var unixTime) ||
                !resources.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object ||
                !resources.TryGetProperty("quotas", out var quotas) || quotas.ValueKind != JsonValueKind.Array || quotas.GetArrayLength() > 2000) throw InvalidResponse();
            DateTimeOffset observedAt;
            try { observedAt = DateTimeOffset.FromUnixTimeMilliseconds(unixTime); }
            catch (ArgumentOutOfRangeException) { throw InvalidResponse(); }
            if (observedAt > DateTimeOffset.UtcNow.AddSeconds(5)) throw InvalidResponse();
            var balances = new Dictionary<string, ResourceObservation>(StringComparer.Ordinal);
            foreach (var field in values.EnumerateObject())
            {
                if (field.Name is not ("souls" or "stamina" or "points" or "sweep-stamina" or "zhu-xie-current") ||
                    !field.Value.TryGetInt64(out var amount) || amount < 0 || amount > 9007199254740991L || !balances.TryAdd(field.Name, new(amount, observedAt))) throw InvalidResponse();
            }
            var limits = new List<GameQuotaObservation>();
            var ids = new HashSet<int>();
            foreach (var quota in quotas.EnumerateArray())
            {
                if (!quota.TryGetProperty("id", out var id) || !id.TryGetInt32(out var gameId) || gameId < 0 || !ids.Add(gameId) ||
                    !Text(quota,"name",128,out var name) || !Text(quota,"family",64,out var family) ||
                    !Text(quota,"period",16,out var period) || period is not ("daily" or "weekly") ||
                    !Text(quota,"poolId",1024,out var pool) || !pool.StartsWith("quota:",StringComparison.Ordinal) ||
                    !quota.TryGetProperty("remaining",out var left) || !left.TryGetInt64(out var remaining) || remaining < 0 ||
                    !quota.TryGetProperty("used",out var consumed) || !consumed.TryGetInt64(out var used) || used < 0 ||
                    !quota.TryGetProperty("limit",out var maximum) || !maximum.TryGetInt64(out var limit) || limit <= 0 ||
                    remaining != Math.Max(0,limit-used) ||
                    !quota.TryGetProperty("usageRecorded", out var recorded) || recorded.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw InvalidResponse();
                // Older or tampered peers must not restore internal 999 quotas.
                if (limit == 999) continue;
                limits.Add(new(gameId,name,family,remaining,used,limit,period,pool,recorded.GetBoolean()));
            }
            SetState(current, observed, OfficialGameConnectionCode.SaveEntered);
            return new(save, observedAt, new System.Collections.ObjectModel.ReadOnlyDictionary<string, ResourceObservation>(balances), limits.AsReadOnly());
        }
        catch (OperationCanceledException) { StopWorker(); throw; }
        finally { operations.Release(); }
    }

    public Task LogoutAsync(CancellationToken cancellationToken)
    {
        // Killing this app-owned worker closes its sockets and clears its in-RAM
        // grant. No remote application or browser profile is terminated.
        StopWorker();
        loginSession.Clear();
        SetCode(OfficialGameConnectionCode.Closed);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        lock (sync) { if (disposed) return; disposed = true; }
        StopWorker();
        SetCode(OfficialGameConnectionCode.Closed);
        // Do not dispose the semaphore while an async callback may still unwind.
    }

    private Worker StartWorker()
    {
        RequireActive();
        lock (sync) backendErrorCode = null;
        var start = new ProcessStartInfo(pythonExecutable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = backendDirectory,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        // Ignore Python environment customization and the user's site packages.
        foreach (var argument in new[] { "-E", "-s", "-B", "-u", Path.Combine(backendDirectory, "official_game_backend.py") })
            start.ArgumentList.Add(argument);
        var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new InvalidOperationException("Game worker did not start.");
            var current = new Worker(process);
            lock (sync)
            {
                RequireActive();
                worker = current;
                state = null;
            }
            _ = DiscardErrorsAsync(process.StandardError);
            return current;
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception) { }
            process.Dispose();
            SetCode(OfficialGameConnectionCode.BackendUnavailable);
            throw new InvalidOperationException("Game connection component unavailable.");
        }
    }

    private async Task<JsonElement> RequestAsync(Worker current, string command, Dictionary<string, object?>? parameters, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var cancellation = linked.Token.Register(() => StopWorker(current));
        var id = Interlocked.Increment(ref nextRequestId);
        var request = parameters ?? new Dictionary<string, object?>();
        request["id"] = id;
        request["command"] = command;
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            string? serialized = JsonSerializer.Serialize(request);
            await current.Process.StandardInput.WriteLineAsync(serialized.AsMemory(), linked.Token).ConfigureAwait(false);
            await current.Process.StandardInput.FlushAsync(linked.Token).ConfigureAwait(false);
            serialized = null;
            var line = await current.Process.StandardOutput.ReadLineAsync(linked.Token).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            if (line is null) throw new GameAccountSessionExpiredException();
            if (line.Length > MaximumReplyCharacters) throw InvalidResponse();
            using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var replyId) || !replyId.TryGetInt64(out var receivedId) || receivedId != id ||
                !root.TryGetProperty("ok", out var ok) || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw InvalidResponse();
            if (!ok.GetBoolean())
            {
                var error = root.TryGetProperty("error", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : "invalid-response";
                ThrowBackendError(error);
            }
            if (!root.TryGetProperty("result", out var result)) throw InvalidResponse();
            return result.Clone();
        }
        catch (Exception) when (linked.IsCancellationRequested)
        {
            StopWorker(current);
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);
            SetCode(OfficialGameConnectionCode.TimedOut);
            throw new TimeoutException("Game connection timed out.");
        }
        catch (GameAccountSessionExpiredException) { SetCode(OfficialGameConnectionCode.SessionEnded); throw; }
        catch (JsonException) { throw InvalidResponse(); }
        catch (IOException) { SetCode(OfficialGameConnectionCode.NetworkUnavailable); throw new IOException("Game connection interrupted."); }
        catch (ObjectDisposedException) { SetCode(OfficialGameConnectionCode.SessionEnded); throw new GameAccountSessionExpiredException(); }
        finally
        {
            // The caller's grant is also disposed immediately after connect.
            request.Remove("token");
        }
    }

    private PublicState ParseState(JsonElement value, string expectedUid)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("connected", out var connected) || connected.ValueKind != JsonValueKind.True ||
            !value.TryGetProperty("account", out var account) || account.ValueKind != JsonValueKind.Object ||
            !Text(account, "uid", 32, out var uid) || uid != expectedUid ||
            !Text(account, "displayName", 256, out var display) ||
            !value.TryGetProperty("saves", out var saves) || saves.ValueKind != JsonValueKind.Array || saves.GetArrayLength() > 128 ||
            !value.TryGetProperty("selectedRid", out var selectedElement)) throw InvalidResponse();
        int? selectedRid = null;
        if (selectedElement.ValueKind != JsonValueKind.Null)
        {
            if (!selectedElement.TryGetInt32(out var selected) || selected < 0) throw InvalidResponse();
            selectedRid = selected;
        }
        var identity = new GameAccountIdentity(Provider, uid, string.IsNullOrWhiteSpace(display) ? "4399 游戏账号" : display);
        var accepted = new List<GameSaveDescriptor>();
        var inactive = new List<UnavailableSaveSlot>();
        var seen = new HashSet<int>();
        foreach (var item in saves.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("rid", out var ridElement) || !ridElement.TryGetInt32(out var rid) || rid < 0 || rid > 127 || !seen.Add(rid) ||
                !item.TryGetProperty("slot", out var slotElement) || !slotElement.TryGetInt32(out var slot) || slot != rid + 1 ||
                !item.TryGetProperty("canEnter", out var canEnter) || canEnter.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw InvalidResponse();
            if (!canEnter.GetBoolean())
            {
                if (selectedRid == rid) throw InvalidResponse();
                inactive.Add(new(slot,false));
                continue;
            }
            if (!Text(item, "characterName", 256, out var character) || string.IsNullOrWhiteSpace(character)) throw InvalidResponse();
            int? level = null;
            if (item.TryGetProperty("level", out var levelElement) && levelElement.ValueKind != JsonValueKind.Null)
            {
                if (!levelElement.TryGetInt32(out var observedLevel) || observedLevel < 0 || observedLevel > 100000) throw InvalidResponse();
                level = observedLevel;
            }
            DateTimeOffset? lastLogout=null;
            if(item.TryGetProperty("lastLogoutMs",out var exit) && exit.ValueKind==JsonValueKind.Number &&
                exit.TryGetInt64(out long ms) && ms>=946684800000 && ms<=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+5000)
                lastLogout=DateTimeOffset.FromUnixTimeMilliseconds(ms);
            accepted.Add(new(new(Provider, uid, Server, rid.ToString(CultureInfo.InvariantCulture)), slot, character, level,lastLogout));
        }
        var selectedSave = selectedRid is null ? null : accepted.SingleOrDefault(save => save.Key.SaveId == selectedRid.Value.ToString(CultureInfo.InvariantCulture));
        if (selectedRid is not null && selectedSave is null) throw InvalidResponse();
        if(value.TryGetProperty("emptySlots",out var empty))
        {
            if(empty.ValueKind!=JsonValueKind.Array || empty.GetArrayLength()+seen.Count>128)throw InvalidResponse();
            foreach(var number in empty.EnumerateArray())
            {
                if(number.ValueKind!=JsonValueKind.Number || !number.TryGetInt32(out int slot) || slot is <1 or >128 ||
                    !seen.Add(slot-1))throw InvalidResponse();
                inactive.Add(new(slot,true));
            }
        }
        var actions=new Dictionary<int,string>();
        if(value.TryGetProperty("slotActions",out var links))
        {
            if(links.ValueKind!=JsonValueKind.Object)throw InvalidResponse();
            var unique=new HashSet<Guid>();
            foreach(var link in links.EnumerateObject())
            {
                if(selectedRid!=null || !int.TryParse(link.Name,NumberStyles.None,CultureInfo.InvariantCulture,out int slot) ||
                    !accepted.Any(s=>s.Slot==slot) && !inactive.Any(s=>s.Slot==slot && s.Empty) ||
                    link.Value.ValueKind!=JsonValueKind.String || !Guid.TryParseExact(link.Value.GetString(),"N",out var key) ||
                    key==Guid.Empty || !unique.Add(key) || !actions.TryAdd(slot,key.ToString("N")))throw InvalidResponse();
            }
        }
        return new(identity, accepted.AsReadOnly(), selectedSave,inactive.OrderBy(s=>s.Slot).ToArray(),actions);
    }

    private static bool Text(JsonElement value, string name, int maximum, out string result)
    {
        result = "";
        if (!value.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String) return false;
        result = element.GetString()!;
        return result.Length <= maximum && !result.Any(char.IsControl);
    }

    private void ThrowBackendError(string? code)
    {
        // Preserve distinctions useful for manual diagnosis without copying
        // arbitrary response text into the UI, logs or diagnostic files.
        lock (sync) backendErrorCode = code is not null && SafeBackendErrors.Contains(code) ? code : "InvalidBackendReply";
        var mapped = code switch
        {
            "CertificatePinMismatch" or "certificate-pin-mismatch" or "tls-pin-mismatch" or "certificate-rejected" => OfficialGameConnectionCode.CertificateRejected,
            "GameAuthorizationRejected" or "GatewayRejected" or "authentication-rejected" or "auth-rejected" or "authorization-rejected" => OfficialGameConnectionCode.AuthenticationRejected,
            "GatewayUnreachable" or "network-unavailable" or "network-error" or "connection-failed" => OfficialGameConnectionCode.NetworkUnavailable,
            "TimedOut" or "HeartbeatTimeout" or "timeout" or "timed-out" => OfficialGameConnectionCode.TimedOut,
            "Disconnected" or "SessionKicked" or "NotConnected" or "session-ended" or "session-expired" or "not-connected" or "disconnected" => OfficialGameConnectionCode.SessionEnded,
            "SaveUnavailable" or "EntryRejected" or "SceneRejected" or "SceneIdentityUnverified" => OfficialGameConnectionCode.SelectionRejected,
            "EntryClientVersionRejected" => OfficialGameConnectionCode.EntryClientVersionRejected,
            "EntryVersionUnavailable" => OfficialGameConnectionCode.EntryVersionUnavailable,
            "ProtocolInvalid" or "HandshakeRejected" or "RouteRejected" => OfficialGameConnectionCode.ProtocolUnavailable,
            "TlsUnavailable" => OfficialGameConnectionCode.TlsUnavailable,
            "EndpointRejected" => OfficialGameConnectionCode.EndpointRejected,
            _ => OfficialGameConnectionCode.InvalidResponse
        };
        SetCode(mapped);
        if (mapped == OfficialGameConnectionCode.SessionEnded) throw new GameAccountSessionExpiredException();
        if (mapped == OfficialGameConnectionCode.TimedOut) throw new TimeoutException("Game request timed out.");
        throw new InvalidOperationException("Game connection request was not accepted.");
    }

    private InvalidDataException InvalidResponse()
    {
        SetCode(OfficialGameConnectionCode.InvalidResponse);
        return new("Game response did not pass verification.");
    }

    private Worker RequireWorker(GameAccountIdentity account)
    {
        RequireActive();
        lock (sync)
        {
            if (account.ProviderId != Provider || state is null || state.Account.AccountId != account.AccountId || worker is null)
                throw new GameAccountSessionExpiredException();
            return worker;
        }
    }

    private PublicState ReadState() { lock (sync) return state ?? throw new GameAccountSessionExpiredException(); }

    private void SetState(Worker current, PublicState verified, OfficialGameConnectionCode code)
    {
        lock (sync)
        {
            RequireActive();
            if (!ReferenceEquals(worker, current)) throw new GameAccountSessionExpiredException();
            state = verified;
        }
        SetCode(code);
    }

    private void StopWorker(Worker? expected = null)
    {
        Worker? stopped;
        lock (sync)
        {
            if (expected is not null && !ReferenceEquals(worker, expected)) return;
            stopped = worker;
            worker = null;
            state = null;
            preparedDaily.Clear();
        }
        if (stopped is null) return;
        try { if (!stopped.Process.HasExited) stopped.Process.Kill(entireProcessTree: true); } catch (Exception) { }
        stopped.Process.Dispose();
        SetCode(DiagnosticsSnapshot.Code);
    }

    private void SetCode(OfficialGameConnectionCode code)
    {
        OfficialGameConnectionDiagnostics changed;
        lock (sync)
            changed = diagnostics = new(code, DateTimeOffset.UtcNow, worker is not null,
                state?.Saves.Count ?? 0, state?.Selected is not null, true);
        var observers = DiagnosticsChanged;
        if (observers is null) return;
        foreach (Action<OfficialGameConnectionDiagnostics> observer in observers.GetInvocationList())
            try { observer(changed); } catch (Exception) { }
    }

    private void RequireActive() => ObjectDisposedException.ThrowIf(disposed, this);
    private static async Task DiscardErrorsAsync(StreamReader reader)
    {
        var buffer = new char[4096];
        try { while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) != 0) { } }
        catch (Exception) { /* Do not retain a worker's raw diagnostic stream. */ }
    }
}

