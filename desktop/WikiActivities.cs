using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed partial class PublicContent
{
    internal async Task<List<EventInfo>?> WikiActivities(Product game,DateTime now,CancellationToken ct)
    {
        if(Product.Find(game.Key)!=game||game.Key is not ("nap" or "hk4e"))return [];
        string app=game.Key=="nap"?"zzz_wiki":"ys_obc";
        using var optional=CancellationTokenSource.CreateLinkedTokenSource(ct);
        optional.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var data=await Get($"https://act-api-takumi-static.mihoyo.com/common/blackboard/{app}/v1/home/position?app_sn={app}",
                optional.Token).ConfigureAwait(false);
            return data.At("list").ValueKind==JsonValueKind.Array?ParseWikiActivities(game,data,now):null;
        }
        catch(Exception ex) when(!ct.IsCancellationRequested&&ex is HttpRequestException or IOException or
            OperationCanceledException or JsonException or InvalidDataException or RegexMatchTimeoutException){return null;}
    }

    private static bool ActivityArticle(string key,string? url)=>url is {Length:>0 and <=96}&&
        url.StartsWith(key=="nap"?"https://www.miyoushe.com/zzz/article/":"https://www.miyoushe.com/ys/article/",StringComparison.Ordinal)&&
        Link.IsMatch(url)&&url.All(char.IsAscii);
    private static string? ActivityImage(string key,string? url)=>url!=null&&WikiImage(url)&&
        url.StartsWith(key=="nap"?"https://act-upload.mihoyo.com/nap-obc-indep/":"https://act-upload.mihoyo.com/ys-obc/",StringComparison.Ordinal)
        ?url:null;

    // The home cards only supply an expiry. create_time is the editor's timestamp,
    // which can fall on either side of the actual opening day.
    internal List<EventInfo> ParseWikiActivities(Product game,JsonElement data,DateTime now)
    {
        if(Product.Find(game.Key)!=game||game.Key is not ("nap" or "hk4e"))return [];
        bool nap=game.Key=="nap";
        var cards=data.ArrayOf("list").Take(32).Where(x=>x.Num("id")==(nap?13:48))
            .SelectMany(x=>x.ArrayOf("children").Take(32)).Where(x=>x.Num("id")==(nap?14:52))
            .SelectMany(x=>x.ArrayOf("children").Take(32))
            .Where(x=>x.Num("id")==(nap?16:53)&&x.Str("name")==(nap?"活动日历":"近期活动"))
            .SelectMany(x=>x.ArrayOf("list")).Take(64);
        List<EventInfo> result=[];
        foreach(var card in cards)
        {
            string title=card.Str("title").Trim(),url=card.Str("url"),icon=card.Str("icon");
            if(card.Num("type")!=2||!Eligible(title)||title.Contains('<')||title.Contains('>')||title.Any(char.IsControl)||
                !ActivityArticle(game.Key,url)||!long.TryParse(card.Str("end_time"),NumberStyles.None,CultureInfo.InvariantCulture,out long ms)||
                ms is <946684800000 or >=4102444800000)continue;
            var finish=DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.AddHours(8);
            if(finish<now.Date.AddDays(-4)||finish>=now.Date.AddDays(199))continue;
            result.Add(new(title,"","",Stamp(finish),"",ActivityImage(game.Key,icon),link:url));
        }
        return result.Distinct().ToList();
    }

    private static string ActivityName(string title)=>Regex.Replace(title,@"(?<=」)活动(?:说明)?\z","",RegexOptions.None,Rx);

    internal List<EventInfo>? MergeWikiActivities(string key,List<EventInfo>? ann,List<EventInfo>? wiki)
    {
        if(key is not ("nap" or "hk4e")||ann is not {Count:>0}||wiki is not {Count:>0})return ann;
        // Announcements ending at HH:mm are stored with :59, while wiki entries
        // usually use :00 for that same last minute.
        static string Minute(string time)=>time.Length==25&&time[16..] is ":00+08:00" or ":59+08:00"?time[..16]:time;
        static (string,string) MatchKey(EventInfo e)=>(ActivityName(e.title),Minute(e.end));
        var cards=wiki.Where(e=>ActivityArticle(key,e.link)).ToLookup(MatchKey);
        var counts=ann.Where(e=>!e.outside).ToLookup(MatchKey);
        return ann.Select(e=>
        {
            if(e.outside||e.category!="限时活动")return e;
            var k=MatchKey(e);
            var matches=cards[k];
            if(matches.Count()!=1||counts[k].Count()!=1)return e;
            var card=matches.First();
            string? image=ActivityImage(key,card.image);
            if(e.image==null&&image!=null)allowed[image]=1;
            return e with{image=e.image??image,link=e.link??card.link};
        }).ToList();
    }

    // The same CMS response used for signal searches sometimes carries an
    // activity that has already disappeared from the in-game announcements.
    internal List<EventInfo>? MergeWikiActivityCms(Product game,List<EventInfo>? ann,JsonElement data,DateTime now)
    {
        if(ann==null||game!=Product.Find("nap"))return ann;
        var rows=data.ArrayOf("list").Take(30)
            .Where(r=>r.Str("sTitle").Length<=1024&&r.ArrayOf("sChanId").Any(c=>c.ValueKind==JsonValueKind.String&&c.GetString()=="279"))
            .Select(r=>(Entry:r,Title:Plain(r.Str("sTitle")),Id:r.Str("iInfoId"),Body:r.Str("sContent"),Posted:r.Str("dtStartTime")))
            .Where(r=>BannerLink("https://zzz.mihoyo.com/news/"+r.Id)&&Eligible(r.Title)&&r.Body.Length is >0 and <=160000&&
                (r.Posted.Length==0||Date(r.Posted,false)<=now)).ToArray();
        var releases=rows.Where(r=>BannerRelease.IsMatch(r.Title))
            .Select(r=>(Version:BannerRelease.Match(r.Title),Time:BannerUpdateTime.Match(Plain(r.Body))))
            .Where(x=>x.Time.Success)
            .Select(x=>(Version:x.Version.Groups["version"].Value,Day:Date(x.Time.Groups["day"].Value,false)?.Date))
            .Where(x=>x.Day<=now).Distinct().ToLookup(x=>x.Version,x=>x.Day);
        List<EventInfo> result=[..ann];
        foreach(var row in rows)
        {
            if(!Regex.IsMatch(row.Title,@"\A「[^「」]{1,96}」活动说明\z",RegexOptions.None,Rx)||CommunityTitle.IsMatch(row.Title))continue;
            string body=Plain(row.Body);
            var window=Regex.Match(body,@"【活动时间】\s*"+Times+CompleteDate,RegexOptions.None,Rx);
            if(!window.Success||Exclude.IsMatch(body)||body.Contains("测试"))continue;
            string? note=null;
            DateTime? begin=Date(window.Groups["begin"].Value,false);
            if(window.Groups["version"].Success)
            {
                var dates=releases[window.Groups["version"].Value];
                if(dates.Count()!=1)continue;
                begin=dates.First();
                note=window.Groups["begin"].Value;
            }
            if(begin is not DateTime from||Date(window.Groups["end"].Value,true) is not DateTime to||!Visible(from,to,now))continue;
            string start=Stamp(from),end=Stamp(to),link="https://zzz.mihoyo.com/news/"+row.Id;
            int overlap=result.FindIndex(e=>!e.outside&&ActivityName(e.title)==ActivityName(row.Title)&&
                string.CompareOrdinal(e.start,end)<0&&string.CompareOrdinal(start,e.end)<0);
            if(overlap>=0&&(result[overlap].start!=start||result[overlap].end!=end))continue;
            string? picture=BannerCover(row.Entry,"nap",row.Id);
            if(picture!=null)allowed[picture]=1;
            if(overlap>=0)
            {
                var original=result[overlap];
                result[overlap]=original with{image=original.image??picture,link=original.link??link};
            }
            else result.Add(new(row.Title,EventKind(row.Title,false),start,end,
                body[window.Index..Math.Min(body.Length,window.Index+window.Length+156)],picture,false,link,note));
        }
        return result;
    }
}
