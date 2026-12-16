using System.Text.Json.Serialization;

namespace DreamAssistant.Core;

public sealed record WantedRow(int Id,string Name,string Target,[property:JsonRequired]bool Known,string Status)
{
    public bool Matches(int filter)=>filter switch {
        0=>true,1=>Name=="挑战化蛇",2=>Name=="捉拿大盗",3=>Name is "挑战化蛇" or "捉拿大盗",_=>false
    };
    public bool MatchesSearch(string term,string group)
    {
        if(string.IsNullOrWhiteSpace(term))return true;
        var prize=QuestReward.For(this,group);
        return $"{Id} {Name} {Target} {StateText} {prize?.RewardId} {prize?.Search} {prize?.PlaceSearch}".Contains(term.Trim(),StringComparison.OrdinalIgnoreCase);
    }
    public TaskInstance? SelectedTask(string group)
    {
        if(Status is not ("open" or "accepted" or "ready") || QuestReward.For(this,group)==null)return null;
        return new() {Kind="quest",DefinitionId=group=="normal"?"QUEST-WANTED":"QUEST-SHENYU",Enabled=true,
            Values=new(){["taskId"]=Id},Daily=new(){TaskAction=Status=="ready"?"claim":Status=="open"?"accept":"complete"}};
    }
    public static bool IsSelected(string definition)=>definition is "QUEST-WANTED" or "QUEST-SHENYU";
    public static QuestReward? SelectedReward(string definition,int id)=>definition switch {
        "QUEST-WANTED"=>QuestReward.Wanted(id,"normal"),
        "QUEST-SHENYU"=>QuestReward.Wanted(id,"shenyu"),
        _=>null
    };
    public string StateText=>Status switch { "claimed"=>"已交付","ready"=>"可交付","accepted"=>"已接取",_=>"待接取" };
}
public sealed record WantedGroup(string Group,int Maximum,[property:JsonRequired]int Used,IReadOnlyList<WantedRow> Rows)
{
    [JsonIgnore] public int Remaining=>Math.Max(0,Maximum-Used);
    public bool HasOtherAccepted(WantedRow row)=>Rows.Any(r=>r.Id!=row.Id && r.Status is "accepted" or "ready");
    public TaskInstance? DirectTask(WantedRow row)
    {
        if(Remaining<=0 || !Rows.Contains(row) || row.Status=="open" && HasOtherAccepted(row) ||
            row.SelectedTask(Group) is not {} task)return null;
        task.Daily.TaskAction=row.Status=="ready"?"claim":"complete";
        return task;
    }

    public static bool Valid(IReadOnlyList<WantedGroup> groups)=>
        groups.Count is 1 or 2 && groups.All(g=>g!=null && g.Group is "normal" or "shenyu" &&
            g.Maximum is 5 or 6 && g.Used is >=0 and <=10000 && g.Rows is {Count:<=1000} &&
            g.Rows.All(r=>r!=null && r.Id>0 && !string.IsNullOrWhiteSpace(r.Name) && r.Name.Length<=96 &&
                !r.Name.Any(char.IsControl) && r.Target is {Length:<=512} &&
                r.Status is "claimed" or "ready" or "accepted" or "open") &&
            g.Rows.Select(r=>r.Id).Distinct().Count()==g.Rows.Count) &&
        groups.Count(g=>g.Group=="normal")==1;

    public static List<TaskInstance> Draft(Catalog catalog,bool normal,bool shenyu,int filter)
    {
        if (filter is <0 or >3) throw new ArgumentOutOfRangeException(nameof(filter));
        var tasks=new List<TaskInstance>();
        foreach(var id in new[]{"RCP-017","RCP-018"})
        {
            if (id=="RCP-017" ? !normal : !shenyu) continue;
            var task=catalog.Task(id).Create();
            task.Enabled=true;
            task.Values["target"]=id=="RCP-017" ? filter : 0;
            tasks.Add(task);
        }
        return tasks;
    }
}

public static class PalaceSouls
{
    public const int Map=3006;
    public const string Title="皇宫 #3006 · 守卫太宗";
    public static WantedRow[] Available(WantedGroup group)=>group.Group!="normal" || group.Remaining<=0 ? [] :
        group.Rows.Where(row=>row.Status is "open" or "accepted" &&
            QuestReward.For(row,group.Group)?.DungeonId==Map).ToArray();

    public static RoutinePlan? Plan(WantedGroup group,IReadOnlyList<WantedRow> selected)
    {
        if(!WantedGroup.Valid([group]) || selected.Count==0 || selected.Count>group.Remaining ||
            selected.DistinctBy(r=>r.Id).Count()!=selected.Count)return null;
        var eligible=Available(group);
        if(selected.Any(row=>!eligible.Contains(row)))return null;
        var plan=new RoutinePlan {Name="刷灵魂 · "+Title,Tasks=[]};
        foreach(var row in selected)
        {
            var task=row.SelectedTask(group.Group)!;
            task.Daily!.TaskAction="complete";
            plan.Tasks.Add(task);
        }
        return plan;
    }
}
