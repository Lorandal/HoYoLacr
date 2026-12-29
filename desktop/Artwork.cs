using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Lacr;

internal sealed class Artwork
{
    private const int MaxBytes=3*1024*1024;
    internal const string Prefix="/assets/pulls/";
    private readonly Dictionary<(string,string),string> byItem=new();
    private readonly Dictionary<(string,string,string),string?> byName=new();
    private sealed record Catalog(ZipArchive Zip,Dictionary<string,ZipArchiveEntry> Images);
    private readonly Catalog catalog;
    private volatile IReadOnlyDictionary<string,string> origins = new Dictionary<string,string>();
    private readonly HashSet<string> known=new(StringComparer.Ordinal);
    internal Func<string,string,string,string,string?,string?>? Supplement {get;set;}
    internal Func<string,Stream?>? CachedImage {get;set;}
    private static readonly Lazy<Artwork> current=new(()=>new());
    internal static Artwork Shared=>current.Value;
    internal IEnumerable<string> Paths=>catalog.Images.Keys.Select(key=>Prefix+key);
    internal int Count=>catalog.Images.Count;
    private static string Normalize(string s)
    {
        var name=s.Trim().Normalize(NormalizationForm.FormKC);
        return string.Concat(name.Where(c=>!char.IsWhiteSpace(c)&&c is not ('·' or '・' or '•' or '「' or '」' or '『' or '』'))).ToUpperInvariant();
    }

    private static Catalog Images(ZipArchive zip)
    {
        var images=new Dictionary<string,ZipArchiveEntry>(StringComparer.Ordinal);
        foreach(var entry in zip.Entries)
        {
            string name=entry.FullName;
            if(entry.Length is >0 and <=MaxBytes && name.Length is 28 or 29 &&
                name[24..] is ".webp" or ".png" or ".jpg" && name[..24].All(char.IsAsciiHexDigit))
                images.Add(name,entry);
        }
        return new Catalog(zip,images);
    }

    internal bool AcceptsSources(IEnumerable<string> keys)=>keys.All(known.Contains);

    internal void AttachSources(IReadOnlyDictionary<string,string> incoming)
    {
        if(!AcceptsSources(incoming.Keys))throw new InvalidDataException("物品图与索引不匹配。");
        origins=incoming;
    }

    private Artwork()
    {
        var stream=typeof(Artwork).Assembly.GetManifestResourceStream("app.artwork")??throw new InvalidDataException();
        var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        catalog=Images(zip);
        using var index=zip.GetEntry("index.json")!.Open();
        var rows=JsonSerializer.Deserialize<string[][]>(index)??throw new InvalidDataException();
        foreach(var fields in rows.OrderBy(a=>a[1].Length==0))
        {
            var (game,item,title,file,alias)=(fields[0],fields[1],fields[2],fields[3],fields[5]);
            if(catalog.Images.Count>0&&!catalog.Images.ContainsKey(file))throw new InvalidDataException("物品图索引损坏。");
            known.Add(file);
            if(item!="")byItem.Add((game,item),file);
            var category=Normalize(fields[4]);
            AddName(game,title,file,category);
            if(alias!="")AddName(game,alias,file,category);
            if(game=="beyond"&&(title.EndsWith("-男")||title.EndsWith("-女")))
            {
                string alt=title[^1]+"性装扮"+title[..^2];
                if(!byName.ContainsKey((game,Normalize(alt),"")))AddName(game,alt,file,category);
            }
        }
    }

    private void AddName(string game,string name,string file,string category)
    {
        if(name.Length==0)return;
        var normalized=Normalize(name);
        void Add(string kind)
        {
            var key=(game,normalized,kind);
            if(!byName.TryAdd(key,file)&&byName[key]!=file)byName[key]=null;
        }
        Add("");
        if(category!="")Add(category);
    }

    internal string? Lookup(string game,Pull p,bool visible=true)
    {
        string? file=Bundled(game,p);
        if(file!=null&&catalog.Images.ContainsKey(file))return file;
        if(!visible)return null;
        string? knownSource=null;
        if(file!=null)origins.TryGetValue(file,out knownSource);
        return Supplement?.Invoke(game,p.Item,p.Name,p.Category,knownSource);
    }

    private string? Bundled(string game,Pull p)
    {
        if(p.Item!=""&&byItem.TryGetValue((game,p.Item),out var file))return file;
        if(p.Name.Length==0)return null;
        var key=Normalize(p.Name);
        var category=Normalize(p.Category);
        if(category!=""&&byName.TryGetValue((game,key,category),out var exact))return exact;
        if(byName.TryGetValue((game,key,""),out var match))return match;
        if(game=="beyond")
            foreach(string prefix in new[]{"男性装扮","女性装扮","套装形录","部件形录","装扮部件","装扮套装","互动动作","互动表情"})
            {
                if(!key.StartsWith(prefix,StringComparison.Ordinal))continue;
                var shortName=key[prefix.Length..];
                if(byName.TryGetValue((game,shortName,prefix),out match)||byName.TryGetValue((game,shortName,""),out match))return match;
            }
        return null;
    }

    internal Stream? Read(string file)
    {
        var active=catalog;
        if(!active.Images.TryGetValue(file,out var entry))return CachedImage?.Invoke(file);
        lock(active.Zip)
        {
            using var source=entry.Open();
            byte[] bytes=new byte[(int)entry.Length];
            source.ReadExactly(bytes);
            return new MemoryStream(bytes,false);
        }
    }
}
