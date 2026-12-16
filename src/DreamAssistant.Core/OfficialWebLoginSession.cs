using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DreamAssistant.Core;

public sealed record OfficialPlatformProfile(string Uid, string UserName, string DisplayName, DateTimeOffset ObservedAt);

public enum OfficialLoginPhase
{
    AwaitingOfficialPage, AwaitingManualLogin, PlatformSignedIn, AuthorizingGame,
    AuthorizationResponseReceived, Error, Closed
}

public enum OfficialLoginErrorCode
{
    ManualLoginRequired, AuthorizationAlreadyInProgress, OfficialPageNotVisible,
    AuthorizationRejected, AccountChanged, TimedOut, NetworkOrResponseError,
    InvalidMessage, InvalidRequest, NavigationFailed, BridgeUnavailable,
    WebViewUnavailable, TlsUnavailable, Cancelled
}

// Display state only. A platform identity or an authorization response is not a
// verified game session, and this state must never imply that saves were loaded.
public sealed record OfficialLoginSnapshot(
    long Revision, long PageGeneration, OfficialLoginPhase Phase,
    OfficialPlatformProfile? Profile, bool BridgeReady,
    bool GameAuthorizationResponseReceived, OfficialLoginErrorCode? ErrorCode)
{
    public bool PlatformLoggedIn => Profile is not null;
    public bool GameSessionAuthenticated => false;
    public bool SavesLoaded => false;
    public bool Busy => Phase == OfficialLoginPhase.AuthorizingGame;
}

/// <summary>
/// Validates messages from the app's own visible official browsing context.
/// No network, browser-profile access, cookie API, or automatic authorization.
/// Notifications may arrive on any thread; UI consumers must marshal and check Revision.
/// </summary>
public sealed class OfficialWebLoginSession : IDisposable
{
    public const string OfficialPage = "https://www.4399.com/flash/zmhj.htm";
    public const string MessageChannel = "zm4-official-game-login-v1";
    public const int MaximumMessageLength = 32768;
    private const string GameId = "100036512";
    private readonly object sync = new();
    private readonly TimeProvider timeProvider;
    private readonly HashSet<string> usedRequestIds = new(StringComparer.Ordinal);
    private string nonce = "";
    private string? pendingRequestId;
    private OfficialPlatformProfile? pendingProfile;
    private OfficialGameAuthorization? grant;
    private bool disposed;
    private OfficialLoginSnapshot snapshot = new(0, 0, OfficialLoginPhase.AwaitingOfficialPage, null, false, false, null);

    public OfficialWebLoginSession(TimeProvider? timeProvider = null)
        => this.timeProvider = timeProvider ?? TimeProvider.System;

    public OfficialLoginSnapshot Snapshot { get { lock (sync) return snapshot; } }
    public event Action<OfficialLoginSnapshot>? StateChanged;

    public static string CreateNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    // Generate a new unpredictable nonce for every top-level navigation. The
    // host retains the returned generation for its WebMessageReceived handler.
    public long BeginNavigation(string hostGeneratedNonce)
    {
        if (!ValidNonce(hostGeneratedNonce)) throw new ArgumentException("A fresh host nonce is required.", nameof(hostGeneratedNonce));
        OfficialLoginSnapshot changed;
        lock (sync)
        {
            RequireActive();
            if (SameSecret(nonce, hostGeneratedNonce)) throw new ArgumentException("A fresh host nonce is required.", nameof(hostGeneratedNonce));
            RevokeGrant();
            nonce = hostGeneratedNonce;
            usedRequestIds.Clear();
            changed = snapshot = new(snapshot.Revision + 1, snapshot.PageGeneration + 1,
                OfficialLoginPhase.AwaitingOfficialPage, null, false, false, null);
        }
        Publish(changed);
        return changed.PageGeneration;
    }

