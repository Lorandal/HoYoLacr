using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed record GiftCode(string code,string source,DateTimeOffset? expires=null,
    string reward="",bool uncertain=false,string? link=null);

internal sealed partial class GiftCodes(string? root=null,HttpMessageHandler? handler=null,TimeProvider? clock=null):IDisposable
{
    internal sealed record Item(string code,string source,long? expires,string reward,bool uncertain);
    internal sealed record Reply(string key,int serial,string status,long updated,Item[] items)
    {
        public string type=>"gifts";
        public string revision{get;}=Guid.NewGuid().ToString("N");
    }

    private sealed record Snapshot(string Game,string Source,long Updated,Item[] Items);
    private sealed record Result(string Status,long Updated,long Attempt,Item[] Items);
    private sealed class Slot
    {
        internal readonly SemaphoreSlim Gate=new(1,1);
        internal readonly Dictionary<string,Snapshot> Last=new();
        internal Result? Recent;
    }

    private static readonly string[] Games=["hk4e","hkrpg","nap","hyg","bh3"];
    private readonly Dictionary<string,Slot> slots=Games.ToDictionary(key=>key,_=>new Slot());
    private readonly GiftNetwork network=new(handler);
    private readonly TimeProvider time=clock??TimeProvider.System;
    private const int MaxBytes=256*1024;
    private static readonly TimeSpan Retain=TimeSpan.FromDays(7);

    internal static bool Request(string[] parts,out int serial)
    {
        serial=0;
        return parts is ["gifts",_,_] or ["gifts",_,_,"refresh"]&&Games.Contains(parts[1])&&
            int.TryParse(parts[2],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out serial)&&serial>0;
    }

    private static string[] Sources(string game)=>game switch {
        "hk4e"=>["米游社前瞻","BetterGI","Gachage"],
        "hkrpg"=>["米游社前瞻","三月七助手","Gachage"],
        "nap"=>["米游社前瞻","Gachage"],
        "bh3" or "hyg"=>["米游社公告"],
        _=>throw new ArgumentException(nameof(game))
    };

    private Task<string> Get(string url,CancellationToken ct)=>network.Get(url,null,ct);

    private static bool Accept(Item item,string source)=>item.source==source&&item.reward!=null&&
        Feeds.Reward(item.reward)==item.reward&&item.code==Feeds.Code(item.code)&&
        item.expires is null or >0&&item.expires is null or <=253402300799999;

    private static Item[] Items(IEnumerable<GiftCode> list,string source)=>list.Select(g=>
    {
        var item=new Item(g.code,source,g.expires?.ToUnixTimeMilliseconds(),Feeds.Reward(g.reward),
            g.uncertain||g.expires==null);
        if(g.source!=source||!Accept(item,source))throw new InvalidDataException();
        return item;
    }).Take(128).ToArray();

    private async Task<Snapshot?> Fetch(string game,string source,DateTimeOffset now,CancellationToken ct)
    {
        try
        {
            var rows=await (source switch {
                "米游社前瞻"=>Live(game,network.Get,now,ct),
                "米游社公告"=>Posts(game,Get,now,ct),
                "Gachage"=>CommunityCodes(game,Get,now,ct),
                _=>Lists(game,Get,now,ct)
            }).ConfigureAwait(false);
            return new(game,source,time.GetUtcNow().ToUnixTimeMilliseconds(),Items(rows,source));
        }
        catch(Exception ex)when(ex is HttpRequestException or InvalidDataException or IOException or JsonException
            or TimeoutException or OperationCanceledException or RegexMatchTimeoutException or ArgumentException or InvalidOperationException)
        {return null;}
    }

