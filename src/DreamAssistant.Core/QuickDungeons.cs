namespace DreamAssistant.Core;

public sealed record QuickSlot(uint StageId, int Count, bool Clear, string VariantId="default", int DelayMs=1000, int GapMs=1000);

public sealed record MainlinePreview(string Name,uint Control,string Boss,string Reward);

public sealed record QuickStage(string Family, string Region, string Label, ExecutableDungeon Map, string VariantId="default")
{
    public override string ToString() => Label;
    private static readonly Lazy<Dictionary<int,MainlinePreview>> Previews=new(()=>
        LocalGameTables.Read<Dictionary<int,MainlinePreview>>("mainline-previews"));
    public MainlinePreview? Details=>Previews.Value.TryGetValue(Map.MapId,out var p) &&
        Map.ControlId==p.Control && Map.Name==p.Name && Map.SpecialEntranceId==0 ? p : null;
    public bool Matches(string term)
    {
        var text=term.Trim();
        return text.Length==0 || $"{Map.MapId} {Label} {Details?.Boss} {Details?.Reward}"
            .Contains(text,StringComparison.OrdinalIgnoreCase);
    }
    public string Description=>Details is {} p ? $"BOSS  {p.Boss}\n副本奖励  {p.Reward}" :
        "当前关卡未收录 BOSS 和奖励配置。";

    public static QuickStage[] Options(Catalog catalog)
    {
        var maps = DungeonExecutionCatalog.Maps.ToDictionary(m => m.ControlId);
        return (from family in catalog.Families
                from region in family.Regions
                from stage in region.Stages
                where maps.ContainsKey(stage.Id)
                select new QuickStage(family.Id, region.Id, $"{region.Name} · {stage.Name.Trim()}", maps[stage.Id])).ToArray();
    }

    public static QuickStage[] SlotOptions(Catalog catalog)
    {
        var all=new List<QuickStage>();
        foreach(var stage in Options(catalog))
        {
            var family=catalog.Families.Single(f=>f.Id==stage.Family);
            string label=$"{family.Name} · {stage.Label}";
            var variants=ActivityExecutionCatalog.Choices(stage.Map.ControlId);
            if (variants.Count<2) all.Add(stage with { Label=label });
            else foreach(var v in variants)
                all.Add(stage with { Map=v.Map, VariantId=v.Id, Label=$"{label} · {v.Name}" });
        }
        return all.ToArray();
    }

    public static QuickStage[] Mainline(Catalog catalog)
    {
        var id = catalog.Families.Single(f => f.Name == "主线副本").Id;
        return Options(catalog).Where(s => s.Family == id && s.Map.MapId is >= 1 and <= 65 &&
            s.Map.SpecialEntranceId == 0).OrderBy(s => s.Map.MapId).ToArray();
    }

    public TaskInstance TaskFor(int count, bool clear,int delayMs=1000,int gapMs=1000)
    {
        if (count is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(count));
        return new TaskInstance
        {
            Kind = "dungeon", DefinitionId = "DUNGEON", Enabled = true,
            Dungeon = new() { FamilyId = Family, RegionId = Region, StageId = Map.ControlId, VariantId=VariantId },
            Settings = new() { RepeatCount = count, SettlementDelayMs=delayMs, BetweenRoundsMs=gapMs, DoNotClear = !clear, OnInsufficient = "stop" }
        };
    }

    private static readonly Lazy<Dictionary<int,string>> Links=new(()=>
    {
        using var data=typeof(QuickStage).Assembly.GetManifestResourceStream("DreamAssistant.Core.Data.mainline-links.json")!;
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<int,string>>(data)!;
    });
    public static string Preview(IEnumerable<QuickStage> stages)=>string.Join(Environment.NewLine,stages.Select(s=>
        $"{s.Map.MapId:00}  {s.Map.Name}"+(s.Details is {} p ? $"  ·  BOSS {p.Boss}  ·  副本奖励 {p.Reward}" : "")+(Links.Value.TryGetValue(s.Map.MapId,out var areas) ? $"  ·  关联 {areas}" : "")));

    public static RoutinePlan ClearRange(Catalog catalog, int first, int last,int delayMs=1000)
    {
        var range = Mainline(catalog).Where(s => s.Map.MapId >= first && s.Map.MapId <= last).ToArray();
        if (first < 1 || last > 65 || first > last ||
            !range.Select(s => s.Map.MapId).SequenceEqual(Enumerable.Range(first, last - first + 1)))
            throw new ArgumentException("主线顺序不完整，请重新选择范围。");
        return new() { Name = $"一键通关 · {first}–{last}", Tasks = range.Select(s => s.TaskFor(1, true,delayMs)).ToList() };
    }
}

