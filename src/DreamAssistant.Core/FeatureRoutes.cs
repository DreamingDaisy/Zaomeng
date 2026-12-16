namespace DreamAssistant.Core;

// The destination describes what the user can open, not whether a live account can execute it.
public sealed record FeatureRoute(string Page, string Label, string Description, string? Group=null, int? Slot=null);

public static class FeatureRoutes
{
    private static readonly HashSet<uint> Maps = DungeonExecutionCatalog.Maps.Select(m=>m.ControlId).ToHashSet();

    public static string Category(ButtonDefinition feature) => feature.OriginalControlId switch
    {
        370002554 => "其他操作 / 羽毛背包",
        >=370330716 and <=370330722 or 370330882 or 370392054 => "宠物坐骑 / 捕捉宠物",
        >=370747515 and <=370747519 or 370747524 or 370747898 => "宠物坐骑 / 捕捉坐骑",
        369412258 or 372144961 or 372144960 or 372144924 or 372144846 or 372144847 or 372144848 or 372144851 => "账号与存档",
        371523088 or 369733213 or 369733214 or 369523009 or 369393079 or 371302663 or 371302686 => "副本刷取 / 快捷入口",
        _ => feature.Group
    };

    public static FeatureRoute Resolve(ButtonDefinition feature)
    {
        var id=feature.OriginalControlId;
        if (Maps.Contains(id)) return new("stage","副本设置","定位到对应关卡。可检查次数、材料与消耗后再运行或加入方案。");
        var location=FeatureOrganization.Locate(feature);
        if (location.CanQueue && DailyExecutionCatalog.Find(FeatureOrganization.CreateAction(feature))!=null)
            return new("routine","日常任务","定位到对应任务，可设置参数后单独启动或加入方案。",location.Group);
        if (location.Group=="生存推衍") return new("survival","原版入口","打开本地推衍。");
        return id switch
        {
            372553779 => new("routine","九转炼丹","打开计时练习、在线对局和手动沙盘。","九转炼丹"),
            371523088 => new("farming-help","刷图说明","查看次数、通关进度、停止和结算规则。"),
            370997113 => new("treasure-help","合成说明","查看材料选择、五行、成长率和未达标处理。"),
            370062327 => new("template","一键日常","打开本地档案的一键日常配置，按原版顺序勾选、保存或执行。"),
            371992351 => new("west","城西次数","查看城西本周剩余奖励次数。购买需要单独确认。"),
            370002554 => new("inventory","羽毛背包","按品质生成清单，核对完整分解范围。","羽毛背包"),
            369733213 => new("quick","刷灵魂","原版皇宫 #3006。可选守卫太宗悬赏或自选主线，分别核对余额。",Slot:-1),
            369733214 => new("quick","一键通关","选择主线起止关卡。实际执行将改变通关进度。",Slot:0),
            369393079 or 371302663 or 371302686 => new("quick","快捷副本","按关卡、BOSS 或奖励查找 65 关主线。可切换至扩展副本，分别保存次数和通关选项。",
                Slot:id==369393079 ? 1 : id==371302663 ? 2 : 3),
            369523009 => new("stop","停止刷图","正在执行时请求停止，已提交的本轮操作会先完成结算。"),
            369412258 => new("account","退出存档","退出当前角色并清空旧背包和资源，账号保持登录。"),
            372144961 => new("account","更新账号信息","在选档状态重新连接并刷新账号和存档列表。"),
            372144960 => new("account","快捷登录","选择已记住的网页登录位置，官网账号匹配后可手动授权。登录状态是否保留由官网决定。"),
            _ when location.Area=="account" => new("account","账号存档","通过官方网页登录并授权。可用登录方式以网页为准。"),
            _ when location.Area=="inventory" => new("inventory",location.Group,"打开对应物资页面，刷新背包后核对当前存档。",location.Group),
            _ when location.Area=="companions" => new("companions",location.Group,
                id is 370747898 or 370392054 ? "前台捕捉运行时按 F8，或在捕捉窗口点击停止并关闭。" :
                "打开对应背包或捕捉设置。只有主动准备并在游戏窗口按 F8 后才会操作。",location.Group),
            _ => new("reference","资料","没有匹配的功能入口。")
        };
    }
}