    // Persist only normalised public text. An empty successful list replaces
    // an old list too, so a withdrawn code does not reappear when offline.
    private void Restore(Slot slot,string game,long now)
    {
        if(root==null)return;
        try
        {
            var path=CommunityFiles.Local(root,"public-gifts-"+game+".json");
            if(path==null||!File.Exists(path))return;
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(file.Length is <2 or >MaxBytes||!WindowsTrust.SamePath(file))return;
            var records=JsonSerializer.Deserialize<Snapshot[]>(file,new JsonSerializerOptions{MaxDepth=5,AllowDuplicateProperties=false});
            if(records==null||records.Length>3)return;
            foreach(var entry in records)
                if(entry!=null&&entry.Game==game&&Sources(game).Contains(entry.Source)&&entry.Updated<=now&&
                    entry.Updated>now-Retain.TotalMilliseconds&&entry.Items is {Length:<=128}&&
                    entry.Items.All(item=>item!=null&&Accept(item,entry.Source)))slot.Last.TryAdd(entry.Source,entry);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException){}
    }

    private void Store(Slot slot,string game)
    {
        if(root==null)return;
        try
        {
            if(CommunityFiles.Local(root,"public-gifts-"+game+".json") is not {} path)return;
            var bytes=JsonSerializer.SerializeToUtf8Bytes(slot.Last.Values.ToArray());
            if(bytes.Length<=MaxBytes)ComponentFile.Write(path,bytes,true);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException){}
    }

    internal static Item[] Merge(IEnumerable<Item> rows,long now)
    {
        // Prefer the official publisher, then dated sources. An explicit end
        // also retires an undated duplicate. Keep useful reward text together.
        return rows.GroupBy(x=>x.code,StringComparer.OrdinalIgnoreCase).Select(group=>{
            var best=group.OrderByDescending(x=>x.source is "米游社前瞻" or "米游社公告")
                .ThenBy(x=>x.expires??long.MaxValue).ThenBy(x=>x.uncertain).First();
            var end=best.expires??group.Min(x=>x.expires);
            return best with{reward=best.reward!=""?best.reward:group.FirstOrDefault(x=>x.reward!="")?.reward??"",
                expires=end,uncertain=best.uncertain||best.expires==null};
        }).Where(x=>x.expires==null||x.expires>now).OrderBy(x=>x.expires??long.MaxValue).ToArray();
    }

    internal async Task<Reply> Read(string game,int serial,bool refresh,CancellationToken ct)
    {
        if(!slots.TryGetValue(game,out var slot)||serial<=0)throw new ArgumentException();
        await slot.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var now=time.GetUtcNow();
            var ms=now.ToUnixTimeMilliseconds();
            if(slot.Recent is {} recent&&ms>=recent.Attempt&&ms-recent.Attempt<
                (refresh?3000:recent.Status=="ok"?300000:15000))
                return new(game,serial,recent.Status=="ok"?"cached":recent.Status,recent.Updated,Merge(recent.Items,ms));
            if(slot.Recent==null)Restore(slot,game,ms);
            var sources=Sources(game);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            var replies=await Task.WhenAll(sources.Select(source=>Fetch(game,source,now,deadline.Token))).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var ok=replies.OfType<Snapshot>().ToArray();
            foreach(var update in ok)slot.Last[update.Source]=update;
            if(ok.Length>0)Store(slot,game);
            ms=time.GetUtcNow().ToUnixTimeMilliseconds();
            List<Item> items=[];
            long updated=0;
            foreach(string source in sources)
            {
                if(slot.Last.TryGetValue(source,out var entry)&&entry.Updated<=ms&&ms-entry.Updated<Retain.TotalMilliseconds)
                {
                    updated=Math.Max(updated,entry.Updated);
                    bool stale=!ok.Contains(entry);
                    items.AddRange(entry.Items.Select(item=>stale?item with{uncertain=true}:item));
                }
                else if(source is "Gachage" or "米游社公告")
                {
                    var bundled=source=="Gachage"?Bundled(game):Published(game);
                    items.AddRange(Items(bundled,source).Select(item=>item with{uncertain=true}));
                }
            }
            string status=ok.Length==0?"offline":ok.Length==sources.Length?"ok":"partial";
            var visible=Merge(items,ms);
            slot.Recent=new(status,updated,ms,visible);
            return new(game,serial,status,updated,visible);
        }
        finally{slot.Gate.Release();}
    }

    public void Dispose()=>network.Dispose();
}
