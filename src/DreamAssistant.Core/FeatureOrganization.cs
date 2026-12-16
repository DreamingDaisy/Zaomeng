namespace DreamAssistant.Core;

public sealed record FeaturePlacement(string Area, string Group, bool CanQueue = false);

// These are UI/source relationships. They do not assert equivalence between a
// shortcut button and the separately configurable original daily workflow.
public static class FeatureOrganization
{
    public static FeaturePlacement Locate(ButtonDefinition button)
    {
        var path = button.OriginalPath;
        string first = path.FirstOrDefault() ?? "";
        string last = path.LastOrDefault() ?? "";
        if (button.OriginalControlId == 372553779) return new("routine", "九转炼丹");
        if (first is "主线副本" or "噩梦副本" or "弥天神域" or "主题副本" or "螺旋地域" or "罗汉堂" or "其他副本")
            return new("farming", first=="主题副本"?"主题挑战":first);
        if (first == "普通日常")
            return button.OriginalControlId == 370062327 ? new("planner", "原版日常方案") : new("routine", "普通任务", true);
        if (first == "活动日常") return new("routine", "活动任务", true);
        if (first == "生存大冒险") return new("routine", "生存推衍");
        if (first == "其他操作")
            return last switch
            {
                "联盟buff" => new("routine", "联盟增益", true),
                "时光重置" => new("routine", "次数重置", true),
                "道具背包" or "装备背包" or "极限装备" or "法宝合成" or "商城兑换" => new("inventory", last),
                _ => new("system", "其他入口")
            };
        if (first is "捕捉宠物" or "捕捉坐骑") return new("companions", last);
        if (first is "cookie" or "登录") return new("account", "登录与会话");
        if (button.OriginalName is "按钮_开刷" or "按钮_一键通关") return new("farming", "快捷入口");
        return new("system", "程序控制");
    }

    public static TaskInstance CreateAction(ButtonDefinition button)
    {
        if (!Locate(button).CanQueue) throw new InvalidDataException("此功能无法直接加入方案。");
        return new() { Kind = "action", DefinitionId = button.Id, Enabled = true,Daily=DailyExecutionCatalog.Defaults("action",button.Id),Settings=DailyExecutionCatalog.DefaultSettings("action",button.Id) };
    }

    public static string TaskGroup(TaskInstance task) => task.Kind switch
    {
        "daily" or "action" or "quest" => "日常任务",
        "dungeon" => "副本刷取",
        _ => "未知任务"
    };
}
