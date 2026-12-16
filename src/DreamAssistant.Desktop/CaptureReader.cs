using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

// The process retains only the classified cue. No OCR text or screenshots are journaled.
internal sealed class CaptureReader
{
    private readonly OcrEngine engine;
    private CaptureReader(OcrEngine engine) => this.engine=engine;
    public static CaptureReader? Create()
    {
        try
        {
            var language=OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(l =>
                l.LanguageTag.StartsWith("zh-Hans",StringComparison.OrdinalIgnoreCase) || l.LanguageTag=="zh-CN");
            return language!=null && OcrEngine.TryCreateFromLanguage(language) is { } e ? new(e) : null;
        }
        catch (Exception ex) when (ex is COMException or PlatformNotSupportedException or TypeLoadException)
        { return null; }
    }

    internal async Task<CaptureFrame> Classify(byte[] bgra,int width,int height,CaptureSpecies target,CompanionCaptureSettings rule,
        bool inspecting=false,string? player=null,string? entry=null,int clientWidth=0,int clientHeight=0,CaptureRoute? route=null,bool autoRelease=false)
    {
        using var data=new DataWriter();
        data.WriteBytes(bgra);
        using var bitmap=SoftwareBitmap.CreateCopyFromBuffer(data.DetachBuffer(),BitmapPixelFormat.Bgra8,
            width,height,BitmapAlphaMode.Ignore);
        var result=await engine.RecognizeAsync(bitmap);
        string text=string.Join("\n",result.Lines.Select(l=>l.Text));
        var layout=CaptureStatLayout.Read(result.Lines.SelectMany(line=>line.Words).Select(word=>{
            var rect=word.BoundingRect;
            return new CaptureWord(word.Text,rect.X,rect.Y,rect.Width,rect.Height);
        }));
        EntryPoint? action=null;
        string normalized=CaptureDistance.Normalize(text);
        string? alternateText=null;
        if(autoRelease)
        {
            var buttons=result.Lines.Where(l=>CaptureDistance.Normalize(l.Text) is "放生" or "放生本次捕获" or "确认" or "确定").ToArray();
            if(!normalized.Contains("放生") && buttons.Length==0 && normalized.Contains("资质") &&
                (normalized.Contains("捕捉成功") || normalized.Contains("抓捕成功") || normalized.Contains("成功捕获")))
            {
                // A thin button border can hide a short caption from OCR. Re-read the same pixels
                // with dark text isolated. Never infer a button from its location alone.
                var contrast=new byte[bgra.Length];
                for(int i=0;i<contrast.Length;i+=4)
                {
                    byte shade=bgra[i]+2*bgra[i+1]+bgra[i+2]<420 ? (byte)0 : (byte)255;
                    contrast[i]=contrast[i+1]=contrast[i+2]=shade;contrast[i+3]=255;
                }
                using var bwData=new DataWriter();
                bwData.WriteBytes(contrast);
                using var bw=SoftwareBitmap.CreateCopyFromBuffer(bwData.DetachBuffer(),BitmapPixelFormat.Bgra8,width,height,BitmapAlphaMode.Ignore);
                var second=await engine.RecognizeAsync(bw);
                alternateText=string.Join("\n",second.Lines.Select(l=>l.Text));
                buttons=second.Lines.Where(l=>CaptureDistance.Normalize(l.Text) is "放生" or "放生本次捕获").ToArray();
                if(buttons.Length==1)text+="\n"+buttons[0].Text;
            }
            if(buttons.Length==1 && buttons[0].Words.Count>0)
            {
                var words=buttons[0].Words.Select(w=>w.BoundingRect).ToArray();
                double left=words.Min(w=>w.Left),right=words.Max(w=>w.Right);
                double top=words.Min(w=>w.Top),bottom=words.Max(w=>w.Bottom);
                if(right-left<width*.25 && bottom-top<height*.12)
                    action=new((left+right)/(2*width),(top+bottom)/(2*height),clientWidth,clientHeight);
            }
        }
        var frame=CaptureFrame.Read(text,target,rule,inspecting,layout,action);
        if(action!=null && alternateText!=null)
        {
            var alternate=CaptureFrame.Read(alternateText,target,rule,inspecting,layout,action);
            if(alternate.Release?.Cue!=frame.Release?.Cue || alternate.Cue!=CaptureCue.Success || alternate.Observed!=frame.Observed ||
                alternate.Assessment!=frame.Assessment)return new(CaptureCue.Blocked);
        }
        bool unsafeScreen=new[]{"购买","支付","确认","确定","取消","金额","充值","商店","商城","登录","密码","聊天","输入框","消耗点券","需要点券","是否消耗","挑战次数不足"}.Any(normalized.Contains);
        if (entry!=null && new[]{"点券","兑换","消耗","付费","元宝","领取","奖励","背包"}.Any(normalized.Contains)) unsafeScreen=true;
        if(frame.Release?.Cue==ReleaseCue.Confirm && !new[]{"购买","支付","金额","充值","商店","商城","登录","密码","聊天","输入框","消耗点券","需要点券","是否消耗","挑战次数不足"}.Any(normalized.Contains))
            unsafeScreen=false;
        if (unsafeScreen) return frame with { UnsafeScreen=true };
        if (player==null && entry==null) return frame;
        var lines=result.Lines.Select(line=>line.Words.Select(word=>
        {
            var box=word.BoundingRect;
            return new CaptureWord(word.Text,box.X/width,box.Y/height,box.Width/width,box.Height/height);
        }).ToArray()).ToArray();
        var names=CaptureDistance.Labels(lines);
        var actor=player==null ? [] : names.Where(n=>n.Label==CaptureDistance.Normalize(player)).ToArray();
        if (route!=null && actor.Length==1 && actor[0].Y is >.12 and <.90)
            frame=route.Locate(frame,bgra,width,height,actor[0].X,actor[0].Y);
        return frame with {
            Distance=player!=null && frame.Cue is (CaptureCue.Target or CaptureCue.Encounter) ? CaptureDistance.Locate(lines,player,target) : null,
            PlayerX=actor.Length==1 && actor[0].Y is >.12 and <.90 ? actor[0].X : null,
            Entry=entry==null ? null : CaptureEntry.Locate(entry,lines,clientWidth,clientHeight)
        };
    }

