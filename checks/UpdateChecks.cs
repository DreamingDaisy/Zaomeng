using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DreamAssistant.Core;

internal static class UpdateChecks
{
    private sealed class Fake(Func<Uri,HttpResponseMessage> reply):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            =>Task.FromResult(reply(request.RequestUri!));
    }
    public static void Run(string root,Action<string,Action> check,Action<bool,string> assert,Action<Action> reject)
    {
        var folder=Path.Combine(root,"updater-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        const string repo="demo/test";
        var payload="offline"u8.ToArray();
        string hash=Convert.ToHexString(SHA256.HashData(payload));
        string tag=$"v{ReleaseUpdate.Current.Major+1}.2.10";
        byte[] Release(string? value=null,bool preview=false,string? digest=null,string host="github.com",string asset=ReleaseUpdate.AssetName)
            =>JsonSerializer.SerializeToUtf8Bytes(new{tag_name=value??tag,draft=false,prerelease=preview,body="新版本",assets=new[]{
                new{name=asset,state="uploaded",size=payload.Length,digest="sha256:"+(digest??hash),
                browser_download_url=$"https://{host}/{repo}/releases/download/{value??tag}/{asset}"}}});
        check("update_source_validation_override_and_disable",()=>{
            assert(UpdatePreferences.Normalize(" https://github.com/demo/test.git ")==repo,"repo");
            foreach(string invalid in new[]{"..","owner/..","https://other.example/demo/test","demo/test?key=1","demo/test/extra","demo/a\\b"})
                reject(()=>UpdatePreferences.Normalize(invalid));
            File.WriteAllText(Path.Combine(folder,"update-repository.txt"),repo);
            assert(UpdatePreferences.Load(folder,folder)==new UpdatePreferences(UpdatePreferences.BuiltIn==""?repo:UpdatePreferences.BuiltIn),"bundled");
            new UpdatePreferences("",false).Save(folder);
            assert(UpdatePreferences.Load(folder,folder)==new UpdatePreferences("",false),"override");
        });
        check("release_tags_numeric_and_stable",()=>{
            var local=new Version(0,75,9);
            assert(ReleaseUpdate.Parse(repo,local,Release("v0.75.10"))?.Version==new Version(0,75,10),"numeric");
            foreach(var input in new[]{Release("v0.75.9"),Release("0.74.100"),Release(preview:true)})
                assert(ReleaseUpdate.Parse(repo,local,input)==null,"ignore");
            foreach(var input in new[]{Release("v0.77.1-rc"),Release(digest:""),Release(host:"other.example"),Release(asset:"source.zip")})
                reject(()=>ReleaseUpdate.Parse(repo,local,input));
        });
        check("release_mock_github_download_hash_redirect_and_truncation",()=>{
            foreach(var mode in new[]{"ok","size","hash","redirect"})
            {
                using var http=new HttpClient(new Fake(url=>{
                    if(url.Host=="api.github.com")
                    {
                        assert(url.AbsolutePath=="/repos/demo/test/releases/latest","latest");
                        return new(HttpStatusCode.OK){Content=new ByteArrayContent(Release())};
                    }
                    if(url.Host=="github.com")return new(HttpStatusCode.Found){
                        Headers={Location=new Uri(mode=="redirect"?"https://bad.example/download":"https://release-assets.githubusercontent.com/download")}};
                    assert(url.Host=="release-assets.githubusercontent.com","unexpected network destination");
                    return new(HttpStatusCode.OK){Content=new ByteArrayContent(mode=="hash"?new byte[payload.Length]:mode=="size"?[1,2]:payload)};
                }));
                var client=new ReleaseClient(http);
                var release=client.Check(repo,CancellationToken.None).GetAwaiter().GetResult()!;
                var zip=Path.Combine(folder,mode+".zip");
                void Download()=>client.Download(release,zip,CancellationToken.None).GetAwaiter().GetResult();
                if(mode=="ok"){Download();assert(File.ReadAllBytes(zip).SequenceEqual(payload),"zip");}
                else reject(Download);
            }
        });
        check("update_rejects_user_data_traversal_links_and_wrong_hash",()=>{
            foreach(string invalid in new[]{"UserData/workspace.json","backend/../UserData/tmp","backend/bad:stream","runtimes/a\\b","backend/CON","backend/x.","backend/link"})
            {
                var path=Path.Combine(folder,Guid.NewGuid()+".zip");
                using(var z=ZipFile.Open(path,ZipArchiveMode.Create))
                {
                    var e=z.CreateEntry(UpdatePackage.Folder+invalid);
                    if(invalid.EndsWith("link"))e.ExternalAttributes=unchecked((int)0xa0000000);
                }
                var version=Version.Parse(tag[1..]);
                reject(()=>UpdatePackage.Extract(path,hash,version,folder+"-bad"));
                try{UpdatePackage.Extract(path,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),version,folder+"-bad");throw new Exception("accepted invalid entry");}
                catch(InvalidDataException ex){assert(!ex.Message.Contains("缺少启动程序"),"rejected before required-file check");}
            }
        });
        check("update_preserves_profiles_and_rolls_back_failed_restart",()=>{
            foreach(bool fail in new[]{false,true})
            {
                string dest=Path.Combine(folder,"app"+fail),stage=Path.Combine(folder,"new"+fail);
                Directory.CreateDirectory(Path.Combine(dest,"UserData"));
                Directory.CreateDirectory(stage);
                File.WriteAllText(Path.Combine(dest,"UserData","workspace.json"),"profile");
                File.WriteAllText(Path.Combine(dest,UpdatePackage.Exe),"old");
                File.WriteAllText(Path.Combine(stage,UpdatePackage.Exe),"new");
                File.WriteAllText(Path.Combine(stage,"DreamAssistant.Core.dll"),"add");
                void Apply()=>UpdatePackage.ReplaceFiles(dest,stage,Path.Combine(folder,"old"+fail),["DreamAssistant.Core.dll",UpdatePackage.Exe],
                    ()=>{if(fail)throw new IOException("restart failed");});
                if(fail)reject(Apply);else Apply();
                assert(File.ReadAllText(Path.Combine(dest,"UserData","workspace.json"))=="profile" &&
                    File.ReadAllText(Path.Combine(dest,UpdatePackage.Exe))==(fail?"old":"new") &&
                    File.Exists(Path.Combine(dest,"DreamAssistant.Core.dll"))!=fail,"rollback");
            }
        });
    }
}
