using System.Globalization;
using System.Text.Json;

namespace DreamAssistant.Core;

public sealed record CraftingRecipe(uint Id, string Name, string Kind, uint? ResultItemId,
    IReadOnlyList<CraftingRecipeVariant> Variants, string? Role = null, string? Slot = null,
    CraftingTreasureRange? TreasureRange = null, string? Suite = null)
{
    public IEnumerable<int> FormulasFor(string role) =>
        Enumerable.Range(0,Variants.Count).Where(i=>role=="全部角色" || Variants[i].Label.StartsWith(role+" · ",StringComparison.Ordinal));

    public int ResolveFormula(string role,string? preferred)
    {
        var candidates=FormulasFor(role).ToArray();
        if (candidates.Length==0) throw new InvalidDataException("当前角色没有对应配方。");
        if (preferred==null) return candidates[0];
        foreach(int index in candidates)
            if (Variants[index].Label==preferred) return index;
        string previousRole=preferred.Split(" · ")[0];
        return candidates.FirstOrDefault(i=>Variants[i].Label.StartsWith(previousRole+" · ",StringComparison.Ordinal),candidates[0]);
    }

    public bool MatchesQuery(string query,string role="全部角色")
    {
        query = query.Trim();
        return Name.Contains(query, StringComparison.OrdinalIgnoreCase) || MatchesId(Id) || MatchesId(ResultItemId) ||
            FormulasFor(role).Select(i=>Variants[i]).Any(variant => variant.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                variant.Requirements.Any(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || MatchesId(item.ItemId)));

        bool MatchesId(uint? id) => id is uint value && value.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal);
    }
}

public sealed record CraftingTreasureRange(decimal MinimumGrowth, decimal MaximumGrowth, bool HasAllFiveElements);

public static class CraftingTargets
{
    private const double GrowthTolerance = 0.0000001;
    public static bool GrowthMeets(double growth, decimal minimum) => double.IsFinite(growth) && growth - (double)minimum >= -GrowthTolerance;

    public static bool? EquipmentMatches(GameInventoryItem item, IReadOnlyDictionary<string, decimal> limits,bool requireAll=false)
    {
        bool unknown=false;
        foreach(var (key,minimum) in limits)
        {
            if(!item.Attributes.TryGetValue(key,out var actual) || !double.IsFinite(actual)) { unknown=true;continue; }
            if(actual>=(double)minimum)
            {
                if(!requireAll)return true;
            }
            else if(requireAll)return false;
        }
        if(unknown)return null;
        return limits.Count==0 || requireAll;
    }

    public static bool? TreasureMatches(GameInventoryItem item, IReadOnlyCollection<uint> elements, decimal? minimumGrowth, bool exact)
        => EvaluateTreasure(item,elements,minimumGrowth,exact).Match;

    public static (bool? Match,bool Complete,string Reason) EvaluateTreasure(GameInventoryItem item,
        IReadOnlyCollection<uint> elements, decimal? minimumGrowth, bool exact)
    {
        var reasons=new List<string>();
        bool missing=false,hit=false,miss=false;
        static string Names(IEnumerable<uint> values)=>string.Join("、",values.Order().Select(v=>"金木水火土"[(int)v-1]));
        if(elements.Count>0)
        {
            if(item.FiveElements is not {Count:>0} actual || actual.Any(v=>v is <1 or >5) ||
                actual.Distinct().Count()!=actual.Count || elements.Any(v=>v is <1 or >5))
            {missing=true;reasons.Add("五行待核");}
            else
            {
                var common=actual.Intersect(elements).ToArray();
                var extra=actual.Except(elements).ToArray();
                var absent=elements.Except(actual).ToArray();
                if(exact ? extra.Length==0 && absent.Length==0 : common.Length>0)
                {hit=true;reasons.Add(exact?"五行完全匹配":"命中五行"+Names(common));}
                else
                {
                    miss=true;
                    if(extra.Length>0 && exact)reasons.Add("多出"+Names(extra));
                    if(absent.Length>0)reasons.Add("缺少"+Names(absent));
                }
            }
        }
        if(minimumGrowth is decimal minimum)
        {
            if(!item.Attributes.TryGetValue("growthRate",out var growth) || !double.IsFinite(growth))
            {missing=true;reasons.Add("成长率待核");}
            else if(GrowthMeets(growth,minimum))
            {hit=true;reasons.Add($"成长率达标（下限 {minimum}）");}
            else {miss=true;reasons.Add($"成长率低于 {minimum}");}
        }
        bool? matched=exact && miss ? false : !exact && hit ? true : missing ? null : !miss;
        return (matched,!missing,string.Join(" · ",reasons));
    }
}

public sealed record CraftingRecipeVariant(string Label, IReadOnlyList<CraftingRequirement> Requirements,
    long? SoulCost, string? Note = null, double? Probability = null);

public sealed record CraftingRequirement(uint ItemId, string Name, int Quantity, string Bag, bool IsScroll);

public sealed record CraftingRequirementEstimate(CraftingRequirement Requirement, long Required, long? Available, long? Missing);

