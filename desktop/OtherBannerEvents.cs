using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed partial class PublicContent
{
    // This is the CN public catalogue, not a player history endpoint. The
    // first line of each sc description carries its own server-time interval.
    private const string PlanetActivityUrl=
        "https://prod-gacha-public-cn-outer.hygxbgd.com/api/v1/gacha/public/activities?region=cn&lang=sc";
    private const string PlanetMoment=@"20[0-9]{2}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}";
    private static readonly Regex PlanetWindow=new(
        @"\A(?<from>"+PlanetMoment+@")\s+UTC\+8\s*[~～]\s*(?<to>"+PlanetMoment+@")(?:\s+UTC\+8)?\z",RegexOptions.None,Rx);
    private static readonly Regex PlanetBreak=new(@"(?:<br\s*/?>|\r?\n)\s*",RegexOptions.IgnoreCase,Rx);
    private static readonly Regex PlanetTitle=new(
        @"\A(?:「(?<name>[^「」<>\r\n]{1,36})」[、\s]*){1,8}(?:服饰套装|主题家具)",RegexOptions.None,Rx);

    internal static async Task<List<EventInfo>?> PlanetBanners(Product game,DateTime now,CancellationToken ct)
    {
        if(game.Key!="hyg"||game.Biz!="hyg_cn"||game!=Product.Find("hyg"))return [];
        try
        {
            var raw=await Http.GetStringAsync(PlanetActivityUrl,ct).ConfigureAwait(false);
            return ParsePlanetBanners(Fields.Parse(raw),now);
        }
        catch(Exception e) when(!ct.IsCancellationRequested &&
            e is HttpRequestException or IOException or TaskCanceledException or JsonException or RegexMatchTimeoutException)
        {return null;}
    }

    internal static List<EventInfo>? ParsePlanetBanners(JsonElement root,DateTime now)
    {
        if(root.Num("code")!=0||root.At("data").ValueKind!=JsonValueKind.Array)return null;
        List<EventInfo> rows=[];
        bool valid=false;
        foreach(var item in root.ArrayOf("data").Take(128))
        {
            if(item.Num("activity_id") is not >0||item.Str("base_pool_type") is not ("1" or "3"))continue;
            var entry=item.ArrayOf("contents").FirstOrDefault(e=>e.Str("language")=="sc");
            string name=entry.Str("activity_name").Trim(),body=entry.Str("content");
            if(!Eligible(name)||name.Length>36||name.IndexOfAny(['<','>','「','」','\r','\n'])>=0||
                body.Length is 0 or >160000)continue;
            var head=PlanetBreak.Split(body.Trim(),3);
            if(head.Length<2)continue;
            var match=PlanetWindow.Match(head[0].Trim());
            if(!match.Success||Date(match.Groups["from"].Value,false) is not DateTime from||
                Date(match.Groups["to"].Value,true) is not DateTime to||from>=to)continue;
            var intro=Plain(head[1]);
            if(!intro.Contains("「"+name+"」")||Exclude.IsMatch(intro)||
                !intro.Contains(item.Str("base_pool_type")=="1"?"星海唤舟":"奇兑"))continue;
            valid=true;
            if(!Visible(from,to,now))continue;
            if(intro.Length>190)intro=intro[..190]+"…";
            rows.Add(new(name,"星海唤舟",Stamp(from),Stamp(to),intro,null,feed:"banners"));
        }
        if(!valid&&root.At("data").GetArrayLength()>0)return null;
        return rows.DistinctBy(e=>(e.title,e.start,e.end)).OrderBy(e=>e.end,StringComparer.Ordinal).ToList();
    }

    internal List<EventInfo> ParsePlanetEvents(JsonElement data,DateTime now)
    {
        // One illustrated notice may announce two different sets. Keep each
        // title tied to its own notice, even when the catalogue is unavailable.
        var notices=data.ArrayOf("list").Take(160)
            .Where(x=>x.Str("content").Length is >0 and <=160000)
            .ToLookup(x=>Plain(x.Str("title")));
        List<EventInfo> result=[];
        foreach(var entry in ParseEvents(data,now))
        {
            var match=PlanetTitle.Match(entry.title);
            var candidates=notices[entry.title].Take(2).ToArray();
            if(entry.outside||!match.Success||candidates.Length!=1){result.Add(entry);continue;}
            var body=Plain(candidates[0].Str("content"));
            int end=body.IndexOf("活动时间",StringComparison.Ordinal);
            int start=body.IndexOf("星海唤舟",StringComparison.Ordinal);
            if(start<0||end<=start||Exclude.IsMatch(body)){result.Add(entry);continue;}
            if(start>0&&body[start-1]=='「')start--;
            var names=match.Groups["name"].Captures.Select(c=>c.Value).Distinct().ToArray();
            var intro=body[start..end].TrimEnd('⭐',' ');
            if(!names.All(n=>intro.Contains("「"+n+"」"))){result.Add(entry);continue;}
            if(intro.Length>190)intro=intro[..190]+"…";
            foreach(var name in names)result.Add(entry with {title=name,category="星海唤舟",text=intro});
        }
        return result;
    }

    internal static (List<EventInfo>? Notices,List<EventInfo>? Banners) MergePlanetEvents(
        List<EventInfo>? notices,List<EventInfo>? banners)
    {
        if(notices==null||banners==null)return (notices,banners);
        var remaining=notices.ToList();
        List<EventInfo> result=[];
        foreach(var pool in banners)
        {
            var matches=remaining.Where(e=>!e.outside&&e.category=="星海唤舟"&&e.title==pool.title&&
                string.CompareOrdinal(e.end,pool.start)>0&&string.CompareOrdinal(pool.end,e.start)>0).ToArray();
            if(matches.Length==0){result.Add(pool);continue;}
            var notice=matches[0];
            // Do not transfer artwork or times across reruns or discrepancies.
            if(matches.Length!=1||notice.end!=pool.end||!(notice.start==pool.start||
                notice.startNote=="公测开服后"&&notice.start[..10]==pool.start[..10]))continue;
            remaining.Remove(notice);
            result.Add(pool with {image=notice.image,link=notice.link});
        }
        return (remaining,result);
    }
}
