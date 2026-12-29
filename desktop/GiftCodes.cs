using System.IO;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed record GiftCode(string code,string source,DateTimeOffset? expires=null,
    string reward="",bool uncertain=false,string? link=null,bool dateOnly=false);

internal sealed partial class GiftCodes(string? root=null,HttpMessageHandler? handler=null,TimeProvider? clock=null):IDisposable
{
    internal sealed record Item(string code,string source,long? expires,string reward,bool uncertain,bool dateOnly=false);
    internal sealed record Reply(string key,int serial,string status,long updated,Item[] items)
    {
        public string type=>"gifts";
        public string revision{get;}=Guid.NewGuid().ToString("N");
    }

    private sealed record Snapshot(string Game,string Source,long Updated,Item[] Items,int Schema=0);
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
    private static readonly TimeSpan ChinaOffset=TimeSpan.FromHours(8);

    // Date-only references have an exclusive boundary for filtering, never a known clock time.
    private readonly record struct Cutoff(DateTimeOffset? End,bool DayOnly=false,DateTimeOffset? From=null)
    {
        internal static Cutoff Day(DateOnly day)=>day==DateOnly.MaxValue?throw new InvalidDataException():
            new(new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue),ChinaOffset),true);
    }
    private static bool ChinaMidnight(long? end)=>end%86_400_000==57_600_000;

    // A post may also contain dates for a discussion, lottery or broadcast. Read only the
    // date(s) attached to the redemption wording, never the last arbitrary date in a sentence.
    private static class WrittenDeadline
    {
        private static readonly TimeSpan Limit=TimeSpan.FromMilliseconds(100);
        private static readonly Regex Label=new(
            @"(?:(?:兑换码|礼包码)\s*(?:的)?(?:有效期(?:限)?|有效时间|有效至|使用期限|兑换时间|截止时间|失效时间|过期时间|截止|截至)|兑换(?:时间|期限|截止时间))\s*(?:截止|截至)?(?:到|至|为|是)?\s*[:：]?|(?<method>兑换方式\s*[:：])|(?<when>(?:兑换码|礼包码)\s*(?:将)?于)",
            RegexOptions.NonBacktracking,Limit);
        private static readonly Regex Stamp=new(
            @"\A\s*(?:北京时间\s*)?(?:(20[0-9]{2})\s*[年/-]\s*)?([0-9]{1,2})\s*[月/-]\s*([0-9]{1,2})(?:\s*日)?(?:\s*([0-9]{1,2})\s*[:：时]\s*([0-9]{1,2})(?:\s*[:：分]\s*([0-9]{1,2})秒?)?分?)?",
            RegexOptions.NonBacktracking,Limit);
        private static readonly Regex Range=new(@"\A(?:至|到|[-–—~～])\s*",RegexOptions.NonBacktracking,Limit);
        private static readonly Regex Ending=new(@"\A(?:过期|失效|截止|结束)",RegexOptions.NonBacktracking,Limit);
        private static readonly Regex Zone=new(@"\A[（(](?:北京时间|UTC\+0?8(?::00)?)[）)]\s*",RegexOptions.NonBacktracking,Limit);
        private static bool TryStamp(ref string text,DateTimeOffset anchor,out Cutoff value)
        {
            value=default;
            var stamp=Stamp.Match(text);
            if(!stamp.Success)return false;
            var parts=stamp.Groups;
            int Part(int i)=>parts[i].Success?int.Parse(parts[i].Value,CultureInfo.InvariantCulture):0;
            int month=Part(2);
            int year=parts[1].Success?Part(1):anchor.Year+(anchor.Month==12&&month==1?1:0);
            try
            {
                value=parts[4].Success?new(new DateTimeOffset(year,month,Part(3),Part(4),Part(5),Part(6),ChinaOffset)):
                    Cutoff.Day(new DateOnly(year,month,Part(3)));
            }
            catch(ArgumentOutOfRangeException){return false;}
            text=Zone.Replace(text[stamp.Length..].TrimStart(' ','\t'),"");
            return true;
        }

        internal static bool TryRead(string text,DateTimeOffset anchor,out Cutoff value)
        {
            value=default;
            var label=Label.Match(text);
            if(!label.Success)return true;
            if(label.NextMatch().Success)return false;
            int start=label.Index+label.Length;
            string tail=text.Substring(start,Math.Min(160,text.Length-start));
            if(!TryStamp(ref tail,anchor,out value))return false;
            var range=Range.Match(tail);
            if(range.Success)
            {
                var from=value.End!.Value.AddDays(value.DayOnly?-1:0);
                tail=tail[range.Length..];
                if(!TryStamp(ref tail,from,out value)||value.End<=from)return false;
                value=value with{From=from};
            }
            if(Ending.IsMatch(tail))return true;
            if(label.Groups["when"].Success)return false;
            if(tail.StartsWith('前')||tail.StartsWith("之前",StringComparison.Ordinal))return true;
            if(label.Groups["method"].Success&&!range.Success)return false;
            return tail.Length==0||"。！、，；,;~～\n）)".Contains(tail[0]);
        }
    }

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
        item.expires is null or >0&&item.expires is null or <=253402300799999&&
        (!item.dateOnly||item.uncertain&&ChinaMidnight(item.expires));

    private static Item[] Items(IEnumerable<GiftCode> list,string source)=>list.Select(g=>
    {
        var item=new Item(g.code,source,g.expires?.ToUnixTimeMilliseconds(),Feeds.Reward(g.reward),
            g.uncertain||g.expires==null||g.dateOnly,g.dateOnly);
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
                "Gachage"=>CommunityCodes(game,Get,now,ct,retainEnds:true),
                _=>Lists(game,Get,now,ct,retainEnds:true)
            }).ConfigureAwait(false);
            return new(game,source,time.GetUtcNow().ToUnixTimeMilliseconds(),Items(rows,source),2);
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
                if(entry!=null&&entry.Schema is 0 or 2&&entry.Game==game&&Sources(game).Contains(entry.Source)&&entry.Updated<=now&&
                    entry.Updated>now-Retain.TotalMilliseconds&&entry.Items is {Length:<=128}&&
                    entry.Items.All(item=>item!=null&&Accept(item,entry.Source)))
                {
                    // Legacy BetterGI only accepted yyyy-MM-dd. A newer exact midnight stays exact, even offline.
                    if(entry.Schema==0&&entry.Source=="BetterGI")
                        foreach(var (i,item) in entry.Items.Index())
                            if(item.uncertain&&ChinaMidnight(item.expires))entry.Items[i]=item with{dateOnly=true};
                    slot.Last.TryAdd(entry.Source,entry with{Schema=2});
                }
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

    private static int Precision(long? end,bool dayOnly,bool uncertain)=>end==null?3:dayOnly?2:uncertain?1:0;

    // Duplicate rows can appear within one response too. Select the deadline before removing expired rows.
    private static List<GiftCode> DistinctCodes(IEnumerable<GiftCode> rows,DateTimeOffset now,bool retainEnds=false)
    {
        var selected=rows.GroupBy(g=>g.code,StringComparer.OrdinalIgnoreCase).Select(group=>{
            var best=group.OrderBy(g=>Precision(g.expires?.ToUnixTimeMilliseconds(),g.dateOnly,g.uncertain))
                .ThenBy(g=>g.expires<=now).ThenBy(g=>g.expires).First();
            return best.reward!=""?best:best with{reward=group.FirstOrDefault(g=>g.reward!="")?.reward??""};
        });
        // Keep explicit ends through the cross-source merge so an undated copy cannot revive a code.
        // Active rows always get first use of the bounded cache.
        return retainEnds?selected.OrderBy(g=>g.expires<=now).ToList():
            selected.Where(g=>g.expires==null||g.expires>now).ToList();
    }

    internal static Item[] Merge(IEnumerable<Item> rows,long now)
    {
        // Keep a deadline with its own provenance and precision, including when the official row is undated.
        return rows.GroupBy(x=>x.code,StringComparer.OrdinalIgnoreCase).Select(group=>{
            var best=group.OrderBy(x=>Precision(x.expires,x.dateOnly,x.uncertain))
                .ThenByDescending(x=>x.source is "米游社前瞻" or "米游社公告")
                .ThenBy(x=>x.expires<=now).ThenBy(x=>x.expires).First();
            return best with{reward=best.reward!=""?best.reward:group.FirstOrDefault(x=>x.reward!="")?.reward??"",
                uncertain=best.uncertain||best.expires==null||best.dateOnly};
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
