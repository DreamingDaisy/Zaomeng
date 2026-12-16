using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace DreamAssistant.Desktop;

// One explicit opt-in per session. No WebView profile, login cookies, or game connection.
internal sealed class OnlineIcons : IDisposable
{
    private const string Root="https://sbai.4399.com/4399swf/upload_swf/ftp15/csya/20150127/1/assets/icon/";
    private readonly HttpClient client;
    private readonly CancellationTokenSource lifetime=new();
    private readonly SemaphoreSlim slots=new(3);
    private readonly Dictionary<string,DrawingImage> images=[];
    private readonly HashSet<string> loading=[];
    private bool closed;
    internal int Pending=>loading.Count;
    internal OnlineIcons(HttpMessageHandler? handler=null)
    {
        client=new HttpClient(handler??new HttpClientHandler {
            AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false,
            AutomaticDecompression=DecompressionMethods.None
        }) {Timeout=TimeSpan.FromSeconds(8)};
    }

    internal ImageSource? Get(string file,bool portrait,ImageSource? fallback=null)
    {
        if(closed || file.Length>32 || !Regex.IsMatch(file,@"\A[0-9]+(?:V[0-9]+)?\.png\z"))return fallback;
        string path=(portrait?"petHeadIcon/":"prop/")+file;
        if(images.TryGetValue(path,out var prior))return prior;
        if(loading.Count>=96)return fallback;
        if(images.Count>=128)images.Remove(images.Keys.First(k=>!loading.Contains(k)));
        var drawing=new ImageDrawing(fallback,new Rect(0,0,32,32));
        var result=new DrawingImage(drawing);
        images.Add(path,result);
        loading.Add(path);
        _=LoadAsync(path,drawing,lifetime.Token);
        return result;
    }

    private async Task LoadAsync(string path,ImageDrawing drawing,CancellationToken cancel)
    {
        bool acquired=false;
        try
        {
            await slots.WaitAsync(cancel);
            acquired=true;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var token=timeout.Token;
            using var response=await client.GetAsync(Root+path,HttpCompletionOption.ResponseHeadersRead,token);
            if(response.StatusCode!=HttpStatusCode.OK || response.Content.Headers.ContentLength is <33 or >1048576)return;
            using var input=await response.Content.ReadAsStreamAsync(token);
            using var bytes=new MemoryStream();
            byte[] block=new byte[16384];
            while(true)
            {
                int n=await input.ReadAsync(block.AsMemory(),token);
                if(n==0)break;
                if(bytes.Length+n>1048576)return;
                bytes.Write(block,0,n);
            }
            if(!PngHeader(bytes.GetBuffer().AsSpan(0,(int)bytes.Length)))return;
            bytes.Position=0;
            var image=await Task.Run(()=>ItemPictures.DecodePng(bytes),token);
            if(!closed && !token.IsCancellationRequested && image!=null && !drawing.IsFrozen)drawing.ImageSource=image;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException)
        {
            // An unavailable or invalid PNG leaves the original fallback intact.
        }
        finally
        {
            loading.Remove(path);
            if(acquired)slots.Release();
        }
    }

    internal static bool PngHeader(ReadOnlySpan<byte> bytes)=>
        bytes.Length>=33 && bytes[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) &&
        BinaryPrimitives.ReadUInt32BigEndian(bytes[8..])==13 && bytes[12..16].SequenceEqual("IHDR"u8) &&
        BinaryPrimitives.ReadUInt32BigEndian(bytes[16..]) is >=1 and <=512 &&
        BinaryPrimitives.ReadUInt32BigEndian(bytes[20..]) is >=1 and <=512;

    public void Dispose()
    {
        if(closed)return;
        closed=true;
        lifetime.Cancel();
        client.Dispose();
        lifetime.Dispose();
        images.Clear();
    }
}
