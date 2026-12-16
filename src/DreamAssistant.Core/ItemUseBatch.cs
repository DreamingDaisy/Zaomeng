using System.Globalization;

namespace DreamAssistant.Core;

public sealed record ItemUseBatch(GameInventoryReadback Initial,GameInventoryItem Item,int Player,int Count)
{
    public static long Stock(GameInventoryBag bag,uint id)=>bag.Rows.Where(i=>i.ItemId==id).Sum(i=>(long)i.Quantity);
    public static int ParseCount(string text,long available)=>int.TryParse(text.Trim(),NumberStyles.None,
        CultureInfo.InvariantCulture,out int n) && n is >=1 and <=10000 && n<=available?n:0;

    public async Task<string> ExecuteAsync(Func<string,Task<GameInventoryActionResult>> submit,
        Func<bool> stop,Action<int,GameInventoryReadback> observe)
    {
        if(Initial.Items==null || !Initial.Items.Rows.Any(r=>ReferenceEquals(r,Item)) || Player is not (1 or 2) ||
           Count is <1 or >10000 || Stock(Initial.Items,Item.ItemId)<Count)return "道具数量或角色无效，未提交。";
        var keys=new HashSet<Guid>();
        var bag=Initial.Items;
        for(int done=0;done<Count;done++)
        {
            if(stop())return "已停止。";
            var row=done==0?Item:bag.Rows.FirstOrDefault(r=>r.ItemId==Item.ItemId);
            if(row==null || !row.ValidUseRoles("items") || row.PrimaryRole!=Item.PrimaryRole || row.SecondRole!=Item.SecondRole ||
                row.Name!=Item.Name)return "道具或角色信息变化，已停止。";
            string? key=Player==1?row.ActionKey:row.SecondActionKey;
            if(!Guid.TryParseExact(key,"N",out var id) || id==Guid.Empty || !keys.Add(id))return "未取得新操作凭据，已停止。";
            var result=await submit(key!);
            if(result.Status!="completed" || result.Inventory is not {Items:{} next} view || view.Save!=Initial.Save ||
                Stock(next,Item.ItemId)!=Stock(bag,Item.ItemId)-1)
                return result.Status switch {
                    "not-sent" or "stale"=>"本次未提交，请刷新背包。",
                    "rejected"=>"游戏拒绝使用，请刷新背包。",
                    _=>"本次消耗未确认，请刷新核对，勿重复提交。"};
            observe(done+1,view);
            bag=next;
        }
        return "已逐次核对消耗。";
    }

    public static IEnumerable<string> Gains(GameInventoryBag before,GameInventoryBag after)
    {
        var initial=before.Rows.GroupBy(r=>r.ItemId).ToDictionary(g=>g.Key,g=>g.Sum(r=>(long)r.Quantity));
        foreach(var group in after.Rows.GroupBy(r=>r.ItemId))
        {
            long amount=group.Sum(r=>(long)r.Quantity)-initial.GetValueOrDefault(group.Key);
            if(amount>0)yield return $"{group.First().Name} × {amount:N0}";
        }
    }
}
