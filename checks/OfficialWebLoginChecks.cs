using System.Text.Json;
using DreamAssistant.Core;

public static class OfficialWebLoginChecks
{
    public static void Run(Catalog catalog, Action<string, Action> check)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        check("official_slot_quick_authorization_requires_live_matching_profile_and_native_click",()=>
        {
            var slot=new WebLoginSlot(Guid.NewGuid(),"样例").Remember("1");
            using var f=new Fixture();
            Require(!QuickWebConsent.CanAuthorize(slot,f.Session.Snapshot,f.Generation),"blank page");
            f.Login();
            Require(QuickWebConsent.CanAuthorize(slot,f.Session.Snapshot,f.Generation),"matching profile");
            Require(!QuickWebConsent.CanAuthorize(slot,f.Session.Snapshot,f.Generation+1),"stale page");
            Require(!f.Grant("no-click"),"unsolicited response");
            Require(f.SendProfile("2","account-b") && !QuickWebConsent.CanAuthorize(slot,f.Session.Snapshot,f.Generation),"wrong account");
            Require(f.SendProfile("1","account-a") && f.Session.BeginAuthorization("manual-confirm"),"native click");
            Require(!QuickWebConsent.CanAuthorize(slot,f.Session.Snapshot,f.Generation),"duplicate authorization");
            Require(f.Grant("manual-confirm"),"matching authorization");
        });
        check("web_login_slot_isolation_and_persistence",()=>
        {
            var state=WorkspaceState.Create(catalog);
            var initial=state.WebLogins;
            var slot=new WebLoginSlot(Guid.NewGuid(),"角色组 B").Remember("12345678912345");
            state.WebLogins=initial.Select(slot);
            var encoded=JsonSerializer.Serialize(state,JsonFormat.Options);
            Require(!encoded.Contains("12345678912345") && !encoded.Contains("account-a"),"raw account exported");
            var restored=JsonSerializer.Deserialize<WorkspaceState>(encoded,JsonFormat.Options)!;
            new PlanValidator(catalog).RequireValid(restored);
            var slots=restored.WebLogins;
            Require(initial.Current.DirectoryUnder("root")==Path.Combine("root","OfficialBrowser"),"original login location");
            Require(slots.Current.DirectoryUnder("root")!=initial.Current.DirectoryUnder("root") &&
                slots.Current.Matches("12345678912345") && !slots.Current.Matches("12345678912346"),"identity mismatch");
            var other=slots.Current with {Id=Guid.NewGuid()};
            Require(!other.Matches("12345678912345"),"moved binding");
            Require(slots.Select(slot with {IdentityCheck=null}).Current.IdentityCheck==null && slots.Current.IdentityCheck!=null,"detach");
            try { slots.Select(other);throw new Exception("duplicate accepted"); }catch(InvalidDataException){}
            Require(!new WebLoginSlots {CurrentId=Guid.NewGuid()}.Valid(),"invalid selection");
        });
        check("official_web_source_nonce_and_generation_are_required", () =>
        {
            using var f = new Fixture();
            var message = f.Message("bridge-ready", new { contractVersion = 1 });
            foreach (var source in new[] { "http://www.4399.com/flash/zmhj.htm", "https://www.4399.com.evil.example/flash/zmhj.htm", "https://ptlogin.4399.com/flash/zmhj.htm", OfficialWebLoginSession.OfficialPage + "?other=1", OfficialWebLoginSession.OfficialPage + "#fragment" })
                Require(!f.Session.TryHandleMessage(source, message, f.Generation), "foreign source accepted");
            Require(!f.Send("bridge-ready", new { contractVersion = 1 }, nonce: new string('B', 64)), "nonce mismatch accepted");
            Require(!f.Session.TryHandleMessage(OfficialWebLoginSession.OfficialPage, message, f.Generation + 1), "future page generation accepted");
            Require(f.Session.Snapshot.Revision == 1 && !f.Session.Snapshot.BridgeReady, "untrusted message mutated state");
            Require(f.Send("bridge-ready", new { contractVersion = 1 }), "official ready rejected");
        });

