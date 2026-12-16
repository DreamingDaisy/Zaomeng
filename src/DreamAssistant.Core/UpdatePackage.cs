using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace DreamAssistant.Core;

public static class UpdatePackage
{
    public const string Folder="造梦行囊_功能补齐开发版/";
    public const string Exe="造梦行囊.exe";
    private static readonly string[] Required=[Exe,"造梦行囊.dll","DreamAssistant.Core.dll","造梦行囊.runtimeconfig.json",
        "造梦行囊.deps.json","backend/runtime/python.exe","backend/official_game_backend.py"];
    private static readonly HashSet<string> Top=new(Required.Concat([
        "DreamAssistant.Core.deps.json","WinRT.Runtime.dll","Microsoft.Windows.SDK.NET.dll",
        "Microsoft.Web.WebView2.Core.dll","Microsoft.Web.WebView2.WinForms.dll","Microsoft.Web.WebView2.Wpf.dll",
        "使用说明.txt","本轮交付与差异.md","update-repository.txt"]));

    private static string Relative(ZipArchiveEntry entry)
    {
        string name=entry.FullName;
        if(!name.StartsWith(Folder,StringComparison.Ordinal) || name.Length>240 ||
            ((entry.ExternalAttributes>>16)&0xf000)==0xa000 || (entry.ExternalAttributes&1024)!=0)
            throw new InvalidDataException("更新包目录或链接不受支持。");
        string rel=name[Folder.Length..];
        var parts=rel.Split('/');
        if(parts.Any(s=>s.Length==0 || s.StartsWith('.') || s.EndsWith('.') || s.Trim()!=s ||
            s.Any(c=>char.IsControl(c) || "\\:*?\"<>|".Contains(c)) ||
            System.Text.RegularExpressions.Regex.IsMatch(s,@"(?i)^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\.|$)")) ||
            !(parts.Length==1?Top.Contains(rel):parts[0] is "backend" or "runtimes" or "ThirdPartyNotices" or "对照表"))
            throw new InvalidDataException("更新包包含非程序文件或不安全的路径。");
        return rel;
    }

    public static List<string> Extract(string archive,string expectedHash,Version expectedVersion,string staging)
    {
        using var file=File.OpenRead(archive);
        if(expectedVersion<=ReleaseUpdate.Current || file.Length>ReleaseUpdate.MaxSize ||
            Convert.ToHexString(SHA256.HashData(file))!=expectedHash)
            throw new InvalidDataException("更新包已变化或版本无效。");
        file.Position=0;
        using var zip=new ZipArchive(file,ZipArchiveMode.Read);
        if(zip.Entries.Count is 0 or >1500)throw new InvalidDataException("更新包文件数量异常。");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach(var entry in zip.Entries)
        {
            if(!names.Add(Relative(entry)) || entry.Length>ReleaseUpdate.MaxSize || (total+=entry.Length)>400L*1024*1024)
                throw new InvalidDataException("更新包有重复文件或解压大小超限。");
        }
        if(!Required.All(names.Contains))throw new InvalidDataException("更新包缺少启动程序或运行库。");
        if(Directory.Exists(staging) || File.Exists(staging))throw new IOException("临时目录已存在。");
        Directory.CreateDirectory(staging);
        var buffer=new byte[65536];
        foreach(var entry in zip.Entries)
        {
            string path=Path.Combine(staging,Relative(entry));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input=entry.Open();
            using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            int n;
            while((n=input.Read(buffer))!=0)
            {
                if(output.Length+n>entry.Length)throw new InvalidDataException("解压大小不符。");
                output.Write(buffer,0,n);
            }
            if(output.Length!=entry.Length)throw new InvalidDataException("解压文件不完整。");
        }
        foreach(var dll in new[]{"造梦行囊.dll","DreamAssistant.Core.dll"})
            if(AssemblyName.GetAssemblyName(Path.Combine(staging,dll)).Version?.ToString(3)!=expectedVersion.ToString())
                throw new InvalidDataException("程序版本与 GitHub 标签不一致。");
        return names.OrderBy(n=>n==Exe?1:0).ToList();
    }

    private static string Destination(string root,string rel)
    {
        string path=root;
        foreach(string part in rel.Split('/'))
        {
            path=Path.Combine(path,part);
            if(new FileInfo(path).LinkTarget!=null || new DirectoryInfo(path).LinkTarget!=null ||
                (File.Exists(path)||Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("程序目录含链接，无法安全更新。");
        }
        return path;
    }

    // Only files from the validated package are touched. Keep backups until restart succeeds.
    public static void ReplaceFiles(string root,string staging,string backup,IReadOnlyList<string> names,Action restart)
    {
        var done=new List<(string Path,string? Original)>();
        try
        {
            foreach(string rel in names)
            {
                string dest=Destination(root,rel);
                if(rel=="update-repository.txt" && File.Exists(dest))continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                string? old=null;
                if(File.Exists(dest))
                {
                    old=Path.Combine(backup,rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                    File.Move(dest,old);
                }
                done.Add((dest,old));
                File.Move(Path.Combine(staging,rel),dest);
            }
            restart();
        }
        catch
        {
            bool recovered=true;
            foreach(var (path,old) in done.AsEnumerable().Reverse())
            {
                try
                {
                    if(old!=null)File.Move(old,path,true);
                    else File.Delete(path);
                }
                catch(IOException){recovered=false;}
                catch(UnauthorizedAccessException){recovered=false;}
            }
            if(!recovered)throw new IOException($"回滚未完成，请保留备份目录 {backup}");
            throw;
        }
    }
}