    public Task<CaptureFrame> Read(nint window,CaptureSpecies target,CompanionCaptureSettings rule,bool inspecting=false,string? player=null,string? entry=null,CaptureRoute? route=null,bool autoRelease=false)
    {
        if (window==0 || !GetClientRect(window,out var rect) || rect.Right<480 || rect.Bottom<320)
            throw new InvalidOperationException("游戏窗口过小。");
        int x=rect.Right/20, y=rect.Bottom/8;
        int width=rect.Right-2*x, height=rect.Bottom-2*y;
        if (route!=null && (width>OcrEngine.MaxImageDimension || height>OcrEngine.MaxImageDimension || (long)width*height>5000000))
            throw new InvalidOperationException("密道识别请缩小游戏窗口。");
        double ratio=route!=null ? 1 : Math.Min(1.5,Math.Min(1600d/width,1000d/height));
        int w=(int)(width*ratio), h=(int)(height*ratio);
        var pixels=new byte[checked(w*h*4)];
        nint source=GetDC(window);
        if (source==0) throw new InvalidOperationException();
        nint dc=0, dib=0, previous=0;
        try
        {
            dc=CreateCompatibleDC(source);
            if (dc==0) throw new InvalidOperationException();
            var header=new BitmapInfo { Size=40, Width=w, Height=-h, Planes=1, Bits=32 };
            dib=CreateDIBSection(source,ref header,0,out var bits,0,0);
            if (dib==0 || bits==0) throw new InvalidOperationException();
            previous=SelectObject(dc,dib);
            if (previous==0 || previous==-1) throw new InvalidOperationException();
            SetStretchBltMode(dc,4);
            if (!StretchBlt(dc,0,0,w,h,source,x,y,width,height,0x00CC0020)) throw new InvalidOperationException();
            GdiFlush();
            Marshal.Copy(bits,pixels,0,pixels.Length);
        }
        finally
        {
            if (previous!=0 && previous!=-1) SelectObject(dc,previous);
            if (dib!=0) DeleteObject(dib);
            if (dc!=0) DeleteDC(dc);
            ReleaseDC(window,source);
        }
        return Classify(pixels,w,h,target,rule,inspecting,player,entry,rect.Right,rect.Bottom,route,autoRelease);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        internal int Size,Width,Height;
        internal ushort Planes,Bits;
        internal int Compression,ImageSize,XResolution,YResolution,Colors,Important;
    }
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd,out Rect rect);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc,ref BitmapInfo header,uint usage,out nint bits,nint section,uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint dc,int mode);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(nint dc,int x,int y,int w,int h,nint source,int sx,int sy,int sw,int sh,uint op);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
}
