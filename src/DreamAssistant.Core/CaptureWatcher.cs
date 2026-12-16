using System.Text;
using System.Text.RegularExpressions;

namespace DreamAssistant.Core;

public enum CaptureCue { None, Encounter, Target, Miss, Success, Blocked }

public sealed record CaptureFrame(CaptureCue Cue, string? Assessment = null, GameCompanion? Observed=null,
    CaptureDistance? Distance=null, string? Nameplate=null, bool ClearScene=false,
    EntryPoint? Entry=null, double? PlayerX=null, bool UnsafeScreen=false, CaptureDistance? MarkDistance=null, bool NextMark=false, bool AmbiguousMark=false,
    bool OrdinaryPrompt=false, bool ItemPrompt=false,string? HiddenScene=null,CaptureReleaseScreen? Release=null)
{
    public static CaptureFrame Read(string text, CaptureSpecies target, CompanionCaptureSettings rule, bool inspecting=false,string? statText=null,EntryPoint? releasePoint=null)
    {
        var lines = text.Normalize(NormalizationForm.FormKC).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => string.Concat(s.Where(c=>!char.IsWhiteSpace(c)))).ToArray();
        if(lines.Any(l=>l.Contains("成功") || l.Contains("放生")) && CaptureReleaseScreen.Conflict(string.Concat(lines)))
            return new(CaptureCue.Blocked);
        if(releasePoint!=null || lines.Any(l=>l.Contains("放生成功")))
        {
            var screen=CaptureReleaseScreen.Read(lines,target,releasePoint);
            if(screen.Cue is ReleaseCue.Offer or ReleaseCue.ReviewOnly)
                return Classify(lines.Where(l=>l is not ("放生" or "放生本次捕获")).ToArray(),target,rule,false,statText) with {Release=screen.Cue==ReleaseCue.Offer ? screen : null};
            if(screen.Cue!=ReleaseCue.None)return new(CaptureCue.Blocked,Release:screen);
        }
        if(!target.CanFight)return Classify(lines,target,rule,inspecting,statText);
        var scenes=lines.Where(line=>CaptureSpecies.All.Any(s=>s.CanFight && s.HiddenScene==line)).ToArray();
        if(scenes.Length>1)return new(CaptureCue.None,UnsafeScreen:true);
        return Classify(lines,target,rule,inspecting,statText) with {HiddenScene=scenes.SingleOrDefault()};
    }

    private static CaptureFrame Classify(string[] lines,CaptureSpecies target,CompanionCaptureSettings rule,bool inspecting,string? statText)
    {
        string all = string.Concat(lines);
        if (new[]{"没有捕捉宠物的葫芦","葫芦不足","道具不足","背包已满","背包空间不足","背包格子不足",
                   "背包已没有空位","宠物栏已满","坐骑栏已满","点券购买","确认购买","连接已断开","重新登录"}.Any(all.Contains))
            return new(CaptureCue.Blocked);
        var hits = CaptureSpecies.All.SelectMany(c => lines.SelectMany(line =>
            Regex.Matches(line, c.Mount ? c.Name : c.Name+"|"+c.YoungName).Select(_=>c))).ToArray();
        bool matched = hits.Length==1 && hits[0]==target && !(target.Name=="熊山君" && all.Contains("熊山君跑酷"));
        // A wrapped percentage or negated message is not an outcome.
        if(Regex.IsMatch(all,@"(捕捉|抓捕)(成功|失败)(概率|率)|成功捕获(概率|率)|(?:未能?|没有|并未)(?:捕捉成功|抓捕成功|成功捕获)"))
            return new(CaptureCue.None);
        var outcomes=lines.Where(l=>Regex.IsMatch(l,@"(捕捉成功|抓捕成功|成功捕获|没有捕捉到|捕捉失败|抓捕失败)(?!率|概率)")).ToArray();
        bool success=outcomes.Any(l=>Regex.IsMatch(l,@"(捕捉成功|抓捕成功|成功捕获)(?!率|概率)"));
        bool failed=outcomes.Any(l=>Regex.IsMatch(l,@"(没有捕捉到|捕捉失败|抓捕失败)(?!率|概率)"));
        if (success && failed || outcomes.Any(l=>l.Contains(target.Mount ? "宠物" : "坐骑"))) return new(CaptureCue.Blocked);
        if(inspecting && failed || (failed || success || inspecting) && hits.Length>0 && !matched)
            return new(CaptureCue.Blocked);
        if((success || failed || inspecting) && new[]{"聊天","放生","宠物背包","坐骑背包","进化预览"}.Any(all.Contains))
            return new(CaptureCue.Blocked);
        if (success || inspecting && matched && (all.Contains("资质") || all.Contains("宝宝") || all.Contains("普通品质")))
        {
            if (!matched) return new(CaptureCue.Success,"身份待核");
            var readLines=statText==null ? lines : statText.Split('\n');
            uint? Value(string label)
            {
                if(readLines.Sum(l=>Regex.Matches(l,label).Count)!=1)return null;
                var matches = readLines.SelectMany(l=>Regex.Matches(l, label + @"[:=]?([0-9]{1,4})(?![0-9.%+]|,[0-9])")).ToArray();
                return matches.Length==1 && uint.TryParse(matches[0].Groups[1].Value,out var value) ? value : null;
            }
            string name=all.Contains(target.Name) ? target.Name : target.YoungName;
            var row = new GameCompanion(0,name,target.Name,null,Value("生命资质"),Value("攻击资质"),
                Value("防御资质"),Value("潜力"),Value("根骨"),Value("灵力"),
                all.Contains("普通品质") == all.Contains("宝宝") || all.Contains("非宝宝") || all.Contains("不是宝宝") ?
                    null : all.Contains("宝宝"));
            if (CaptureRanges.For(target).ForResult(row.IsBaby).Above(row))
                return new(CaptureCue.Success,"资质缺失");
            if (!target.Mount && rule.BabyOnly && row.IsBaby==null) return new(CaptureCue.Success,"身份待核");
            if (rule.Health.HasValue && !row.HealthAptitude.HasValue || rule.Attack.HasValue && !row.AttackAptitude.HasValue ||
                rule.Defense.HasValue && !row.DefenseAptitude.HasValue || !target.Mount &&
                (rule.Potential.HasValue && !row.Potential.HasValue || rule.Bone.HasValue && !row.Bone.HasValue ||
                rule.Spirit.HasValue && !row.Spirit.HasValue)) return new(CaptureCue.Success,"资质缺失");
            return new(CaptureCue.Success,rule.Evaluate(row,target.Mount) ?? "未达标",row);
        }
        if (failed) return new(CaptureCue.Miss);
        if (all.Contains("背包") || all.Contains("物品栏") || all.Contains("商店") ||
            all.Contains("聊天") || all.Contains("选择目标") || all.Contains("资质") ||
            all.Contains("根骨") || all.Contains("放生") || all.Contains("进化") ||
            all.Contains("捕捉结果") || all.Contains("获得宠物") || all.Contains("获得坐骑")) return new(CaptureCue.None);
        if (!matched) return new(CaptureCue.None,ClearScene:hits.Length==0 && all.Length>0);
        bool ordinary=lines.Any(l=>l.Contains("普通捕捉") || l.Contains("普通抓捕"));
        bool item=lines.Any(l=>l.Contains("道具捕捉") || l.Contains("道具抓捕"));
        if(!target.Mount && (ordinary || item || all.Contains("坐骑捕捉") || all.Contains("捕捉坐骑")))
            return new(CaptureCue.Blocked);
        if (target.Mount && (ordinary || item) && new[]{"不可用","无法捕捉","无法抓捕","未解锁","数量不足","已耗尽","禁止捕捉"}.Any(all.Contains))
            return new(CaptureCue.Blocked);
        if (target.Mount && !ordinary && !item)
            return target.CanFight && !all.Contains("捕捉") && !all.Contains("抓捕")
                ? new(CaptureCue.Encounter,Nameplate:target.Name) : new(CaptureCue.None);
        return new(CaptureCue.Target,Nameplate:all.Contains(target.Name) ? target.Name : target.YoungName,
            OrdinaryPrompt:ordinary,ItemPrompt:item);
    }
}

