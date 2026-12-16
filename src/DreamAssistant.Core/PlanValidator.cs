namespace DreamAssistant.Core;

public sealed class PlanValidator(Catalog catalog)
{
    public List<ValidationIssue> Validate(RoutinePlan? plan)
    {
        List<ValidationIssue> issues = [];
        void Error(string path, string message) => issues.Add(new(path, message));
        if (plan is null) { Error("plan", "请选择或创建一个方案。"); return issues; }
        if (plan.SchemaVersion != 3) Error("schemaVersion", "不支持该方案版本。");
        if (plan.PlanId == Guid.Empty) Error("planId", "方案标识无效。");
        if (string.IsNullOrWhiteSpace(plan.Name) || plan.Name.Length > 80) Error("name", "方案名称需为 1～80 个字符。");
        if (plan.Tasks is null || plan.Tasks.Count > 500) { Error("tasks", "每个方案最多可保存 500 项任务。"); return issues; }
        var ids = new HashSet<Guid>();
        for (int i = 0; i < plan.Tasks.Count; i++)
        {
            var task = plan.Tasks[i]; var path = $"tasks[{i}]";
            if (task is null) { Error(path, "方案中有空白任务。"); continue; }
            if (task.InstanceId == Guid.Empty || !ids.Add(task.InstanceId)) Error(path, "任务实例标识为空或重复。");
            if(task.Daily is null || !task.Daily.Valid())Error(path+".daily","日常次数、答案或消耗上限无效。");
            if(DailyExecutionCatalog.IsPrepared(task) && (task.Settings is {SettlementDelayMs:>60000} or {BetweenRoundsMs:>60000} || task.Values?.Any(v=>v.Key=="count" && v.Value>10000)==true))Error(path,"日常间隔上限为 60,000 毫秒，次数上限为 10,000。");
            if (task.Settings is null || task.Settings.RepeatMode is not ("fixed" or "available" or "manual") || task.Settings.RepeatCount < 1 || task.Settings.SettlementDelayMs < 1 || task.Settings.BetweenRoundsMs < 0 || task.Settings.PointBudget < 0 || task.Settings.ReserveStamina < 0 || task.Settings.OnInsufficient is not ("skip" or "stop"))
                Error(path + ".settings", "重复方式、间隔或资源预算无效。");
            if (task.Kind == "dungeon")
            {
                var family = catalog.Families.SingleOrDefault(f => f.Id == task.Dungeon?.FamilyId);
                var region = family?.Regions.SingleOrDefault(r => r.Id == task.Dungeon?.RegionId);
                if (region is null || !region.Stages.Any(s => s.Id == task.Dungeon?.StageId)) Error(path + ".dungeon", "功能、大图和关卡不匹配，请重新选择。");
                if (task.Dungeon is not null && !ActivityExecutionCatalog.Valid(task.Dungeon)) Error(path+".dungeon.variantId", "活动选项无效，请重新选择。");
                if (task.DefinitionId != "DUNGEON" || task.Values is null || task.Values.Count != 0) Error(path, "刷图任务的参数结构无效。");
                continue;
            }
            if (task.Kind == "action")
            {
                var button = catalog.Buttons.SingleOrDefault(b => b.Id == task.DefinitionId);
                if (button is null || (!DailyExecutionCatalog.IsLocalSurvival(task) && !FeatureOrganization.Locate(button).CanQueue)) Error(path, "这个任务无法添加到方案。");
                if (task.Dungeon is not null || task.Values is null || task.Values.Count != 0) Error(path, "单项任务包含无法识别的地图或设置。");
                if (task.Settings is not null && (task.Settings.RepeatMode != "fixed" || task.Settings.RepeatCount != 1 || !DailyExecutionCatalog.IsLocalSurvival(task) && !DailyExecutionCatalog.IsPrepared(task) && (task.Settings.AllowPointCurrency || task.Settings.PointBudget != 0))) Error(path, "单项任务仅保留原入口一次；次数和消耗请在日常设置中配置。");
                continue;
            }
            if(task.Kind=="quest")
            {
                if(task.Dungeon is not null || task.Values is null || task.Values.Count!=1 ||
                    !task.Values.TryGetValue("taskId",out var taskId) || taskId<0 ||
                    task.DefinitionId is not ("QUEST-DAILY" or "QUEST-SIDE") && WantedRow.SelectedReward(task.DefinitionId,taskId)==null)
                    Error(path,"任务列表选择无效。");
                continue;
            }
            if (task.Kind != "daily" || task.Dungeon is not null) { Error(path, "未知任务类型。"); continue; }
            var definition = catalog.Tasks.SingleOrDefault(d => d.Id == task.DefinitionId);
            if (definition is null) { Error(path, "无法识别此任务类型。"); continue; }
            if (task.Values is null) { Error(path, "请填写任务设置。"); continue; }
            var fields = definition.Fields.Where(f => f.Key != "enabled").ToList();
            foreach (var key in task.Values.Keys.Except(fields.Select(f => f.Key))) Error(path + "." + key, "无法识别此设置。");
            foreach (var field in fields)
            {
                if (!task.Values.TryGetValue(field.Key, out int value)) { Error(path + "." + field.Key, $"缺少{field.Label}。"); continue; }
                if (field.Type == "integer" && value < 1) Error(path + "." + field.Key, "次数必须为正整数。");
                if (field.Type == "choice" && !field.Options.Any(o => o.Index == value && !o.IsSeparator)) Error(path + "." + field.Key, "请选择一个有效目标。");
            }
        }
        return issues;
    }
    public void RequireValid(RoutinePlan? plan)
    {
        var issues = Validate(plan);
        if (issues.Count > 0) throw new InvalidDataException(string.Join("\n", issues.Take(6).Select(i => i.Path + "：" + i.Message)));
    }
    public void RequireValid(WorkspaceState? state)
    {
        if (state is null || state.SchemaVersion != 3 || state.Profiles is null || state.Profiles.Count is < 1 or > 100 || state.Theme is not ("light" or "dark"))
            throw new InvalidDataException("工作区版本、主题或档案数量无效。");
        if (state.WebLogins?.Valid()!=true) throw new InvalidDataException("网页登录位置无效。");
        var profileIds = new HashSet<Guid>();
        foreach (var profile in state.Profiles)
        {
            if (profile is null || profile.ProfileId == Guid.Empty || !profileIds.Add(profile.ProfileId) || string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > 80 || profile.Plans is null || profile.Plans.Count is < 1 or > 100)
                throw new InvalidDataException("档案标识、名称或方案数量无效。");
            if(profile.SaveDailyPlans==null || profile.SaveDailyPlans.Any(pair=>pair.Key.Length!=64 ||
                pair.Key.Any(c=>!char.IsAsciiHexDigitUpper(c)) || pair.Value==null))
                throw new InvalidDataException("一键日常的存档配置无效。");
            IEnumerable<RoutinePlan> quickPlans=profile.SaveDailyPlans.Values;
            if(profile.QuickDaily!=null)quickPlans=quickPlans.Append(profile.QuickDaily);
            foreach(var daily in quickPlans)
            {
                RequireValid(daily);
                if (!QuickDailyPlan.HasOriginalOrder(catalog,daily))
                    throw new InvalidDataException("一键日常的任务顺序或类型不正确。");
            }
            var planIds = new HashSet<Guid>();
            if (profile.FarmingDraft is not null) RequireValid(new RoutinePlan { Name = "刷图配置草稿", Tasks = [profile.FarmingDraft] });
            if (profile.Farming is null || profile.Farming.FeatureId is not ("farming.youdu.mainline" or "farming.youdu.nightmare") || profile.Farming.RepeatCount < 1 || profile.Farming.SettlementDelayMs < 1)
                throw new InvalidDataException("刷材料配置中的副本、次数或结算间隔无效。");
            foreach (var plan in profile.Plans)
            {
                RequireValid(plan);
                if (!planIds.Add(plan.PlanId)) throw new InvalidDataException("同一档案中的方案标识不能重复。");
            }
            if (!planIds.Contains(profile.ActivePlanId)) throw new InvalidDataException("档案中的当前方案不存在。");
        }
        if (!profileIds.Contains(state.ActiveProfileId)) throw new InvalidDataException("当前档案不存在。");
    }
}