    // Invoke only following the user's explicit native authorization action.
    // This method registers correlation; it never performs the request itself.
    public bool BeginAuthorization(string requestId)
    {
        OfficialLoginSnapshot changed;
        bool accepted;
        lock (sync)
        {
            RequireActive();
            if (!ValidRequestId(requestId) || usedRequestIds.Contains(requestId) || usedRequestIds.Count >= 1024)
                return false;
            if (pendingRequestId is not null) return false;
            accepted = snapshot.BridgeReady && snapshot.Profile is not null;
            RevokeGrant();
            if (accepted)
            {
                usedRequestIds.Add(requestId);
                pendingRequestId = requestId;
                pendingProfile = snapshot.Profile;
            }
            changed = Update(snapshot with
            {
                Phase = accepted ? OfficialLoginPhase.AuthorizingGame : OfficialLoginPhase.Error,
                GameAuthorizationResponseReceived = false,
                ErrorCode = accepted ? null : OfficialLoginErrorCode.ManualLoginRequired
            });
        }
        Publish(changed);
        return accepted;
    }

    public bool TryHandleMessage(string actualSource, string json)
        => TryHandleMessage(actualSource, json, Snapshot.PageGeneration);

    public bool TryHandleMessage(string actualSource, string json, long pageGeneration)
    {
        if (!StringComparer.Ordinal.Equals(actualSource, OfficialPage) || json is null || json.Length > MaximumMessageLength)
            return false;
        OfficialLoginSnapshot changed;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (!UniqueObject(root) || !Text(root, "channel", 64, out var channel) || channel != MessageChannel ||
                !Text(root, "nonce", 256, out var incomingNonce) || !Text(root, "type", 64, out var type) ||
                !root.TryGetProperty("requestId", out var requestElement) ||
                !root.TryGetProperty("payload", out var payload) || !UniqueObject(payload)) return false;
            string? requestId = null;
            if (requestElement.ValueKind != JsonValueKind.Null &&
                (requestElement.ValueKind != JsonValueKind.String || !ValidRequestId(requestId = requestElement.GetString()))) return false;
            lock (sync)
            {
                if (disposed || nonce.Length == 0 || snapshot.PageGeneration != pageGeneration || !SameSecret(nonce, incomingNonce)) return false;
                switch (type)
                {
                    case "bridge-ready":
                        if (requestId is not null || !payload.TryGetProperty("contractVersion", out var version) ||
                            !version.TryGetInt32(out var contractVersion) || contractVersion != 1) return false;
                        changed = Update(snapshot with
                        {
                            BridgeReady = true,
                            Phase = snapshot.GameAuthorizationResponseReceived ? OfficialLoginPhase.AuthorizationResponseReceived
                                : pendingRequestId is not null ? OfficialLoginPhase.AuthorizingGame
                                : snapshot.Profile is null ? OfficialLoginPhase.AwaitingManualLogin : OfficialLoginPhase.PlatformSignedIn,
                            ErrorCode = null
                        });
                        break;
                    case "platform-profile":
                        if (requestId is not null || !payload.TryGetProperty("loggedIn", out var loggedIn) ||
                            loggedIn.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                            !payload.TryGetProperty("profile", out var profileElement)) return false;
                        OfficialPlatformProfile? profile = null;
                        if (loggedIn.GetBoolean())
                        {
                            if (!ReadProfile(profileElement, out profile)) return false;
                        }
                        else if (profileElement.ValueKind != JsonValueKind.Null) return false;
                        var accountChanged = !SameAccount(snapshot.Profile, profile);
                        if (accountChanged) RevokeGrant();
                        changed = Update(snapshot with
                        {
                            Profile = profile,
                            GameAuthorizationResponseReceived = !accountChanged && snapshot.GameAuthorizationResponseReceived,
                            Phase = profile is null ? OfficialLoginPhase.AwaitingManualLogin
                                : pendingRequestId is not null ? OfficialLoginPhase.AuthorizingGame
                                : !accountChanged && snapshot.GameAuthorizationResponseReceived ? OfficialLoginPhase.AuthorizationResponseReceived
                                : OfficialLoginPhase.PlatformSignedIn,
                            ErrorCode = null
                        });
                        break;
                    case "game-auth-response":
                        if (!MatchesPending(requestId) || !Text(payload, "gameId", 16, out var gameId) || gameId != GameId ||
                            !payload.TryGetProperty("profile", out var grantedProfile) || !ReadProfile(grantedProfile, out var observed) ||
                            !SameAccount(snapshot.Profile, observed) || !SameAccount(pendingProfile, observed) ||
                            !Text(payload, "token", 16384, out var token) || !ValidToken(token) ||
                            !Text(payload, "userAgent", 1024, out var userAgent) || !PlainNonempty(userAgent, 1024)) return false;
                        grant?.Dispose();
                        grant = new(token, userAgent, observed!, snapshot.PageGeneration);
                        pendingRequestId = null;
                        pendingProfile = null;
                        changed = Update(snapshot with
                        {
                            Phase = OfficialLoginPhase.AuthorizationResponseReceived,
                            GameAuthorizationResponseReceived = true, ErrorCode = null
                        });
                        break;
                    case "game-auth-error":
                        if (!MatchesPending(requestId) || !Text(payload, "code", 64, out var code)) return false;
                        var error = MapError(code);
                        RevokeGrant();
                        changed = Update(snapshot with
                        {
                            Phase = OfficialLoginPhase.Error, GameAuthorizationResponseReceived = false,
                            Profile = error is OfficialLoginErrorCode.ManualLoginRequired or OfficialLoginErrorCode.AccountChanged ? null : snapshot.Profile,
                            ErrorCode = error
                        });
                        break;
                    default: return false;
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            // Never retain parse exceptions, response text, or partially parsed credentials.
            return false;
        }
        Publish(changed);
        return true;
    }

    public void ReportHostError(OfficialLoginErrorCode code)
    {
        if (!Enum.IsDefined(code)) code = OfficialLoginErrorCode.InvalidMessage;
        OfficialLoginSnapshot changed;
        lock (sync)
        {
            RequireActive();
            RevokeGrant();
            changed = Update(snapshot with { Phase = OfficialLoginPhase.Error, GameAuthorizationResponseReceived = false, ErrorCode = code });
        }
        Publish(changed);
    }

    public void Clear()
    {
        OfficialLoginSnapshot changed;
        lock (sync)
        {
            RequireActive();
            RevokeGrant(); nonce = ""; usedRequestIds.Clear();
            changed = snapshot = new(snapshot.Revision + 1, snapshot.PageGeneration + 1,
                OfficialLoginPhase.AwaitingOfficialPage, null, false, false, null);
        }
        Publish(changed);
    }

    // The game adapter in this assembly takes ownership once. Receiving this
    // grant does not itself claim a verified game session.
    internal OfficialGameAuthorization? ConsumeAuthorization()
    {
        lock (sync)
        {
            RequireActive();
            var result = grant;
            grant = null;
            return result;
        }
    }

    public void Dispose()
    {
        OfficialLoginSnapshot changed;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            RevokeGrant(); nonce = ""; usedRequestIds.Clear();
            changed = snapshot = new(snapshot.Revision + 1, snapshot.PageGeneration + 1,
                OfficialLoginPhase.Closed, null, false, false, null);
        }
        Publish(changed);
    }