        check("official_web_platform_login_does_not_authorize_or_load_saves", () =>
        {
            using var f = new Fixture(); f.Login();
            var state = f.Session.Snapshot;
            Require(state.PlatformLoggedIn && state.Phase == OfficialLoginPhase.PlatformSignedIn, "platform profile absent");
            Require(!state.GameAuthorizationResponseReceived && !state.GameSessionAuthenticated && !state.SavesLoaded, "platform login claimed game success");
            Require(!f.Grant("unregistered"), "authorization accepted without explicit action");
            Require(!f.Session.Snapshot.GameAuthorizationResponseReceived, "unsolicited response became a grant");
        });

        check("official_web_explicit_request_is_correlated_and_response_is_not_game_auth", () =>
        {
            using var f = new Fixture(); f.Login();
            Require(f.Session.BeginAuthorization("request-a"), "explicit request rejected");
            Require(!f.Grant("stale-request") && f.Session.Snapshot.Busy, "stale response altered pending request");
            Require(f.Grant("request-a"), "correlated response rejected");
            Require(f.Session.Snapshot.GameAuthorizationResponseReceived && !f.Session.Snapshot.GameSessionAuthenticated && !f.Session.Snapshot.SavesLoaded, "response misrepresented as game login");
            Require(!f.Grant("request-a") && !f.Session.BeginAuthorization("request-a"), "request replay accepted");
        });

        check("official_web_account_switch_and_logout_revoke_pending_and_granted_authorization", () =>
        {
            using var f = new Fixture(); f.Login();
            Require(f.Session.BeginAuthorization("pending-a"), "pending request rejected");
            Require(f.SendProfile("2", "account-b"), "account switch rejected");
            Require(!f.Grant("pending-a") && !f.Session.Snapshot.GameAuthorizationResponseReceived, "old account grant accepted");
            Require(f.Session.BeginAuthorization("grant-b") && f.Grant("grant-b", "2", "account-b"), "new account grant rejected");
            Require(f.Send("platform-profile", new { loggedIn = false, profile = (object?)null }), "logout rejected");
            Require(!f.Session.Snapshot.PlatformLoggedIn && !f.Session.Snapshot.GameAuthorizationResponseReceived, "logout retained account or response");
            Require(!f.Grant("grant-b", "2", "account-b"), "logout resurrected grant");
        });

        check("official_web_navigation_invalidates_old_nonce_request_and_profile", () =>
        {
            using var f = new Fixture(); f.Login();
            Require(f.Session.BeginAuthorization("old-page"), "request rejected");
            var oldMessage = f.Message("game-auth-response", f.GrantPayload(), "old-page");
            var oldGeneration = f.Generation;
            f.Generation = f.Session.BeginNavigation(new string('C', 64));
            Require(!f.Session.TryHandleMessage(OfficialWebLoginSession.OfficialPage, oldMessage, oldGeneration), "old page generation accepted");
            Require(!f.Session.TryHandleMessage(OfficialWebLoginSession.OfficialPage, oldMessage, f.Generation), "old nonce accepted with current generation");
            Require(!f.Session.Snapshot.PlatformLoggedIn && !f.Session.Snapshot.GameAuthorizationResponseReceived && !f.Session.Snapshot.BridgeReady, "navigation retained state");
        });

        check("official_web_invalid_identity_message_size_duplicates_and_missing_ua_are_rejected", () =>
        {
            using var f = new Fixture(); f.Login();
            foreach (var uid in new[] { "0", "-1", "+1", "01", "1e4", "１", new string('1', 33) })
                Require(!f.SendProfile(uid, "account"), "invalid UID accepted");
            Require(!f.SendProfile("1", " ") && !f.SendProfile("1", new string('a', 257)), "invalid account accepted");
            Require(!f.Session.TryHandleMessage(OfficialWebLoginSession.OfficialPage, new string(' ', OfficialWebLoginSession.MaximumMessageLength + 1), f.Generation), "oversize message accepted");
            var duplicate = f.Message("bridge-ready", new { contractVersion = 1 }).Replace("\"type\":", "\"type\":\"platform-profile\",\"type\":", StringComparison.Ordinal);
            Require(!f.Session.TryHandleMessage(OfficialWebLoginSession.OfficialPage, duplicate, f.Generation), "duplicate envelope accepted");
            Require(f.Session.BeginAuthorization("ua-required"), "request rejected");
            Require(!f.Send("game-auth-response", new { profile = f.Profile(), gameId = "100036512", token = Fixture.SyntheticToken }, "ua-required"), "missing browser UA accepted");
            Require(!f.Send("game-auth-response", new { profile = f.Profile(), gameId = "100036512", token = "Error: SECRET_BODY", userAgent = "UA" }, "ua-required"), "official error accepted as token");
        });

