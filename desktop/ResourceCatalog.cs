using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Lacr;

// A release contains public image references and byte ranges in the two
// official MiSans distributions. It never carries a replacement font or code.
internal sealed class ResourceCatalog
{
    private const int Maximum=3*1024*1024;
    private sealed record Region(long Offset,int Length,long Total);
    private readonly Dictionary<string,Region> fonts=new(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string,string> Images {get;}
    internal FontBackup? Backup {get;}
    internal string Digest {get;}
    private readonly byte[] data;
    private readonly byte[] proof;

    private ResourceCatalog(ReleaseFeed feed,ReleaseIndex index,byte[] bytes)
    {
        Digest=index.Resources.Sha256;
        Backup=index.Backup;
        proof=feed.Proof(index.Resources);
        data=bytes;
        if(bytes.Length!=index.Resources.Size||Convert.ToHexString(SHA256.HashData(bytes))!=index.Resources.Sha256)
            throw new InvalidDataException();
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions {MaxDepth=5,AllowDuplicateProperties=false});
        var root=doc.RootElement;
        if(root.GetPropertyCount()!=3||root.GetProperty("version").GetString()!=index.Version)
            throw new InvalidDataException();
        var faces=root.GetProperty("fonts");
        if(faces.GetPropertyCount()!=ResourceIdentity.Files.Length)throw new InvalidDataException();
        foreach(var file in ResourceIdentity.Files)
        {
            var part=faces.GetProperty(file.Name);
            if(part.GetPropertyCount()!=4||part.GetProperty("sha256").GetString()!=file.Sha256)
                throw new InvalidDataException();
            var range=new Region(part.GetProperty("offset").GetInt64(),part.GetProperty("length").GetInt32(),
                part.GetProperty("total").GetInt64());
            if(range.Total is <=0 or >536870912||range.Offset<0||range.Length is <=0 or >25165824||
                range.Offset>range.Total-range.Length)throw new InvalidDataException();
            fonts.Add(file.Name,range);
        }
        var images=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var image in root.GetProperty("images").EnumerateObject())
        {
            if(images.Count>=10000||image.Name.Length is <28 or >29||
               image.Value.GetString() is not {Length:>0 and <1024} url||!ArtworkNetwork.ImageUrl(url))
                throw new InvalidDataException();
            images.Add(image.Name,url);
        }
        if(!Artwork.Shared.AcceptsSources(images.Keys))throw new InvalidDataException();
        Images=images;
    }

    internal Task Fetch(FontOrigin source,string name,Stream target,CancellationToken ct)
    {
        var r=fonts[name];
        return source.Fetch(name,r.Offset,r.Length,r.Total,target,ct);
    }

    private static string FileName(string root,string version)=>Path.Combine(root,"catalog-"+version+".dat");

    internal static async Task<ResourceCatalog?> Cached(ReleaseFeed feed,string root,string version,CancellationToken ct)
    {
        try
        {
            var file=new FileInfo(FileName(root,version));
            if(!file.Exists||file.Length is <=4 or >Maximum+98308||file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return null;
            await using var stream=file.OpenRead();
            var buffer=new byte[checked((int)file.Length)];
            await stream.ReadExactlyAsync(buffer,ct);
            var count=BitConverter.ToInt32(buffer);
            if(count is <=0 or >98304||count+4>=buffer.Length)return null;
            var index=feed.VerifyCached(buffer[4..(count+4)],version);
            return new ResourceCatalog(feed,index,buffer[(count+4)..]);
        }
        catch(Exception) when(!ct.IsCancellationRequested){return null;}
    }

    internal static async Task<ResourceCatalog> Read(ReleaseFeed feed,ReleaseIndex index,string path,
        string root,CancellationToken ct)
    {
        if(new FileInfo(path).Length is <=0 or >Maximum)throw new InvalidDataException();
        var catalog=new ResourceCatalog(feed,index,await File.ReadAllBytesAsync(path,ct));
        // The cache is optional. On a read-only disk the validated catalog can
        // still be used immediately. Never trust a cache without checking the proof.
        var target=FileName(root,index.Version);
        var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        bool written=false;
        try
        {
            var folder=Directory.CreateDirectory(root);
            for(var d=folder;d!=null;d=d.Parent)
                if(d.Attributes.HasFlag(FileAttributes.ReparsePoint))return catalog;
            await using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            {
                written=true;
                await file.WriteAsync(BitConverter.GetBytes(catalog.proof.Length),ct);
                await file.WriteAsync(catalog.proof,ct);
                await file.WriteAsync(catalog.data,ct);
                await file.FlushAsync(ct);
            }
            File.Move(temp,target,true);
            written=false;
        }
        catch(Exception e) when(e is UnauthorizedAccessException or IOException){}
        finally{if(written)try{File.Delete(temp);}catch{}}
        return catalog;
    }
}
