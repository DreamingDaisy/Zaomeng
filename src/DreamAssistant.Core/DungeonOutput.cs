namespace DreamAssistant.Core;

public sealed class DungeonOutput
{
    public sealed record Line(string Text,bool Warning);
    private readonly List<MaterialRunRecord> stages=[];
    private int lastConfirmed;
    private Guid? batch;
    private Guid? previous;

    public static string PointChargeText(MaterialRunRecord round) => round.PointStatus switch {
        "pending"=> $"预计花费 {round.ExpectedPointCost} 点券",
        "unknown"=> $"扣费未确认（预计 {round.ExpectedPointCost} 点券）",
        "mismatch"=> $"实扣 {round.PointsSpent:N0} 点券，与预计 {round.ExpectedPointCost} 不符",
        "confirmed"=> $"实扣 {round.PointsSpent:N0} 点券",
        _=>"未使用点券"
    };

    public static Line Describe(MaterialRunRecord record)
    {
        bool confirmed=record.Confirmed && record.Status=="completed";
        string state=confirmed ? "结算成功" : record.Status=="rejected" ? "进入未获接受" : "结果未确认";
        var text=$"{record.MapName} · 第 {record.Round} 轮 · "+(record.DoNotClear?"不通关":"通关")+
            $" · {state} · {PointChargeText(record)}";
        if(!confirmed) return new(text+(string.IsNullOrWhiteSpace(record.Reason)?"":"。"+record.Reason),true);
        return new(text+"。"+Items([record]),NeedsReview(record));
    }
    private static bool NeedsReview(MaterialRunRecord r)=>r.Drops==null || r.PartialDropDetails ||
        r.PointStatus is "pending" or "unknown" or "mismatch";

    private static string Items(IEnumerable<MaterialRunRecord> records)
    {
        bool missing=records.Any(r=>r.Drops==null || r.PartialDropDetails);
        var groups=records.SelectMany(r=>r.Drops??[]).GroupBy(d=>d.ItemId).ToArray();
        if(groups.Length==0)return missing?"掉落明细未读取。":"无物品掉落。";
        return "拾取 "+string.Join("、",groups.Select(g=>$"{g.First().DisplayName} × {g.Sum(i=>(long)i.Quantity)}"))+
            (missing?"\n另有掉落明细未读取。":"");
    }

    // Journal writes include intermediate states. Emit each terminal phase before the next can fail.
    public Line? Observe(MaterialRunRecord record)
    {
        if(record.Status=="running" || record.EndedAt==null || record.RunId==previous)return null;
        previous=record.RunId;
        if(stages.Count>0 && (stages[0].TaskId!=record.TaskId || stages[0].BatchId!=record.BatchId ||
            stages[0].Round!=record.Round))stages.Clear();
        stages.Add(record);
        return Describe(record);
    }
    public Line? Summary(DungeonExecutionRecord run)
    {
        if(batch!=run.BatchId){batch=run.BatchId;lastConfirmed=0;}
        var task=run.Tasks[run.TaskIndex];
        if(run.Confirmed<=lastConfirmed)return null;
        lastConfirmed=run.Confirmed;
        if(stages.Count<2 || stages.Any(s=>s.BatchId!=run.BatchId || s.TaskId!=task.TaskId ||
            s.Round!=run.Round || !s.Confirmed))return null;
        return new($"{task.Name} · 第 {run.Round} 轮合计（含上面 {stages.Count} 个阶段） · "+Items(stages),
            stages.Any(NeedsReview));
    }
}
