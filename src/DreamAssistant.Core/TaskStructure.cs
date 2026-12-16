namespace DreamAssistant.Core;

public sealed class FeatureFamily
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<MapRegion> Regions { get; set; } = [];
    public override string ToString() => Name;
}
public sealed class MapRegion
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<StageDefinition> Stages { get; set; } = [];
    public override string ToString() => Name;
}
public sealed class StageDefinition
{
    public uint Id { get; set; }
    public string Name { get; set; } = "";
    public string OriginalName { get; set; } = "";
    public List<string> OriginalPath { get; set; } = [];
    public string ConstraintHint { get; set; } = "unknown";
    public bool ExecutionAvailable { get; set; }
    public override string ToString() => Name;
}
public sealed class DungeonSelection
{
    public string FamilyId { get; set; } = "";
    public string RegionId { get; set; } = "";
    public uint StageId { get; set; }
    public string VariantId { get; set; } = "default";
    public DungeonSelection Copy() => new() { FamilyId = FamilyId, RegionId = RegionId, StageId = StageId, VariantId = VariantId };
}
public sealed class ExecutionSettings
{
    public string RepeatMode { get; set; } = "fixed";
    public int RepeatCount { get; set; } = 1;
    public int SettlementDelayMs { get; set; } = 1000;
    public int BetweenRoundsMs { get; set; } = 1000;
    public bool DoNotClear { get; set; } = true;
    public bool AllowActivityItems { get; set; }
    public bool AllowPointCurrency { get; set; }
    public int PointBudget { get; set; }
    public int ReserveStamina { get; set; }
    public string OnInsufficient { get; set; } = "skip";
    public ExecutionSettings Copy() => (ExecutionSettings)MemberwiseClone();
}
public static class ConfigurationMigration
{
    public static void Upgrade(RoutinePlan plan)
    {
        if (plan.SchemaVersion is 1 or 2) plan.SchemaVersion = 3;
        if (plan.SchemaVersion != 3) throw new InvalidDataException("不支持该方案版本。");
        foreach (var task in plan.Tasks ?? []) if (task?.Kind=="dungeon") { DungeonCatalogCompatibility.Normalize(task.Dungeon); NormalizeActivity(task); }
    }
    private static void NormalizeActivity(TaskInstance task)
    {
        // Before 0.18 this UI target was configuration-only. Its generic
        // default checkbox never represented a supported non-clearing mode.
        if(task.Dungeon?.StageId==372070188 && task.Settings is not null) task.Settings.DoNotClear=false;
    }
    public static void Upgrade(WorkspaceState state, Catalog catalog)
    {
        if (state.SchemaVersion is not (1 or 2 or 3)) throw new InvalidDataException("不支持该工作区版本。");
        bool legacy = state.SchemaVersion == 1;
        foreach (var profile in state.Profiles ?? [])
        {
            if (profile is null || profile.Plans is null) throw new InvalidDataException("档案或方案列表无效。");
            foreach (var plan in profile.Plans ?? []) Upgrade(plan);
            if (profile.FarmingDraft?.Kind=="dungeon") { DungeonCatalogCompatibility.Normalize(profile.FarmingDraft.Dungeon); NormalizeActivity(profile.FarmingDraft); }
            if (legacy && profile.FarmingDraft is null && profile.Farming is not null)
            {
                uint id = profile.Farming.FeatureId.EndsWith("nightmare", StringComparison.Ordinal) ? 0x1627e538u : 0x16276fa8u;
                var family = catalog.Families.Single(f => f.Regions.Any(r => r.Stages.Any(s => s.Id == id)));
                var region = family.Regions.Single(r => r.Stages.Any(s => s.Id == id));
                profile.FarmingDraft = new() { Kind = "dungeon", DefinitionId = "DUNGEON", Dungeon = new() { FamilyId = family.Id, RegionId = region.Id, StageId = id }, Settings = new() { RepeatCount = profile.Farming.RepeatCount, SettlementDelayMs = profile.Farming.SettlementDelayMs, DoNotClear = profile.Farming.DoNotClear, AllowPointCurrency = profile.Farming.AllowPointCurrency } };
            }
        }
        state.SchemaVersion = 3;
    }
}

public sealed record ResourceCost(string PoolId, int UnitsPerRound);
public sealed record ResourceObservation(long Available, DateTimeOffset ObservedAt, bool Confirmed = true);
public sealed record ResourceRequest(Guid TaskId, int PlannedRounds, IReadOnlyList<ResourceCost> Costs, bool NoCostConfirmed = false);
public sealed record ResourceAllocation(Guid TaskId, int AllocatedRounds, string Status, string Reason);

// Pool identities and costs must come from a verified backend, never from static guide guesses.
public static class SharedResourcePlanner
{
    public static List<ResourceAllocation> Allocate(IEnumerable<ResourceRequest> requests,
        IReadOnlyDictionary<string, ResourceObservation> observations,
        IReadOnlyDictionary<string, int> reserves, DateTimeOffset now)
    {
        var ledger = observations.ToDictionary(x => x.Key, x => Math.Max(0, x.Value.Available - Math.Max(0, reserves.GetValueOrDefault(x.Key))));
        List<ResourceAllocation> allocations = [];
        foreach (var request in requests)
        {
            if (request.PlannedRounds < 1 || request.Costs.Any(c => c.UnitsPerRound < 1) || request.Costs.Select(c => c.PoolId).Distinct().Count() != request.Costs.Count)
                throw new InvalidDataException("资源请求的次数、单次消耗或资源池标识无效。");
            if (request.Costs.Count == 0)
            { allocations.Add(request.NoCostConfirmed ? new(request.TaskId, request.PlannedRounds, "ready", "此任务免费。") : new(request.TaskId, 0, "unknown", "消耗规则未读取，请刷新存档资源。")); continue; }
            if (request.Costs.Any(c => !observations.TryGetValue(c.PoolId, out var balance) || !balance.Confirmed || balance.Available < 0 || now - balance.ObservedAt > TimeSpan.FromMinutes(2) || balance.ObservedAt > now.AddSeconds(5)))
            { allocations.Add(new(request.TaskId, 0, "unknown", "请刷新存档资源。")); continue; }
            int rounds = request.Costs.Aggregate(request.PlannedRounds, (limit, cost) => (int)Math.Min(limit, ledger[cost.PoolId] / cost.UnitsPerRound));
            foreach (var cost in request.Costs) ledger[cost.PoolId] -= checked((long)rounds * cost.UnitsPerRound);
            allocations.Add(new(request.TaskId, rounds, rounds == request.PlannedRounds ? "ready" : "insufficient", rounds == request.PlannedRounds ? "共享资源预算可满足。" : "资源不足；按队列顺序分配，未自动购买。"));
        }
        return allocations;
    }
}

public sealed record GameSave(string AccountReference, string ServerReference, string SaveId, int Slot, string CharacterName);
public sealed record SessionSnapshot(bool Authenticated, GameSave? ActiveSave, DateTimeOffset? ObservedAt);
public interface IAccountGateway
{
    bool Available { get; }
    SessionSnapshot Snapshot { get; }
}
public sealed class UnconnectedAccountGateway : IAccountGateway
{
    public bool Available => false;
    public SessionSnapshot Snapshot => new(false, null, null);
}
