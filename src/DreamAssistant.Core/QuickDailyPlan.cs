namespace DreamAssistant.Core;

public static class QuickDailyPlan
{
    public static RoutinePlan Create(Catalog catalog)
    {
        var plan=DailyExecutionCatalog.CreateCurrentTemplate(catalog);
        plan.Name="一键日常";
        plan.Tasks.RemoveAll(DailyExecutionCatalog.IsLocalSurvival);
        return plan;
    }

    public static bool HasOriginalOrder(Catalog catalog,RoutinePlan plan) =>
        plan.Tasks.Select(t=>(t.Kind,t.DefinitionId))
            .SequenceEqual(Create(catalog).Tasks.Select(t=>(t.Kind,t.DefinitionId)));

    public static bool HasSave(LocalProfile profile,GameSaveKey save)=>
        profile.SaveDailyPlans.ContainsKey(QuestReceipt.Scope(save));

    public static RoutinePlan Draft(Catalog catalog,LocalProfile profile,GameSaveKey? save=null)
    {
        if(save!=null && profile.SaveDailyPlans.TryGetValue(QuestReceipt.Scope(save),out var stored))
            return stored.Copy("一键日常");
        var plan=profile.QuickDaily?.Copy("一键日常")??Create(catalog);
        if(save==null || profile.QuickDaily==null)return plan;
        // An offline template carries choices, never authorization for another save.
        foreach(var task in plan.Tasks)
        {
            var d=task.Daily;
            task.Settings.AllowPointCurrency=task.Settings.AllowActivityItems=false;
            task.Settings.PointBudget=0;
            d.AllowItems=d.AllowContribution=d.AllowSouls=d.AllowCooldownPurchase=false;
            d.ItemLimit=d.ContributionBudget=0;d.SoulBudget=0;
            d.DisassembleFeathers=d.UpgradeDifficulty=false;
            d.PetTeam=["","",""];
        }
        return plan;
    }

    public static bool Commit(LocalProfile profile,GameSaveKey? save,RoutinePlan draft,Func<bool> persist)
    {
        string? key=save==null?null:QuestReceipt.Scope(save);
        var old=key==null?profile.QuickDaily:profile.SaveDailyPlans.GetValueOrDefault(key);
        var copy=draft.Copy("一键日常");
        if(key==null)profile.QuickDaily=copy;
        else profile.SaveDailyPlans[key]=copy;
        bool written=false;
        try { written=persist();return written; }
        finally
        {
            if(!written)
            {
                if(key==null)profile.QuickDaily=old;
                else if(old==null)profile.SaveDailyPlans.Remove(key);
                else profile.SaveDailyPlans[key]=old;
            }
        }
    }

    public static string? ExtraCosts(TaskInstance task)
    {
        var notes=new List<string>();
        if(task.Settings.AllowPointCurrency)notes.Add($"点券上限 {task.Settings.PointBudget:N0}");
        if(task.Daily.AllowItems)notes.Add($"道具上限 {task.Daily.ItemLimit:N0}");
        if(task.Daily.AllowContribution)notes.Add($"贡献上限 {task.Daily.ContributionBudget:N0}");
        if(task.Daily.DisassembleFeathers)notes.Add("每次挑战后分解白蓝紫羽毛");
        if(task.Daily.UpgradeDifficulty)notes.Add("挑战前提升难度");
        return notes.Count==0?null:string.Join("、",notes);
    }

    public static string? Unavailable(RoutinePlan plan)
    {
        foreach(var task in plan.Tasks.Where(t=>t.Enabled))
        {
            if (DailyExecutionCatalog.RouteLimit(task) is string reason) return reason;
        }
        return null;
    }
}
