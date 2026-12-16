using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreamAssistant.Core;

public static class JsonFormat
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 32,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}

public sealed class Catalog
{
    public int SchemaVersion { get; set; }
    public string SourceRevision { get; set; } = "";
    public string SourceSha256 { get; set; } = "";
    public List<TaskDefinition> Tasks { get; set; } = [];
    public List<ButtonDefinition> Buttons { get; set; } = [];
    public List<FeatureFamily> Families { get; set; } = [];
    public TaskDefinition Task(string id) => Tasks.Single(t => t.Id == id);
    public ButtonDefinition Button(string id) => Buttons.Single(b => b.Id == id);
    public StageDefinition Stage(uint id) => Families.SelectMany(f => f.Regions).SelectMany(r => r.Stages).Single(s => s.Id == id);

    public static Catalog Load()
    {
        using var stream = typeof(Catalog).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.catalog.json")
            ?? throw new InvalidDataException("未找到内置功能目录。");
        var catalog = JsonSerializer.Deserialize<Catalog>(stream, JsonFormat.Options)
            ?? throw new InvalidDataException("功能目录为空。");
        if (catalog.Tasks.Count != 34 || catalog.Tasks.Sum(t => t.Fields.Count) != 75 || catalog.Buttons.Count != 369)
            throw new InvalidDataException("内置目录完整性检查未通过。");
        return catalog;
    }
}

public sealed class TaskDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Group { get; set; } = "";
    public int OriginalOrder { get; set; }
    public bool ExecutionAvailable { get; set; }
    public List<FieldDefinition> Fields { get; set; } = [];
    public override string ToString() => Name;
    public TaskInstance Create() => new()
    {
        DefinitionId = Id,
        Daily = DailyExecutionCatalog.Defaults("daily",Id),
        Settings = DailyExecutionCatalog.DefaultSettings("daily",Id),
        Enabled = Fields.Single(f => f.Key == "enabled").InitialValue.GetBoolean(),
        Values = Fields.Where(f => f.Key != "enabled").ToDictionary(f => f.Key, f => f.InitialValue.GetInt32())
    };
}

