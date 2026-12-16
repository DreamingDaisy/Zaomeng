namespace DreamAssistant.Core;

public sealed record StartingRole(int Id,string Name)
{
    public override string ToString()=>Name;
    public static IReadOnlyList<StartingRole> All {get;}=Array.AsReadOnly<StartingRole>([
        new(2001,"孙悟空"),new(2002,"唐三藏"),new(2003,"猪八戒"),new(2004,"沙悟净"),
        new(2005,"小白龙"),new(20001,"玉兔儿"),new(20002,"哪吒")]);
}

public sealed partial class OfficialGameAccountAdapter
{
    public string? SlotTicket(GameAccountIdentity? account,int slot,bool empty)
    {
        lock(sync)
        {
            if(account==null || state?.Account!=account || state.Selected!=null ||
                (empty ? !state.Inactive.Any(s=>s.Slot==slot && s.Empty) : !state.Saves.Any(s=>s.Slot==slot)))return null;
            return state.SlotActions.GetValueOrDefault(slot);
        }
    }

    public async Task<string> ChangeSlotAsync(GameAccountIdentity account,int slot,string ticket,
        int[] roles,string confirmation,CancellationToken token)
    {
        var chosen=roles.ToArray();
        bool create=chosen.Length!=0;
        if(chosen.Length>2 || !chosen.All(id=>StartingRole.All.Any(r=>r.Id==id)) ||
            confirmation!=(create?"确认创建":"确认删除") || !Guid.TryParseExact(ticket,"N",out _))
            throw new InvalidOperationException("请核对存档操作。");
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current=RequireWorker(account);
            if(ticket!=SlotTicket(account,slot,create))return "stale";
            var response=await RequestAsync(current,"change-slot",new() {
                ["slot"]=slot,["key"]=ticket,["roles"]=chosen,["confirmation"]=confirmation
            },token).ConfigureAwait(false);
            if(!response.TryGetProperty("session",out var session) || !Text(response,"status",32,out var status) ||
                status is not ("completed" or "rejected" or "uncertain" or "stale"))throw InvalidResponse();
            var updated=ParseState(session,account.AccountId);
            if(updated.Selected!=null)throw InvalidResponse();
            SetState(current,updated,OfficialGameConnectionCode.Connected);
            if(status=="completed" && (create ? !updated.Saves.Any(s=>s.Slot==slot) :
                !updated.Inactive.Any(s=>s.Slot==slot && s.Empty)))return "uncertain";
            return status;
        }
        catch{StopWorker();throw;}
        finally{operations.Release();}
    }
}
