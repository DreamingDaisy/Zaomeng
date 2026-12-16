using System.Text.Json;

namespace DreamAssistant.Core;

public sealed record DungeonPointRule(int MapId,int QuotaId,string PoolId,int Limit,string Period,int Cost,string Name);
public sealed record DungeonPointCharge(int MapId,int Cost);
public static class DungeonPointCosts
{
    public static readonly IReadOnlyList<DungeonPointRule> Rules=Load();
    private static IReadOnlyList<DungeonPointRule> Load()
    {
        using var stream=typeof(DungeonPointCosts).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.point-execution-rules.json") ?? throw new InvalidDataException("缺少点券规则。");
        var rows=JsonSerializer.Deserialize<List<DungeonPointRule>>(stream,JsonFormat.Options) ?? throw new InvalidDataException("点券规则无效。");
        if(rows.Count!=79 || rows.Select(r=>r.MapId).Distinct().Count()!=rows.Count || rows.Any(r=>r.MapId!=r.QuotaId || r.Cost is <1 or >10000 || r.Limit<1 || r.Period is not ("daily" or "weekly"))) throw new InvalidDataException("点券规则无效。");
        return rows.AsReadOnly();
    }
    public static DungeonPointRule? Find(int quotaId,string pool,int limit,string period) => Rules.SingleOrDefault(r=>r.QuotaId==quotaId && r.PoolId==pool && r.Limit==limit && r.Period==period);
    public static bool Supports(ExecutableDungeon? map) => map is not null && (map.ActivityOperation is "pan-tao-normal" or "pan-tao-nightmare" ||
        map.QuotaLimit>0 && Find(map.QuotaGameId==0?map.MapId:map.QuotaGameId,map.QuotaPool!,map.QuotaLimit,map.QuotaPeriod) is { } rule &&
        (map.MapId==rule.MapId || (map.PreparationMaps??[]).Contains(rule.MapId)));
    public static bool ValidQuote(ExecutableDungeon map,ExecutionSettings settings,IReadOnlyList<DungeonPointCharge>? charges) => charges is null || charges.Count==0 ||
        settings.AllowPointCurrency && charges.Count<=2 && charges.Select(c=>c.MapId).Distinct().Count()==charges.Count &&
        charges.All(c=>c.Cost>0 && (c.MapId==map.MapId || (map.PreparationMaps??[]).Contains(c.MapId)) &&
            Find(map.QuotaGameId==0?map.MapId:map.QuotaGameId,map.QuotaPool!,map.QuotaLimit,map.QuotaPeriod) is { } price && price.MapId==c.MapId && price.Cost==c.Cost) &&
        charges.Sum(c=>(long)c.Cost)<=settings.PointBudget;
    public static string Hint(ExecutableDungeon? map)
    {
        if(map is null || !Supports(map)) return "此关卡的点券追加不可用。";
        var cost=map.MapId<0?200:Find(map.QuotaGameId==0?map.MapId:map.QuotaGameId,map.QuotaPool!,map.QuotaLimit,map.QuotaPeriod)!.Cost;
        return $"优先使用免费次数。用完后每轮花费 {cost} 点券，可在下方设置预算。";
    }
}
