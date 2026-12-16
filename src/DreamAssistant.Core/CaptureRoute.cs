namespace DreamAssistant.Core;

// Samples are taken from an unscaled crop, in BGRA order. Never accept two distinct matches.
public sealed class RouteMark
{
    private readonly int w,h;
    private readonly byte[] crop;
    public int Width=>w;
    public int Height=>h;
    public byte[] CopyPixels()=>(byte[])crop.Clone();
    private readonly (int X,int Y,int B,int G,int R)[] samples;
    public RouteMark(byte[] pixels,int width,int height)
    {
        if (width is <24 or >200 || height is <24 or >200 || pixels.Length!=width*height*4)
            throw new ArgumentException("请选取宽高各 24 至 200 像素的 PNG 局部截图。");
        w=width; h=height; crop=(byte[])pixels.Clone();
        var points=new List<(int X,int Y,int B,int G,int R)>();
        for(int j=1;j<24;j+=2)
        for(int i=1;i<24;i+=2)
        {
            int x=i*w/24,y=j*h/24,k=4*(x+y*w);
            if (pixels[k+3]!=255) throw new ArgumentException("请使用不透明的游戏截图。");
            points.Add((x,y,pixels[k],pixels[k+1],pixels[k+2]));
        }
        double b=points.Average(p=>p.B),g=points.Average(p=>p.G),r=points.Average(p=>p.R);
        var sorted=points.OrderByDescending(p=>Math.Abs(p.B-b)+Math.Abs(p.G-g)+Math.Abs(p.R-r)).ToArray();
        var q=sorted[36];
        if (Math.Abs(q.B-b)+Math.Abs(q.G-g)+Math.Abs(q.R-r)<38)
            throw new ArgumentException("图案过于单一，请包含明显的轮廓和颜色变化。");
        samples=sorted;
    }

    public (double X,double Y)? Find(byte[] pixels,int width,int height,out bool ambiguous)
    {
        ambiguous=false;
        if (width<w || height<h || (long)width*height>5000000 || pixels.Length!=4*width*height) return null;
        int best=int.MaxValue,bx=0,by=0;
        for(int y=0;y<=height-h;y++)
        for(int x=0;x<=width-w;x++)
        {
            int error=0;
            foreach(var p in samples)
            {
                int k=4*(x+p.X+(y+p.Y)*width);
                int e=Math.Abs(p.B-pixels[k])+Math.Abs(p.G-pixels[k+1])+Math.Abs(p.R-pixels[k+2]);
                if (e>110 || (error+=e)>samples.Length*21) { error=int.MaxValue; break; }
            }
            if (error==int.MaxValue) continue;
            if (best!=int.MaxValue && (Math.Abs(x-bx)>w/4 || Math.Abs(y-by)>h/4))
            { ambiguous=true;return null; }
            if (error<best) { best=error; bx=x; by=y; }
        }
        return best==int.MaxValue ? null : ((bx+w*.5)/width,(by+h*.5)/height);
    }
}

