using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

internal static class UpdateInstaller
{
    private sealed record Request(int Parent,string Version,string Digest,string Data,string Notes);
    public static void Launch(string zip,ReleaseUpdate update,string data)
    {
        var root=AppContext.BaseDirectory;
        if(!string.Equals(Environment.ProcessPath,Path.Combine(root,UpdatePackage.Exe),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请从正式使用包启动更新。");
        string job=Guid.NewGuid().ToString("N");
        using var handoff=new EventWaitHandle(false,EventResetMode.ManualReset,"Local\\ZaomengHandoff"+job);
        string temp=Path.Combine(root,".zaomeng-update-"+job);
        Directory.CreateDirectory(temp);
        foreach(string name in new[]{UpdatePackage.Exe,"造梦行囊.dll","造梦行囊.deps.json","造梦行囊.runtimeconfig.json","DreamAssistant.Core.dll"})
            File.Copy(Path.Combine(root,name),Path.Combine(temp,name));
        File.Copy(zip,Path.Combine(temp,"package.zip"));
        var start=new ProcessStartInfo(Path.Combine(temp,UpdatePackage.Exe)){
            WorkingDirectory=temp,UseShellExecute=false,RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false)
        };
        start.ArgumentList.Add("--apply-update");
        using var helper=Process.Start(start)??throw new IOException("更新程序未能启动。");
        helper.StandardInput.WriteLine(JsonSerializer.Serialize(new Request(Environment.ProcessId,update.Version.ToString(),
            update.Sha256,data,update.Notes)));
        helper.StandardInput.Close();
        for(int i=0;i<200;i++)
        {
            if(handoff.WaitOne(100))return;
            if(helper.HasExited)break;
        }
        throw new IOException("更新进程未确认，程序保持打开。");
    }

    public static int Install()
    {
        var temp=new DirectoryInfo(AppContext.BaseDirectory);
        if(!temp.Name.StartsWith(".zaomeng-update-",StringComparison.Ordinal) ||
           !Guid.TryParseExact(temp.Name[".zaomeng-update-".Length..],"N",out var id) ||
           temp.Parent==null || !Console.IsInputRedirected)return 2;
        string root=temp.Parent.FullName;
        string exe=Path.Combine(root,UpdatePackage.Exe);
        string staging=Path.Combine(temp.FullName,"new");
        string backup=Path.Combine(temp.FullName,"backup");
        try
        {
            using var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8);
            var request=JsonSerializer.Deserialize<Request>(input.ReadLine()??"")??throw new InvalidDataException();
            using var parent=Process.GetProcessById(request.Parent);
            if(!string.Equals(parent.MainModule?.FileName,exe,StringComparison.OrdinalIgnoreCase))return 2;
            var version=Version.Parse(request.Version);
            var names=UpdatePackage.Extract(Path.Combine(temp.FullName,"package.zip"),request.Digest,version,staging);
            using(var handoff=EventWaitHandle.OpenExisting("Local\\ZaomengHandoff"+id.ToString("N")))handoff.Set();
            if(!parent.WaitForExit(60000))throw new IOException("原程序仍在运行，已取消安装。");
            bool started=false;
            UpdatePackage.ReplaceFiles(root,staging,backup,names,()=>{
                var start=new ProcessStartInfo(exe){WorkingDirectory=root,UseShellExecute=false};
                start.ArgumentList.Add("--data-dir");
                start.ArgumentList.Add(request.Data);
                var signal="Local\\ZaomengReady"+id.ToString("N");
                using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,signal);
                start.ArgumentList.Add("--update-ready");
                start.ArgumentList.Add(id.ToString("N"));
                if(!string.IsNullOrWhiteSpace(request.Notes))
                    File.WriteAllText(Path.Combine(request.Data,$"notice-{version}.txt"),request.Notes);
                using var child=Process.Start(start)??throw new IOException("无法启动新版。");
                for(int i=0;i<300;i++)
                {
                    if(ready.WaitOne(100)){started=true;return;}
                    if(child.HasExited)throw new IOException("新版未能正常启动。");
                }
                // Never replace the files of a child that may still be starting.
                MessageBox.Show("新版启动尚未确认，已保留原文件备份。\n"+backup,"造梦行囊");
            });
            if(started)
            {
                try
                {
                    File.Delete(Path.Combine(temp.FullName,"package.zip"));
                    if(Directory.Exists(backup))Directory.Delete(backup,true);
                    Directory.Delete(staging,true);
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
            }
            return 0;
        }
        catch(Exception e)
        {
            MessageBox.Show($"更新未完成。请检查原目录后重新启动。\n{e.Message}\n更新目录  {temp.FullName}","造梦行囊");
            return 1;
        }
    }

    public static void Signal(string[] args)
    {
        int pos=Array.IndexOf(args,"--update-ready");
        if(pos<0 || pos+1>=args.Length || !Guid.TryParseExact(args[pos+1],"N",out var id))return;
        if(EventWaitHandle.TryOpenExisting("Local\\ZaomengReady"+id.ToString("N"),out var signal))
        {
            using(signal)signal.Set();
            var dir=Path.Combine(AppContext.BaseDirectory,".zaomeng-update-"+id.ToString("N"));
            _=Task.Run(async ()=>{
                for(int i=0;i<10;i++)
                {
                    await Task.Delay(1000);
                    try
                    {
                        if(!Directory.Exists(dir) || File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))return;
                        foreach(string name in new[]{UpdatePackage.Exe,"造梦行囊.dll","造梦行囊.deps.json","造梦行囊.runtimeconfig.json","DreamAssistant.Core.dll"})
                            File.Delete(Path.Combine(dir,name));
                        Directory.Delete(dir);
                        return;
                    }
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
                }
            });
        }
    }
}