    private OfficialLoginSnapshot Update(OfficialLoginSnapshot next) => snapshot = next with { Revision = snapshot.Revision + 1 };
    private bool MatchesPending(string? id) => id is not null && pendingRequestId is not null &&
        StringComparer.Ordinal.Equals(id, pendingRequestId) && SameAccount(snapshot.Profile, pendingProfile);
    private void RevokeGrant() { grant?.Dispose(); grant = null; pendingRequestId = null; pendingProfile = null; }
    private void RequireActive() => ObjectDisposedException.ThrowIf(disposed, this);
    private static bool SameAccount(OfficialPlatformProfile? a, OfficialPlatformProfile? b)
        => a is null ? b is null : b is not null && a.Uid == b.Uid && a.UserName == b.UserName;
    private bool ReadProfile(JsonElement value, out OfficialPlatformProfile? profile)
    {
        profile = null;
        if (!UniqueObject(value) || !Text(value, "uid", 32, out var uid) || uid.Length == 0 || uid[0] is < '1' or > '9' ||
            uid.Any(c => c is < '0' or > '9') || !Text(value, "userName", 256, out var name) || !PlainNonempty(name, 256) ||
            !Text(value, "displayName", 256, out var display) || display.Any(char.IsControl)) return false;
        profile = new(uid, name, display, timeProvider.GetUtcNow());
        return true;
    }
    private static bool Text(JsonElement element, string name, int maximum, out string value)
    {
        value = "";
        if (!element.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String) return false;
        value = item.GetString()!;
        return value.Length <= maximum;
    }
    private static bool UniqueObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        return element.EnumerateObject().All(property => names.Add(property.Name));
    }
    private static bool PlainNonempty(string value, int maximum) => !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);
    private static bool ValidToken(string value) => PlainNonempty(value, 16384) && !value.TrimStart().StartsWith("Error:", StringComparison.OrdinalIgnoreCase) &&
        !value.Contains("<html", StringComparison.OrdinalIgnoreCase) && !value.Contains("<!doctype", StringComparison.OrdinalIgnoreCase);
    private static bool ValidRequestId(string? value) => value is { Length: > 0 and <= 128 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static bool ValidNonce(string? value) => value is { Length: >= 32 and <= 256 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+' or '/' or '=');
    private static bool SameSecret(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    private static OfficialLoginErrorCode MapError(string code) => code switch
    {
        "already-in-progress" => OfficialLoginErrorCode.AuthorizationAlreadyInProgress,
        "official-page-not-visible" => OfficialLoginErrorCode.OfficialPageNotVisible,
        "manual-login-required" => OfficialLoginErrorCode.ManualLoginRequired,
        "official-authorization-rejected" => OfficialLoginErrorCode.AuthorizationRejected,
        "platform-account-changed" => OfficialLoginErrorCode.AccountChanged,
        "timeout" => OfficialLoginErrorCode.TimedOut,
        "network-or-response-error" => OfficialLoginErrorCode.NetworkOrResponseError,
        _ => OfficialLoginErrorCode.InvalidMessage
    };
    private void Publish(OfficialLoginSnapshot changed)
    {
        lock (sync) { if (!ReferenceEquals(snapshot, changed)) return; }
        var observers = StateChanged;
        if (observers is null) return;
        foreach (Action<OfficialLoginSnapshot> observer in observers.GetInvocationList())
            try { observer(changed); }
            catch (Exception) { /* An observer cannot prevent credential revocation. */ }
    }
}

// Deliberately has no public credential properties, deconstruction, or record
// generated ToString. Disposing drops the reference; immutable strings cannot
// promise immediate physical erasure from managed memory.
internal sealed class OfficialGameAuthorization(string value, string userAgent, OfficialPlatformProfile profile, long pageGeneration) : IDisposable
{
    private string? token = value;
    internal string UserAgent { get; } = userAgent;
    internal OfficialPlatformProfile Profile { get; } = profile;
    internal long PageGeneration { get; } = pageGeneration;
    internal void UseToken(Action<string> use)
    {
        ArgumentNullException.ThrowIfNull(use);
        use(token ?? throw new ObjectDisposedException(nameof(OfficialGameAuthorization)));
    }
    public void Dispose() => token = null;
    public override string ToString() => "Official game authorization (redacted)";
}
