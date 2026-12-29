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
    private sealed record Asset(string Name, long Bytes, string? Digest=null);
    // Cache verification per file generation, not on every WebView media read.
    private readonly ConcurrentDictionary<string,(long Bytes,long Modified,string Digest)> verified = new(StringComparer.Ordinal);

    private string Digest(FileStream stream)
    {
        long modified=File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks;
        if (verified.TryGetValue(stream.Name,out var prior) && prior.Bytes==stream.Length && prior.Modified==modified)
            return prior.Digest;
        var digest=Convert.ToHexString(SHA256.HashData(stream));
        stream.Position=0;
        verified[stream.Name]=(stream.Length,modified,digest);
        return digest;
    }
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

    private Manifest? Read(Product game)
    {
        string folder=Folder(game), path=Path.Combine(folder,"current.json");
        try
        {
            if (!File.Exists(path) || !RegisteredInstallations.OrdinaryFolder(folder)) return null;
            Manifest? m;
            using (var file = RegisteredInstallations.OpenFile(path,32768))
                m = JsonSerializer.Deserialize<Manifest>(file);
            // Keep the validated choice list usable even when the selected poster is gone.
            return m?.Source?.image!=null && m.Poster!=null ? m : null;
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

    private Asset? Existing(string folder,string? url,Asset? expected,bool video=false)
    {
        if(url==null || !(video?PublicContent.Video(url):PublicContent.Image(url)))return null;
        var name=FileId(url);
        if(expected!=null && expected.Name!=name)return null;
        try
        {
            using var stream=RegisteredInstallations.OpenFile(Path.Combine(folder,name),(video?64:16)*1024*1024);
            if(expected!=null && expected.Bytes!=stream.Length)return null;
            var digest=Digest(stream);
            if(expected?.Digest!=null && expected.Digest!=digest)return null;
            Span<byte> data=stackalloc byte[64];
            int n=stream.Read(data);
            bool valid=video?data[..n].StartsWith(new byte[]{0x1a,0x45,0xdf,0xa3}):IsPicture(url,data[..n]);
            return valid?new Asset(name,stream.Length,digest):null;
        }
        catch(Exception ex)when(InstallPolicy.SafeFailure(ex)){return null;}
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
        var current=Read(game);
        var previews=new Preview[items.Length];
        var options=new ParallelOptions { CancellationToken=ct,MaxDegreeOfParallelism=2 };
        await Parallel.ForEachAsync(Enumerable.Range(0,items.Length),options,async (i,token)=>
        {
            var item=items[i];
            Asset? asset=null;
            try
            {
                asset=Existing(folder,item.image,current?.Source.image==item.image?current?.Poster:null);
                if(asset==null&&online)asset=await Download(folder,item.image!,false,token).ConfigureAwait(false);
            }
            catch(Exception ex)when(!token.IsCancellationRequested&&(InstallPolicy.SafeFailure(ex)||ex is HttpRequestException or OperationCanceledException)){}
            previews[i]=new Preview(item.choice!,Url(game,asset),item.url!=null);
        }).ConfigureAwait(false);
        return previews;
    }

    internal Edition? Current(Product game)
    {
        if(Read(game) is not {} m)return null;
        var folder=Folder(game);
        var poster=Existing(folder,m.Source.image,m.Poster);
        if(poster==null)return null;
        return Expose(game,m with {
            Poster=poster,
            Theme=m.Theme==null?null:Existing(folder,m.Source.theme,m.Theme),
            Video=m.Video==null?null:Existing(folder,m.Source.url,m.Video,true)
        });
    }

    internal Stream? Open(string address)
    {
        if (!files.TryGetValue(address,out var asset)) return null;
        try
        {
            var stream=RegisteredInstallations.OpenFile(asset.Name,asset.Bytes);
            try
            {
                // No hashing on the UI thread. A changed file must go through the cache worker again.
                if (stream.Length == asset.Bytes && verified.TryGetValue(stream.Name,out var prior) &&
                    prior.Bytes==asset.Bytes && prior.Digest==asset.Digest &&
                    File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks==prior.Modified) return stream;
            }
            catch { stream.Dispose(); throw; }
            stream.Dispose();
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) { }
        return null;
    }

    private static async Task<long> Save(string file, byte[] bytes, CancellationToken ct)
    {
        var temp=file+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            await File.WriteAllBytesAsync(temp,bytes,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            long modified=File.GetLastWriteTimeUtc(temp).Ticks;
            File.Move(temp,file,true);
            return modified;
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
        string file=Path.Combine(folder,name);
        string digest=Convert.ToHexString(SHA256.HashData(bytes));
        long modified=await Save(file,bytes,ct).ConfigureAwait(false);
        verified[file]=(bytes.Length,modified,digest);
        return new(name,bytes.Length,digest);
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
            var poster=Existing(folder,source.image,old?.Source.image==source.image?old?.Poster:null);
            if(poster==null&&!online)throw new InvalidDataException();
            poster??=await Download(folder,source.image,false,ct).ConfigureAwait(false);
            Asset? theme=Existing(folder,source.theme,old?.Source.theme==source.theme?old?.Theme:null);
            Asset? video=Existing(folder,source.url,old?.Source.url==source.url?old?.Video:null,true);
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
                verified.TryRemove(path,out _);
                try { File.Delete(path); } catch (Exception ex) when (InstallPolicy.SafeFailure(ex)) {}
            }
            return result;
        }
        finally { write.Release(); }
    }
}
