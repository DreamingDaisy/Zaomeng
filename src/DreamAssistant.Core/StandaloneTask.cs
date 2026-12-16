namespace DreamAssistant.Core;

public static class StandaloneTask
{
    public static RoutinePlan Prepare(Catalog catalog, TaskInstance source)
    {
        var task = source.Copy(); task.Enabled = true;
        var snapshot = new RoutinePlan { Name = "单项任务", Tasks = [task] };
        new PlanValidator(catalog).RequireValid(snapshot);
        return snapshot;
    }
}
