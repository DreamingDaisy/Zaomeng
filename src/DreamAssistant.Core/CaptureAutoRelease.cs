namespace DreamAssistant.Core;

public enum ReleaseCue { None, Offer, Confirm, Complete, Blocked, ReviewOnly }

public sealed record CaptureReleaseScreen(ReleaseCue Cue,EntryPoint? Point=null,string? Name=null)
{
    public static bool Conflict(string all)=>
        new[]{"上次","历史","上回","之前","先前","其他玩家","当前选择","选中的","已断开","断开连接","连接中断","掉线","离线","重连","网络异常","网络错误","连接失败","超时","登录","背包已满","空间不足"}.Any(all.Contains) ||
        System.Text.RegularExpressions.Regex.IsMatch(all,@"(?i)(?:[12]P|P[12]|玩家[一二12]|角色[一二12])");
    // A general inventory list or generic confirmation must never authorize a click.
    public static CaptureReleaseScreen Read(string[] lines,CaptureSpecies target,EntryPoint? point)
    {
        var all=string.Concat(lines);
        if(!all.Contains("放生"))return new(ReleaseCue.None);
        var blocked=new CaptureReleaseScreen(ReleaseCue.Blocked);
        if(Conflict(all) || new[]{"交易","商场","物品栏","更换","选中","领取","付费","金额","需要","元宝","取消放生","背包","出战","锁定","批量","多选","全部","聊天","商店","商城","购买","支付","点券","密码","消耗","进化","失败","未能","不可放生","保护","输入","兑换","登录","充值","出售","道具栏"}.Any(all.Contains) ||
            all.IndexOf("放生",StringComparison.Ordinal)!=all.LastIndexOf("放生",StringComparison.Ordinal))return blocked;
        var messages=lines.Where(l=>l.Length>0).ToArray();
        string kind=target.Mount?"坐骑":"宠物";
        if(messages.Length==1 && (all.TrimEnd('!','。')=="放生成功" || all.TrimEnd('!','。')==kind+"放生成功"))
            return new(ReleaseCue.Complete);
        if(point is not {} p || p.ClientWidth<480 || p.ClientHeight<320 || p.X is not (>.08 and <.92) || p.Y is not (>.25 and <.95))
            return blocked;
        var titles=messages.Where(l=>l.Contains("捕捉成功") || l.Contains("抓捕成功") || l.Contains("成功捕获")).ToArray();
        if(titles.Length==1 && !all.Contains("确认") && !all.Contains("确定") && !all.Contains("取消") &&
            messages.Count(l=>l is "放生" or "放生本次捕获")==1)
        {
            var title=titles[0].TrimEnd('!','。');
            bool current=title.StartsWith("本次",StringComparison.Ordinal);
            if(current)title=title[2..];
            if(title.StartsWith(kind,StringComparison.Ordinal))title=title[kind.Length..];
            if(title is not ("捕捉成功" or "抓捕成功" or "成功捕获"))return blocked;
            // A generic button cannot establish which individual it applies to.
            if(!current && !messages.Contains("放生本次捕获"))return new(ReleaseCue.ReviewOnly);
            return new(ReleaseCue.Offer,p);
        }
        if(messages.Length!=3 || messages.Count(l=>l is "确认" or "确定")!=1 || messages.Count(l=>l=="取消")!=1)return blocked;
        foreach(var name in target.Mount ? new[]{target.Name} : new[]{target.Name,target.YoungName})
        {
            if(messages.Select(l=>l.TrimEnd('?','。')).Any(s=>s==$"确定放生{name}" || s==$"是否放生{name}" ||
                s==$"确定要放生{name}" || s==$"确认放生{name}" || s==$"是否放生刚捕捉的{name}"))
                return new(ReleaseCue.Confirm,p,name);
        }
        return blocked;
    }

    public static bool Eligible(GameCompanion row,CaptureSpecies target,CompanionCaptureSettings rule)
    {
        if(rule.Target!=target.Name || target.ExceedsRange(rule) || row.SpeciesName!=target.Name ||
            (!target.Mount && !row.IsBaby.HasValue) || rule.Evaluate(row,target.Mount)!=null)return false;
        var bounds=CaptureRanges.For(target).ForResult(row.IsBaby);
        uint?[] values=[row.HealthAptitude,row.AttackAptitude,row.DefenseAptitude,row.Potential,row.Bone,row.Spirit];
        return Enumerable.Range(0,bounds.Minimum.Length).All(i=>values[i] is uint v && v>=bounds.Minimum[i] && v<=bounds.Maximum[i]);
    }

    public static bool Stable(EntryPoint? previous,EntryPoint? current)=>previous is {} a && current is {} b &&
        a.ClientWidth==b.ClientWidth && a.ClientHeight==b.ClientHeight &&
        Math.Abs(a.X-b.X)*a.ClientWidth<5 && Math.Abs(a.Y-b.Y)*a.ClientHeight<5;
}
