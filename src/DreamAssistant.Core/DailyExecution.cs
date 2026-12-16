using System.Text.Json;

namespace DreamAssistant.Core;

public sealed record DailyBinding(string Kind,string DefinitionId);
public sealed record DailyStep(string Name,string Route,JsonElement Body,string Projection,int DelayAfterMs);
public sealed record DailyWorkflow(string Key,string Name,IReadOnlyList<DailyBinding> Bindings,IReadOnlyList<DailyStep> Steps);
public sealed record DailyOperationDefinition(string Kind,string DefinitionId,string Name,string Operation,int DefaultCount,IReadOnlyList<FieldDefinition> Fields);
public sealed record DailyQuest(int Id,string Name,string Group,bool Accepted,bool Completed,string Description,string Target,
    bool Manual=false,int? RewardId=null,int? Required=null,int? Progress=null)
{
    public string StateLabel=>Completed ? "可交付" : Accepted ? "已接取" : "未接取";
    public bool HasValidProgress=>Required==null ? Progress==null :
        Required is >=2 and <=10000 && (Progress==null || Progress>=0 && Progress<=Required) &&
        (!Completed || Progress==Required) && (Accepted || Progress==0);
    public bool NeedsProgressCheck=>Accepted && !Completed && Required!=null && (Progress==null || Progress>=Required);
    public bool CanComplete=>(!Manual || Completed) && !NeedsProgressCheck;
    public string ProgressText=>Required==null ? "" : Progress==null ? $"进度未读取 · 目标 {Required}" :
        $"进度 {Progress}/{Required}"+(NeedsProgressCheck ? " · 待确认交付" : Completed ? "" : $" · 还需 {Required-Progress}");
    public TaskInstance Draft(string action)=>new() { Kind="quest",DefinitionId=Group=="daily"?"QUEST-DAILY":"QUEST-SIDE",
        Enabled=true,Values=new(){["taskId"]=Id},Daily=new(){ TaskAction=action } };
}
public sealed record QuestQuota(int Used,int Maximum)
{
    public int Remaining=>Math.Max(0,Maximum-Used);
}
public sealed record QuestOverview(IReadOnlyList<DailyQuest> Rows,QuestQuota? Quota)
{
    public IEnumerable<DailyQuest> Filter(string group,string search,int status,IReadOnlyDictionary<int,QuestSample>? samples=null)=>
        Rows.Where(q=>q.Group==group && (status switch {1=>q.Completed,2=>q.Accepted && !q.Completed,3=>!q.Accepted,4=>q.Accepted && !q.Completed && q.Progress>0 && q.Progress<q.Required,5=>q.NeedsProgressCheck,_=>true}) &&
            $"{q.Name} {q.Id} {q.Target} {q.RewardId} {QuestReward.For(q)?.Search} {QuestReward.For(q)?.PlaceSearch} {samples?.GetValueOrDefault(q.Id)?.Search}".Contains(search.Trim(),StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(q=>q.Completed).ThenByDescending(q=>q.Accepted);
}
public sealed record DailyPet(string EntityId,string Name,int Level)
{ public override string ToString()=>Name+$" · Lv.{Level}"; }
public static class DailyExecutionCatalog
{
    public static readonly IReadOnlyList<DailyWorkflow> Workflows=Load();
    private static IReadOnlyList<DailyWorkflow> Load()
    {
        using var s=typeof(Catalog).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.daily-workflows.json")!;
        return JsonSerializer.Deserialize<List<DailyWorkflow>>(s,JsonFormat.Options)!.AsReadOnly();
    }
    public static readonly IReadOnlyList<DailyOperationDefinition> Definitions=LoadDefinitions();
    private static IReadOnlyList<DailyOperationDefinition> LoadDefinitions()
    {
        using var s=typeof(Catalog).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.daily-operations.json")!;
        using var doc=JsonDocument.Parse(s);
        return JsonSerializer.Deserialize<List<DailyOperationDefinition>>(doc.RootElement.GetProperty("definitions"),JsonFormat.Options)!.AsReadOnly();
    }
    public static DailyOperationDefinition? Definition(TaskInstance task)=>Definitions.SingleOrDefault(d=>d.Kind==task.Kind && d.DefinitionId==task.DefinitionId);
    public static bool IsPrepared(TaskInstance task)=>Definition(task) is not null;
    public static bool IsLocalSurvival(TaskInstance task) =>
        task.Kind == "daily" && task.DefinitionId == "RCP-007" ||
        task.Kind == "action" && task.DefinitionId is "BTN-372052514" or "BTN-371056325" or
            "BTN-369431616" or "BTN-369431617" or "BTN-369431618" or "BTN-369431619" or
            "BTN-369431620" or "BTN-369431621" or "BTN-369431622";
    public static bool IsSpiral(string kind,string id) =>
        (kind,id) is ("daily","RCP-016") or ("action","BTN-370062320");
    public static DailyOptions Defaults(string kind,string id)
    {
        var d=Definitions.SingleOrDefault(d=>d.Kind==kind && d.DefinitionId==id);
        return new() { Count=d?.DefaultCount??1,ChallengeCountMode=kind=="action" && (d?.Operation is "arena" or "pet-arena")?"available":"fixed" };
    }
    public static ExecutionSettings DefaultSettings(string kind,string id)=>new()
    {
        BetweenRoundsMs=Definitions.SingleOrDefault(d=>d.Kind==kind && d.DefinitionId==id)?.Operation is "arena" or "pet-arena"?0:1000,
        DoNotClear = !IsSpiral(kind,id)
    };
    public static RoutinePlan CreateNonCombatTemplate(Catalog catalog)
    {
        // An explicit list prevents future battle activities from entering this template.
        var plan = CreateCurrentTemplate(catalog);
        plan.Tasks.RemoveAll(t => t.Kind == "action" ? t.DefinitionId != "BTN-370062323" :
            t.Kind != "daily" || t.DefinitionId is not ("RCP-011" or "RCP-013" or "RCP-004" or
                "RCP-005" or "RCP-008" or "RCP-009" or "RCP-012" or "RCP-006"));
        foreach (var task in plan.Tasks) task.Enabled = false;
        return plan;
    }
    public static RoutinePlan CreateCurrentTemplate(Catalog catalog)
    {
        var plan=RoutinePlan.Create(catalog);
        // 旧版 adds this checkbox before arena/pet arena. Keep all34 older
        // definitions, including the now off-screen likes entry, unchanged.
        var weekend=FeatureOrganization.CreateAction(catalog.Button("BTN-370062323"));weekend.Enabled=false;
        plan.Tasks.Insert(plan.Tasks.FindIndex(t=>t.DefinitionId=="RCP-002"),weekend);
        return plan;
    }
    private static readonly Lazy<Dictionary<(string,int,int),(string Hint,int FirstMap,int Variable,int Fixed)>> Routes=new(()=>
    {
        using var s=typeof(Catalog).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.daily-operations.json")!;
        using var doc=JsonDocument.Parse(s);
        var root=doc.RootElement;
        var names=root.GetProperty("routeNames");
        return root.GetProperty("cases").EnumerateArray().Where(r=>r.GetProperty("battles").GetArrayLength()>0)
            .ToDictionary(r=>(r.GetProperty("definitionId").GetString()!,r.GetProperty("target").GetInt32(),r.GetProperty("mode").GetInt32()),
                r=>("挑战顺序："+string.Join("；",r.GetProperty("battles").EnumerateArray().Select(b=>string.Join(" → ",
                    b.GetProperty("phases").EnumerateArray().Select(m=>names.GetProperty(m.GetInt32().ToString()).GetString())))),
                    r.GetProperty("battles")[0].GetProperty("phases")[0].GetInt32(),
                    r.GetProperty("battles").EnumerateArray().Count(b=>b.GetProperty("countFromField").GetBoolean()),
                    r.GetProperty("battles").EnumerateArray().Count(b=>!b.GetProperty("countFromField").GetBoolean())));
    });
    private static (string,int,int) RouteKey(TaskInstance task)=>
        (task.DefinitionId,task.Values.GetValueOrDefault("target"),task.Values.GetValueOrDefault("mode"));
    public static bool HasRoute(TaskInstance task)=>Routes.Value.ContainsKey(RouteKey(task));
    public static bool FixedRounds(TaskInstance task)=>Routes.Value.TryGetValue(RouteKey(task),out var row) && row.Variable==0;
    public static int? BattleRounds(TaskInstance task)=>Routes.Value.TryGetValue(RouteKey(task),out var row)
        ? row.Variable*task.Values.GetValueOrDefault("count",1)+row.Fixed : null;
    public static string? RoundHint(TaskInstance task)
    {
        if (!Routes.Value.TryGetValue(RouteKey(task),out var row) || row.Variable+row.Fixed<=1) return null;
        if (row.Variable==0) return $"固定各 1 次，共 {row.Fixed} 轮";
        return $"{row.Variable} 个目标各 {task.Values.GetValueOrDefault("count",1)} 次，共 {BattleRounds(task)} 轮";
    }
    public static string? RouteLimit(TaskInstance task)
    {
        if (Definition(task) is not { Operation:"dungeon-recipe" } d) return null;
        if (!HasRoute(task)) return $"{d.Name}没有对应路线，请更换目标或阶数。";
        int perRound=task.DefinitionId=="RCP-019" && task.Daily.DisassembleFeathers ? 2 : 1;
        return BattleRounds(task)>10000/perRound ? $"{d.Name}超出单项 10000 步上限，请减少次数。" : null;
    }

    public static string? RouteHint(TaskInstance task)
    {
        if(Definition(task)?.Operation!="dungeon-recipe")return null;
        if (!Routes.Value.TryGetValue(RouteKey(task),out var route))
            return "这个目标没有此阶数的路线，请换个阶数或目标。";
        string? note=TierNote(task,task.Values.GetValueOrDefault("mode"));
        var times=RoundHint(task);
        var level=task.DefinitionId=="RCP-020" && RohanLevels.For(route.FirstMap) is int n ? $"配置等级 {n} · " : "";
        return (note==null ? "" : note+"。")+(times==null ? "" : times+"。")+level+route.Hint;
    }

    // A few different 旧版 selector values point at exactly the same map.
    // Compare map IDs against the earlier tiers of this target, not UI text.
    public static IEnumerable<(int Target,int Mode,ExecutableDungeon Map)> RohanChoices(TaskDefinition definition)
    {
        if(definition.Id!="RCP-020")yield break;
        foreach(var option in definition.Fields.Single(f=>f.Key=="target").Options.Where(o=>o.IsSelectable))
        foreach(var tier in definition.Fields.Single(f=>f.Key=="mode").Options.Where(o=>o.IsSelectable))
        {
            if(!Routes.Value.TryGetValue((definition.Id,option.Index,tier.Index),out var route))continue;
            var name=option.Text.Trim()+(tier.Index==0?"":$"{tier.Index+1}阶");
            var map=DungeonExecutionCatalog.Maps.SingleOrDefault(m=>m.MapId==route.FirstMap && m.QuotaGameId==6001 && m.Name==name);
            if(map!=null)yield return (option.Index,tier.Index,map);
        }
    }

    public static string RohanQuota(GameResourceReadback? data)
    {
        const string shared="全堂每日共用 3 次";
        var rows=data?.Quotas.Where(q=>q.GameId==6001).ToArray();
        if(rows is not [{UsageRecorded:true,PoolId:"quota:6001",Period:"daily",Limit:3,Used:>=0,Remaining:>=0 and <=3} q] ||
            q.Remaining!=Math.Max(0,3-q.Used))return shared+" · 余次待核";
        return $"{shared} · {data!.ObservedAt.ToLocalTime():MM-dd HH:mm} 剩 {q.Remaining} 次";
    }

    public static string? TierNote(TaskInstance task,int mode)
    {
        if (task.DefinitionId!="RCP-020") return null;
        int target=task.Values.GetValueOrDefault("target");
        if (!Routes.Value.TryGetValue((task.DefinitionId,target,mode),out var selected)) return "无对应路线";
        for(int earlier=0;earlier<mode;earlier++)
            if (Routes.Value.TryGetValue((task.DefinitionId,target,earlier),out var tier) &&
                tier.FirstMap==selected.FirstMap)
                return earlier==0 ? "实际执行一阶" : "实际执行二阶";
        return null;
    }

    public static IReadOnlyList<ChoiceOption> DisplayChoices(TaskInstance task,FieldDefinition field)
    {
        if (task.DefinitionId!="RCP-020" || field.Key!="mode") return field.Options;
        return field.Options.Select(option=>TierNote(task,option.Index) is string note ?
            new ChoiceOption {Index=option.Index,Text=$"{option.Text}（{note}）",IsSeparator=option.IsSeparator}
            : option).ToArray();
    }
    public static DailyWorkflow? Find(TaskInstance task)=>Workflows.SingleOrDefault(w=>w.Bindings.Any(b=>b.Kind==task.Kind && b.DefinitionId==task.DefinitionId)) ??
        (Definition(task) is { } d?new("prepare:"+d.DefinitionId,d.Name,[new(d.Kind,d.DefinitionId)],[new("读取日常条件","",JsonSerializer.SerializeToElement(new{}),"runtime",0)]):null);
    public static string? Blocker(TaskInstance task)
    {
        if(task.Kind=="dungeon")return DungeonExecutionCatalog.Blocker(task);
        if(IsLocalSurvival(task))return "生存大冒险请在日常任务的「生存推衍」页计算。";
        if(Find(task) is null)return "此任务无法在方案中运行。取消勾选后可以继续。";
        if(task.Dungeon is not null || task.Daily is null || !task.Daily.Valid())return "日常任务参数无效。";
        if(RouteLimit(task) is string limit) return limit;
        if(!IsPrepared(task) && task.Values.Count!=0)return "此领取任务不接受附加参数。";
        if(task.Settings.AllowPointCurrency && task.Settings.PointBudget<=0)return "启用点券后请设置本任务支出上限。";
        return null;
    }
    public static string? PlanBlocker(RoutinePlan plan)
    {
        var tasks=plan.Tasks.Where(t=>t.Enabled && !IsLocalSurvival(t)).ToList();
        if(tasks.Count==0)return "请先勾选需要执行的任务。";
        foreach(var task in tasks)if(Blocker(task) is { } reason)return reason;
        return ExecutionCapacity.Check(tasks);
    }
}
public sealed record DailyResourceCost(string Resource,long Amount);
public sealed record DailyResourceGain(string Resource,long Amount);
public sealed record DailyStepReply(Guid RunId,string Workflow,int Step,string Status,int? Code,IReadOnlyList<MaterialDrop>? Rewards,string? Outcome=null,long? PointsSpent=0,string PointStatus="free",int UnknownRewardParts=0,IReadOnlyList<DailyResourceCost>? Costs=null,string? Detail=null,IReadOnlyList<DailyResourceGain>? Gains=null,QuestReceipt? QuestReceipt=null);
public sealed record DailyStepRecord(Guid RunId,string Name,string Status,int? Code,IReadOnlyList<MaterialDrop>? Rewards,string? Outcome=null,long? PointsSpent=0,string PointStatus="free",int UnknownRewardParts=0,IReadOnlyList<DailyResourceCost>? Costs=null,string? Detail=null,IReadOnlyList<DailyResourceGain>? Gains=null,QuestReceipt? QuestReceipt=null);
public interface IDailyStepBackend
{
    Task<bool> RefreshSameSaveAsync(CancellationToken token)=>Task.FromResult(false);
    Task<DailyWorkflow> PrepareAsync(TaskInstance task,Guid executionId,CancellationToken token)=>Task.FromResult(DailyExecutionCatalog.Find(task)??throw new InvalidOperationException("日常任务无效。"));
    Task<DailyStepReply> ExecuteAsync(DailyWorkflow workflow,int step,Guid executionId,Guid runId,CancellationToken token);
}

public sealed partial class OfficialGameAccountAdapter
{
    private readonly Dictionary<Guid,(GameSaveKey Save,DailyWorkflow Flow)> preparedDaily=[];
    public async Task<IReadOnlyList<DailyPet>> ReadDailyPetsAsync(GameAccountIdentity account,GameSaveKey save,CancellationToken token)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current=RequireWorker(account);if(ReadState().Selected?.Key!=save)throw new InvalidOperationException("请先进入存档。");
            var result=await RequestAsync(current,"daily-pets",new Dictionary<string,object?>(),token).ConfigureAwait(false);
            if(!result.TryGetProperty("session",out var rawState) || !result.TryGetProperty("pets",out var raw))throw InvalidResponse();
            var observed=ParseState(rawState,account.AccountId);if(observed.Selected?.Key!=save)throw InvalidResponse();
            var pets=JsonSerializer.Deserialize<List<DailyPet>>(raw,JsonFormat.Options)??throw InvalidResponse();
            if(pets.Count>500 || pets.Any(p=>p is null || string.IsNullOrWhiteSpace(p.EntityId) || p.EntityId.Length>96 || p.EntityId.Any(char.IsControl) || string.IsNullOrWhiteSpace(p.Name) || p.Name.Length>128 || p.Level is <0 or >10000) || pets.Select(p=>p.EntityId).Distinct().Count()!=pets.Count)throw InvalidResponse();
            SetState(current,observed,OfficialGameConnectionCode.SaveEntered);return pets;
        }
        catch(JsonException){throw InvalidResponse();}
        catch(OperationCanceledException){StopWorker();throw;}
        finally{operations.Release();}
    }
    public async Task<IReadOnlyList<WantedGroup>> ReadWantedAsync(GameAccountIdentity account,GameSaveKey save,CancellationToken token)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current=RequireWorker(account);if(ReadState().Selected?.Key!=save)throw new InvalidOperationException("请先进入存档。");
            var result=await RequestAsync(current,"wanted-overview",new Dictionary<string,object?>(),token).ConfigureAwait(false);
            if(!result.TryGetProperty("session",out var rawState) || !result.TryGetProperty("wanted",out var raw))throw InvalidResponse();
            var observed=ParseState(rawState,account.AccountId);if(observed.Selected?.Key!=save)throw InvalidResponse();
            var quests=JsonSerializer.Deserialize<List<WantedGroup>>(raw,JsonFormat.Options)??throw InvalidResponse();
            if (!WantedGroup.Valid(quests)) throw InvalidResponse();
            SetState(current,observed,OfficialGameConnectionCode.SaveEntered);return quests;
        }
        catch(JsonException){throw InvalidResponse();}
        catch(OperationCanceledException){StopWorker();throw;}
        finally{operations.Release();}
    }
    public async Task<IReadOnlyList<DailyQuest>> ReadDailyOverviewAsync(GameAccountIdentity account,GameSaveKey save,CancellationToken token)=>
        (await ReadQuestOverviewAsync(account,save,token).ConfigureAwait(false)).Rows;

    public async Task<QuestOverview> ReadQuestOverviewAsync(GameAccountIdentity account,GameSaveKey save,CancellationToken token)
    {
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current=RequireWorker(account);if(ReadState().Selected?.Key!=save)throw new InvalidOperationException("请先进入存档。");
            var result=await RequestAsync(current,"daily-overview",new Dictionary<string,object?>(),token).ConfigureAwait(false);
            if(!result.TryGetProperty("session",out var rawState) || !result.TryGetProperty("quests",out var raw))throw InvalidResponse();
            var observed=ParseState(rawState,account.AccountId);if(observed.Selected?.Key!=save)throw InvalidResponse();
            var quests=JsonSerializer.Deserialize<List<DailyQuest>>(raw,JsonFormat.Options)??throw InvalidResponse();
            if(quests.Count>500 || quests.Any(q=>q==null || !q.HasValidProgress || q.Completed && !q.Accepted || q.RewardId is <=0) || quests.Select(q=>q.Id).Distinct().Count()!=quests.Count || quests.Any(q=>q is null || q.Id<=0 || q.Group is not ("daily" or "side") || string.IsNullOrWhiteSpace(q.Name) || q.Name.Length>96 || q.Description is null || q.Description.Length>2048 || q.Target is null || q.Target.Length>256))throw InvalidResponse();
            QuestQuota? quota=null;
            if(result.TryGetProperty("questQuota",out var limit) && limit.ValueKind!=JsonValueKind.Null)
            {
                if(limit.ValueKind!=JsonValueKind.Object || !limit.TryGetProperty("used",out _) ||
                    limit.Deserialize<QuestQuota>(JsonFormat.Options) is not { Used:>=0 and <=10000,Maximum:>=4 and <=6 } verified)
                    throw InvalidResponse();
                quota=verified;
            }
            SetState(current,observed,OfficialGameConnectionCode.SaveEntered);return new(quests,quota);
        }
        catch(JsonException){throw InvalidResponse();}
        catch(OperationCanceledException){StopWorker();throw;}
        finally{operations.Release();}
    }
    public async Task<DailyWorkflow> PrepareDailyAsync(GameAccountIdentity account,GameSaveKey save,TaskInstance task,Guid executionId,CancellationToken token)
    {
        if(executionId==Guid.Empty || !DailyExecutionCatalog.IsPrepared(task) || DailyExecutionCatalog.Blocker(task) is not null)throw new InvalidOperationException("日常配置无效。");
        new PlanValidator(Catalog.Load()).RequireValid(new RoutinePlan { Tasks=[task] });
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current=RequireWorker(account);if(ReadState().Selected?.Key!=save)throw new InvalidOperationException("请先进入存档。");
            var result=await RequestAsync(current,"daily-prepare",new Dictionary<string,object?> { ["executionId"]=executionId.ToString("D"),["kind"]=task.Kind,["definitionId"]=task.DefinitionId,["values"]=task.Values,["options"]=JsonSerializer.SerializeToElement(task.Daily,JsonFormat.Options),["settings"]=JsonSerializer.SerializeToElement(task.Settings,JsonFormat.Options) },token).ConfigureAwait(false);
            if(!result.TryGetProperty("session",out var session) || !result.TryGetProperty("workflow",out var raw))throw InvalidResponse();
            var observed=ParseState(session,account.AccountId);if(observed.Selected?.Key!=save)throw InvalidResponse();
            var flow=JsonSerializer.Deserialize<DailyWorkflow>(raw,JsonFormat.Options)??throw InvalidResponse();
            var definition=DailyExecutionCatalog.Definition(task)!;
            if(flow.Key!="prepared:"+executionId.ToString("D") || flow.Name!=definition.Name || flow.Bindings is null || flow.Bindings.Count!=1 || flow.Bindings[0]!=new DailyBinding(task.Kind,task.DefinitionId) || flow.Steps is null || flow.Steps.Count is <1 or >10000 || flow.Steps.Any(s=>s is null || string.IsNullOrWhiteSpace(s.Name) || s.Name.Length>96 || s.Name.Any(char.IsControl) || s.Route!="" || s.Body.ValueKind!=JsonValueKind.Object || s.Body.EnumerateObject().Any() || s.Projection!="runtime" || s.DelayAfterMs!=0))throw InvalidResponse();
            if(preparedDaily.Count>500)preparedDaily.Clear();preparedDaily[executionId]=(save,flow);
            SetState(current,observed,OfficialGameConnectionCode.SaveEntered);return flow;
        }
        catch(OperationCanceledException){StopWorker();throw;}
        catch(JsonException){throw InvalidResponse();}
        finally{operations.Release();}
    }
    public async Task<DailyStepReply> DailyStepAsync(GameAccountIdentity account,GameSaveKey save,DailyWorkflow workflow,int step,Guid executionId,Guid runId,CancellationToken token)
    {
        if(!(DailyExecutionCatalog.Workflows.Contains(workflow) || preparedDaily.TryGetValue(executionId,out var prepared) && prepared.Save==save && ReferenceEquals(prepared.Flow,workflow)) || step<0 || step>=workflow.Steps.Count || runId==Guid.Empty || executionId==Guid.Empty)throw new InvalidOperationException("日常任务参数无效。");
        await operations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var current=RequireWorker(account);
            if(ReadState().Selected?.Key!=save)throw new InvalidOperationException("请先进入存档。");
            var result=await RequestAsync(current,"daily-step",new Dictionary<string,object?> { ["runId"]=runId.ToString("D"),["executionId"]=executionId.ToString("D"),["workflow"]=workflow.Key,["step"]=step },token).ConfigureAwait(false);
            if(!result.TryGetProperty("session",out var session) || !result.TryGetProperty("daily",out var data))throw InvalidResponse();
            var observed=ParseState(session,account.AccountId);
            if(observed.Selected?.Key!=save)throw InvalidResponse();
            DailyStepReply reply;
            try{reply=ParseDailyReply(data,workflow,step,runId);}catch(InvalidDataException){throw InvalidResponse();}
            SetState(current,observed,OfficialGameConnectionCode.SaveEntered);return reply;
        }
        catch(OperationCanceledException){StopWorker();throw;}
        finally{operations.Release();}
    }
    public static DailyStepReply ParseDailyReply(JsonElement data,DailyWorkflow flow,int step,Guid runId)
    {
        if(data.ValueKind!=JsonValueKind.Object || new[]{"runId","workflow","step","status","code","rewards"}.Any(k=>!data.TryGetProperty(k,out _)))throw new InvalidDataException("日常回复未能核对。");
        DailyStepReply reply;
        try{reply=JsonSerializer.Deserialize<DailyStepReply>(data,JsonFormat.Options)??throw new InvalidDataException("日常回复未能核对。");}
        catch(JsonException){throw new InvalidDataException("日常回复未能核对。");}
        if(reply.RunId!=runId || reply.Workflow!=flow.Key || reply.Step!=step || reply.Status is not ("confirmed" or "rejected" or "uncertain") ||
            reply.Status=="confirmed" && reply.Code!=200 || reply.Status=="rejected" && (reply.Code is null or 200 or <0) || reply.Status=="uncertain" && reply.Code is not null ||
            reply.Status!="confirmed" && reply.Outcome!="Partial" && (reply.Rewards is not null || reply.Gains is {Count:>0}) || !QuestReceipt.Valid(reply.QuestReceipt,reply.Status,reply.Rewards) || !MaterialDropDetails.Valid(reply.Rewards) || !DailyHistory.ValidExtras(reply.Outcome,reply.PointsSpent,reply.PointStatus,reply.UnknownRewardParts,reply.Costs,reply.Detail,reply.Gains))throw new InvalidDataException("日常回复未能核对。");
        return reply;
    }
}

