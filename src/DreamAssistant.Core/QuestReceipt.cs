using System.Security.Cryptography;
using System.Text.Json;

namespace DreamAssistant.Core;

public sealed record QuestReceipt(int TaskId,int RewardId,IReadOnlyList<MaterialDrop>? Items)
{
    public static string Scope(GameSaveKey save)=>Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new[]{save.ProviderId,save.AccountId,save.ServerId,save.SaveId})));

    public static bool Valid(QuestReceipt? receipt,string status,IReadOnlyList<MaterialDrop>? total)=>
        receipt==null || status=="confirmed" && receipt.TaskId>0 && receipt.RewardId>0 &&
        total!=null && MaterialDropDetails.Valid(receipt.Items) &&
        (receipt.Items==null || receipt.Items.All(i=>total.Any(t=>t!=null && t.ItemId==i.ItemId &&
            t.Name==i.Name && t.Quantity>=i.Quantity)));

    public static Dictionary<int,QuestSample> Latest(QuestOverview board,GameSaveKey save,IEnumerable<DungeonExecutionRecord> runs)
    {
        var scope=Scope(save);
        var samples=new Dictionary<int,QuestSample>();
        var seen=new HashSet<int>();
        var expected=board.Rows.ToDictionary(q=>q.Id,q=>q.RewardId);
        foreach(var run in runs.Where(r=>r.QuestScope==scope).OrderByDescending(r=>r.StartedAt))
        foreach(var step in run.Tasks.SelectMany(t=>t.DailySteps??[]).Reverse())
        {
            if(step.QuestReceipt is not {} receipt || !Valid(receipt,step.Status,step.Rewards) ||
                !seen.Add(receipt.TaskId) || expected.GetValueOrDefault(receipt.TaskId)!=receipt.RewardId ||
                receipt.Items is not {Count:>0} items) continue;
            samples.Add(receipt.TaskId,new(run.StartedAt,items));
        }
        return samples;
    }
}

public sealed record QuestSample(DateTimeOffset Started,IReadOnlyList<MaterialDrop> Items)
{
    public string Search=>string.Join(" ",Items.Select(i=>$"{i.ItemId} {i.DisplayName}"));
    public string Label=>$"上次交付物品（{Started.ToLocalTime():yyyy-MM-dd} 批次）  "+
        string.Join("、",Items.Select(i=>$"{i.DisplayName} × {i.Quantity}"));
}
