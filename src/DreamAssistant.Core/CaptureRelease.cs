namespace DreamAssistant.Core;

public sealed record CaptureMiss(int Slot,GameCompanion Row,string Reason);
public sealed record CaptureReleaseOutcome(int Count,string Message,GameInventoryReadback? Latest);

public sealed class CaptureRelease
{
    private readonly GameInventoryReadback initial;
    private readonly bool mount;
    private readonly GameCompanionBag bag;
    public IReadOnlyList<CaptureMiss> Candidates {get;}

    private CaptureRelease(GameInventoryReadback initial,bool mount,GameCompanionBag bag,List<CaptureMiss> candidates)
    {
        this.initial=initial;
        this.mount=mount;
        this.bag=bag;
        Candidates=candidates.AsReadOnly();
    }

    private static bool Unique(GameCompanionBag? value)=>value?.ComparisonScope!=null &&
        value.Used==value.Rows.Count && value.Rows.All(r=>!string.IsNullOrWhiteSpace(r.ComparisonTag)) &&
        value.Rows.Select(r=>r.ComparisonTag).Distinct().Count()==value.Used;

    public static CaptureRelease? Prepare(GameInventoryReadback before,GameInventoryReadback current,
        CompanionCaptureSettings settings,bool mount,int successes)
    {
        var old=mount?before.Mounts:before.Pets;
        var bag=mount?current.Mounts:current.Pets;
        var target=CaptureSpecies.Find(settings.Target,mount);
        if(target==null || target.ExceedsRange(settings) || current.SaleProtected || successes<1 ||
            before.Save!=current.Save || before.ObservedAt>=current.ObservedAt || old==null || bag==null ||
            !Unique(old) || !Unique(bag) || old.ComparisonScope!=bag.ComparisonScope ||
            bag.Used-old.Used!=successes || bag.Actions==null)return null;
        var known=old.Rows.ToDictionary(x=>x.ComparisonTag!);
        var fresh=bag.Rows.ToDictionary(x=>x.ComparisonTag!);
        if(known.Any(kv=>fresh.GetValueOrDefault(kv.Key)!=kv.Value))return null;
        var result=new List<CaptureMiss>();
        for(int i=0;i<bag.Used;i++)
        {
            var row=bag.Rows[i];
            string tag=row.ComparisonTag!;
            if(known.ContainsKey(tag))continue;
            if(mount ? row.SpeciesName!=target.Name : !target.IsYoung(row))return null;
            if(row.Level!=1 || !mount && row.IsBaby==null ||
                bag.Actions.GetValueOrDefault(tag) is not {Player:0,Release:not null})continue;
            var range=CaptureRanges.For(target).ForResult(row.IsBaby);
            uint?[] actual=[row.HealthAptitude,row.AttackAptitude,row.DefenseAptitude,row.Potential,row.Bone,row.Spirit];
            int?[] goals=[settings.Health,settings.Attack,settings.Defense,settings.Potential,settings.Bone,settings.Spirit];
            string[] names=["生命","攻击","防御","潜力","根骨","灵力"];
            var reasons=new List<string>();
            bool complete=true;
            for(int j=0;j<range.Maximum.Length;j++)
            {
                if(actual[j] is not uint n || n<range.Minimum[j] || n>range.Maximum[j]){complete=false;break;}
                if(goals[j] is int floor && n<floor)reasons.Add($"{names[j]} {n} < {floor}");
            }
            if(!mount && settings.BabyOnly && row.IsBaby==false)reasons.Add("普通品质，要求宝宝");
            if(complete && reasons.Count>0 && settings.Evaluate(row,mount)==null)
                result.Add(new(i+1,row,string.Join(" · ",reasons)));
        }
        return result.Count==0?null:new(current,mount,bag,result);
    }

    public async Task<CaptureReleaseOutcome> ExecuteAsync(IReadOnlyList<CaptureMiss> selected,
        Func<string,Task<GameInventoryActionResult>> submit,Func<bool> stop,Action<int> progress)
    {
        var queue=selected.ToArray();
        if(queue.Length==0 || queue.Distinct().Count()!=queue.Length || queue.Any(x=>!Candidates.Contains(x)))
            return new(0,"名单无效，未提交。",initial);
        var expected=bag.Rows.ToDictionary(r=>r.ComparisonTag!);
        var current=initial;
        int count=0;
        foreach(var item in queue)
        {
            if(stop())return new(count,"已停止。",current);
            var tag=item.Row.ComparisonTag!;
            var active=mount?current.Mounts:current.Pets;
            if(current.SaleProtected || active?.Actions?.GetValueOrDefault(tag) is not {Player:0,Release:string key} ||
                !Guid.TryParseExact(key,"N",out var id) || id==Guid.Empty)
                return new(count,"个体状态已变化，已停止。",current);
            var result=await submit(key);
            if(result.Status!="completed" || result.Inventory is not {} next || next.Save!=initial.Save)
                return new(count,"未确认放生结果，请刷新背包，勿重复提交。",null);
            var after=mount?next.Mounts:next.Pets;
            expected.Remove(tag);
            if(after==null || after.ComparisonScope!=bag.ComparisonScope || !Unique(after) ||
                after.Used!=expected.Count || after.Rows.Any(r=>expected.GetValueOrDefault(r.ComparisonTag!)!=r))
                return new(count,"其余个体或存档发生变化，已停止，请刷新核对。",null);
            current=next;
            progress(++count);
        }
        return new(count,"名单已处理完毕。",current);
    }
}