public static class DailyHistory
{
    public static bool ValidExtras(string? outcome,long? points,string pointStatus,int unknown,IReadOnlyList<DailyResourceCost>? costs,string? detail=null,IReadOnlyList<DailyResourceGain>? gains=null)=>
        (outcome is null or "ConditionNotMet" or "AlreadyCompleted" or "NoAvailableAttempts" or "NotOpen" or "PermissionRequired" or "InsufficientResources" or "SelectionUnavailable" or "PetTeamRequired" or "PetTeamInvalid" or "StateUnverified" or "Partial") && (points is null or >=0 and <=9007199254740991L) && (pointStatus is "free" or "pending" or "confirmed" or "unknown" or "mismatch") && unknown is >=0 and <=10000 &&
        (detail is null || detail.Length<=256 && !detail.Any(char.IsControl)) && (costs is null || costs.Count<=3 && costs.All(c=>c is not null && (c.Resource is "souls" or "items" or "contribution") && c.Amount is >=0 and <=9007199254740991L) && costs.Select(c=>c.Resource).Distinct().Count()==costs.Count) &&
        (gains is null || gains.Count<=2 && gains.All(g=>g is not null && (g.Resource is "arena-coins" or "pet-arena-points") && g.Amount is >0 and <=9007199254740991L) && gains.Select(g=>g.Resource).Distinct().Count()==gains.Count);
    public static bool Valid(DungeonTaskProgress task)
    {
        if(task.Kind=="dungeon")return task.DailySteps is null;
        if(task.Kind!="daily" || task.DailySteps is not { } steps || task.Planned is <1 or >10000 || steps.Count>task.Planned || steps.Count!=task.Attempts || steps.Any(r=>r is null))return false;
        return steps.Count(r=>r.Status=="confirmed")==task.Confirmed && steps.Select(r=>r.RunId).Distinct().Count()==steps.Count && steps.All(r=>r.RunId!=Guid.Empty && !string.IsNullOrWhiteSpace(r.Name) && r.Name.Length<=96 && !r.Name.Any(char.IsControl) &&
            r.Status is "pending" or "confirmed" or "rejected" or "uncertain" && MaterialDropDetails.Valid(r.Rewards) && QuestReceipt.Valid(r.QuestReceipt,r.Status,r.Rewards) && ValidExtras(r.Outcome,r.PointsSpent,r.PointStatus,r.UnknownRewardParts,r.Costs,r.Detail,r.Gains) && (r.Status=="confirmed"?r.Code==200:((r.Rewards is null && r.Gains is not {Count:>0}) || r.Outcome=="Partial") && (r.Status=="rejected"?r.Code is >=0 and not 200:r.Code is null)));
    }
    public static DungeonTaskProgress Interrupted(DungeonTaskProgress task)=>task.DailySteps is null?
        task.Status=="running" ? task with { Status="uncertain" } : task : task with {
        DailySteps=task.DailySteps.Select(s=>s.Status=="pending"?s with { Status="uncertain",PointsSpent=s.PointStatus=="pending"?null:s.PointsSpent,PointStatus=s.PointStatus=="pending"?"unknown":s.PointStatus }:s).ToArray(),Status=task.Status=="running"?"uncertain":task.Status
    };
    public static string Status(DailyStepRecord step)=>step.Status switch {
        "confirmed"=>"已确认","rejected"=>step.Outcome switch { "PermissionRequired"=>"需要启用对应消耗选项并设置上限","InsufficientResources"=>"资源或剩余次数不足","PetTeamRequired"=>"请读取宠物列表并选择三只出战宠物；未找到斗宠1、斗宠2、斗宠3命名队伍","PetTeamInvalid"=>"出战队伍无效，请重新选择本存档的三只不同宠物","SelectionUnavailable"=>"原版没有此选择组合的执行路线","NotOpen"=>"当前未开放","AlreadyCompleted"=>"已完成，无需重复执行","NoAvailableAttempts"=>"剩余免费挑战次数已用完，未开始战斗","StateUnverified"=>"条件未确认","Partial"=>"部分步骤未完成","ConditionNotMet" when step.Code==0=>"当前条件未满足",_=>$"游戏未接受操作（代码 {step.Code}）" },"pending"=>"等待确认",_=>"结果未确认"
    };
}
