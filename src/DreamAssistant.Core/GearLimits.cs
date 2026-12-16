namespace DreamAssistant.Core;

public sealed record GearStatLimit(decimal Min,decimal Max,bool Random)
{
    public string Range=>$"{Min:0.########}–{Max:0.########}";
}

public sealed record GearLimits(Dictionary<string,GearStatLimit> Stats,int Rolls)
{
    private static readonly Lazy<Dictionary<uint,GearLimits>> catalog=new(()=>
        LocalGameTables.Read<Dictionary<uint,GearLimits>>("gear-limits"));
    public static GearLimits? For(uint? id)=>id.HasValue?catalog.Value.GetValueOrDefault(id.Value):null;
    public static string Label(string key)=>GameInventoryItem.AttributeNames[key];

    public const decimal Ignore=999999m;
    public string? Check(IReadOnlyDictionary<string,decimal> goals,bool requireAll=false)
    {
        int random=0;
        foreach(var (key,floor) in goals)
        {
            if(!Stats.TryGetValue(key,out var info))return "此装备没有所选打造属性，请核对目标。";
            if(floor<0 || floor>info.Max)return $"{Label(key)}目标超出范围，配置上限 {info.Max:0.########}。";
            if(info.Random)random++;
        }
        return requireAll && random>Rolls?$"此装备最多出现 {Rolls} 项随机属性，当前选择了 {random} 项。请减少随机目标。":null;
    }
}
