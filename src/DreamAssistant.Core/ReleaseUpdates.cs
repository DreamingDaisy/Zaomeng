using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DreamAssistant.Core;

public sealed record UpdatePreferences(string Repository="",bool Automatic=true)
{
    public static string BuiltIn => Normalize(typeof(UpdatePreferences).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute),false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>()
        .FirstOrDefault(a=>a.Key=="DefaultUpdateSource")?.Value ?? "");
    public static string Normalize(string input)
    {
        string value=input.Trim().TrimEnd('/');
        const string prefix="https://github.com/";
        if(value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))value=value[prefix.Length..];
        if(value.EndsWith(".git",StringComparison.OrdinalIgnoreCase))value=value[..^4];
        if(value.Length==0 && input.Trim().Length==0)return "";
        if(!Regex.IsMatch(value,@"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?/[A-Za-z0-9_.-]{1,100}\z")
            || value.Split('/')[1] is "." or "..")throw new InvalidDataException("请填写 GitHub 用户名/仓库名或对应的 GitHub 仓库网址。");
        return value;
    }

    public static UpdatePreferences Load(string data,string root)
    {
        string path=Path.Combine(data,"updates.json");
        if(File.Exists(path))
        {
            var saved=JsonSerializer.Deserialize<UpdatePreferences>(File.ReadAllText(path));
            if(saved?.Repository==null)throw new InvalidDataException("请重新保存更新来源。");
            return saved with { Repository=saved.Repository=="@default"?BuiltIn:Normalize(saved.Repository) };
        }
        if(BuiltIn!="")return new(BuiltIn);
        string bundled=Path.Combine(root,"update-repository.txt");
        return new(File.Exists(bundled)?Normalize(File.ReadAllText(bundled)):"");
    }

    public void Save(string data)
    {
        Directory.CreateDirectory(data);
        string path=Path.Combine(data,"updates.json");
        var temp=path+"."+Guid.NewGuid().ToString("N");
        File.WriteAllText(temp,JsonSerializer.Serialize(this with {Repository=Repository!="" && Repository==BuiltIn?"@default":Normalize(Repository)}));
        File.Move(temp,path,true);
    }
}

public sealed record ReleaseUpdate(string Repository,Version Version,string Notes,string Sha256,long Size,Uri Asset)
{
    public const string AssetName="Zaomeng-Windows.zip";
    public const long MaxSize=128L*1024*1024;
    public static Version Current
    {
        get
        {
            var version=typeof(ReleaseUpdate).Assembly.GetName().Version!;
            return new(version.Major,version.Minor,version.Build);
        }
    }

    public static ReleaseUpdate? Parse(string repo,Version local,byte[] json)
    {
        using var doc=JsonDocument.Parse(json);
        var root=doc.RootElement;
        if(root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())return null;
        var tag=root.GetProperty("tag_name").GetString()??"";
        if(!Regex.IsMatch(tag,@"\Av?[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") ||
            !Version.TryParse(tag.TrimStart('v'),out var version) || version.ToString()!=tag.TrimStart('v'))
            throw new InvalidDataException("正式版标签应类似 v0.75.1。");
        if(version<=local)return null;
        var items=root.GetProperty("assets").EnumerateArray().Where(a=>a.GetProperty("name").GetString()==AssetName).ToArray();
        if(items.Length!=1)throw new InvalidDataException($"发现 v{version}，尚未发布 {AssetName}。");
        var file=items[0];
        long size=file.GetProperty("size").GetInt64();
        var url=$"https://github.com/{repo}/releases/download/{tag}/{AssetName}";
        string digest=file.TryGetProperty("digest",out var hash)?hash.GetString()??"":"";
        if(file.GetProperty("state").GetString()!="uploaded" || size is <=0 or >MaxSize ||
            !string.Equals(file.GetProperty("browser_download_url").GetString(),url,StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(digest,@"\Asha256:[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("发布包地址、大小或 GitHub SHA-256 摘要无效，未下载。");
        string notes=root.TryGetProperty("body",out var body)?body.GetString()?.Trim()??"":"";
        return new(repo,version,notes.Length>2500?notes[..2500]+"…":notes,digest[7..].ToUpperInvariant(),size,new Uri(url));
    }
}

public sealed class ReleaseClient(HttpClient http)
{
    private async Task<HttpResponseMessage> Fetch(Uri url,bool asset,CancellationToken token)
    {
        for(int n=0;n<4;n++)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            request.Headers.UserAgent.ParseAdd("Zaomeng-Windows/"+ReleaseUpdate.Current);
            if(!asset)request.Headers.Accept.ParseAdd("application/vnd.github+json");
            var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
            if(response.StatusCode==HttpStatusCode.OK)return response;
            using(response)
            {
                if(asset && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
                   response.Headers.Location is {IsAbsoluteUri:true,Scheme:"https",IsDefaultPort:true,UserInfo:""} redirect &&
                   redirect.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com")
                {url=redirect;continue;}
                throw new InvalidDataException(response.StatusCode switch {
                    HttpStatusCode.NotFound=>"找不到公开仓库、正式版或对应的更新包。",
                    HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests=>"GitHub 暂时限制请求，请稍后再试。",
                    _=>$"GitHub 未返回有效内容（HTTP {(int)response.StatusCode}）。"
                });
            }
        }
        throw new InvalidDataException("更新地址重定向次数过多。");
    }

    private static async Task Copy(HttpContent content,Stream dest,long limit,CancellationToken token)
    {
        if(content.Headers.ContentLength>limit)throw new InvalidDataException("更新内容过大。");
        using var input=await content.ReadAsStreamAsync(token);
        var buffer=new byte[65536];
        long count=0;
        int size;
        while((size=await input.ReadAsync(buffer,token))>0)
        {
            if((count+=size)>limit)throw new InvalidDataException("下载大小超出声明值。");
            await dest.WriteAsync(buffer.AsMemory(0,size),token);
        }
    }

    public async Task<ReleaseUpdate?> Check(string repository,CancellationToken token)
    {
        string repo=UpdatePreferences.Normalize(repository);
        if(repo=="")throw new InvalidDataException("请先设置 GitHub 更新仓库。");
        using var reply=await Fetch(new Uri($"https://api.github.com/repos/{repo}/releases/latest"),false,token);
        using var data=new MemoryStream();
        await Copy(reply.Content,data,1024*1024,token);
        return ReleaseUpdate.Parse(repo,ReleaseUpdate.Current,data.ToArray());
    }

    public async Task Download(ReleaseUpdate update,string zip,CancellationToken token)
    {
        using var reply=await Fetch(update.Asset,true,token);
        await using var file=new FileStream(zip,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true);
        await Copy(reply.Content,file,update.Size,token);
        file.Position=0;
        if(file.Length!=update.Size || Convert.ToHexString(await SHA256.HashDataAsync(file,token))!=update.Sha256)
            throw new InvalidDataException("下载内容与 GitHub 的 SHA-256 摘要不符，已停止更新。");
    }
}