public sealed record CraftingRecipeEstimate(IReadOnlyList<CraftingRequirementEstimate> Rows, long? SoulCost,
    long? SoulsRequired, long? SoulsAvailable, long? SoulsMissing, long? MaterialLimit);

public static class CraftingRecipeCatalog
{
    public const int MaxPlannedAttempts = 10_000;
    private static readonly Lazy<IReadOnlyList<CraftingRecipe>> Embedded = new(Load);

    public static IReadOnlyList<CraftingRecipe> Recipes => Embedded.Value;

    public static CraftingRecipeEstimate Estimate(CraftingRecipeVariant variant, GameInventoryReadback? inventory, long? souls,
        int plannedAttempts = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(plannedAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(plannedAttempts, MaxPlannedAttempts);
        var rows = new List<CraftingRequirementEstimate>();
        var limits = new List<long>();
        bool hasUnknownCost = variant.SoulCost is null;

        // A repeated ID in a variant spends from the same bag total. Each
        // alternative is estimated on its own against the full inventory.
        foreach (var group in variant.Requirements.GroupBy(row => (row.ItemId, row.Bag)))
        {
            var requirement = group.First() with
            {
                Quantity = group.Sum(row => row.Quantity),
                IsScroll = group.Any(row => row.IsScroll)
            };
            var bag = requirement.Bag switch
            {
                "items" => inventory?.Items,
                "equipment" => inventory?.Equipment,
                _ => null
            };
            long? available = bag?.Rows.Where(item => item.ItemId == requirement.ItemId).Sum(item => (long)item.Quantity);
            long required = (long)requirement.Quantity * plannedAttempts;
            long? missing = available is long count ? Math.Max(0, required - count) : null;
            rows.Add(new(requirement, required, available, missing));
            if (available is long known) limits.Add(known / requirement.Quantity);
            else hasUnknownCost = true;
        }

        long? soulsRequired = checked(variant.SoulCost * plannedAttempts);
        long? soulsMissing = soulsRequired switch
        {
            0 => 0,
            long cost when souls is long balance => Math.Max(0, cost - balance),
            _ => null
        };
        if (variant.SoulCost is > 0)
        {
            if (souls is long balance) limits.Add(balance / variant.SoulCost.Value);
            else hasUnknownCost = true;
        }
        long? limit = limits.Count == 0 ? null : limits.Min();
        if (hasUnknownCost && limit != 0) limit = null;

        return new(rows.AsReadOnly(), variant.SoulCost, soulsRequired, souls, soulsMissing, limit);
    }

    private static IReadOnlyList<CraftingRecipe> Load()
    {
        using var stream = typeof(CraftingRecipeCatalog).Assembly
            .GetManifestResourceStream("DreamAssistant.Core.Data.crafting-recipes.json")
            ?? throw new InvalidDataException("未找到内置配方目录。");
        using var document = JsonDocument.Parse(stream);
        var recipes = document.RootElement.GetProperty("recipes")
            .Deserialize<List<CraftingRecipe>>(JsonFormat.Options)
            ?? throw new InvalidDataException("配方目录为空。");
        if (recipes.Count == 0 || recipes.Select(recipe => (recipe.Kind, recipe.Id)).Distinct().Count() != recipes.Count)
            throw new InvalidDataException("配方目录有重复或缺失的条目。");

        return recipes.Select(Validate).ToList().AsReadOnly();
    }

    private static CraftingRecipe Validate(CraftingRecipe recipe)
    {
        if (recipe.Id == 0 || recipe.ResultItemId == 0 || string.IsNullOrWhiteSpace(recipe.Name) ||
            recipe.Kind is not ("equipment" or "treasure") || recipe.Variants is not { Count: > 0 } ||
            recipe.Kind == "equipment" && (string.IsNullOrWhiteSpace(recipe.Role) ||
                recipe.Slot is not ("armor" or "weapon" or "weaponTwo" or "ornament")) ||
            recipe.Kind == "treasure" && (recipe.TreasureRange is not { MinimumGrowth: > 0 } range ||
                range.MaximumGrowth < range.MinimumGrowth))
            throw new InvalidDataException("配方条目无效。");

        return recipe with
        {
            Name = recipe.ResultItemId is uint resultId ? ItemDisplayNames.Get(resultId, recipe.Name) : recipe.Name,
            Variants = recipe.Variants.Select(variant =>
            {
                if (string.IsNullOrWhiteSpace(variant.Label) || variant.SoulCost is < 0 ||
                    variant.Probability is < 0 or > 1 ||
                    variant.Requirements is not { Count: > 0 } ||
                    variant.Requirements.Any(row => row.ItemId == 0 || row.Quantity <= 0 ||
                        string.IsNullOrWhiteSpace(row.Name) || row.Bag is not ("items" or "equipment" or "unknown")))
                    throw new InvalidDataException("配方的材料或费用无效。");
                return variant with
                {
                    Requirements = Array.AsReadOnly(variant.Requirements.Select(row =>
                        row with { Name = ItemDisplayNames.Get(row.ItemId, row.Name) }).ToArray())
                };
            }).ToList().AsReadOnly()
        };
    }
}