        check("official_web_tokens_never_enter_snapshots_events_text_or_serialized_session", () =>
        {
            using var f = new Fixture();
            var notifications = new List<OfficialLoginSnapshot>(); f.Session.StateChanged += notifications.Add;
            f.Login(); Require(f.Session.BeginAuthorization("private-response") && f.Grant("private-response"), "grant rejected");
            var state = f.Session.Snapshot;
            foreach (var text in new[] { state.ToString(), f.Session.ToString()!, JsonSerializer.Serialize(state), JsonSerializer.Serialize(f.Session), JsonSerializer.Serialize(notifications) })
                Require(!text.Contains(Fixture.SyntheticToken, StringComparison.Ordinal), "credential escaped into public state");
            Require(f.Session.BeginAuthorization("unsafe-error"), "new authorization rejected");
            Require(f.Send("game-auth-error", new { code = "RAW_SECRET_ERROR_BODY" }, "unsafe-error"), "safe mapping failed");
            Require(f.Session.Snapshot.ErrorCode == OfficialLoginErrorCode.InvalidMessage && !JsonSerializer.Serialize(f.Session).Contains("RAW_SECRET", StringComparison.Ordinal), "server error text leaked");
            f.Session.ReportHostError(OfficialLoginErrorCode.TlsUnavailable);
            Require(!f.Session.Snapshot.GameAuthorizationResponseReceived && !f.Session.Snapshot.GameSessionAuthenticated, "TLS unavailable claimed game auth");
        });

        check("official_web_display_name_is_text_and_observer_failure_cannot_block_cleanup", () =>
        {
            using var f = new Fixture(); f.Login();
            Require(f.Send("platform-profile", new { loggedIn = true, profile = new { uid = "1", userName = "account-a", displayName = "<b>昵称</b>" } }), "plain display rejected");
            Require(f.Session.Snapshot.Profile?.DisplayName == "<b>昵称</b>", "display name interpreted or transformed");
            f.Session.StateChanged += _ => throw new InvalidOperationException("observer failure");
            f.Session.Clear(); Require(!f.Session.Snapshot.PlatformLoggedIn && !f.Session.Snapshot.GameAuthorizationResponseReceived, "observer prevented cleanup");
        });
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Fixture : IDisposable
    {
        internal const string SyntheticToken = "SYNTHETIC_GAME_AUTHORIZATION_SECRET_DO_NOT_LOG";
        internal OfficialWebLoginSession Session { get; } = new();
        internal string Nonce { get; } = new('A', 64);
        internal long Generation { get; set; }
        internal Fixture() => Generation = Session.BeginNavigation(Nonce);
        internal object Profile(string uid = "1", string name = "account-a") => new { uid, userName = name, displayName = "显示昵称" };
        internal object GrantPayload(string uid = "1", string name = "account-a") => new { profile = Profile(uid, name), gameId = "100036512", token = SyntheticToken, userAgent = "Synthetic Browser UA" };
        internal string Message(string type, object payload, string? requestId = null, string? nonce = null)
            => JsonSerializer.Serialize(new { channel = OfficialWebLoginSession.MessageChannel, nonce = nonce ?? Nonce, type, requestId, payload });
        internal bool Send(string type, object payload, string? requestId = null, string? nonce = null)
            => Session.TryHandleMessage(OfficialWebLoginSession.OfficialPage, Message(type, payload, requestId, nonce), Generation);
        internal bool SendProfile(string uid, string name) => Send("platform-profile", new { loggedIn = true, profile = Profile(uid, name) });
        internal bool Grant(string requestId, string uid = "1", string name = "account-a") => Send("game-auth-response", GrantPayload(uid, name), requestId);
        internal void Login()
        {
            Require(Send("bridge-ready", new { contractVersion = 1 }), "bridge fixture failed");
            Require(SendProfile("1", "account-a"), "profile fixture failed");
        }
        public void Dispose() => Session.Dispose();
    }
}
