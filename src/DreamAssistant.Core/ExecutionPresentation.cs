namespace DreamAssistant.Core;

public static class ExecutionPresentation
{
    public static string Progress(DungeonExecutionRecord run)
    {
        if(run.Status!="running")return run.Tasks.All(IsSkipped)?(run.Tasks.SelectMany(t=>t.DailySteps??[]).Any(s=>s.Outcome=="NoAvailableAttempts")?"免费挑战次数已用完":"本次无需重复执行"):run.Stage;
        var task=run.Tasks[run.TaskIndex];
        return task.Name+(run.Round>0?$" · {run.Round:N0}"+(task.Planned>0?$" / {task.Planned:N0}":" 轮"):" · 准备中");
    }
    public static string GainName(string resource)=>resource switch { "arena-coins"=>"竞技币","pet-arena-points"=>"斗宠积分",_=>resource };
    public static bool IsSkipped(DungeonTaskProgress task)=>task.Status=="completed" && task.DailySteps is {Count:>0} steps &&
        steps.All(s=>s.Status=="rejected" && s.Outcome is "AlreadyCompleted" or "NoAvailableAttempts");
    public static string TaskState(DungeonTaskProgress task)
    {
        if(task.DailySteps is {Count:>0} closed && closed.All(s=>s.Status=="rejected" && s.Outcome=="NotOpen"))return "未开放，已跳过";
        if(IsSkipped(task))return task.DailySteps!.Any(s=>s.Outcome=="NoAvailableAttempts") ? "已跳过 · 免费次数已用完" : "已跳过 · 无需重复执行";
        if(task.Status=="completed" && task.Planned>task.Confirmed)
        {
            if(task.DailySteps?.Any(s=>s.Outcome=="NoAvailableAttempts")==true)
                return task.Confirmed>0 ? "其余步骤免费次数已用完" : "免费次数已用完";
            if(task.DailySteps?.Any(s=>s.Outcome=="AlreadyCompleted")==true)return "其余步骤无需重复执行";
            return "未全部完成";
        }
        return task.Status switch {
            "completed"=>"已完成","partial"=>"部分步骤未完成","not-eligible"=>"本次未完成，请查看步骤结果",
            "running"=>"执行中","stopped"=>"已停止","waiting"=>"未执行","exhausted"=>"按资源结束",
            "insufficient"=>"资源不足，剩余未执行","rejected"=>"未获接受","uncertain"=>"结果未确认",_=>"需要核对"
        };
    }
    public static string TaskLine(DungeonTaskProgress task)
    {
        string planned=task.Planned==0 ? task.RepeatMode=="available" ? "按可用资源/次数" : "手动停止" : task.Planned.ToString("N0");
        string counts=IsSkipped(task) || task.Kind=="daily" && task.Attempts==0 ? "" : $" · 确认 {task.Confirmed:N0} / {planned}"+(task.Kind=="daily"?" 步":"");
        string fee=task.PointBudget>0 ? $" · 点券 {task.PointsSpent:N0} / 上限 {task.PointBudget:N0}" : "";
        var issue=task.DailySteps?.LastOrDefault(s=>s.Status is "uncertain" or "rejected" &&
            s.Outcome is not ("AlreadyCompleted" or "NoAvailableAttempts"));
        string? reason=task.EndReason??issue?.Detail;
        if(issue!=null && string.IsNullOrWhiteSpace(reason))
            reason=issue.Status=="uncertain"?"无法核实回执，请核对游戏内记录。":DailyHistory.Status(issue);
        string code=issue?.Code is >0 && reason?.Contains(issue.Code.Value.ToString())!=true ? $" · 服务器代码 {issue.Code}" : "";
        return task.Name+counts+" · "+TaskState(task)+fee+code+(string.IsNullOrWhiteSpace(reason)?"":" · "+reason);
    }
    public static string StepLine(DailyStepRecord step)
    {
        var parts=new List<string>{step.Name+" · "+DailyHistory.Status(step)};
        if (!string.IsNullOrWhiteSpace(step.Detail))parts.Add(step.Detail);
        if (step.Rewards is {Count:>0})parts.Add(string.Join("、",step.Rewards.Select(d=>$"{d.DisplayName} × {d.Quantity:N0}")));
        else if (step.Status=="confirmed" && step.Rewards==null)parts.Add("物品奖励明细未读取");
        if(step.Gains is {Count:>0})parts.Add(string.Join("、",step.Gains.Select(g=>$"{GainName(g.Resource)} +{g.Amount:N0}")));
        if(step.PointStatus is "unknown" or "pending")parts.Add("点券支出未确认");
        else if(step.PointsSpent>0 || step.PointStatus=="mismatch")
            parts.Add($"点券支出 {step.PointsSpent:N0}"+(step.PointStatus=="mismatch"?"（与预计费用不一致）":""));
        if(step.Costs is {Count:>0})parts.Add(string.Join("、",step.Costs.Select(c=>
            (c.Resource switch {"souls"=>"灵魂","contribution"=>"贡献",_=>"道具"})+$"支出 {c.Amount:N0}")));
        if(step.UnknownRewardParts>0)parts.Add($"另有 {step.UnknownRewardParts} 份奖励缺少明细");
        return string.Join("\n",parts);
    }
    public static IReadOnlyList<DailyStepRecord> VisibleDailySteps(DungeonTaskProgress task)
    {
        var steps = task.DailySteps ?? [];
        if (task.Status != "completed" || steps.Count == 0 ||
            !steps[0].Name.StartsWith("读取并继续生存大冒险", StringComparison.Ordinal)) return steps;
        int end = steps.Count;
        while (end > 1 && steps[end - 1] is { Outcome: "AlreadyCompleted", PointsSpent: 0, PointStatus: "free", Detail: null,
            UnknownRewardParts: 0 } step && step.Rewards is not { Count: > 0 } && step.Costs is not { Count: > 0 } && step.Gains is not { Count: > 0 }) end--;
        return end == steps.Count ? steps : steps.Take(end).ToArray();
    }
    public static IReadOnlyList<DailyResourceGain> Gains(IEnumerable<DailyStepRecord> steps)=>steps
        .Where(s=>s.Status=="confirmed" || s.Outcome=="Partial").SelectMany(s=>s.Gains??[])
        .GroupBy(g=>g.Resource).Select(g=>new DailyResourceGain(g.Key,g.Sum(x=>x.Amount))).ToArray();
}

