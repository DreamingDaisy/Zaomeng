using System.Text.Json;

namespace DreamAssistant.Core;

internal static class LocalGameTables
{
    internal static T Read<T>(string name) where T:class
    {
        using var stream=typeof(LocalGameTables).Assembly.GetManifestResourceStream($"DreamAssistant.Core.Data.{name}.json")
            ?? throw new InvalidDataException("缺少本地配置表。");
        return JsonSerializer.Deserialize<T>(stream)??throw new InvalidDataException("本地配置表为空。");
    }
}

public sealed record QuestPrize(int Id,string Name,int? Count);
public sealed record QuestLocation(int Id,string Name)
{
    public override string ToString()=>$"{Name} #{Id}";
}
public sealed record QuestReward(int RewardId,string Group,int Souls,int Experience,QuestPrize[] Items,string TaskName,int? DungeonId=null,QuestLocation[]? Locations=null)
{
    private static readonly Lazy<Dictionary<int,QuestReward>> catalog=new(()=>
        LocalGameTables.Read<Dictionary<int,QuestReward>>("quest-rewards"));
    private static readonly Lazy<Dictionary<int,QuestReward>> wanted=new(()=>
        LocalGameTables.Read<Dictionary<int,QuestReward>>("wanted-rewards"));
    public static int WantedCount=>wanted.Value.Count;
    public static QuestReward? Wanted(int id,string group)=>wanted.Value.TryGetValue(id,out var match) &&
        match.Group==group?match:null;
    public static QuestReward? For(WantedRow row,string group)=>row.Known &&
        wanted.Value.TryGetValue(row.Id,out var match) && match.Group==group && match.TaskName==row.Name ? match:null;
    public static int Count=>catalog.Value.Count;
    public static QuestReward? For(DailyQuest quest)=>catalog.Value.TryGetValue(quest.Id,out var match) &&
        match.RewardId==quest.RewardId && match.Group==quest.Group ? match:null;
    public string Label=>$"配置奖励  灵魂 {Souls:N0} · 经验 {Experience:N0}"+
        (Items.Length==0?"":" · "+string.Join("、",Items.Select(i=>i.Count is int n?$"{i.Name} × {n:N0}":$"{i.Name}（装备）")));
    public string Place(bool manual=false)
    {
        if(Locations is not {Length:>0} spots || spots[0].Id!=DungeonId)return "任务地点待核";
        if(manual)return $"参考地点  {spots[0]} · 需在游戏内手动完成目标";
        if(spots.Length==1)return $"任务地点  {spots[0]}";
        return $"任务地点  {spots[0]}（执行） · 其他候选  "+string.Join("、",spots.Skip(1));
    }
    public string Search=>string.Join(" ",Items.Select(i=>$"{i.Name} {i.Id}"));
    public string PlaceSearch=>string.Join(" ",(Locations??[]).Select(loc=>loc.ToString()));
}

public sealed record CaptureBounds(int[] Minimum,int[] Maximum)
{
    public string Describe()
    {
        string Span(int n)=>$"{Minimum[n]}–{Maximum[n]}";
        return $"生命 {Span(0)} / 攻击 {Span(1)} / 防御 {Span(2)}"+
            (Maximum.Length==6?$" / 潜力、根骨、灵力 {Span(3)}":"");
    }
    public bool Above(GameCompanion row)=>row.HealthAptitude>Maximum[0] || row.AttackAptitude>Maximum[1] ||
        row.DefenseAptitude>Maximum[2] || Maximum.Length==6 &&
        (row.Potential>Maximum[3] || row.Bone>Maximum[4] || row.Spirit>Maximum[5]);
}
public sealed record CaptureRanges(CaptureBounds Normal,CaptureBounds? Baby)
{
    private static readonly Lazy<Dictionary<string,CaptureRanges>> catalog=new(()=>
        LocalGameTables.Read<Dictionary<string,CaptureRanges>>("capture-ranges"));
    public static CaptureRanges For(CaptureSpecies species)=>catalog.Value[species.Name];
    public string Label=>Baby==null?"初始资质  "+Normal.Describe():
        $"普通  {Normal.Describe()}\n宝宝  {Baby.Describe()}";
    public CaptureBounds ForResult(bool? baby)=>baby==false?Normal:Baby??Normal;
}
