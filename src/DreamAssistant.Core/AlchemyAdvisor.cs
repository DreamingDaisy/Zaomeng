namespace DreamAssistant.Core;

public enum MergeAnchor { Placed,Top,Left }
public sealed record AlchemyRule(bool Straight,MergeAnchor Anchor)
{
    public static readonly AlchemyRule Default=new(false,MergeAnchor.Placed);
    public string Pattern=>Straight?"横竖直线":"相邻连通";
    public string Location=>Anchor switch {MergeAnchor.Top=>"最上格",MergeAnchor.Left=>"最左格",_=>"落子格"};
}

public sealed class AlchemyAdvisor
{
    public const int MaxAutoSteps=600;
    private static readonly AlchemyRule[] All=(from straight in new[]{false,true}
        from anchor in Enum.GetValues<MergeAnchor>() select new AlchemyRule(straight,anchor)).ToArray();
    private AlchemyRule[] possible=All;
    public AlchemyRule? Detected=>possible.Length==1?possible[0]:null;
    public string Description
    {
        get
        {
            var first=possible[0];
            string pattern=possible.All(r=>r.Straight==first.Straight)?first.Pattern:"形状待核";
            string anchor=possible.All(r=>r.Anchor==first.Anchor)?first.Location:"合成位置待核";
            return $"{pattern} · {anchor}";
        }
    }
    public static bool Fast(int remainingMs)=>remainingMs<=60000;

    // Only changed boards after an acknowledged placement provide evidence.
    // An otherwise empty cell can receive a new residue during the same turn.
    public bool Observe(AlchemyTurn before,int pos,AlchemyTurn after)
    {
        if(after.Status!="playing" || !before.CanPlay(pos) || before.Cells[pos]!=0 ||
            after.Cells.Length!=42 || before.Cells.SequenceEqual(after.Cells))return true;
        bool Fits(AlchemyRule rule)
        {
            var cells=before.Preview(pos,rule).Board;
            int residue=0;
            for(int i=0;i<42;i++)
            {
                if(cells[i]==after.Cells[i])continue;
                if(cells[i]!=0 || after.Cells[i]!=-1 || ++residue>1)return false;
            }
            return true;
        }
        var matches=possible.Where(Fits).ToArray();
        if(matches.Length==0){possible=All;return false;}
        possible=matches;
        return true;
    }

    public int Recommend(AlchemyTurn turn,int remainingMs)=>Choose(turn,possible[0],Fast(remainingMs));

    internal static int Choose(AlchemyTurn turn,AlchemyRule rule,bool fast)
    {
        int empty=turn.Empty;
        var moves=new List<(int Pos,int Value,int[] Board)>();
        for(int i=0;i<42;i++)
        {
            if(!turn.CanPlay(i))continue;
            var (board,chains,anchor)=turn.Simulate(i,rule);
            int merit=turn.Cells[i]<0?(empty<=3?80:-200):chains*1000;
            foreach(int n in AlchemyTurn.Neighbors(anchor))
            {
                if(board[n]==0)merit+=2;
                else if(board[n]==board[anchor])merit+=30;
                else if(board[n]==board[anchor]+1)merit+=12;
            }
            moves.Add((i,merit,board));
        }
        if(moves.Count==0)return -1;
        var ranked=moves.OrderByDescending(m=>m.Value);
        if(fast)return ranked.First().Pos;
        int best=-1;
        double bestValue=double.NegativeInfinity;
        foreach(var move in ranked.Take(8))
        {
            double bonus=0;
            if(turn.Cells[move.Pos]==0)
            {
                int weight=0;
                foreach(var draw in AlchemyPractice.Draws(move.Board.Max()))
                {
                    var next=turn with {Cells=move.Board,Next=draw.Tier};
                    int strongest=0;
                    for(int j=0;j<42;j++)
                        if(AlchemyTurn.Playable(j) && next.Cells[j]==0)
                            strongest=Math.Max(strongest,next.Simulate(j,rule).Chains);
                    weight+=draw.Weight;
                    bonus+=draw.Weight*strongest*150;
                }
                bonus/=weight;
            }
            double value=move.Value+bonus;
            if(value>bestValue){bestValue=value;best=move.Pos;}
        }
        return best;
    }
}