public sealed class FieldDefinition
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Type { get; set; } = "";
    public JsonElement InitialValue { get; set; }
    public uint OriginalControlId { get; set; }
    public string OriginalKey { get; set; } = "";
    public List<ChoiceOption> Options { get; set; } = [];
}
public sealed class ChoiceOption
{
    public int Index { get; set; }
    public string Text { get; set; } = "";
    public bool IsSeparator { get; set; }
    [JsonIgnore] public bool IsSelectable => !IsSeparator;
    public override string ToString() => Text;
}
public sealed class ButtonDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string OriginalName { get; set; } = "";
    public uint OriginalControlId { get; set; }
    public string Group { get; set; } = "";
    public bool ExecutionAvailable { get; set; }
    public List<string> OriginalPath { get; set; } = [];
}
public sealed class TaskInstance
{
    public string Kind { get; set; } = "daily";
    public DungeonSelection? Dungeon { get; set; }
    public ExecutionSettings Settings { get; set; } = new();
    private DailyOptions? daily;
    private bool dailyAssigned;
    public DailyOptions Daily
    {
        get { if(!dailyAssigned){daily=DailyExecutionCatalog.Defaults(Kind,DefinitionId);dailyAssigned=true;}return daily!; }
        set {daily=value;dailyAssigned=true;}
    }
    [JsonRequired]
    public Guid InstanceId { get; set; } = Guid.NewGuid();
    [JsonRequired]
    public string DefinitionId { get; set; } = "";
    [JsonRequired]
    public bool Enabled { get; set; }
    [JsonRequired]
    public Dictionary<string, int> Values { get; set; } = [];
    public TaskInstance Copy() => new() { Kind = Kind, DefinitionId = DefinitionId, Enabled = Enabled, Values = new(Values), Dungeon = Dungeon?.Copy(), Settings = Settings.Copy(), Daily=Daily.Copy() };
}
public sealed class DailyOptions
{
    public int Count { get; set; } = 1;
    public string ChallengeCountMode { get; set; } = "fixed";
    public int Day { get; set; }
    public string AnswerMode { get; set; } = "optimal";
    public int[] Answers { get; set; } = [1,1,1,1,1,1,1,1,1,1];
    public bool AllowItems { get; set; }
    public int ItemLimit { get; set; }
    public bool AllowSouls { get; set; }
    public long SoulBudget { get; set; }
    public bool AllowContribution { get; set; }
    public int ContributionBudget { get; set; }
    public bool AllowCooldownPurchase { get; set; }
    public bool DisassembleFeathers { get; set; }
    public bool UpgradeDifficulty { get; set; }
    public string[] PetTeam { get; set; } = ["","",""];
    public string TaskAction { get; set; } = "complete";
    public DailyOptions Copy()=>new() { Count=Count,ChallengeCountMode=ChallengeCountMode,Day=Day,AnswerMode=AnswerMode,Answers=[..Answers],AllowItems=AllowItems,ItemLimit=ItemLimit,AllowSouls=AllowSouls,SoulBudget=SoulBudget,AllowContribution=AllowContribution,ContributionBudget=ContributionBudget,AllowCooldownPurchase=AllowCooldownPurchase,DisassembleFeathers=DisassembleFeathers,UpgradeDifficulty=UpgradeDifficulty,PetTeam=[..PetTeam],TaskAction=TaskAction };
    public bool Valid()=>Count is >=1 and <=10000 && (ChallengeCountMode is "fixed" or "available") && Day is >=0 and <=7 && (AnswerMode is "optimal" or "fixed" or "manual") && Answers is { Length:10 } && Answers.All(a=>a is >=1 and <=4) && ItemLimit is >=0 and <=10000 && SoulBudget is >=0 and <=9007199254740991L && ContributionBudget>=0 && PetTeam is { Length:3 } && PetTeam.All(p=>p is not null && p.Length<=96 && !p.Any(char.IsControl)) && TaskAction is "complete" or "accept" or "claim";
}
public sealed class RoutinePlan
{
    [JsonRequired]
    public int SchemaVersion { get; set; } = 3;
    [JsonRequired]
    public Guid PlanId { get; set; } = Guid.NewGuid();
    [JsonRequired]
    public string Name { get; set; } = "我的日常";
    [JsonRequired]
    public List<TaskInstance> Tasks { get; set; } = [];
    public override string ToString() => Name;
    public static RoutinePlan Create(Catalog catalog) => new() { Tasks = catalog.Tasks.Select(t => t.Create()).ToList() };
    public RoutinePlan Copy(string name) => new() { Name = name, Tasks = Tasks.Select(t => t.Copy()).ToList() };
}
public sealed class LocalProfile
{
    [JsonRequired]
    public Guid ProfileId { get; set; } = Guid.NewGuid();
    [JsonRequired]
    public string Name { get; set; } = "默认档案";
    [JsonRequired]
    public Guid ActivePlanId { get; set; }
    [JsonRequired]
    public List<RoutinePlan> Plans { get; set; } = [];
    [JsonRequired]
    public FarmingSettings Farming { get; set; } = new();
    public TaskInstance? FarmingDraft { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public RoutinePlan? QuickDaily { get; set; }
    public Dictionary<string,RoutinePlan> SaveDailyPlans {get;set;}=[];
    public bool LoadItemIcons { get; set; }
    public bool LoadShopIcons { get; set; }
    public Dictionary<int, QuickSlot> QuickSlots { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompanionCaptureSettings? PetCapture { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompanionCaptureSettings? MountCapture { get; set; }
    public override string ToString() => Name;
}
public sealed record CompanionCaptureSettings(int? Attempts, int? Health, int? Attack, int? Defense,
    int? Potential = null, int? Bone = null, int? Spirit = null, bool BabyOnly = false,
    string? Target = null)
{
    public static string[] Targets(bool mount) => CaptureSpecies.All.Where(c => c.Mount == mount).Select(c => c.Name).ToArray();

    public string? Evaluate(GameCompanion row, bool mount)
    {
        if (Target != null && Target != row.SpeciesName &&
            CaptureSpecies.Find(Target, mount)?.IsYoung(row) != true) return null;
        bool missing = false;
        bool Meets(uint? value, int? floor)
        {
            if (floor is null) return true;
            if (value is null) { missing = true; return true; }
            return value >= floor;
        }
        if (!Meets(row.HealthAptitude, Health) || !Meets(row.AttackAptitude, Attack) ||
            !Meets(row.DefenseAptitude, Defense) || (!mount &&
            (!Meets(row.Potential, Potential) || !Meets(row.Bone, Bone) || !Meets(row.Spirit, Spirit)))) return null;
        if (!mount && BabyOnly && row.IsBaby == false) return null;
        if (missing) return "资质缺失";
        return !mount && BabyOnly && row.IsBaby is null ? "身份待核" : "达标";
    }
}
public sealed class FarmingSettings
{
    [JsonRequired]
    public string FeatureId { get; set; } = "farming.youdu.mainline";
    [JsonRequired]
    public int RepeatCount { get; set; } = 1;
    [JsonRequired]
    public int SettlementDelayMs { get; set; } = 1000;
    [JsonRequired]
    public bool DoNotClear { get; set; } = true;
    [JsonRequired]
    public bool AllowPointCurrency { get; set; }
}
public sealed class WorkspaceState
{
    [JsonRequired]
    public int SchemaVersion { get; set; } = 3;
    [JsonRequired]
    public string Theme { get; set; } = "dark";
    [JsonRequired]
    public Guid ActiveProfileId { get; set; }
    [JsonRequired]
    public List<LocalProfile> Profiles { get; set; } = [];
    public WebLoginSlots WebLogins {get;set;}=new();
    [JsonIgnore] public LocalProfile ActiveProfile => Profiles.Single(p => p.ProfileId == ActiveProfileId);
    [JsonIgnore] public RoutinePlan ActivePlan => ActiveProfile.Plans.Single(p => p.PlanId == ActiveProfile.ActivePlanId);
    public static WorkspaceState Create(Catalog catalog)
    {
        var plan = new RoutinePlan();
        var reference = RoutinePlan.Create(catalog); reference.Name = "原版日常参考";
        var profile = new LocalProfile { Plans = [plan, reference], ActivePlanId = plan.PlanId };
        return new() { Profiles = [profile], ActiveProfileId = profile.ProfileId };
    }
}

public sealed record ValidationIssue(string Path, string Message);
public sealed record ExecutionAvailability(bool Available, string Reason);

public interface IExecutionBackend
{
    ExecutionAvailability Check(RoutinePlan snapshot);
}
public sealed class UnconnectedBackend : IExecutionBackend
{
    public ExecutionAvailability Check(RoutinePlan snapshot) => new(false, "当前无法运行方案，仍可编辑和保存。");
}