public sealed record TaskRewardSummary(string Name,string Status,int Confirmed,int Planned,
    IReadOnlyList<MaterialDrop> Drops,IReadOnlyList<DailyResourceGain> Gains,int UnknownParts,string? Reason=null,bool Skipped=false,string? StateLabel=null)
{
    public string Text => Name+" · "+(Skipped?"已跳过":StateLabel??Status switch { "completed"=>"已完成","exhausted"=>"已结束","stopped"=>"已停止","partial"=>"部分完成","uncertain"=>"结果未确认",_=>"未完成" })+
        (Skipped?"":$"（{Confirmed:N0}"+(Planned>0?$" / {Planned:N0}":"")+"）")+
        (Reason is null?"":"\n"+Reason)+(Skipped?"":"\n本项累计收益："+
        (Drops.Count+Gains.Count==0?(UnknownParts>0?"明细未读取":Confirmed==0 || Status is not ("completed" or "exhausted")?"奖励未确认":"已结算，本次无物品或积分奖励"):
            string.Join("、",Drops.Select(d=>$"{d.DisplayName} × {d.Quantity:N0}").Concat(Gains.Select(g=>$"{ExecutionPresentation.GainName(g.Resource)} +{g.Amount:N0}"))))+
        (UnknownParts>0?$"。另有 {UnknownParts:N0} 份物品缺少明细":""));
}

// Snapshots of the full execution totals avoid depending on the 100-round
// detail journal. Tasks run sequentially; each terminal summary is emitted once.
public sealed class TaskRewardTracker
{
    private Guid batch;
    private readonly Dictionary<Guid,(Dictionary<uint,int> Drops,int Unknown)> starts=[];
    private readonly HashSet<Guid> finished=[];
    public TaskRewardSummary? Observe(DungeonExecutionRecord run)
    {
        if(batch!=run.BatchId){batch=run.BatchId;starts.Clear();finished.Clear();}
        var task=run.Tasks[run.TaskIndex];
        if(!starts.ContainsKey(task.TaskId))starts[task.TaskId]=(run.Drops.ToDictionary(d=>d.ItemId,d=>d.Quantity),run.UnknownDropRounds);
        if(task.Status is "waiting" or "running" || !finished.Add(task.TaskId))return null;
        var baseline=starts[task.TaskId];
        var drops=run.Drops.Select(d=>d with { Quantity=d.Quantity-baseline.Drops.GetValueOrDefault(d.ItemId) }).Where(d=>d.Quantity>0).ToArray();
        var steps=task.DailySteps??[];
        bool skipped=ExecutionPresentation.IsSkipped(task);
        var visible=ExecutionPresentation.VisibleDailySteps(task);
        var failed=visible.LastOrDefault(s=>s.Status=="uncertain" || s.Status=="rejected" &&
            s.Outcome is not ("AlreadyCompleted" or "NoAvailableAttempts")) ??
            visible.LastOrDefault(s=>s.Status=="rejected");
        var reason=failed is null?null:DailyHistory.Status(failed)+(failed.Detail is null?"":"；"+failed.Detail);
        return new(task.Name,task.Status,task.Confirmed,task.Planned,drops,ExecutionPresentation.Gains(steps),Math.Max(0,run.UnknownDropRounds-baseline.Unknown),reason??task.EndReason??(run.Status!="running"?run.Reason:null),skipped,ExecutionPresentation.TaskState(task));
    }
}
