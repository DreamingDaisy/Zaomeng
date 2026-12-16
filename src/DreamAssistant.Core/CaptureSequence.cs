namespace DreamAssistant.Core;

// A key press only records an attempt. Only a subsequent bag comparison can show a gain.
public sealed class CaptureSequence
{
    public int Limit { get; }
    public int Sent { get; private set; }
    public bool Active { get; private set; }
    public bool Ended { get; private set; }
    public string Status { get; private set; } = "请切换到游戏，对准目标后按 F8。";
    private readonly bool mount;
    private readonly long interval;
    private long next;
    private nint bound;

    public CaptureSequence(int limit, bool mounts, int seconds)
    {
        if (limit is < 1 or > 100 || seconds is < 2 or > 30) throw new ArgumentOutOfRangeException();
        Limit=limit; mount=mounts; interval=seconds*1000L;
    }

    public static bool IsGame(string title) =>
        (title.StartsWith("造梦西游4", StringComparison.Ordinal) || title.StartsWith("造梦西游四",StringComparison.Ordinal)) &&
        !new[]{"修改","助手","辅助","下载","攻略","一键","教程","视频","论坛","搜索","百度","行囊","外挂","工具"}.Any(title.Contains);

    public void Toggle(nint current, long now)
    {
        if (Ended) return;
        if (Active) { Stop("已手动停止"); return; }
        if (current == 0 || bound != 0 && bound != current)
        { Status="未识别原游戏窗口，没有发送按键。"; return; }
        bound=current; Active=true; next=now+350; Status="已锁定前台游戏，F8 停止。";
    }

    public void Tick(nint current, long now, Func<bool> press)
    {
        if (!Active || Ended) return;
        if (current != bound) { Stop("前台窗口或焦点已改变"); return; }
        if (now < next) return;
        if (!press()) { Stop("按键未确认，已停止"); return; }
        Sent++;
        if (Sent >= Limit) { Stop("已到尝试上限"); return; }
        if (mount) { Active=false; Status="请等下一次捕捉提示出现，再按 F8。"; return; }
        next=now+interval;
        Status="正在尝试，成功后请按 F8 停止。";
    }

    public void Stop(string reason) { Active=false; Ended=true; Status=reason; }
}
