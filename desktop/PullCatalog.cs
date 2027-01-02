using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed record Pull(string Id,string Time,string Pool,string Rank,string Name,string Item,string Category,
    string Schedule,string Quantity="1", bool? Target=null);

internal sealed record PullBook(string Game,string Uid,string Language,Pull[] Rows,string Region="");
internal sealed record PoolFact(string Type,string Begin,string End,int[] Ups);

internal sealed class PullCatalog
{
    private static readonly Lazy<PullCatalog> instance=new(()=>new());
    internal static PullCatalog Shared=>instance.Value;
    private readonly Dictionary<(string,string),(string Rank,string Name)> items=new();
    private readonly Dictionary<string,string> genshinIds=new(StringComparer.Ordinal);
    private readonly Dictionary<(string,string),PoolFact[]> schedules=new();

    // Event-exclusive characters seen on the second banner through 7.3 phase I.
    // An UP entry alone does not prove exclusivity. Leave new IDs unclassified
    // for merged imports until their event notice confirms limited availability.
    private static readonly HashSet<int> LimitedOnSecondBanner=
    [
        10000002,10000022,10000026,10000029,10000030,10000033,10000037,10000038,
        10000046,10000047,10000049,10000051,10000052,10000054,10000057,10000058,
        10000060,10000063,10000066,10000070,10000071,10000073,10000075,10000078,
        10000082,10000084,10000086,10000087,10000089,10000091,10000093,10000094,
        10000095,10000096,10000098,10000099,10000103,10000104,10000106,10000107,
        10000112,10000116,10000120,10000122,10000123,10000130,10000140,10000147
    ];

    private PullCatalog()
    {
        using var stream=typeof(PullCatalog).Assembly.GetManifestResourceStream("app.banners")
            ??throw new InvalidDataException("缺少卡池资料");
        using var data=JsonDocument.Parse(stream);
        foreach(var game in data.RootElement.EnumerateObject())
        {
            foreach(var value in game.Value.GetProperty("items").EnumerateObject())
            {
                string id=value.Name,name=value.Value[1].GetString()!;
                items.Add((game.Name,id),(value.Value[0].GetRawText(),name));
                if(game.Name=="hk4e"&&name.Length>0)genshinIds.TryAdd(name,id);
            }
            var facts=game.Value.GetProperty("banners").EnumerateArray().Select(b=>new PoolFact(
                b.GetProperty("type").GetString()!,b.GetProperty("begin").GetString()!,
                b.GetProperty("end").GetString()!,b.GetProperty("ups").EnumerateArray().Select(i=>i.GetInt32()).ToArray()));
            foreach(var pool in facts.GroupBy(x=>x.Type))schedules.Add((game.Name,pool.Key),pool.OrderByDescending(x=>x.Begin).ToArray());
        }
    }

    internal Pull Complete(string game,Pull p)
    {
        if(game=="hk4e"&&p.Item==""&&genshinIds.TryGetValue(p.Name,out var id))p=p with {Item=id};
        if(items.TryGetValue((game,p.Item),out var info))
            p=p with {Name=p.Name==""?info.Name:p.Name, Rank=p.Rank==""?info.Rank:p.Rank};
        return p;
    }

    private static string? BannerRelease(PoolFact[] banners,string time,int item)
    {
        bool covered=false;
        foreach(var b in banners)
        {
            if(string.CompareOrdinal(time,b.Begin)<0||string.CompareOrdinal(time,b.End)>0)continue;
            covered=true;
            if(b.Ups.Contains(item))return "1";
            if(b.Ups.Contains(-item))return "2";
        }
        return covered?"0":null;
    }

    // "1" and "2" mean debut and rerun. "0" is a known non-featured result.
    internal string? Release(string game,Pull p)
    {
        if(!int.TryParse(p.Item,NumberStyles.None,CultureInfo.InvariantCulture,out int item)||item<=0
            ||!items.TryGetValue((game,p.Item),out var info)||!schedules.TryGetValue((game,p.Pool),out var banners))return null;
        var direct=BannerRelease(banners,p.Time,item);
        // Some backups keep only the shared 301 group. Resolve the display
        // without changing the source pool used for merging and re-export.
        if(direct!="0"||game!="hk4e"||p.Pool!="301"||!schedules.TryGetValue((game,"400"),out var second))return direct;
        var alternate=BannerRelease(second,p.Time,item);
        if(alternate is not ("1" or "2"))return direct;
        if(!LimitedOnSecondBanner.Contains(item)||info.Rank!="5"||p.Rank!="5"||
            genshinIds.TryGetValue(p.Name,out var named)&&named!=p.Item)return null;
        return alternate;
    }

