namespace DreamAssistant.Core;

public sealed record ActivityVariant(uint ControlId, string Id, string Name, ExecutableDungeon Map)
{ public override string ToString() => Name; }

// UI event records -> native handlers, not names guessed from Dungeon.xml.
public static class ActivityExecutionCatalog
{
    public static readonly IReadOnlyList<ActivityVariant> Variants = Array.AsReadOnly(new ActivityVariant[] {
        new(369433449,"default","默认",new ExecutableDungeon(369433449,2085,"年兽", SpecialEntranceId: 369433449, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2061,2062,2085", QuotaGameId: 2085)),
        new(371119356,"normal","任务一",new ExecutableDungeon(371119356,2033,"广寒宫·任务一", SpecialEntranceId: 371119356, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2033", QuotaGameId: 2033)),
        new(371119356,"default","任务二",new ExecutableDungeon(371119356,2057,"广寒宫·任务二", SpecialEntranceId: 371119356, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2057", QuotaGameId: 2057)),
        new(369540338,"normal","普通",new ExecutableDungeon(369540338,2083,"造梦花园·普通", SpecialEntranceId: 369540338, ExecutionCategory: "activity", QuotaLimit: 3, QuotaPool: "quota:2083,2084", QuotaGameId: 2083)),
        new(369540338,"default","噩梦",new ExecutableDungeon(369540338,2084,"造梦花园·噩梦", SpecialEntranceId: 369540338, ExecutionCategory: "activity", QuotaLimit: 3, QuotaPool: "quota:2083,2084", QuotaGameId: 2084)),
        new(369575154,"default","默认",new ExecutableDungeon(369575154,2081,"挑战刑天", SpecialEntranceId: 369575154, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2050,2051,2081", QuotaGameId: 2081)),
        new(369703727,"default","默认",new ExecutableDungeon(369703727,2029,"解救牛郎", SpecialEntranceId: 369703727, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2029", QuotaGameId: 2029)),
        new(369703744,"default","默认",new ExecutableDungeon(369703744,2055,"解救织女", SpecialEntranceId: 369703744, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2055", QuotaGameId: 2055)),
        new(369762882,"default","默认",new ExecutableDungeon(369762882,2087,"造梦玄女", SpecialEntranceId: 369762882, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2086,2087", QuotaGameId: 2087)),
        new(369762899,"default","默认",new ExecutableDungeon(369762899,2052,"消灭田鼠", SpecialEntranceId: 369762899, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2052", QuotaGameId: 2052)),
        new(369762913,"default","默认",new ExecutableDungeon(369762913,2092,"金甲战猿", SpecialEntranceId: 369762913, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2091,2092", QuotaGameId: 2092)),
        new(369433508,"default","默认",new ExecutableDungeon(369433508,2090,"造梦GM威廉", SpecialEntranceId: 369433508, ExecutionCategory: "activity", QuotaLimit: 3, QuotaPool: "quota:2063,2090", QuotaGameId: 2090)),
        new(370598923,"default","默认",new ExecutableDungeon(370598923,2089,"疯玩暑假GM", SpecialEntranceId: 370598923, ExecutionCategory: "activity", QuotaLimit: 3, QuotaPool: "quota:2053,2089", QuotaGameId: 2089)),
        new(370777550,"default","默认",new ExecutableDungeon(370777550,2135,"地藏之愿", SpecialEntranceId: 370777550, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2135", QuotaGameId: 2135)),
        new(371088642,"default","默认",new ExecutableDungeon(371088642,2136,"浪里个浪", SpecialEntranceId: 371088642, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2136", QuotaGameId: 2136, MinimumDelayMs: 10000)),
        new(369433509,"default","默认",new ExecutableDungeon(369433509,2121,"挑战屏翳", SpecialEntranceId: 369433509, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2064,2065,2066,2121", QuotaGameId: 2121)),
        new(371149055,"normal","普通",new ExecutableDungeon(371149055,-1,"蟠桃盛会·普通", SpecialEntranceId: 371149055, ExecutionCategory: "activity", ActivityOperation: "pan-tao-normal")),
        new(371149055,"default","噩梦",new ExecutableDungeon(371149055,-1,"蟠桃盛会·噩梦", SpecialEntranceId: 371149055, ExecutionCategory: "activity", ActivityOperation: "pan-tao-nightmare")),
        new(371149108,"default","默认",new ExecutableDungeon(371149108,2139,"仙境危机", SpecialEntranceId: 371149108, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2138,2139", QuotaGameId: 2139)),
        new(371179537,"default","默认",new ExecutableDungeon(371179537,2035,"疯狂万圣节", SpecialEntranceId: 371179537, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2035", QuotaGameId: 2035)),
        new(371299709,"default","默认",new ExecutableDungeon(371299709,1014,"热闹圣诞节", SpecialEntranceId: 371299709, ExecutionCategory: "activity", QuotaLimit: 3, QuotaPool: "quota:1014", QuotaGameId: 1014)),
        new(371333512,"default","默认",new ExecutableDungeon(371333512,2152,"谷仓鼠患", SpecialEntranceId: 371333512, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2151,2152,2153", QuotaGameId: 2152)),
        new(371392572,"normal","普通",new ExecutableDungeon(371392572,2164,"缉妖令-螃蟹·普通", SpecialEntranceId: 371392572, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2164,2165", QuotaGameId: 2164)),
        new(371392572,"default","噩梦",new ExecutableDungeon(371392572,2165,"缉妖令-螃蟹·噩梦", SpecialEntranceId: 371392572, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2164,2165", QuotaGameId: 2165)),
        new(372052359,"normal","普通",new ExecutableDungeon(372052359,2156,"缉妖令-蜘蛛·普通", SpecialEntranceId: 372052359, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2156,2157", QuotaGameId: 2156)),
        new(372052359,"default","噩梦",new ExecutableDungeon(372052359,2157,"缉妖令-蜘蛛·噩梦", SpecialEntranceId: 372052359, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2156,2157", QuotaGameId: 2157)),
        new(371932642,"default","默认",new ExecutableDungeon(371932642,2161,"玉兔逐月", SpecialEntranceId: 371932642, ExecutionCategory: "activity", QuotaLimit: 2, QuotaPool: "quota:2161", QuotaGameId: 2161)),
        new(371992399,"default","默认",new ExecutableDungeon(371992399,2166,"福果来", SpecialEntranceId: 371992399, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2166", QuotaGameId: 2166)),
        new(372070188,"default","默认",new ExecutableDungeon(372070188,0,"魔渊诛邪", SpecialEntranceId: 372070188, ExecutionCategory: "activity", ActivityOperation: "zhu-xie")),
        new(372263364,"default","默认",new ExecutableDungeon(372263364,2173,"极乐试炼", SpecialEntranceId: 372263364, ExecutionCategory: "activity")),
    });
    public static readonly IReadOnlyList<ExecutableDungeon> Defaults = Variants.Where(v=>v.Id=="default").Select(v=>v.Map).ToArray();
    public static readonly IReadOnlyList<ExecutableDungeon> ResolvedMaps = Array.AsReadOnly(new ExecutableDungeon[] {
        new ExecutableDungeon(371149055,2140,"蟠桃盛会", SpecialEntranceId: 371149055, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2140,2141,2174,2175", QuotaGameId: 2140, ActivityOperation: "pan-tao-resolved"),
        new ExecutableDungeon(371149055,2141,"蟠桃盛会", SpecialEntranceId: 371149055, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2140,2141,2174,2175", QuotaGameId: 2141, ActivityOperation: "pan-tao-resolved"),
        new ExecutableDungeon(371149055,2174,"蟠桃盛会", SpecialEntranceId: 371149055, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2140,2141,2174,2175", QuotaGameId: 2174, ActivityOperation: "pan-tao-resolved"),
        new ExecutableDungeon(371149055,2175,"蟠桃盛会", SpecialEntranceId: 371149055, ExecutionCategory: "activity", QuotaLimit: 1, QuotaPool: "quota:2140,2141,2174,2175", QuotaGameId: 2175, ActivityOperation: "pan-tao-resolved"),
    });
    public static IEnumerable<ExecutableDungeon> All => Variants.Select(v=>v.Map).Concat(ResolvedMaps);
    public static List<ActivityVariant> Choices(uint control) => Variants.Where(v=>v.ControlId==control).ToList();
    public static ExecutableDungeon? Find(DungeonSelection selection) => Variants.FirstOrDefault(v=>v.ControlId==selection.StageId && v.Id==selection.VariantId)?.Map;
    public static bool Valid(DungeonSelection selection) => Choices(selection.StageId).Count==0 ? selection.VariantId=="default" : Find(selection) is not null;
    public static bool AcceptResolved(ExecutableDungeon requested,ExecutableDungeon resolved) =>
        requested.ActivityOperation is "pan-tao-normal" or "pan-tao-nightmare" &&
        resolved.ControlId==requested.ControlId && resolved.SpecialEntranceId==requested.SpecialEntranceId &&
        (requested.ActivityOperation=="pan-tao-normal" ? resolved.MapId is 2140 or 2174 : resolved.MapId is 2141 or 2175) &&
        ResolvedMaps.Any(m=>m.MapId==resolved.MapId) && resolved.DoNotClear==requested.DoNotClear && resolved.ReserveStamina==requested.ReserveStamina;
}
