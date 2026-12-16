namespace DreamAssistant.Core;

// Only the five known former groups and their actual child controls migrate.
// Wrong family/region/stage combinations remain invalid instead of guessed.
public static class DungeonCatalogCompatibility
{
    public const string AncientRegionId = "family-6/369413927:4";
    private static readonly IReadOnlyDictionary<string,uint[]> LegacyAncient = new Dictionary<string,uint[]>
    {
        ["family-6/369413927:4/371902792:0"] = [371902876,371902881],
        ["family-6/369413927:4/371902792:1"] = [371902877,371962822],
        ["family-6/369413927:4/371902792:2"] = [371902878,371992378],
        ["family-6/369413927:4/371902792:3"] = [371902879,371992455],
        ["family-6/369413927:4/371902792:4"] = [371902880,372022041],
    };
    public static void Normalize(DungeonSelection? selection)
    {
        if(selection is { FamilyId:"family-3",RegionId:"family-3/all",StageId:>=369431643 and <=369431658 })
            selection.RegionId="family-3/group-"+((selection.StageId-369431643)/4+1);
        if (selection is { FamilyId: "family-6", RegionId: string regionId } && LegacyAncient.TryGetValue(regionId,out var children) && children.Contains(selection.StageId))
            selection.RegionId=AncientRegionId;
    }
}
