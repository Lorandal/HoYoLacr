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
    internal sealed record Item(string code,string source,long? expires,string reward,bool uncertain,bool dateOnly=false)
    {
        // Send the same boundary to the drawer so it can age out rows while
        // offline, even on a machine in a different time zone.
        public long? hideAt
        {
            get
            {
                if(expires is not long end)return null;
                if(end>=LastMonthStart)return DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();
                return DateTimeOffset.FromUnixTimeMilliseconds(end).ToOffset(ChinaOffset).AddMonths(1).ToUnixTimeMilliseconds();
            }
        }
    }
    internal sealed record Reply(string key,int serial,string status,long updated,Item[] items)
    {
        public string type=>"gifts";
        public string revision{get;}=Guid.NewGuid().ToString("N");
    }

    private sealed record Snapshot(string Game,string Source,long Updated,Item[] Items,int Schema=0,Item[]? History=null);
    private sealed record Result(string Status,long Attempt,string[] Fresh);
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
    private const int MaxHistory=24;
    private static readonly TimeSpan Retain=TimeSpan.FromDays(7);
    // Publication lookback also covers long-running birthday gifts and
    // duplicate cutoffs. Display lifetime is a calendar month after expiry.
    private static readonly TimeSpan SourceLookback=TimeSpan.FromDays(60);
    private static readonly TimeSpan ChinaOffset=TimeSpan.FromHours(8);
    private static readonly long LastMonthStart=new DateTimeOffset(9999,12,1,0,0,0,ChinaOffset).ToUnixTimeMilliseconds();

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
        "hk4e"=>["米游社前瞻","BetterGI","Gachage","观测枢"],
        "hkrpg"=>["米游社前瞻","三月七助手","Gachage","BWIKI","StarRailAssistant"],
        "nap"=>["米游社前瞻","Gachage","BWIKI"],
        "hyg"=>["米游社公告","BWIKI","木木与 Holyfox"],
        "bh3"=>["米游社公告","爱酱小跟班"],
        _=>throw new ArgumentException(nameof(game))
    };

    private Task<string> Get(string url,CancellationToken ct)=>network.Get(url,null,ct);

    private static bool Accept(Item item,string source)=>item.source==source&&item.reward!=null&&
        Feeds.Reward(item.reward)==item.reward&&item.code==Feeds.Code(item.code)&&
        item.expires is null or >0&&item.expires is null or <=253402300799999&&
        (!item.dateOnly||item.uncertain&&ChinaMidnight(item.expires));

    private static Item ToItem(GiftCode g)=>new(g.code,g.source,g.expires?.ToUnixTimeMilliseconds(),Feeds.Reward(g.reward),
        g.uncertain||g.expires==null||g.dateOnly,g.dateOnly);

    private static Item[] Items(IEnumerable<GiftCode> list,string source)=>list.Select(g=>
    {
        var item=ToItem(g);
        if(!Accept(item,source))throw new InvalidDataException();
        return item;
    }).Take(128).ToArray();

    private async Task<Snapshot?> Fetch(string game,string source,DateTimeOffset now,CancellationToken ct)
    {
        try
        {
            var rows=await (source switch {
                "米游社前瞻"=>Live(game,network.Get,now,ct,retainEnds:true),
                "米游社公告"=>Posts(game,Get,now,ct,retainEnds:true),
                "Gachage"=>CommunityCodes(game,Get,now,ct,retainEnds:true),
                "BetterGI" or "三月七助手"=>Lists(game,Get,now,ct,retainEnds:true),
                "观测枢"=>Observatory(game,Get,now,ct,retainEnds:true),
                "BWIKI"=>WikiCodes(game,Get,now,ct,retainEnds:true),
                "木木与 Holyfox"=>PlanetCodes(Get,now,ct,retainEnds:true),
                "爱酱小跟班"=>AssistantPosts(game,Get,now,ct,retainEnds:true),
                "StarRailAssistant"=>RailAssistant(game,Get,now,ct,retainEnds:true),
                _=>throw new ArgumentException(nameof(source))
            }).ConfigureAwait(false);
            return new(game,source,time.GetUtcNow().ToUnixTimeMilliseconds(),Items(rows,source),3);
        }
        catch(Exception ex)when(ex is HttpRequestException or InvalidDataException or IOException or JsonException
            or TimeoutException or OperationCanceledException or RegexMatchTimeoutException or ArgumentException or InvalidOperationException)
        {return null;}
    }

    // A successful response replaces the current list, even when empty. Only a real deadline
    // that had already passed at replacement can enter local history.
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
            if(records==null||records.Length>Sources(game).Length)return;
            foreach(var entry in records)
                if(entry!=null&&entry.Schema is 0 or 2 or 3&&entry.Game==game&&Sources(game).Contains(entry.Source)&&
                    entry.Updated>0&&entry.Updated<=now&&entry.Items is {Length:<=128}&&
                    entry.Items.All(item=>item!=null&&Accept(item,entry.Source))&&
                    (entry.History==null||entry.Schema==3&&entry.History.Length<=MaxHistory&&
                        entry.History.All(item=>item!=null&&item.expires<=now&&Accept(item,entry.Source))))
                {
                    // Legacy BetterGI only accepted yyyy-MM-dd. A newer exact midnight stays exact, even offline.
                    if(entry.Schema==0&&entry.Source=="BetterGI")
                        foreach(var (i,item) in entry.Items.Index())
                            if(item.uncertain&&ChinaMidnight(item.expires))entry.Items[i]=item with{dateOnly=true};
                    slot.Last.TryAdd(entry.Source,entry with{Schema=3});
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
            var bytes=JsonSerializer.SerializeToUtf8Bytes(slot.Last.Values.ToArray(),CacheOptions);
            if(bytes.Length<=MaxBytes)ComponentFile.Write(path,bytes,true);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException){}
    }

    private static readonly JsonSerializerOptions CacheOptions=new(){IgnoreReadOnlyProperties=true};
    private static long ChinaDay(long end)=>(end+(long)ChinaOffset.TotalMilliseconds)/86_400_000;
    private static bool Official(Item item)=>item.source is "米游社前瞻" or "米游社公告" or "爱酱小跟班";

    // Pick a deadline before filtering expired rows, both within one response and across sources.
    // A stale mirror must not become the winner just because the verified deadline has passed.
    private static (T value,string reward) Resolve<T>(IEnumerable<T> group,Func<T,Item> describe,long now)
    {
        var rows=group.Select(value=>(value,item:describe(value))).ToArray();
        if(rows.Length==1)return (rows[0].value,rows[0].item.reward);
        var latestDay=rows.Where(x=>x.item.dateOnly).Max(x=>x.item.expires);
        // A confirmed later issue can reuse a code, but an uncertain mirror cannot extend it.
        static int Trust(Item item)=>!item.uncertain?0:Official(item)?1:2;
        // A supplemental time may refine a date on the same Beijing day,
        // but must not replace an established time or move the date.
        static bool Supplemental(Item item)=>item.source is "BWIKI" or "观测枢" or "StarRailAssistant" or "木木与 Holyfox";
        bool knownEnd=rows.Any(x=>!Supplemental(x.item)&&!x.item.dateOnly&&x.item.expires!=null);
        var trustByDay=rows.Select(x=>x.item).Where(x=>!x.dateOnly&&x.expires!=null)
            .GroupBy(x=>ChinaDay(x.expires!.Value)).ToDictionary(g=>g.Key,g=>g.Min(Trust));
        int Priority(Item item)
        {
            if(item.expires is not long end)return 5;
            if(Supplemental(item)&&(knownEnd||latestDay is long day&&ChinaDay(end)!=ChinaDay(day-1)))return 6;
            if(!item.dateOnly&&trustByDay[ChinaDay(end)]<Trust(item))return 6;
            if(end<=now)return item.dateOnly||latestDay-end>86_400_000?4:2;
            return item.dateOnly?3:item.uncertain?1:0;
        }
        var best=rows.OrderBy(x=>Priority(x.item))
            .ThenByDescending(x=>x.item.expires<=now?x.item.expires:null)
            .ThenByDescending(x=>Official(x.item)).ThenByDescending(x=>x.item.expires).First();
        // A code can be issued again for a different reward. Only supplement this issue.
        string reward=best.item.reward;
        if(reward=="")reward=rows.Select(x=>x.item).FirstOrDefault(x=>x.reward!=""&&
            (x.expires==null||x.expires==best.item.expires))?.reward??"";
        return (best.value,reward);
    }
    private static bool RecentEnd(Item item,long now)=>item.expires<=now&&item.hideAt>now;
    private static IEnumerable<Item> History(Snapshot snapshot,long now)=>
        snapshot.Items.Concat(snapshot.History??[]).Where(x=>RecentEnd(x,now));

    private static Snapshot Replace(Snapshot current,Snapshot? prior,long now)
    {
        if(prior==null)return current;
        // A feed can drop the time (or the entire date) without withdrawing the code.
        // Retain only a previously supplied cutoff for a row still present in this response.
        var known=prior.Items.Concat(prior.History??[]).Where(x=>RecentEnd(x,now)||
            x.expires>now&&prior.Updated<=now&&now-prior.Updated<Retain.TotalMilliseconds)
            .ToLookup(x=>x.code,StringComparer.OrdinalIgnoreCase);
        foreach(var (i,item) in current.Items.Index())
        {
            if(item.expires!=null&&!item.dateOnly)continue;
            var priorEnd=known[item.code].FirstOrDefault(x=>item.expires is not long day?x.expires>now:
                !x.dateOnly&&x.expires is long end&&(end==day||ChinaDay(end)==ChinaDay(day-1)));
            if(priorEnd!=null)current.Items[i]=item with{expires=priorEnd.expires,dateOnly=priorEnd.dateOnly,uncertain=true};
        }
        var dated=current.Items.Where(x=>x.expires!=null).Select(x=>x.code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var retained=History(prior,now).Where(x=>!dated.Contains(x.code)).OrderByDescending(x=>x.expires)
            .DistinctBy(x=>x.code,StringComparer.OrdinalIgnoreCase).Take(MaxHistory).ToArray();
        return retained.Length==0?current:current with{History=retained};
    }

    private static List<GiftCode> DistinctCodes(IEnumerable<GiftCode> rows,DateTimeOffset now,bool retainEnds=false)
    {
        long ms=now.ToUnixTimeMilliseconds();
        var selected=rows.GroupBy(g=>g.code,StringComparer.OrdinalIgnoreCase).Select(group=>{
            var (best,reward)=Resolve(group,ToItem,ms);
            return best.reward==reward?best:best with{reward=reward};
        });
        // Keep explicit ends through the cross-source merge so an undated copy cannot revive a code.
        // Active rows always get first use of the bounded cache.
        return retainEnds?selected.OrderBy(g=>g.expires<=now).ThenByDescending(g=>g.expires<=now?g.expires:null).ToList():
            selected.Where(g=>g.expires==null||g.expires>now).ToList();
    }

    internal static Item[] Merge(IEnumerable<Item> rows,long now)
    {
        // Keep a deadline with its own provenance and precision, including when the official row is undated.
        var distinct=rows.GroupBy(x=>x.code,StringComparer.OrdinalIgnoreCase).Select(group=>{
            var (best,reward)=Resolve(group,x=>x,now);
            return best with{reward=reward,
                uncertain=best.uncertain||best.expires==null||best.dateOnly};
        }).ToArray();
        return distinct.Where(x=>x.expires==null||x.expires>now).OrderBy(x=>x.expires??long.MaxValue)
            .Concat(distinct.Where(x=>RecentEnd(x,now)).OrderByDescending(x=>x.expires).Take(MaxHistory)).ToArray();
    }

    // Re-evaluate both day boundaries and local retention even for a coalesced or cached request.
    private static Reply Current(Slot slot,string game,int serial,Result result,long now,bool cached)
    {
        List<Item> items=[];
        long updated=0;
        foreach(string source in Sources(game))
        {
            var entry=slot.Last.GetValueOrDefault(source);
            if(entry!=null&&entry.Updated<=now&&now-entry.Updated<Retain.TotalMilliseconds)
            {
                updated=Math.Max(updated,entry.Updated);
                bool stale=!result.Fresh.Contains(source);
                items.AddRange(entry.Items.Select(item=>stale?item with{uncertain=true}:item));
                if(entry.History!=null)items.AddRange(entry.History.Where(x=>RecentEnd(x,now)));
                continue;
            }
            if(entry!=null&&entry.Updated<=now)
                items.AddRange(History(entry,now).Select(item=>item with{uncertain=true}));
            if(source is "Gachage" or "米游社公告")
            {
                var bundled=source=="Gachage"?Bundled(game):Published(game);
                // A known withdrawal or revised deadline must also override the built-in offline copy.
                items.AddRange(Items(bundled,source)
                    .Where(x=>entry==null||entry.Items.Any(y=>x.code.Equals(y.code,StringComparison.OrdinalIgnoreCase)&&x.expires==y.expires))
                    .Where(x=>x.expires==null||x.expires>now||RecentEnd(x,now))
                    .Select(item=>item with{uncertain=true}));
            }
        }
        return new(game,serial,cached&&result.Status=="ok"?"cached":result.Status,updated,Merge(items,now));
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
                return Current(slot,game,serial,recent,ms,true);
            if(slot.Recent==null)Restore(slot,game,ms);
            var sources=Sources(game);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            var replies=await Task.WhenAll(sources.Select(source=>Fetch(game,source,now,deadline.Token))).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var ok=replies.OfType<Snapshot>().ToArray();
            ms=time.GetUtcNow().ToUnixTimeMilliseconds();
            foreach(var update in ok)slot.Last[update.Source]=Replace(update,slot.Last.GetValueOrDefault(update.Source),ms);
            if(ok.Length>0)Store(slot,game);
            string status=ok.Length==0?"offline":ok.Length==sources.Length?"ok":"partial";
            slot.Recent=new(status,ms,ok.Select(x=>x.Source).ToArray());
            return Current(slot,game,serial,slot.Recent,ms,false);
        }
        finally{slot.Gate.Release();}
    }

    public void Dispose()=>network.Dispose();
}
