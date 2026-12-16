namespace DreamAssistant.Core;

public sealed record RemovedPlanTask(int Index, TaskInstance Task);
public sealed record TaskRemoval(Guid PlanId, IReadOnlyList<RemovedPlanTask> Items);

public static class PlanTaskEdits
{
    public static TaskRemoval Remove(RoutinePlan plan, IReadOnlySet<Guid> ids)
    {
        if (ids.Any(id => !plan.Tasks.Any(t => t.InstanceId == id)))
            throw new InvalidDataException("待删除的任务已发生变化，请刷新后重试。");
        var removed = plan.Tasks.Select((task, index) => new RemovedPlanTask(index, task))
            .Where(item => ids.Contains(item.Task.InstanceId)).ToList();
        plan.Tasks.RemoveAll(t => ids.Contains(t.InstanceId));
        return new(plan.PlanId, removed);
    }

    public static void Restore(RoutinePlan plan, TaskRemoval removal)
    {
        if (plan.PlanId != removal.PlanId || plan.Tasks.Count + removal.Items.Count > 500 ||
            removal.Items.Any(item => plan.Tasks.Any(t => t.InstanceId == item.Task.InstanceId)))
            throw new InvalidDataException("无法在当前方案恢复这次删除，现有任务未改变。");
        foreach (var item in removal.Items.OrderBy(item => item.Index))
            plan.Tasks.Insert(Math.Min(item.Index, plan.Tasks.Count), item.Task);
    }
}
