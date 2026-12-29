using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lacr;

internal sealed class WallpaperCache(string root, HttpClient? transport = null)
{
    internal const string Origin = "https://lacr.invalid/scene/";
    private static readonly HttpClient Network = new(new HttpClientHandler
    {
        UseCookies = false, UseDefaultCredentials = false, AllowAutoRedirect = false
    }) { Timeout = TimeSpan.FromSeconds(90) };
    private readonly ConcurrentDictionary<string, Asset> files = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim write = new(1);
    private sealed record Asset(string Name, long Bytes);
    private sealed record Manifest(Edition Source, Asset Poster, Asset? Theme, Asset? Video, Edition[]? Choices=null);
    internal sealed record Preview(string id, string? image, bool dynamic);
    private static string FileId(string url) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))) +
        Path.GetExtension(url).ToLowerInvariant();
    private string Folder(Product game) => Path.Combine(root,"Backgrounds","Official",game.Key);

    private bool PrepareFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        if (!RegisteredInstallations.OrdinaryFolder(folder)) throw new InvalidDataException();
        return true;
    }

    private static bool ValidAsset(string folder, Asset? asset, string? url, bool video)
    {
        if (url == null || asset == null || !(video ? PublicContent.Video(url) : PublicContent.Image(url)) ||
            asset.Name != FileId(url) || asset.Bytes <= 0 || asset.Bytes > (video ? 64 : 16) * 1024 * 1024) return false;
        var file = new FileInfo(Path.Combine(folder,asset.Name));
        return file.Exists && file.Length == asset.Bytes && !file.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    private Manifest? Read(Product game)
    {
        string folder=Folder(game), path=Path.Combine(folder,"current.json");
        try
        {
            if (!File.Exists(path) || !RegisteredInstallations.OrdinaryFolder(folder)) return null;
            Manifest? m;
            using (var file = RegisteredInstallations.OpenFile(path,32768))
                m = JsonSerializer.Deserialize<Manifest>(file);
            if (m?.Source?.image == null || !ValidAsset(folder,m.Poster,m.Source.image,false)) return null;
            return m with {
                Theme = ValidAsset(folder,m.Theme,m.Source.theme,false) ? m.Theme : null,
                Video = ValidAsset(folder,m.Video,m.Source.url,true) ? m.Video : null
            };
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { return null; }
    }

    private string? Url(Product game, Asset? asset)
    {
        if(asset==null)return null;
        string url=Origin+game.Key+"/"+asset.Name;
        files[url]=asset with { Name=Path.Combine(Folder(game),asset.Name) };
        return url;
    }

    private Edition Expose(Product game, Manifest m) =>
        new(Url(game,m.Poster),Url(game,m.Theme),Url(game,m.Video),m.Source.baked??game.Key=="hk4e",m.Source.choice);

    private static Asset? Existing(string folder,string? url,bool video=false)
    {
        if(url==null)return null;
        var name=FileId(url);
        var file=new FileInfo(Path.Combine(folder,name));
        if(!file.Exists||file.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
        var found=new Asset(name,file.Length);
        if(!ValidAsset(folder,found,url,video))return null;
        using var stream=RegisteredInstallations.OpenFile(file.FullName,found.Bytes);
        Span<byte> data=stackalloc byte[64];
        int n=stream.Read(data);
        return (video?data[..n].StartsWith(new byte[]{0x1a,0x45,0xdf,0xa3}):IsPicture(url,data[..n]))?found:null;
    }

    internal Edition[] Choices(Product game)
    {
        var choices=Read(game)?.Choices;
        if(choices is not {Length:>0 and <=9})return [];
        if(choices.Any(e=>e==null||!PublicContent.ValidChoice(e.choice)||e.choice=="auto"||
            e.image==null||!PublicContent.Poster(e.image)||e.theme!=null&&!PublicContent.Poster(e.theme)||
            e.url!=null&&!PublicContent.Video(e.url))||choices.Select(e=>e.choice).Distinct().Count()!=choices.Length)return [];
        return choices;
    }

    internal async Task<Preview[]> Gallery(Product game,Edition[] choices,bool online,CancellationToken ct)
    {
        var items=choices.Where(item=>item.image!=null&&PublicContent.Poster(item.image)&&PublicContent.ValidChoice(item.choice)).Take(9).ToArray();
        if(items.Length==0)return [];
        string folder=Folder(game);
        if(!PrepareFolder(folder))return [];
        var previews=new Preview[items.Length];
        var options=new ParallelOptions { CancellationToken=ct,MaxDegreeOfParallelism=2 };
        await Parallel.ForEachAsync(Enumerable.Range(0,items.Length),options,async (i,token)=>
        {
            var item=items[i];
            Asset? asset=null;
            try
            {
                asset=Existing(folder,item.image);
                if(asset==null&&online)asset=await Download(folder,item.image!,false,token).ConfigureAwait(false);
            }
            catch(Exception ex)when(!token.IsCancellationRequested&&(InstallPolicy.SafeFailure(ex)||ex is HttpRequestException or OperationCanceledException)){}
            previews[i]=new Preview(item.choice!,Url(game,asset),item.url!=null);
        }).ConfigureAwait(false);
        return previews;
    }

    internal Edition? Current(Product game) => Read(game) is { } m ? Expose(game,m) : null;

    internal Stream? Open(string address)
    {
        if (!files.TryGetValue(address,out var asset)) return null;
        try
        {
            var stream=RegisteredInstallations.OpenFile(asset.Name,asset.Bytes);
            if (stream.Length == asset.Bytes) return stream;
            stream.Dispose();
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { }
        return null;
    }

    private static async Task Save(string file, byte[] bytes, CancellationToken ct)
    {
        var temp=file+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            await File.WriteAllBytesAsync(temp,bytes,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(temp,file,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private async Task<Asset> Download(string folder, string url, bool video, CancellationToken ct)
    {
        if (!(video ? PublicContent.Video(url) : PublicContent.Image(url))) throw new InvalidDataException();
        int max=(video?64:16)*1024*1024;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(video?90:25));
        using var response=await (transport??Network).GetAsync(url,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
        if (response.StatusCode!=HttpStatusCode.OK || response.Content.Headers.ContentLength is <=0 ||
            response.Content.Headers.ContentLength > max) throw new InvalidDataException();
        await using var input=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        byte[] bytes;
        if (response.Content.Headers.ContentLength is long length)
        {
            bytes=GC.AllocateUninitializedArray<byte>((int)length);
            await input.ReadExactlyAsync(bytes,timeout.Token).ConfigureAwait(false);
        }
        else
        {
            using var memory=new MemoryStream();
            var buffer=new byte[65536];
            int n;
            while ((n=await input.ReadAsync(buffer,timeout.Token).ConfigureAwait(false))!=0)
            {
                if (memory.Length+n>max) throw new InvalidDataException();
                memory.Write(buffer,0,n);
            }
            bytes=memory.ToArray();
        }
        if (video) WallpaperVideo.KeepPicture(bytes);
        else if (!IsPicture(url,bytes)) throw new InvalidDataException();
        var name=FileId(url);
        await Save(Path.Combine(folder,name),bytes,ct).ConfigureAwait(false);
        return new(name,bytes.Length);
    }

    private static bool IsPicture(string url, ReadOnlySpan<byte> data) => data.Length > 32 &&
        Path.GetExtension(url).ToLowerInvariant() switch
        {
            ".webp" => data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8),
            ".png" => data.StartsWith(new byte[]{137,80,78,71,13,10,26,10}),
            ".jpeg" or ".jpg" => data[0] == 255 && data[1] == 216 && data[2] == 255,
            _ => false
        };

    internal async Task<Edition> Refresh(Product game, Edition source, bool motion, Action<Edition> still, CancellationToken ct,Edition[]? choices=null,bool online=true)
    {
        if (source.image == null) throw new InvalidDataException();
        await write.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string folder=Folder(game);
            if(!PrepareFolder(folder))throw new InvalidDataException();
            var old=Read(game);
            var poster=old?.Source.image==source.image ? old!.Poster : Existing(folder,source.image);
            if(poster==null&&!online)throw new InvalidDataException();
            poster??=await Download(folder,source.image,false,ct).ConfigureAwait(false);
            Asset? theme=old?.Source.theme==source.theme ? old?.Theme : Existing(folder,source.theme);
            Asset? video=old?.Source.url==source.url ? old?.Video : Existing(folder,source.url,true);
            if (online && source.theme!=null && theme==null)
            {
                try { theme=await Download(folder,source.theme,false,ct).ConfigureAwait(false); }
                catch(Exception ex) when (!ct.IsCancellationRequested && (InstallPolicy.SafeFailure(ex) || ex is HttpRequestException or OperationCanceledException)) {}
            }
            if(old?.Choices!=null&&choices!=null&&choices.SequenceEqual(old.Choices))choices=old.Choices;
            var next=new Manifest(source,poster,theme,video,choices);
            async Task Commit() => await Save(Path.Combine(folder,"current.json"),JsonSerializer.SerializeToUtf8Bytes(next),ct).ConfigureAwait(false);
            if (next!=old) await Commit().ConfigureAwait(false);
            if (online && motion && video==null && source.url!=null)
            {
                still(Expose(game,next));
                video=await Download(folder,source.url,true,ct).ConfigureAwait(false);
                next=next with { Video=video };
                await Commit().ConfigureAwait(false);
            }
            var result=Expose(game,next);
            var keep=new HashSet<string?> { next.Poster.Name,next.Theme?.Name,next.Video?.Name };
            foreach(var option in choices??[])
                foreach(var uri in new[]{option.image,option.theme,option.url})
                    if(uri!=null)keep.Add(FileId(uri));
            foreach (string path in Directory.EnumerateFiles(folder))
            {
                string name=Path.GetFileName(path);
                if (keep.Contains(name) ||
                    Path.GetFileNameWithoutExtension(name).Length!=64 || !Path.GetFileNameWithoutExtension(name).All(char.IsAsciiHexDigit) ||
                    Path.GetExtension(name) is not (".webp" or ".png" or ".jpg" or ".jpeg" or ".webm")) continue;
                files.TryRemove(Origin+game.Key+"/"+name,out _);
                try { File.Delete(path); } catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) {}
            }
            return result;
        }
        finally { write.Release(); }
    }
}
