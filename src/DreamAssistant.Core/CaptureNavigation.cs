namespace DreamAssistant.Core;

public readonly record struct EntryPoint(double X,double Y,int ClientWidth,int ClientHeight);

// Entry only accepts one exact location label. No purchases or secondary confirmation clicks.
public sealed class CaptureEntry
{
    private EntryPoint? last, moved;
    private bool playerWasVisible;
    private long started = -1, previous, clicked = -1;
    public bool Finished { get; private set; }
    public string? Failure { get; private set; }
    public bool Clicked => clicked>=0;
    public string Status => Clicked ? "已点击入口，正在等待场景切换。" : "正在核对地图入口。";

    public static EntryPoint? Locate(string entry,IEnumerable<CaptureWord[]> lines,int width,int height)
    {
        if (width<480 || height<320 || !CaptureSpecies.All.Any(s=>s.Entrances.Contains(entry))) return null;
        var matches=CaptureDistance.Labels(lines).Where(x=>x.Label==entry).ToArray();
        if (matches.Length!=1) return null;
        var m=matches[0];
        if (m.X is <=0.03 or >=0.97 || m.Y is <=0.04 or >=0.94) return null;
        return new(m.X,m.Y,width,height);
    }

    public void Observe(CaptureFrame frame, long now, Func<EntryPoint,bool> click)
    {
        if (Failure!=null || Finished) return;
        if (started<0) started=now;
        if (frame.Cue==CaptureCue.Blocked || frame.UnsafeScreen)
        { Failure="检测到购买、菜单或确认提示，已停止进场。"; return; }
        if (now-started>30000) { Failure="未确认进场，已停止。请手动进入目标场景。"; return; }
        if (Clicked)
        {
            if (now-clicked<1500) return;
            bool target=frame.Cue is CaptureCue.Target or CaptureCue.Encounter;
            if (frame.Entry==null)
            {
                moved=null;
                Finished=target || !playerWasVisible && frame.PlayerX!=null && frame.ClearScene;
                return;
            }
            var label=frame.Entry.Value;
            if (!target || last is not { } origin || label.ClientWidth!=origin.ClientWidth ||
                label.ClientHeight!=origin.ClientHeight ||
                Math.Max(Math.Abs(label.X-origin.X),Math.Abs(label.Y-origin.Y))<.12)
            { moved=null; return; }
            Finished=moved is { } prior && now-previous is >=150 and <=1000 &&
                Math.Abs(label.X-prior.X)<.01 && Math.Abs(label.Y-prior.Y)<.01;
            moved=label; previous=now;
            return;
        }
        if (frame.Entry is not { } point || frame.Cue!=CaptureCue.None)
        { last=null; return; }
        if (last is { } old && old.ClientWidth==point.ClientWidth && old.ClientHeight==point.ClientHeight &&
            now-previous is >=150 and <=1000 && Math.Abs(point.X-old.X)*point.ClientWidth<6 &&
            Math.Abs(point.Y-old.Y)*point.ClientHeight<6)
        {
            if (!click(point)) Failure="入口位置或焦点发生变化，已停止。";
            else { clicked=now; playerWasVisible=frame.PlayerX!=null; }
        }
        previous=now; last=point;
    }
}

public sealed class CapturePatrol
{
    private long next;
    private double? previous;
    private long previousAt;
    private int direction=1;
    public int Steps { get; private set; }
    public void ResetFrames() => previous=null;
    public ApproachAction Decide(CaptureFrame frame,long now)
    {
        if (frame.UnsafeScreen || frame.Cue!=CaptureCue.None || !frame.ClearScene ||
            frame.PlayerX is not double x || !double.IsFinite(x) || x is <0.08 or >0.92 || now<next)
        { ResetFrames(); return ApproachAction.Wait; }
        var prior=previous;
        previous=x;
        long elapsed=now-previousAt;
        previousAt=now;
        if (prior==null || elapsed is <100 or >1200 || Math.Abs(prior.Value-x)>0.035) return ApproachAction.Wait;
        ResetFrames();
        if (Steps>=12) return ApproachAction.Stop;
        if (Steps==6) direction=-direction;
        if (x>=.78) direction=-1;
        if (x<=.22) direction=1;
        Steps++; next=now+500;
        return direction<0 ? ApproachAction.Left : ApproachAction.Right;
    }
}