    internal static readonly Dictionary<string,string[][]> Pools=new()
    {
        ["hk4e"]=[["301","400"],["302"],["200"],["100"],["500"]],
        ["hkrpg"]=[["11"],["12"],["1"],["2"],["21"],["22"]],
        ["nap"]=[["2"],["3"],["1"],["5"],["102"],["103"]],
        ["beyond"]=[["1000"],["2000","20011","20021"],["20012","20022"]],
        // Historical LACR categories have no activity ID. Keep those records
        // separate instead of guessing which current activity they came from.
        ["hyg"]=[["outfit"],["furniture"],["300001"],["300002"],["300003"],["300004"],["300005"],["300006"]],
        ["bh3"]=[["character"],["equipment"],["other"]]
    };

    internal static bool Supports(string game,string pool)=>Pools.TryGetValue(game,out var types)&&types.Any(t=>t.Contains(pool));
    internal static bool Official(string game,string uid)=>game switch
    {
        "hk4e" or "hkrpg" or "beyond"=>Regex.IsMatch(uid,@"\A[1-3][0-9]{8}\z"),
        "nap"=>Regex.IsMatch(uid,@"\A[1-4][0-9]{7,9}\z"),
        "hyg" or "bh3"=>Regex.IsMatch(uid,@"\A[1-9][0-9]{5,10}\z"),
        _=>false
    };
    internal static bool IsRare(string game,int pool,Pull p)=>game switch
    {
        "nap"=>p.Rank=="4",
        "beyond"=>pool==0?p.Rank=="4":p.Rank=="5",
        "hyg"=>true,
        "bh3"=>p.Target==true,
        _=>p.Rank=="5"
    };

    internal static object Summary(PullBook book,int index)
    {
        var game=book.Game;
        var mapping=Pools[game];
        var gaps=new SortedSet<int>();
        var pools=mapping.Select((types,i)=>{
            int pending=0,missing=0,total=0;
            int unknownTarget=game=="bh3"?book.Rows.Count(p=>p.Target==null&&types.Contains(p.Pool)):0;
            bool allDrops=unknownTarget>0||game=="bh3"&&i==2;
            var hits=new List<object>();
            foreach(var p in book.Rows)
            {
                if(!types.Contains(p.Pool)) continue;
                total++;
                if(game!="beyond"||i<2)
                    gaps.Add(DateOnly.ParseExact(p.Time.AsSpan(0,10),"yyyy-MM-dd",CultureInfo.InvariantCulture).DayNumber);
                pending++;
                if(p.Rank==""&&game is not ("bh3" or "hyg")){missing++;continue;}
                if(!allDrops&&!IsRare(game,i,p))continue;
                string name=p.Name!=""?p.Name:"#"+p.Item;
                if(allDrops)
                {
                    // Self-service history names the reward but may omit any
                    // target flag. Show the whole pool without inventing hits.
                    hits.Add(new{name,category=p.Category,pool=p.Pool,day=p.Time,quantity=p.Quantity,target=p.Target});
                    if(p.Target==true)pending=0;
                    continue;
                }
                var release=Shared.Release(game,p);
                bool? up=release==null?null:release!="0";
                var art=Artwork.Shared.Lookup(game,p,visible:false);
                if(game=="hyg")
                    hits.Add(new{name,item=p.Item,category=p.Category,rank=p.Rank,art,pulls=pending,day=p.Time,
                        up,release,pool=p.Pool,quantity=p.Quantity});
                else
                    hits.Add(new{name,item=p.Item,category=p.Category,rank=p.Rank,art,pulls=pending,day=p.Time,up,release});
                pending=0;
            }
            hits.Reverse();
            if(game=="bh3")return (object)new{pending,total,missing,hits,complete=missing==0,knownStart=false,unknownTarget};
            return new{pending,total,missing,hits,complete=missing==0,knownStart=false};
        }).ToArray();
        int? longest=gaps.Count<2?null:gaps.Zip(gaps.Skip(1),(first,next)=>next-first-1).Max();
        var exports=PullExchange.Formats(game).ToDictionary(f=>f,f=>book.Rows.Count(p=>PullExchange.CanExport(game,f,p)));
        // An interchange file can include every draw but omit local metadata.
        var extraFields=book.Region!=""||game=="hk4e"&&book.Rows.Any(p=>p.Schedule!="");
        return new{key=game,uid=book.Uid,index,pools,longest,exports,extraFields,total=book.Rows.Length};
    }
}
