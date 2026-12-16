using System.Text;

namespace DreamAssistant.Core;

// All coordinates are fractions of the sampled game area. Text never leaves the current frame.
public readonly record struct CaptureWord(string Text, double X, double Y, double Width, double Height);
public readonly record struct CaptureDistance(double X, double Y)
{
    public static string Normalize(string name) =>
        string.Concat(name.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c)));

    public static bool ValidPlayer(string name)
    {
        var label=Normalize(name);
        return label.Length is >=2 and <=24 && !CaptureSpecies.All.Any(s =>
            label.Contains(s.Name) || !s.Mount && label.Contains(s.YoungName));
    }

    public static List<(string Label,double X,double Y)> Labels(IEnumerable<CaptureWord[]> lines)
    {
        var names=new List<(string Label,double X,double Y)>();
        foreach (var line in lines)
        {
            // OCR may group two distant nameplates onto the same line or split a name into characters.
            int i=0;
            while (i<line.Length)
            {
                var first=line[i++];
                var last=first;
                var label=new StringBuilder(first.Text);
                while (i<line.Length && line[i].X-last.X-last.Width <= Math.Max(last.Width/Math.Max(1,last.Text.Length)*0.85,0.006))
                {
                    last=line[i++];
                    label.Append(last.Text);
                }
                string text=Normalize(label.ToString());
                double x=(first.X+last.X+last.Width)/2, y=first.Y+first.Height/2;
                if (x is >0.01 and <0.99 && y is >0.03 and <0.97) names.Add((text,x,y));
            }
        }
        return names;
    }

    public static CaptureDistance? Locate(IEnumerable<CaptureWord[]> lines, string player,CaptureSpecies species)
    {
        if (!ValidPlayer(player)) return null;
        var names=Labels(lines);
        string self=Normalize(player);
        var players=names.Where(n=>n.Label==self).ToArray();
        var targets=names.Where(n=>n.Label==species.Name || !species.Mount && n.Label==species.YoungName).ToArray();
        if (players.Length!=1 || targets.Length!=1) return null;
        return new(targets[0].X-players[0].X,targets[0].Y-players[0].Y);
    }
}

public enum ApproachAction { Wait, Left, Right, Jump, Lower, Capture, Stop, HopLeft, HopRight, Descend }

public sealed class CaptureApproach
{
    private CaptureDistance? previous;
    private long previousAt,settleUntil;
    private double? lastGap;
    private int stalled;
    private CaptureDistance? anchor, hopFrom;
    private long lastMoveAt;
    public bool Hopped {get;private set;}
    public bool Descended {get;private set;}
    private CaptureDistance? alignmentStart;
    public bool Aligning=>alignmentStart!=null;
    public bool CheckingDescent {get;private set;}
    public bool AwaitingLanding=>hopFrom!=null || CheckingDescent;
    public void Interrupted() { Forget(); anchor=null; }
    public int Jumps { get; private set; }
    public int Steps { get; private set; }
    public void Forget() => previous=null;

    public ApproachAction Decide(CaptureDistance? distance, long now,bool allowJump=false,bool allowHop=false,bool allowDescend=false,bool alignBeforeDrop=false)
    {
        if (now<settleUntil) { Forget(); return ApproachAction.Wait; }
        if (distance is not { } d || !double.IsFinite(d.X) || !double.IsFinite(d.Y) ||
            Math.Abs(d.X)>1 || d.Y>1 || d.Y<(allowJump ? -0.36 : -0.14))
        { Interrupted(); return ApproachAction.Wait; }
        var prior=previous;
        previous=d;
        long elapsed=now-previousAt;
        previousAt=now;
        if (prior is not { } p) return ApproachAction.Wait;
        if (elapsed is <100 or >1200 || Math.Abs(p.X-d.X)>0.04 ||
            Math.Abs(p.Y-d.Y)>0.04 || (p.Y>.14)!=(d.Y>.14) || (p.Y<-.14)!=(d.Y<-.14) || Math.Abs(p.X)<=0.085 != (Math.Abs(d.X)<=0.085))
        { anchor=null; return ApproachAction.Wait; }
        Forget();
        double gap=Math.Abs(d.X);
        if(CheckingDescent)
        {
            CheckingDescent=false;
            if(Math.Abs(d.Y)>.14 || Math.Abs(p.Y)>.14)return ApproachAction.Stop;
        }
        if (hopFrom is {} start)
        {
            hopFrom=null;
            if (gap>.085 && (gap>=Math.Abs(start.X)-.005 || Math.Sign(d.X)!=Math.Sign(start.X)))
                return ApproachAction.Stop;
        }
        if(alignmentStart is {} from)
        {
            // A step can take the player off a ledge. Re-evaluate the level before pressing down.
            if(d.Y<-.14 || (d.Y>.14 && (Math.Abs(from.Y-d.Y)>.06 || Math.Abs(from.Y-p.Y)>.06 ||
                gap>.085 && (Math.Sign(d.X)!=Math.Sign(from.X) || gap>=Math.Abs(from.X)-.005))))
                return ApproachAction.Stop;
            alignmentStart=null;
        }
        if (d.Y>.14)
        {
            anchor=null;
            if(!allowDescend || Descended || Jumps>=3 ||
                d.Y>.36 || p.Y>.36 || d.Y<.17 || p.Y<.17)return ApproachAction.Lower;
            if(gap>.085)
            {
                if(!alignBeforeDrop)return ApproachAction.Lower;
                if(Steps>=12)return ApproachAction.Stop;
                Steps++;
                alignmentStart=d;
                settleUntil=now+450;
                return d.X<0 ? ApproachAction.Left : ApproachAction.Right;
            }
            lastGap=null;stalled=0;
            Descended=CheckingDescent=true;
            Jumps++;settleUntil=now+1200;
            return ApproachAction.Descend;
        }
        if (gap<=0.085)
        {
            anchor=null; lastGap=null; stalled=0;
            if (d.Y<-.14)
            {
                if (Jumps>=3) return ApproachAction.Stop;
                Jumps++;
                settleUntil=now+1200;
                return ApproachAction.Jump;
            }
            return ApproachAction.Capture;
        }
        if (lastGap.HasValue && gap>=lastGap.Value-0.005) stalled++;
        else stalled=0;
        if (Steps>=12) return ApproachAction.Stop;
        bool sameLevel=Math.Abs(p.Y)<=.14 && Math.Abs(d.Y)<=.14;
        if (stalled==0) anchor=sameLevel ? d : null;
        else if (anchor is {} first && (!sameLevel || now-lastMoveAt>2000 ||
            Math.Abs(first.X-d.X)>.015 || Math.Abs(first.X-p.X)>.015 ||
            Math.Abs(first.Y-d.Y)>.03 || Math.Abs(first.Y-p.Y)>.03)) anchor=null;
        lastMoveAt=now;
        if (stalled>=3)
        {
            if (!allowHop || Hopped || anchor==null || Jumps>=3) return ApproachAction.Stop;
            Hopped=true;
            Steps++; Jumps++;
            hopFrom=d;
            lastGap=gap;
            settleUntil=now+1200;
            return d.X<0 ? ApproachAction.HopLeft : ApproachAction.HopRight;
        }
        Steps++;
        settleUntil=now+450;
        lastGap=gap;
        return d.X<0 ? ApproachAction.Left : ApproachAction.Right;
    }
}