public enum RouteTask { Strike=0, Door=1, Ice=2, Waypoint=3, Interior=4 }
public sealed record RouteStep(RouteTask Task,RouteMark Mark,string Label);
public enum RouteMove { Left,Right,Jump,Hit,Enter,HopLeft,HopRight }
public sealed class CaptureRoute
{
    private readonly RouteStep[] steps;
    private readonly bool jump,hop;
    private long landingDeadline;
    private CaptureApproach approach=new();
    private long deadline=-1, next;
    private int hits,confirm;
    private long confirmedAt=-1;
    private bool checkingCreature;
    private readonly CapturePatrol? search;
    private bool entered, lower,inside;
    private readonly string scene;
    private readonly bool breakIce;
    private long seenSceneAt;
    private double? seenPlayer;
    public int Index {get;private set;}
    public bool Finished {get;private set;}
    public string? Failure {get;private set;}
    public string Status => entered && !inside && steps[Index].Task==RouteTask.Door ? $"已按 W，等待确认{scene}或目标坐骑。" :
        landingDeadline!=0 ? "已跳跃，等待重新确认角色与原图样。" :
        lower ? "密道目标在下层，已暂停。请手动下层后重新定位。" : $"密道 {Index+1}/{steps.Length} · {steps[Index].Label} · 已普攻 {hits} 次";
    public CaptureRoute(CaptureSpecies target,IEnumerable<RouteStep> route,bool allowJump,bool patrol=false,bool allowHop=false)
    {
        steps=route.ToArray();
        var afterDoor=steps.SkipWhile(s=>s.Task!=RouteTask.Door).Skip(1).ToArray();
        if (!target.CanFight || steps.Length is <1 or >12 ||
            steps.Count(s=>s.Task==RouteTask.Door)!=1 ||
            steps.TakeWhile(s=>s.Task!=RouteTask.Door).Any(s=>s.Task is not (RouteTask.Strike or RouteTask.Waypoint)) ||
            afterDoor.SkipWhile(s=>s.Task==RouteTask.Interior).Any(s=>s.Task!=RouteTask.Ice) ||
            steps.Count(s=>s.Task==RouteTask.Ice)>(target.Name=="金毛吼" ? 1 : 0))
            throw new ArgumentException("请依次添加路标或前置目标、一个传送门、可选门内路标，最后可加金毛吼冰封图。");
        var door=steps.Single(s=>s.Task==RouteTask.Door).Mark;
        if(afterDoor.Any(s=>s.Mark.Width==door.Width && s.Mark.Height==door.Height &&
            s.Mark.CopyPixels().SequenceEqual(door.CopyPixels())))
            throw new ArgumentException("门内图样不能与进门图相同。");
        scene=target.HiddenScene!;
        breakIce=afterDoor.Any(s=>s.Task==RouteTask.Ice);
        jump=allowJump;hop=allowHop;
        if (patrol) search=new();
    }
    public CaptureFrame Locate(CaptureFrame frame,byte[] pixels,int width,int height,double x,double y)
    {
        if (Finished || Failure!=null || frame.UnsafeScreen || frame.Cue is not (CaptureCue.None or CaptureCue.Encounter)) return frame;
        if(entered && steps[Index].Task==RouteTask.Door)return frame;
        var mark=steps[Index].Mark.Find(pixels,width,height,out bool ambiguous);
        if (ambiguous) return frame with { AmbiguousMark=true };
        if (mark is { } p)
            return frame with { MarkDistance=new(p.X-x,p.Y-y) };
        if (hits>0 && Index+1<steps.Length)
        {
            var candidate=steps[Index+1].Mark.Find(pixels,width,height,out bool multiple);
            return frame with { NextMark=candidate!=null, AmbiguousMark=multiple };
        }
        return frame;
    }

