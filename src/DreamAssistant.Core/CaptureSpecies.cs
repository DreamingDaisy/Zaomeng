namespace DreamAssistant.Core;

// Pet.xml devPetId, Dungeon.xml petIds/horseId and Prop.xml descriptions.
public sealed record CaptureSpecies(string Name, string YoungName, uint YoungId, string Area,
    uint ToolId = 0, string Tool = "", bool Mount = false)
{
    public static IReadOnlyList<CaptureSpecies> All { get; } = [
        new("咕咕兔","兔仔",2000300,"广寒宫、玉兔逐月（限时）"),
        new("吱吱鼠","鼠仔",2000100,"神兽森林"),
        new("咚咚猴","猴丸",2000500,"神兽森林"),
        new("咴咴马","炎马",2001800,"神兽森林（限时）"),
        new("瑞雪兽","雪团",2000800,"神兽森林（限时）"),
        new("泡泡鱼","鱼丸",2000900,"神兽森林（限时）"),
        new("寂寞狗","孤犬",2001000,"神兽森林（限时）"),
        new("熊山君","",0,"朱雀街密道",138000001,"蜂王浆",true),
        new("金毛吼","",0,"九龙宝殿密道",138100002,"大骨头",true),
        new("青鬃狮王","",0,"五台山口密道",138200003,"羊腿",true),
        new("小羊驼","",0,"雪地跑酷（限时）",Mount:true),
        new("烈焰羊驼","",0,"雪地跑酷（限时）",138300001,"烈焰羊铃",true)
    ];
    public static CaptureSpecies? Find(string? name, bool mount) => All.SingleOrDefault(c=>c.Mount==mount && c.Name==name);
    public int OriginalMapId=>Name switch {
        "咕咕兔"=>2033, "熊山君"=>1003, "金毛吼"=>1005, "青鬃狮王"=>1010,
        "小羊驼"=>1008, "烈焰羊驼"=>1023, _ when !Mount=>2021,
        _=>throw new InvalidOperationException("未核对该品种的捕捉地点。")
    };
    public string OriginalLocation=>OriginalMapId switch {
        2033=>"广寒宫 #2033 · 20 级",2021=>"神兽森林 #2021 · 25 级",
        1003=>"长安隐藏关 #1003",1005=>"普陀隐藏 #1005",1010=>"五台隐藏 #1010",
        _=>$"雪地跑酷 #{OriginalMapId} · 请核对目标品种"
    };
    public string? HiddenScene=>OriginalMapId switch {
        1003=>"长安隐藏关",1005=>"普陀隐藏",1010=>"五台隐藏",_=>null
    };
    public bool CanFight => Mount && Name is "熊山君" or "金毛吼" or "青鬃狮王";
    public string[] Entrances => Name switch
    {
        "咕咕兔" => ["广寒宫","玉兔逐月"],
        "熊山君" => ["朱雀街"],
        "金毛吼" => ["九龙宝殿"],
        "青鬃狮王" => ["五台山口"],
        "小羊驼" or "烈焰羊驼" => ["雪地跑酷"],
        _ => ["神兽森林"]
    };
    public bool IsYoung(GameCompanion row) => !Mount && (row.SpeciesId == YoungId || row.SpeciesId == YoungId+1)
        && row.SpeciesName == YoungName;
    public int[] Maximum=>CaptureRanges.For(this).ForResult(null).Maximum;
    public bool ExceedsRange(CompanionCaptureSettings rule) =>
        rule.Health > Maximum[0] || rule.Attack > Maximum[1] || rule.Defense > Maximum[2] ||
        !Mount && (rule.Potential > Maximum[3] || rule.Bone > Maximum[4] || rule.Spirit > Maximum[5]);
    public static readonly (uint Id,string Name)[] Gourds = [(156100001,"木灵葫芦"),(156200001,"火灵葫芦"),(156300001,"紫金葫芦")];
}

