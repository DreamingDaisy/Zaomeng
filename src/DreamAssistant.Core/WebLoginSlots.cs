using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace DreamAssistant.Core;

// WebView2 owns site state. The workspace stores labels and optional identity checks only.
public sealed record WebLoginSlot(Guid Id,string Label,string? IdentityCheck=null)
{
    public override string ToString()=>Label;
    public string DirectoryUnder(string root)=>Id==Guid.Empty
        ? Path.Combine(root,"OfficialBrowser")
        : Path.Combine(root,"WebAccounts",Id.ToString("N"));

    public WebLoginSlot Remember(string uid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uid);
        var salt=Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        return this with { IdentityCheck=salt+Check(salt,uid) };
    }
    private string Check(string salt,string uid)=>Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{Id:N}|{salt}|{uid}")));
    public bool Matches(string uid)=>IdentityCheck is {Length:96} code &&
        !string.IsNullOrWhiteSpace(uid) && code[32..]==Check(code[..32],uid);
}

public sealed class WebLoginSlots
{
    public Guid CurrentId {get;set;}
    public List<WebLoginSlot> Entries {get;set;}=[new(Guid.Empty,"默认登录")];
    [JsonIgnore] public WebLoginSlot Current=>Entries.Single(s=>s.Id==CurrentId);
    public bool Valid()=>Entries is {Count:>=1 and <=100} &&
        Entries.All(s=>s!=null && !string.IsNullOrWhiteSpace(s.Label) && s.Label.Length<=80 &&
            !s.Label.Any(char.IsControl) && (s.IdentityCheck==null ||
            s.IdentityCheck.Length==96 && s.IdentityCheck.All(Uri.IsHexDigit))) &&
        Entries.Any(s=>s.Id==Guid.Empty) && Entries.Any(s=>s.Id==CurrentId) &&
        Entries.Select(s=>s.Id).Distinct().Count()==Entries.Count &&
        Entries.Select(s=>s.Label.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()==Entries.Count;

    public WebLoginSlots Select(WebLoginSlot slot)
    {
        var next=new WebLoginSlots { CurrentId=slot.Id,Entries=[..Entries] };
        int i=next.Entries.FindIndex(s=>s.Id==slot.Id);
        if (i<0) next.Entries.Add(slot); else next.Entries[i]=slot;
        if (!next.Valid()) throw new InvalidDataException("请使用不同的登录位置名称，最多保存 100 个位置。");
        return next;
    }
}

// Check the live page again at the native authorization click.
public static class QuickWebConsent
{
    public static bool CanAuthorize(WebLoginSlot slot,OfficialLoginSnapshot state,long navigation)=>
        navigation>0 && navigation==state.PageGeneration && state.BridgeReady &&
        state.Phase==OfficialLoginPhase.PlatformSignedIn && state.ErrorCode==null &&
        !state.GameAuthorizationResponseReceived && state.Profile!=null && slot.Matches(state.Profile.Uid);
}
