namespace DreamAssistant.Core;

public sealed record CaptureAttempt(int Number,string Verdict,GameCompanion? Observed,bool Settled)
{
    public string Describe(CaptureSpecies species)
    {
        string result=Settled?(Observed==null?Verdict:"成功 · "+Verdict):Verdict=="等待结果"?"结果未确认":$"待核（{Verdict}）";
        string line=$"第 {Number} 次 · {species.Name} · {result}";
        if(Observed is not {} r)return line;
        static string Value(uint? v)=>v?.ToString()??"—";
        line+=$" · 生命 {Value(r.HealthAptitude)} · 攻击 {Value(r.AttackAptitude)} · 防御 {Value(r.DefenseAptitude)}";
        if(!species.Mount)
            line+=$" · 潜力 {Value(r.Potential)} · 根骨 {Value(r.Bone)} · 灵力 {Value(r.Spirit)} · "+
                (r.IsBaby switch {true=>"宝宝",false=>"普通",_=>"品质待核"});
        return line;
    }

    // The bag may be sorted differently. Match each screen result to one distinct new row.
    public static bool Agrees(IReadOnlyList<CaptureAttempt> attempts,GameCompanionBag? old,GameCompanionBag? current,
        CompanionCaptureSettings rule,bool mount)
    {
        if(old?.ComparisonScope==null || current==null || current.ComparisonScope!=old.ComparisonScope ||
            attempts.Count==0 || attempts.Any(a=>!a.Settled) || CaptureSpecies.Find(rule.Target,mount) is not {} target)
            return false;
        var known=old.Rows.Select(r=>r.ComparisonTag).ToHashSet();
        if(old.Rows.Count!=old.Used || current.Rows.Count!=current.Used || known.Any(string.IsNullOrEmpty) || known.Count!=old.Used || current.Rows.Any(r=>string.IsNullOrEmpty(r.ComparisonTag)) ||
            current.Rows.Select(r=>r.ComparisonTag).Distinct().Count()!=current.Used)return false;
        var added=current.Rows.Where(r=>!known.Contains(r.ComparisonTag)).ToArray();
        var seen=attempts.Where(a=>a.Verdict is not ("失败" or "已放生")).ToArray();
        if(added.Length!=seen.Length || added.Length>256)return false;
        if(added.Length==0)return attempts.Any(a=>a.Verdict=="已放生") && old.Rows.ToHashSet().SetEquals(current.Rows);
        var owner=Enumerable.Repeat(-1,added.Length).ToArray();
        bool Match(int index,bool[] visited)
        {
            var reading=seen[index];
            if(reading.Observed is not {} a || a.SpeciesName!=target.Name)return false;
            for(int i=0;i<added.Length;i++)
            {
                var r=added[i];
                if(visited[i] || (mount?r.SpeciesName!=target.Name:!target.IsYoung(r)) ||
                    reading.Verdict!=(rule.Evaluate(r,mount)??"未达标") ||
                    a.HealthAptitude!=null && a.HealthAptitude!=r.HealthAptitude ||
                    a.AttackAptitude!=null && a.AttackAptitude!=r.AttackAptitude ||
                    a.DefenseAptitude!=null && a.DefenseAptitude!=r.DefenseAptitude ||
                    !mount && (a.IsBaby!=null && a.IsBaby!=r.IsBaby ||
                    a.Potential!=null && a.Potential!=r.Potential || a.Bone!=null && a.Bone!=r.Bone ||
                    a.Spirit!=null && a.Spirit!=r.Spirit))continue;
                visited[i]=true;
                if(owner[i]<0 || Match(owner[i],visited)){owner[i]=index;return true;}
            }
            return false;
        }
        return Enumerable.Range(0,seen.Length).All(i=>Match(i,new bool[added.Length]));
    }
}