public sealed record CaptureReport(int Added,int Matches,int Pending,int Removed,string[] Details,
    int Changed,int Ambiguous,string[] ToolChanges,bool HasIdentity)
{
    // Keys are one-based positions in this readback, never persistent entity IDs.
    public IReadOnlyDictionary<int,string> Positions {get;init;}=new Dictionary<int,string>();
    public static IEnumerable<(uint Id,string Name)> Tools(bool mount)=>mount
        ? CaptureSpecies.All.Where(c=>c.Mount && c.ToolId!=0).Select(c=>(c.ToolId,c.Tool)).Distinct()
        : CaptureSpecies.Gourds;

    public static GameInventoryReadback Snapshot(GameInventoryReadback view,bool mount)
    {
        var ids=Tools(mount).Select(t=>t.Id).ToHashSet();
        var rows=view.Items?.Rows.Where(r=>ids.Contains(r.ItemId))
            .Select(r=>new GameInventoryItem(r.ItemId,r.Name,r.Category,r.Quantity,"",null,new Dictionary<string,double>())).ToArray();
        return new(view.Save,view.ObservedAt,rows==null ? null : new(null,rows.Length,rows),null,
            Pets:!mount && view.Pets is {} pets ? pets with {Actions=null} : null,
            Mounts:mount && view.Mounts is {} mounts ? mounts with {Actions=null} : null);
    }

    public static CaptureReport Compare(GameInventoryReadback before, GameInventoryReadback after,
        CompanionCaptureSettings rule, bool mount)
    {
        if (before.Save != after.Save || before.ObservedAt >= after.ObservedAt)
            throw new InvalidDataException("请使用同一存档先后读取的两份背包。");
        var old = mount ? before.Mounts : before.Pets;
        var fresh = mount ? after.Mounts : after.Pets;
        if (old==null || fresh==null || old.Used!=old.Rows.Count || fresh.Used!=fresh.Rows.Count)
            throw new InvalidDataException("背包未完整读取，请刷新。");
        if (old.ComparisonScope!=fresh.ComparisonScope)
            throw new InvalidDataException("存档身份已经变化，请重新记录捕捉前背包。");
        bool identified=old.ComparisonScope!=null;
        if (identified && old.Rows.Concat(fresh.Rows).Any(r=>string.IsNullOrWhiteSpace(r.ComparisonTag)))
            throw new InvalidDataException("缺少个体标识，请重新读取。");
        static GameCompanion Signature(GameCompanion r)=>r with { Name="",Level=null,ComparisonTag=null };
        static string Number(uint? n)=>n?.ToString()??"—";
        string Describe(GameCompanion row)
        {
            string stats=$"生命 {Number(row.HealthAptitude)} · 攻击 {Number(row.AttackAptitude)} · 防御 {Number(row.DefenseAptitude)}";
            if(mount) return stats;
            string grade=row.IsBaby switch {true=>"宝宝",false=>"普通",_=>"品质待核"};
            return $"{grade} · {stats} · 潜力 {Number(row.Potential)} · 根骨 {Number(row.Bone)} · 灵力 {Number(row.Spirit)}";
        }
        int added=0,matches=0,pending=0,removed=0,changed=0,ambiguous=0;
        var entries=new List<string>();
        string Tag(GameCompanion r)=>identified ? r.ComparisonTag! : "";
        var original=old.Rows.ToLookup(Tag);
        var current=fresh.Rows.ToLookup(Tag);
        var slots=fresh.Rows.Select((r,i)=>(Tag:Tag(r),Slot:i+1)).ToLookup(x=>x.Tag,x=>x.Slot);
        var positions=new Dictionary<int,string>();
        foreach(string key in original.Select(g=>g.Key).Union(current.Select(g=>g.Key)))
        {
            var prior=original[key].ToArray();
            var now=current[key].ToArray();
            if (identified && prior.Length==1 && now.Length==1)
            {
                if (Signature(prior[0])!=Signature(now[0]))
                {
                    changed++;
                    int slot=slots[key].Single();
                    positions[slot]="原有变化";
                    entries.Add($"原有个体变化 · 序号 {slot} · {prior[0].SpeciesName} → {now[0].SpeciesName} · {now[0].Name}\n{Describe(now[0])}");
                }
                continue;
            }
            bool duplicate=identified && (prior.Length>1 || now.Length>1);
            if(duplicate)foreach(int slot in slots[key])positions[slot]="重复待核";
            var remaining=prior.GroupBy(Signature).ToDictionary(g=>g.Key,g=>g.Count());
            foreach(var row in now)
            {
                var signature=Signature(row);
                if (remaining.GetValueOrDefault(signature)>0) { remaining[signature]--;continue; }
                added++;
                string? verdict=rule.Evaluate(row,mount);
                if (duplicate) { ambiguous++;verdict="标识重复，待核"; }
                if (verdict=="达标") matches++;
                else if (verdict!=null) pending++;
                string where="";
                if(identified && !duplicate)
                {
                    int slot=slots[key].Single();
                    positions[slot]=verdict=="达标"?"新增达标":verdict!=null?"新增待核":"新增其他";
                    where=$"序号 {slot} · ";
                }
                else if(duplicate)where=$"同组序号 {string.Join("、",slots[key])} · ";
                entries.Add($"新增候选 · {where}{row.SpeciesName} · {(duplicate?"个体未确定":row.Name)} · {verdict??"未达标或非目标"}\n{Describe(row)}");
            }
            removed+=remaining.Values.Sum();
        }
        var changes=new List<string>();
        if (before.Items!=null && after.Items!=null)
        {
            foreach(var tool in Tools(mount))
            {
                long Count(GameInventoryBag bag)=>bag.Rows.Where(r=>r.ItemId==tool.Id).Sum(r=>(long)r.Quantity);
                long first=Count(before.Items),last=Count(after.Items);
                if (first!=last) changes.Add($"{tool.Name}  {first} → {last}（{last-first:+0;-0;0}）");
            }
            if (changes.Count==0) changes.Add("捕捉道具数量未变。");
        }
        else changes.Add("捕捉道具未完整读取，无法核对数量。");
        return new(added,matches,pending,removed,entries.ToArray(),changed,ambiguous,changes.ToArray(),identified){Positions=positions};
    }
}
