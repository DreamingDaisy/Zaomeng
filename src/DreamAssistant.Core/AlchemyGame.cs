namespace DreamAssistant.Core;

// Rows are indexed by the game's y (left to right); x increases from bottom to top.
public sealed record AlchemyTurn(int[] Cells, int Next, int Water, int Score, int RemainingMs,
    string Status = "playing", int? Reward = null,bool ScoreKnown=true,long? RewardBefore=null)
{
    public static readonly int[] Scores = [0,1,3,9,27,81,243,729,2187,6561];
    public static bool Playable(int i) => i is >= 0 and < 42 and not (0 or 1 or 4 or 5 or 6 or 11 or 30 or 35 or 36 or 37 or 40 or 41);
    public static int DisplayIndex(int row, int column) => column * 6 + 5 - row;
    public static int Total(int[] board) => board.Select((v,i) => Playable(i) && v > 0 ? Scores[v] : 0).Sum();
    public bool CanPlay(int i) => Status == "playing" && Playable(i) && (Cells[i] == 0 || Cells[i] == -1 && Water > 0);
    public int Empty => Enumerable.Range(0,42).Count(i => Playable(i) && Cells[i] == 0);

    public bool HasMove=>Status=="playing" && Cells.Length==42 && Enumerable.Range(0,42).Any(CanPlay);
    public bool ShouldFinish(int remaining,int target)=>Status=="playing" &&
        (remaining<=0 || !HasMove || ScoreKnown && target>0 && Score>=target);
    public string ScoreText=>ScoreKnown ? Score.ToString("N0") : "未确认";
    public static string EntryHint(string? state)=>state switch {
        "resume"=>"有未结束的正式局，请选择继续正式局。",
        "free"=>"存档显示免费次数未使用，开局时将再次核对。",
        "used"=>"存档显示免费机会已使用，不会购买额外次数。",
        _=>"未读取到有效的活动次数，无法确认是否开放。"
    };
    public static string RewardCheck(long? before,GameInventoryBag? items,int? receipt)
    {
        if (before==null || items==null) return "未读全两次道具背包，无法核对老君简令净变化。";
        long after=items.Rows.Where(r=>r.ItemId==105200006).Sum(r=>(long)r.Quantity);
        long delta=after-before.Value;
        string verdict=receipt==null ? "未收到明确数量" : receipt.Value==delta ? "与回执相符" : "与回执不符，请核对其他增减";
        return $"老君简令 {before:N0} → {after:N0}（{delta:+#,0;-#,0;0}） · {verdict}";
    }

    public static AlchemyTurn NewPractice() => new(new int[42],1,3,0,300000);

    internal static IEnumerable<int> Neighbors(int i)
    {
        if (i % 6 > 0 && Playable(i-1)) yield return i-1;
        if (i % 6 < 5 && Playable(i+1)) yield return i+1;
        if (Playable(i-6)) yield return i-6;
        if (Playable(i+6)) yield return i+6;
    }

    public (int[] Board,int Chains) Preview(int index)=>Preview(index,AlchemyRule.Default);
    public (int[] Board,int Chains) Preview(int index,AlchemyRule rule)
    {
        var move=Simulate(index,rule);
        return (move.Board,move.Chains);
    }

    internal (int[] Board,int Chains,int Anchor) Simulate(int index,AlchemyRule rule)
    {
        if (!CanPlay(index))throw new ArgumentOutOfRangeException(nameof(index));
        var board=(int[])Cells.Clone();
        if(board[index]==-1){board[index]=0;return (board,0,index);}
        board[index]=Next;
        int chains=0;
        while(board[index]<9)
        {
            int tier=board[index];
            var group=new List<int>(3){index};
            if(rule.Straight)
            {
                foreach(int stride in new[]{1,6})
                {
                    for(int offset=-2;offset<=0;offset++)
                    {
                        int first=index+stride*offset,last=first+2*stride;
                        if(!Playable(first)||!Playable(first+stride)||!Playable(last)||
                            stride==1 && first/6!=last/6 ||
                            board[first]!=tier || board[first+stride]!=tier || board[last]!=tier)continue;
                        group[0]=first;group.Add(first+stride);group.Add(last);
                        break;
                    }
                    if(group.Count==3)break;
                }
            }
            else
            {
                for(int i=0;i<group.Count && group.Count<3;i++)
                    foreach(int n in Neighbors(group[i]))
                        if(board[n]==tier && !group.Contains(n) && group.Count<3)group.Add(n);
            }
            if(group.Count!=3)break;
            index=rule.Anchor switch {
                MergeAnchor.Top=>group.MinBy(i=>(5-i%6)*7+i/6),
                MergeAnchor.Left=>group.Min(),
                _=>index
            };
            foreach(int cell in group)board[cell]=0;
            board[index]=tier+1;
            chains++;
        }
        return (board,chains,index);
    }

    public int Recommend()=>AlchemyAdvisor.Choose(this,AlchemyRule.Default,true);

}

public sealed class AlchemyPractice(Random random)
{
    // JiuZhuan.xml: possible next tiers and relative weights by highest tier.
    private static readonly int[][] Weights = [[1],[1,1],[1,3,2],[1,3,2],[1,3,2],[1,3,3,2],[1,3,3,2],[1,3,3,2],[1,1,3,3]];
    private static readonly int[] First = [1,1,1,2,2,3,4,5,5];
    internal static IEnumerable<(int Tier,int Weight)> Draws(int highest)
    {
        for(int i=0;i<Weights[highest-1].Length;i++)
            yield return (First[highest-1]+i,Weights[highest-1][i]);
    }
    private static readonly int[] WaterPercent = [0,0,0,5,5,10,15,15,20];
    public int Steps { get; private set; }
    public int LastChains { get; private set; }
    public AlchemyTurn Current { get; private set; } = AlchemyTurn.NewPractice();
    public AlchemyTurn Play(int position, int remainingMs)
    {
        if (remainingMs <= 0) return Current = Current with { RemainingMs=0,Status="ended" };
        var (board,chains) = Current.Preview(position);
        LastChains = chains;
        int water = Current.Water, next = Current.Next;
        if (Current.Cells[position] < 0) water--;
        else
        {
            Steps++;
            int highest = board.Max() - 1;
            var weights = Weights[highest];
            int roll = random.Next(weights.Sum());
            next = First[highest];
            foreach (var w in weights) { if (roll < w) break; roll -= w; next++; }
            if (random.Next(100) < WaterPercent[highest]) water++;
            int residue = Steps switch { < 30 => 0, < 50 => 3, < 80 => 6, _ => 12 };
            var open = Enumerable.Range(0,42).Where(i => AlchemyTurn.Playable(i) && board[i] == 0).ToArray();
            if (open.Length > 0 && random.Next(100) < residue) board[open[random.Next(open.Length)]] = -1;
        }
        Current = new(board,next,water,AlchemyTurn.Total(board),remainingMs);
        return Current = !Current.HasMove ? Current with { Status="ended" } : Current;
    }
}
