namespace DreamAssistant.Core;

public sealed record GameQuotaObservation(int GameId, string Name, string Family, long Remaining,
    long Used, long Limit, string Period, string PoolId, bool UsageRecorded = false);

// Runtime readback only. Never serialized with configuration or diagnostics.
public sealed record GameResourceReadback(GameSaveKey Save, DateTimeOffset ObservedAt,
    IReadOnlyDictionary<string, ResourceObservation> Values, IReadOnlyList<GameQuotaObservation> Quotas);
