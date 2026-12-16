using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private TaskInstance? catalogDungeon;
    private Guid catalogDungeonProfile;

    private void OpenFeature(ButtonDefinition feature)
    {
        if (!EditsValid()) return;
        var route=FeatureRoutes.Resolve(feature);
        switch(route.Page)
        {
            case "stage":
                var stage=QuickStage.Options(catalog).Single(s=>s.Map.ControlId==feature.OriginalControlId);
                catalogDungeon=stage.TaskFor(1,stage.Map.ControlId==372070188);
                catalogDungeonProfile=state.ActiveProfileId;
                Go("farming"); break;
            case "routine":
                routineGroup=route.Group!;
                routineQuery=feature.OriginalControlId==372553779 ? "" : feature.Name;
                Go("routine"); break;
            case "inventory":
                inventoryGroup=route.Group!;
                Go("inventory"); break;
            case "companions":
                companionGroup=route.Group!;
                catalogCaptureTarget=CaptureSpecies.Find(feature.Name,companionGroup=="捕捉坐骑")?.Name;
                Go("companions"); break;
            case "account":
                Go("account");
                if (feature.OriginalControlId==372144960) webLoginPicker?.Focus();
                break;
            case "template": ShowQuickDaily(); break;
            case "west": _=ShowWestRewardAsync(); break;
            case "quick": ShowQuickDungeon(route.Slot!.Value); break;
            case "stop": if (materialTrialActive) RequestExecutionStop(); break;
            case "farming-help": ShowFarmingHelp(); break;
            case "treasure-help": ShowTreasureHelp(); break;
            case "survival": routineGroup="生存推衍"; Go("routine"); break;
            default: Notice(route.Description); break;
        }
    }

    private void ShowFarmingHelp() => AppDialog.ShowMessage(this,"刷图必看",
        "先在账号存档选择角色，核对体力、挑战次数和背包空格。一个存档请只保持一个游戏连接。\n\n"+
        "固定次数按设置的轮数结束。按剩余资源需要可读取的额度。手动停止模式请放在方案最后。勾选“不通关”时不推进通关进度，仍可能消耗资源。\n\n"+
        "点券追加需要单独开启并设置预算。城西额外奖励次数单独购买。停止运行会等待当前操作结束。遇到未确认结果，先同步资源、刷新背包并查看运行记录，避免重复消耗。");

    private void ShowTreasureHelp() => AppDialog.ShowMessage(this,"法宝合成说明",
        "先选法宝和材料角色，再刷新背包。点击「对比合成公式」可查看各心法缺口。预算和合成均只计入能逐件确认、未锁定且强化等级明确为 0 的装备。请提前锁定想保留的装备，确认时逐组检查。\n\n"+
        "原版建议合成前预留至少 4 个背包空位。未勾选完全匹配时，命中任一所选五行或达到最低成长率即停。勾选后，五行集合必须一致，填写了成长率时还需达到下限。\n\n"+
        "每次只判断新增产物。首次达标、材料不足或结果未确认时停止。未设置目标时按计划制作并保留全部产物。自动分解默认关闭，开启后不使用保护道具，可能损失材料。");
}