public sealed record QuickOrigin(Guid ProfileId,int Slot,string? SaveScope=null);
public sealed record QuickCompletion(DungeonExecutionRecord Run,GameResourceReadback? FinalRead)
{
    public long? SoulDelta(GameResourceReadback before)
    {
        if(Run.EndedAt is not {} end || FinalRead is not {} after || before.Save!=after.Save ||
            before.ObservedAt>Run.StartedAt || end<Run.StartedAt ||
            after.ObservedAt.ToUnixTimeMilliseconds()<end.ToUnixTimeMilliseconds() ||
            before.ObservedAt>=after.ObservedAt ||
            before.Values.GetValueOrDefault("souls") is not {Confirmed:true,Available:>=0} start ||
            after.Values.GetValueOrDefault("souls") is not {Confirmed:true,Available:>=0} finish ||
            start.ObservedAt!=before.ObservedAt || finish.ObservedAt!=after.ObservedAt)return null;
        return finish.Available-start.Available;
    }

    public static string Duration(DungeonExecutionRecord run)
    {
        if(run.EndedAt is not {} end || end<run.StartedAt)return "耗时待核";
        var span=end-run.StartedAt;
        return $"耗时 {(long)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}.{span.Milliseconds/100}";
    }

    public static (int First,int Last)? Unconfirmed(QuickOrigin source,QuickStage[] options,IEnumerable<DungeonExecutionRecord> records)
    {
        if(source.Slot!=0 || string.IsNullOrWhiteSpace(source.SaveScope))return null;
        var latest=records.Where(r=>r.QuickSource==source).OrderByDescending(r=>r.StartedAt).FirstOrDefault();
        if(latest==null || latest.Status is "running" or "completed" || latest.Tasks.Count==0)return null;
        int offset=Array.FindIndex(options,s=>s.Map.Name==latest.Tasks[0].Name);
        if(offset<0 || offset+latest.Tasks.Count>options.Length)return null;
        int? first=null;
        for(int i=0;i<latest.Tasks.Count;i++)
        {
            var step=latest.Tasks[i];
            if(step.Kind!="dungeon" || step.Planned!=1 || step.Name!=options[i+offset].Map.Name)return null;
            if(step.Confirmed!=1)first??=offset+i;
            else if(first!=null)return null;
        }
        return first is {} index ? (index,offset+latest.Tasks.Count-1) : null;
    }
}

public static class QuickDrops
{
    public static string Describe(QuickOrigin source,IEnumerable<DungeonExecutionRecord> runs,IEnumerable<MaterialRunRecord> rounds)
    {
        var run=runs.Where(r=>r.QuickSource==source && r.Tasks.Count==1 && r.Tasks[0].Kind=="dungeon")
            .OrderByDescending(r=>r.StartedAt).FirstOrDefault();
        if (run==null) return "当前档案在此位置暂无运行记录。";
        var task=run.Tasks[0];
        var lines=new List<string> {
            $"{run.StartedAt.ToLocalTime():MM-dd HH:mm} · {task.Name} · {run.Stage}",
            $"已确认 {task.Confirmed}/{task.Planned} 轮 · 尝试 {task.Attempts} 轮"
        };
        if (!string.IsNullOrWhiteSpace(run.Reason)) lines.Add(run.Reason);
        string Items(IEnumerable<MaterialDrop> drops)=>string.Join("、",drops.GroupBy(d=>d.ItemId)
            .Select(g=>$"{g.First().DisplayName} × {g.Sum(d=>(long)d.Quantity)}"));
        if (run.Drops.Count!=0) lines.Add("已记录合计  "+Items(run.Drops));
        else if (run.UnknownDropRounds==0 && task.Confirmed>0 && run.Status=="completed") lines.Add("已确认无物品掉落。");
        if (run.UnknownDropRounds>0) lines.Add("部分掉落明细未读取，合计可能不完整。");
        var grouped=rounds.Where(r=>r.BatchId==run.BatchId && r.TaskId==task.TaskId)
            .GroupBy(r=>r.Round).OrderByDescending(g=>g.Key).ToList();
        if (grouped.Count<task.Attempts) lines.Add("历史明细仅保留最近 100 条结算记录，部分轮次缺失。");
        foreach(var g in grouped)
        {
            var drops=Items(g.Where(r=>r.Confirmed).SelectMany(r=>r.Drops??[]));
            bool unknown=g.Any(r=>!r.Confirmed || r.Drops==null || r.PartialDropDetails);
            string detail=drops.Length>0 ? drops : unknown ? "" : "无物品掉落";
            lines.Add($"第 {g.Key} 轮 · {detail}"+(unknown ? "（明细未确认完整）" : ""));
        }
        return string.Join(Environment.NewLine,lines);
    }
}
