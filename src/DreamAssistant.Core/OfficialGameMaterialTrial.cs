using System.Text.Json;

namespace DreamAssistant.Core;

public sealed partial class OfficialGameAccountAdapter
{
    public async Task<ExecutableDungeon> ResolveActivityAsync(GameAccountIdentity account,GameSaveKey save,ExecutableDungeon map,CancellationToken token)
    {
        if (map.ControlId!=371149055 || map.ActivityOperation is not ("pan-tao-normal" or "pan-tao-nightmare")) throw new InvalidOperationException("活动入口无效。");
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current=RequireWorker(account);
            if(ReadState().Selected?.Key!=save) throw new InvalidOperationException("请先进入存档。");
            var result=await RequestAsync(current,"activity-resolve",new Dictionary<string,object?> { ["entranceId"]=map.SpecialEntranceId,["variant"]=map.ActivityOperation=="pan-tao-normal"?"normal":"nightmare" },token).ConfigureAwait(false);
            if(!result.TryGetProperty("session",out var session) || !result.TryGetProperty("mapId",out var mid) || !mid.TryGetInt32(out var id)) throw InvalidResponse();
            var observed=ParseState(session,account.AccountId);
            if(observed.Selected?.Key!=save) throw InvalidResponse();
            var resolved=ActivityExecutionCatalog.ResolvedMaps.SingleOrDefault(m=>m.MapId==id);
            if(resolved is null || (map.ActivityOperation=="pan-tao-normal" ? id is not (2140 or 2174) : id is not (2141 or 2175))) throw InvalidResponse();
            SetState(current,observed,OfficialGameConnectionCode.SaveEntered);
            return resolved with { Name=map.Name,DoNotClear=map.DoNotClear,ReserveStamina=map.ReserveStamina };
        }
        catch(OperationCanceledException) { StopWorker();throw; }
        finally { operations.Release(); }
    }
    public async Task<MaterialTrialReply> MaterialTrialAsync(GameAccountIdentity account, GameSaveKey save,
        Guid runId, bool begin, CancellationToken cancellationToken, int mapId = 60, bool doNotClear = true, int reserveStamina = 0, int specialEntranceId = 0, bool allowActivityItems = false, bool allowPointCurrency = false, int pointBudget = 0, int expectedPointCost = 0)
    {
        if (runId == Guid.Empty) throw new InvalidOperationException("运行标识无效。");
        if (mapId<0 || !DungeonExecutionCatalog.AllMaps.Any(m => m.MapId == mapId || (m.ContinuationMaps??[]).Contains(mapId) || (m.PreparationMaps??[]).Contains(mapId))) throw new InvalidOperationException("此关卡无法刷取，请选择其他关卡。");
        if (specialEntranceId != 0 && !DungeonExecutionCatalog.AllMaps.Any(m => m.SpecialEntranceId == specialEntranceId && (m.MapId == mapId || (m.ContinuationMaps??[]).Contains(mapId)))) throw new InvalidOperationException("副本入口与场景不匹配。");
        if (allowActivityItems && mapId!=2139) throw new InvalidOperationException("活动道具选项不适用于本关。");
        if(pointBudget<0 || expectedPointCost<0 || expectedPointCost>10000 || expectedPointCost>0 && (!allowPointCurrency || !DungeonPointCosts.Rules.Any(r=>r.MapId==mapId && r.Cost==expectedPointCost))) throw new InvalidOperationException("点券额度或预计费用无效。");
        await operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = RequireWorker(account);
            if (ReadState().Selected?.Key != save) throw new InvalidOperationException("请先进入存档。");
            var fields = new Dictionary<string, object?> { ["runId"] = runId.ToString("D") };
            if (begin) { fields["mapId"] = mapId; fields["doNotClear"] = doNotClear; fields["allowPointCurrency"] = allowPointCurrency; if(allowPointCurrency) { fields["pointBudget"]=pointBudget;fields["expectedPointCost"]=expectedPointCost; } if (mapId>65) fields["reserveStamina"] = reserveStamina; if (specialEntranceId!=0) fields["entranceId"] = specialEntranceId; if (allowActivityItems) fields["allowActivityItems"]=true; }
            var result = await RequestAsync(current, begin ? "material-begin" : "material-settle", fields, cancellationToken).ConfigureAwait(false);
            if (!result.TryGetProperty("session", out var session)) throw InvalidResponse();
            var observed = ParseState(session, account.AccountId);
            if (observed.Selected?.Key != save || !result.TryGetProperty("trial", out var trial) ||
                !Text(trial,"runId",36,out var returnedId) || returnedId != runId.ToString("D") ||
                !Text(trial,"status",32,out var status) || status is not ("entered" or "confirmed" or "rejected" or "uncertain") ||
                begin && status == "confirmed") throw InvalidResponse();
            if (trial.TryGetProperty("mapId",out var returnedMap) && (!returnedMap.TryGetInt32(out var observedMap) || observedMap != mapId)) throw InvalidResponse();
            string? error = null;
            if (trial.TryGetProperty("error",out var e) && e.ValueKind != JsonValueKind.Null)
            {
                error = e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                if (error is not ("EntryUnconfirmed" or "EntryRejected" or "BagSpaceInsufficient" or "SettlementUnconfirmed" or "SettlementRejected" or "DropFormatUnsupported" or "ResourceUnverified" or "InsufficientStamina" or "QuotaExhausted" or "PointQuoteChanged" or "PointBudgetExceeded" or "InsufficientPoints")) throw InvalidResponse();
            }
            if ((status is "entered" or "confirmed") != (error is null)) throw InvalidResponse();
            int? rewards = null;
            if (trial.TryGetProperty("rewardRows",out var count) && count.ValueKind != JsonValueKind.Null)
            { if (!count.TryGetInt32(out var n) || n is < 0 or > 40000 || status != "confirmed") throw InvalidResponse(); rewards = n; }
            List<MaterialDrop>? drops = null;
            if (trial.TryGetProperty("drops",out var detail) && detail.ValueKind != JsonValueKind.Null)
            {
                if (status != "confirmed" || detail.ValueKind != JsonValueKind.Array || detail.GetArrayLength() > 128) throw InvalidResponse();
                drops = [];
                foreach (var row in detail.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("itemId",out var item) ||
                        !item.TryGetUInt32(out var itemId) || !Text(row,"name",96,out var name) ||
                        !row.TryGetProperty("quantity",out var quantity) || !quantity.TryGetInt32(out var units)) throw InvalidResponse();
                    drops.Add(new(itemId,name,units));
                }
                if (!MaterialDropDetails.Valid(drops)) throw InvalidResponse();
            }
            bool partialDrops = false;
            if (trial.TryGetProperty("partialDropDetails",out var partial))
            {
                if (partial.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw InvalidResponse();
                partialDrops = partial.GetBoolean();
                if (partialDrops && drops is not { Count: > 0 }) throw InvalidResponse();
            }
            long? spent=0;string pointStatus="free";
            if(trial.TryGetProperty("pointStatus",out var ps))
            {
                if(ps.ValueKind!=JsonValueKind.String || !trial.TryGetProperty("pointsSpent",out var amount)) throw InvalidResponse();
                pointStatus=ps.GetString()!;
                if(amount.ValueKind==JsonValueKind.Null) spent=null;
                else if(!amount.TryGetInt64(out var value) || value<0 || value>9007199254740991L) throw InvalidResponse();
                else spent=value;
                if(pointStatus switch { "free"=>spent!=0 || expectedPointCost!=0 && status!="rejected","confirmed"=>expectedPointCost<=0 || spent is null || spent!=0 && spent!=expectedPointCost,"unknown"=>spent is not null,"mismatch"=>spent is null || spent==0 || spent==expectedPointCost,_=>true }) throw InvalidResponse();
            }
            else if(expectedPointCost>0 || trial.TryGetProperty("pointsSpent",out _)) throw InvalidResponse();
            SetState(current, observed, OfficialGameConnectionCode.SaveEntered);
            return new(runId,status,error,rewards,drops,spent,pointStatus,partialDrops);
        }
        catch (OperationCanceledException) { StopWorker(); throw; }
        finally { operations.Release(); }
    }
}