// No timer-only retries. Each attempt must be followed by a new visible outcome.
public sealed class CaptureWatcher(CaptureSpecies species, CompanionCaptureSettings rule, int seconds,
    bool continueMisses=false, bool approach=false)
{
    private readonly CaptureApproach tracking = new();
    private readonly CapturePatrol patrol = new();
    public bool UseItem { get; init; }
    public bool AlignBeforeDrop { get; init; }
    public bool DescendEnabled { get; init; }
    public bool HopEnabled { get; init; }
    public bool JumpEnabled { get; init; }
    public bool AttackEnabled { get; init; }
    public int Attacks { get; private set; }
    public int Jumps => tracking.Jumps;
    private CaptureCue previousCue;
    public int? AvailableSlots { get; init; }
    public bool PatrolEnabled { get; init; }
    public int Steps => tracking.Steps+patrol.Steps;
    private int stable;
    private long deadline, earliest;
    private bool awaiting, waitingForLevel;
    private string? assessment;
    private GameCompanion? lastObservation;
    private long lastObservedAt,stableAt,clearAt;
    private bool needClear;
    private int clearCount;
    private string? lastNameplate;
    public bool AutoRelease {get;init;}
    public int Released {get;private set;}
    public bool AllowReviewRelease {get;private set;}
    public bool ReleasePending=>releasing!=null;
    private GameCompanion? releasing;
    private CaptureReleaseScreen? priorScreen;
    private long screenAt;
    private bool confirmed;
    private bool Pair(CaptureReleaseScreen screen,long now)
    {
        bool stable=priorScreen?.Cue==screen.Cue && now-screenAt is >=100 and <=1200 &&
            (screen.Cue==ReleaseCue.Complete || CaptureReleaseScreen.Stable(priorScreen.Point,screen.Point));
        priorScreen=screen;screenAt=now;
        return stable;
    }
    private void ReleaseFeedback(CaptureFrame frame,long now,Func<EntryPoint,bool>? click)
    {
        if(frame.Release is not {} screen)
        {
            priorScreen=null;
            if(frame.UnsafeScreen || frame.Cue!=CaptureCue.None)Stop("放生画面发生变化，已停止。");
            return;
        }
        if(screen.Cue==ReleaseCue.Offer && !confirmed && frame.Observed==releasing)
        {priorScreen=null;return;}
        if(screen.Cue==ReleaseCue.Confirm && screen.Name==releasing!.Name)
        {
            if(confirmed || !Pair(screen,now))return;
            confirmed=true;priorScreen=null;
            if(screen.Point is not {} point || click?.Invoke(point)!=true)Stop("放生确认失败，已停止。");
            else Status="已确认放生，等待成功提示。";
            return;
        }
        if(screen.Cue!=ReleaseCue.Complete){Stop("放生提示不符，已停止，请核对背包。");return;}
        if(!Pair(screen,now))return;
        Released++;
        Result("已放生",releasing);
        releasing=null;priorScreen=null;confirmed=false;
        awaiting=false;assessment=null;lastObservation=null;
        if(Sent>=(rule.Attempts??1)){FinishBatch("未达标个体已放生，次数已用完。");return;}
        needClear=true;clearCount=0;deadline=now+60000;
        Status="已识别放生成功，等待返回场景后继续。";
    }
    public bool Inspecting => assessment!=null;
    private readonly List<CaptureAttempt> attempts=[];
    public IReadOnlyList<CaptureAttempt> Attempts=>attempts;
    private void Result(string label,GameCompanion? observed=null,bool settled=true)
    {
        attempts[^1]=new(Sent,label,observed,settled);
    }
    public int Successes { get; private set; }
    public int Sent { get; private set; }
    public int Failures { get; private set; }
    public bool Running { get; private set; }
    public bool Ended { get; private set; }
    public string Status { get; private set; } = "请在游戏窗口按 F8 启动识别。";
    public void Begin(long now)
    {
        if (Running || Ended) return;
        if (UseItem && (!species.Mount || species.ToolId==0)) { Stop("该目标不支持道具捕捉。"); return; }
        if (AvailableSlots is <=0) { Stop("记录中的空位已用完，请重新核对背包。");return; }
        Running=true;
        deadline=now+60000;
        Status=$"正在查找{species.Name}，F8 停止。";
    }
    public void SceneReady(long now)
    {
        if (Running && Sent==0) deadline=now+60000;
    }
    public void Stop(string reason) { Running=false; Ended=true; Status=reason; }
    private void FinishBatch(string reason)
    {
        AllowReviewRelease=AutoRelease;
        Stop(reason);
    }
    public void Observe(CaptureFrame frame,long now,Func<bool> press,Func<int,bool>? move=null,Func<bool>? jump=null,Func<bool>? attack=null,Func<int,bool>? hop=null,Func<bool>? descend=null,Func<EntryPoint,bool>? releaseClick=null)
    {
        if (!Running) return;
        if(awaiting && now>=deadline)
        {
            if(assessment!=null && frame.Assessment=="资质缺失")assessment="资质缺失";
            Stop(ReleasePending?"放生回执超时，请核对背包，勿重复操作。":
                assessment!=null?$"已识别成功提示 · {assessment}，请核对背包。":"未能确认捕捉结果，已停止，不重复发键。");
            return;
        }
        if(ReleasePending)
        {
            if(frame.UnsafeScreen){Stop("放生期间发现其他提示，已停止。");return;}
            ReleaseFeedback(frame,now,releaseClick);return;
        }
        if(needClear && Released>0 && frame.Release?.Cue==ReleaseCue.Complete)
        {clearCount=0;if(now>=deadline)Stop("放生结果画面未消失，已停止。");return;}
        if(frame.Release!=null && (!AutoRelease || !awaiting || frame.Release.Cue!=ReleaseCue.Offer || frame.Cue!=CaptureCue.Success))
        {Stop("放生画面与本次捕捉不符，已停止。");return;}
        if(AutoRelease && frame.UnsafeScreen){Stop("发现其他对话框，已停止。");return;}
        if (Inspecting && frame.Cue==CaptureCue.Miss)
        { Stop("先后出现成功和失败提示，请核对背包。");return; }
        if (frame.Cue==CaptureCue.Blocked) { Stop("道具、背包或游戏状态需核对，已停止。"); return; }
        if (frame.UnsafeScreen && !awaiting) { Stop("发现对话框或菜单，已停止操作。"); return; }
        if (frame.Cue==CaptureCue.Success && awaiting)
        {
            if (assessment==null) { Successes++; deadline=now+5000; }
            var label=frame.Assessment ?? "身份待核";
            Result(label,frame.Observed,false);
            if(AutoRelease && lastObservation!=null && frame.Observed!=lastObservation)
            { Stop("前后资质读数不一致，已停止，请核对背包。");return; }
            if(AutoRelease && label=="未达标" && frame.Observed is {} observed)
            {
                if(!CaptureReleaseScreen.Eligible(observed,species,rule))
                {Stop("资质或品质不完整，已保留并停止。");return;}
                bool same=lastObservation==observed && now-lastObservedAt is >=100 and <=1200;
                lastObservation=observed;lastObservedAt=now;assessment="未达标结论待核";
                if(now>=deadline){Stop("放生条件未确认，已停止。");return;}
                if(frame.Release is {} offer)
                {
                    if(!Pair(offer,now) || !same)return;
                    releasing=observed;priorScreen=null;deadline=now+8000;
                    Result("放生待核",observed,false);
                    if(offer.Point is not {} point || releaseClick?.Invoke(point)!=true)Stop("放生点击未确认，已停止。");
                    else Status="已点本次捕捉结果中的放生，等待确认。";
                    return;
                }
                priorScreen=null;
                if(!same)return;
                Result(label,observed);
                if(Sent>=(rule.Attempts??1) || AvailableSlots is not int slots || Successes-Released>=slots)
                {FinishBatch("结果页无可确认的放生按钮，请回同存档核对并放生。");return;}
                awaiting=false;assessment=null;lastObservation=null;needClear=true;clearCount=0;deadline=now+60000;
                Status="已记录未达标个体，回读时处理，等待场景恢复。";
                return;
            }
            if (label=="未达标" && continueMisses && AvailableSlots is int free && Successes>=free)
            { Result(label,frame.Observed);Stop("已保留未达标个体，成功提示已达到记录空位数，请核对背包。");return; }
            if (label=="未达标" && continueMisses && Sent < (rule.Attempts??1) && frame.Observed!=null)
            {
                if (frame.Observed==lastObservation && now-lastObservedAt is >=100 and <=1200 && now<deadline)
                {
                    Result(label,frame.Observed);
                    awaiting=false; assessment=null; lastObservation=null; needClear=true; clearCount=0;
                    deadline=now+60000;
                    Status="已保留未达标个体，等待离开结果画面。";
                    return;
                }
                lastObservation=frame.Observed;lastObservedAt=now;
                assessment="未达标结论待核";
            }
            else if (label is "身份待核" or "资质缺失") { assessment=label; lastObservation=null; }
            else { Result(label,frame.Observed);FinishBatch($"识别到捕捉成功 · {label}，请核对背包。"); return; }
            Status="已识别成功提示，正在核对资质。";
        }
        else lastObservation=null;
        if (assessment!=null)
        {
            if (now>=deadline) Stop($"已识别成功提示 · {assessment}，请核对背包。");
            return;
        }
        if (now>=deadline)
        {
            Stop(awaiting ? "未能确认捕捉结果，已停止，不重复发键。" : "等待目标超时，已停止。");
            return;
        }
        if (awaiting)
        {
            if (frame.Cue!=CaptureCue.Miss) return;
            Result("失败");
            Failures++;
            if(UseItem){Stop("道具捕捉出现失败提示，消耗待核，已停止。");return;}
            awaiting=false;
            if (Sent >= (rule.Attempts ?? 1)) { FinishBatch("已达到尝试上限。"); return; }
            Status="识别到失败，等待目标再次出现。";
            deadline=now+60000;
            return;
        }
        if (needClear)
        {
            clearCount=frame.ClearScene ? (now-clearAt is >=100 and <=1200 ? clearCount+1 : 1) : 0;
            clearAt=now;
            if (clearCount>=2) { needClear=false; Status="等待下一个目标。"; }
            return;
        }
        if(tracking.Aligning && frame.Cue is CaptureCue.Target or CaptureCue.Encounter && frame.Nameplate!=lastNameplate)
        { Stop("下跳前目标名称变化，已停止。"); return; }
        if (tracking.AwaitingLanding && frame.Cue is CaptureCue.Target or CaptureCue.Encounter && frame.Nameplate!=lastNameplate)
        { Stop("跳跃后目标名称变化，已停止。"); return; }
        if (!tracking.Aligning && !tracking.AwaitingLanding && !waitingForLevel && PatrolEnabled && approach && frame.Cue==CaptureCue.None && now>=earliest)
        {
            stable=0; tracking.Interrupted();
            var step=patrol.Decide(frame,now);
            if (step==ApproachAction.Stop) { Stop("巡查已达上限，未发现可捕捉目标。"); return; }
            if (step==ApproachAction.Wait) { Status="等待清晰的场景和角色名。"; return; }
            if (move==null || !move(step==ApproachAction.Left ? -1 : 1)) { Stop("巡查移动未确认，已停止。"); return; }
            Status=$"正在巡查 · {patrol.Steps}/12 步";
            return;
        }
        patrol.ResetFrames();
        bool encounter=frame.Cue==CaptureCue.Encounter && species.CanFight && approach;
        if (frame.Cue!=previousCue) { stable=0; tracking.Interrupted(); previousCue=frame.Cue; }
        if ((!encounter && frame.Cue!=CaptureCue.Target) || now<earliest) { stable=0; tracking.Interrupted(); return; }
        if(!species.Mount && (frame.ItemPrompt || frame.OrdinaryPrompt))
        { Stop("出现坐骑捕捉提示，已停止宠物操作。");return; }
        if (species.Mount && !encounter && !(UseItem ? frame.ItemPrompt : frame.OrdinaryPrompt))
        {
            stable=0;
            tracking.Interrupted();
            Status=UseItem ? "等待道具捕捉提示，不使用普通捕捉。" : "等待普通捕捉提示，不使用道具。";
            return;
        }
        if (lastNameplate!=frame.Nameplate) { stable=0; tracking.Interrupted(); lastNameplate=frame.Nameplate; }
        if (approach)
        {
            bool canDescend=DescendEnabled && !species.Mount && !UseItem && !frame.ItemPrompt && !frame.OrdinaryPrompt &&
                frame.Cue==CaptureCue.Target && (frame.Nameplate==species.Name || frame.Nameplate==species.YoungName);
            bool landing=tracking.CheckingDescent;
            bool aligning=tracking.Aligning;
            var action=tracking.Decide(frame.Distance,now,JumpEnabled,HopEnabled,canDescend,AlignBeforeDrop);
            if(aligning && action==ApproachAction.Stop){Stop("下跳前未能继续靠近或高度变化，已停止。");return;}
            if(action==ApproachAction.Descend)
            {
                if(descend==null || !descend())Stop("下跳按键未确认，已停止。");
                else Status="已尝试下跳，等待同层定位。";
                return;
            }
            if(landing && action==ApproachAction.Stop){Stop("下跳后仍未确认同层，已停止。");return;}
            if(landing && action==ApproachAction.Wait)return;
            if (action is ApproachAction.HopLeft or ApproachAction.HopRight)
            {
                if (hop==null || !hop(action==ApproachAction.HopLeft ? -1 : 1)) Stop("短跳未确认，已停止。");
                else Status="连续三步未靠近，已短跳，等待重新定位。";
                return;
            }
            if (action==ApproachAction.Lower)
            {
                waitingForLevel=true;
                Status="目标在下层，已暂停移动。请手动下层，重新定位后继续。";
                return;
            }
            if (waitingForLevel && action==ApproachAction.Wait) return;
            waitingForLevel=false;
            if (action==ApproachAction.Jump)
            {
                if (jump==null || !jump()) Stop("跳跃未确认，已停止。");
                else Status="已向上跳跃，等待重新定位。";
                return;
            }
            if (action==ApproachAction.Stop) { Stop("靠近目标时距离未缩短或移动已达上限，请检查角色位置。"); return; }
            if (action==ApproachAction.Wait) { Status="等待清晰、稳定的角色名与目标名。"; return; }
            if (action is ApproachAction.Left or ApproachAction.Right)
            {
                int direction=action==ApproachAction.Left ? -1 : 1;
                if (move==null || !move(direction)) { Stop("移动未确认，已停止。"); return; }
                if(tracking.Aligning){Status=direction<0 ? "向左对准下层宠物，等待重新定位。" : "向右对准下层宠物，等待重新定位。";return;}
                Status=direction<0 ? "向左靠近，正在重新定位。" : "向右靠近，正在重新定位。";
                return;
            }
            if (action!=ApproachAction.Capture) { Stop("靠近动作未确认。"); return; }
            if (encounter)
            {
                if (!AttackEnabled) { Status="已靠近，等待坐骑捕捉提示。"; return; }
                if (Attacks>=12) { Stop("已达到 12 次普攻上限，未见捕捉提示。"); return; }
                if (attack==null || !attack()) { Stop("普攻未确认，已停止。"); return; }
                Attacks++;
                earliest=now+800;
                Status="已普攻，等待坐骑状态变化。";
                return;
            }
            stable=1; // Decide already required two stable positions.
        }
        if(!approach && now-stableAt is <100 or >1200)stable=0;
        stableAt=now;
        if (++stable<2) return;
        stable=0;
        if (!press()) { Stop("窗口、焦点或按键状态变化，已停止。"); return; }
        Sent++;
        attempts.Add(new(Sent,"等待结果",null,false));
        awaiting=true;
        earliest=now+seconds*1000L;
        deadline=now+10000;
        Status="正在等待捕捉结果，F8 停止。";
    }
}