    private bool Confirm(bool creature,long now)
    {
        if (checkingCreature!=creature || now-confirmedAt is <100 or >1200) confirm=0;
        confirmedAt=now; checkingCreature=creature;
        search?.ResetFrames();
        return ++confirm>=2;
    }
    public void Observe(CaptureFrame frame,long now,Func<RouteMove,bool> send)
    {
        if (Finished || Failure!=null) return;
        if (deadline<0) deadline=now+45000;
        if (frame.UnsafeScreen || frame.Cue is CaptureCue.Blocked or CaptureCue.Success or CaptureCue.Miss)
        { Failure="发现菜单或结果提示，已停止密道操作。"; return; }
        if (now>=deadline) { Failure="密道步骤超时，请核对位置、图样和缩放。"; return; }
        if (now<next) return;
        if (frame.AmbiguousMark) { Failure="同屏有多个相似图案，请重新选图。"; return; }
        if(entered && frame.HiddenScene!=null && frame.HiddenScene!=scene)
        { Failure=$"隐藏关与目标不符，预期{scene}，已停止。"; return; }
        if(entered && !inside)
        {
            if(frame.HiddenScene==scene && frame.ClearScene && frame.Cue==CaptureCue.None &&
                frame.PlayerX is double x && x is >=.08 and <=.92)
            {
                if(seenPlayer is {} old && now-seenSceneAt is >=100 and <=1200 && Math.Abs(x-old)<=.035)
                {
                    inside=true;
                    search?.ResetFrames();
                    if(steps[Index].Task==RouteTask.Door){Finished=true;return;}
                }
                seenPlayer=x;seenSceneAt=now;
            }
            else seenPlayer=null;
        }
        if(landingDeadline!=0)
        {
            if(now>=landingDeadline){Failure="跳跃后未重新定位原图样，请手动确认位置。";return;}
            if(frame.PlayerX==null || frame.MarkDistance==null)
            {
                approach.Interrupted();
                search?.ResetFrames();
                confirm=0;
                return;
            }
        }
        bool creature=frame.Cue is CaptureCue.Target or CaptureCue.Encounter;
        if (frame.Cue==CaptureCue.Target || entered && creature && frame.MarkDistance==null &&
            (!breakIce || hits>0))
        {
            approach.Forget();
            if (Confirm(true,now)) Finished=true;
            return;
        }
        if (hits>0 && frame.NextMark && frame.MarkDistance==null && frame.PlayerX!=null && frame.ClearScene)
        {
            approach.Forget();
            if (Confirm(false,now)) Advance(now);
            return;
        }
        confirm=0;
        if (entered && steps[Index].Task==RouteTask.Door) return;
        if (!lower && search!=null && (!entered || inside) && frame.MarkDistance==null && frame.ClearScene)
        {
            approach.Forget();
            var step=search.Decide(frame,now);
            if(step==ApproachAction.Stop){Failure="密道巡查已达 12 步，请手动走近或在前面补充路标。";return;}
            if (step is ApproachAction.Left or ApproachAction.Right)
            {
                if (!send(step==ApproachAction.Left ? RouteMove.Left : RouteMove.Right)) Failure="密道巡查未确认。";
                next=now+500;
            }
            return;
        }
        search?.ResetFrames();
        if (frame.PlayerX==null || !(frame.ClearScene || creature && steps[Index].Task is RouteTask.Ice or RouteTask.Interior))
        { approach.Forget(); return; }
        var action=approach.Decide(frame.MarkDistance,now,jump,hop);
        if (action==ApproachAction.Wait) return;
        landingDeadline=0;
        if (action==ApproachAction.Lower) { lower=true; return; }
        lower=false;
        if (action==ApproachAction.Stop) { Failure="未能靠近密道目标，已停止。"; return; }
        if(action==ApproachAction.Capture && steps[Index].Task is RouteTask.Waypoint or RouteTask.Interior)
        {
            if(steps[Index].Task==RouteTask.Interior)inside=true;
            if(Index+1==steps.Length){Finished=true;return;}
            Advance(now);
            search?.ResetFrames();
            return;
        }
        var move=action switch {
            ApproachAction.Left=>RouteMove.Left, ApproachAction.Right=>RouteMove.Right,
            ApproachAction.Jump=>RouteMove.Jump,
            ApproachAction.HopLeft=>RouteMove.HopLeft,ApproachAction.HopRight=>RouteMove.HopRight,
            ApproachAction.Capture=>steps[Index].Task==RouteTask.Door ? RouteMove.Enter : RouteMove.Hit,
            _=>throw new InvalidOperationException("无法确认密道操作。")
        };
        if (move==RouteMove.Hit && hits>=12) { Failure="该图样已普攻 12 次，未确认变化。"; return; }
        if (!send(move)) { Failure="密道按键未确认，已停止。"; return; }
        if (move is RouteMove.Left or RouteMove.Right) next=now+450;
        if (move is RouteMove.Jump or RouteMove.HopLeft or RouteMove.HopRight)
        {
            next=now+1200;
            landingDeadline=now+5000;
            search?.ResetFrames();
        }
        if (move==RouteMove.Hit) { hits++; next=now+650; }
        if (move==RouteMove.Enter)
        {
            entered=true;deadline=now+45000;search?.ResetFrames();
            if (Index+1<steps.Length) Advance(now);
            next=now+1500;
        }
    }
    private void Advance(long now)
    {
        Index++; lower=false; hits=confirm=0; approach=new(); deadline=now+45000;
    }
}
