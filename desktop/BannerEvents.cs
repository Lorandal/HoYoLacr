using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed partial class PublicContent
{
    // The two official Chinese sites publish complete announcement bodies in these channels.
    internal static string? BannerUrl(string key)=>key switch
    {
        "hkrpg"=>"https://act-api-takumi-static.mihoyo.com/content_v2_user/app/1963de8dc19e461c/getContentList?iPageSize=30&iPage=1&iChanId=257&sLangKey=zh-cn",
        "nap"=>"https://api-takumi-static.mihoyo.com/content_v2_user/app/706fd13a87294881/getContentList?iPageSize=30&iPage=1&iChanId=279&sLangKey=zh-cn",
        _=>null
    };

    internal static bool BannerLink(string url)=>Regex.IsMatch(url,
        @"\Ahttps://(?:sr|zzz)\.mihoyo\.com/news/[1-9][0-9]{0,16}\z",RegexOptions.None,Rx);
    internal static bool BannerPicture(string url)=>Regex.IsMatch(url,
        @"\Ahttps://fastcdn\.mihoyo\.com/content-v2/(?:hkrpg|nap)/[1-9][0-9]{0,16}/[0-9a-f]{32}_[0-9]{1,21}\.(?:png|jpg|jpeg|webp)\z",RegexOptions.None,Rx);

    private static string? BannerCover(JsonElement row,string key,string id)
    {
        string ext=row.Str("sExt");
        if(ext.Length is 0 or >32768)return null;
        try
        {
            string url=Fields.Parse(ext).ArrayOf(key=="hkrpg"?"news-poster":"news-banner").FirstOrDefault().Str("url");
            if(url.StartsWith($"https://fastcdn.mihoyo.com/content-v2/{key}/{id}/",StringComparison.Ordinal)&&BannerPicture(url))
                return url;
        }
        catch(JsonException){ /* Cover metadata is optional. */ }
        return null;
    }

    // A single announcement may cover several pools. The article cover belongs
    // to its lead group. For a separate rerun, use only the illustration directly
    // above a matching character description, never a light cone or a rule image.
    private static string? WarpIllustration(JsonElement row,string id,string characters,string? title=null)
    {
        if (characters.Length==0 || characters.Contains('、')) return null;
        string html=row.Str("sContent");
        var images=Regex.Matches(html,"<img\\s+[^>]{0,600}?\\bsrc=\"(?<url>[^\"<>]{1,300})\"[^>]{0,600}>",RegexOptions.IgnoreCase,Rx);
        for(int i=0;i<images.Count && i<64;i++)
        {
            var image=images[i];
            var uri=image.Groups["url"].Value;
            if(!uri.StartsWith($"https://fastcdn.mihoyo.com/content-v2/hkrpg/{id}/",StringComparison.Ordinal) ||
                !BannerPicture(uri)) continue;
            int start=image.Index+image.Length;
            int end=i+1<images.Count ? images[i+1].Index : html.Length;
            string caption=Plain(html.Substring(start,Math.Min(1400,end-start))).Split('▌',2)[0];
            int marker=caption.IndexOf("角色活动跃迁期间",StringComparison.Ordinal);
            if(marker is <0 or >80||title!=null&&!caption[..marker].TrimEnd().EndsWith("「"+title+"」",StringComparison.Ordinal))continue;
            var name=WarpNames.Match(caption,marker,Math.Min(160,caption.Length-marker));
            if(name.Success && name.Groups["kind"].Value=="角色" && name.Groups["name"].Captures.Count==1 &&
                name.Groups["name"].Value.Split(['(','（'],2)[0].Trim()==characters) return uri;
        }
        return null;
    }

    private const string BannerVersion=@"[0-9]{1,2}\.[0-9]{1,2}";
    private static readonly Regex BannerTitle=new(@"\A(?<version>"+BannerVersion+@")\s*版本\s*(?<kind>活动跃迁|限时频段)(?:[（(](?:其[一二三四]|[上中下]期)[）)])?\z",RegexOptions.None,Rx);
    private static readonly Regex BannerRelease=new(@"\A(?<version>"+BannerVersion+@")\s*版本.{0,38}更新(?:公告|说明)\z",RegexOptions.None,Rx);
    private static readonly Regex WarpPreview=new(
        @"\A(?:(?<version>"+BannerVersion+@")\s*版本|【(?<version>"+BannerVersion+@")】)\s*"+
        @"(?:预下载\s*[&＆]\s*)?更新(?:维护)?预告(?:\s*[&＆]\s*预下载)?\z",RegexOptions.None,Rx);
    private static readonly Regex WarpAnchor=new(
        """<a(?:\s+(?<attr>[a-z0-9_:-]+)\s*=\s*(?:"(?<value>[^"<>]*)"|'(?<value>[^'<>]*)'))+\s*>""",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Rx);
    private const string WarpParameter=@"[a-z][a-z0-9_]{0,47}=[A-Za-z0-9_.-]{1,96}";
    // The 4.3 and 4.4 topics have no "version" in the key. Never infer a
    // release from this opaque name or pass any of the tracking parameters on.
    private static readonly Regex WarpAddress=new(
        @"\Ahttps://act\.mihoyo\.com/puzzle/hkrpg/(?<key>e[0-9]{7,8}[A-Za-z][A-Za-z0-9_]{0,54})/index\.html\?"+
        @"(?<query>"+WarpParameter+@"(?:&"+WarpParameter+@"){0,15})\z",RegexOptions.None,Rx);
    private const string CompleteDate=@"(?![0-9:：]|\s*[0-9]{1,2}[:：时])";
    private static readonly Regex BannerUpdateTime=new(@"更新(?:开始)?时间[】〓：:\s]*(?<day>"+DatePattern+@")"+CompleteDate,RegexOptions.None,Rx);
    private static readonly Regex BannerWindow=new(
        @"\A(?:(?:(?<day>20[0-9]{2}[/年-][0-9]{1,2}[/月-][0-9]{1,2}日?)\s*)?(?<version>"+BannerVersion+@")\s*版本更新后|(?<start>"+DatePattern+@"))"+
        @"\s*(?:~|～|—|-|至|到)\s*(?<end>"+DatePattern+@")"+CompleteDate,RegexOptions.None,Rx);
    private static readonly Regex WarpNames=new(@"5\s*星(?<kind>角色|光锥)\s*(?:「(?<name>[^「」]{1,60})」[、\s]*){1,8}",RegexOptions.None,Rx);
    private static readonly Regex SignalNames=new(@"S\s*级(?<kind>代理人|音擎)\s*(?:\[(?<name>[^\[\]]{1,60})\][、\s]*){1,8}",RegexOptions.None,Rx);
    private static readonly Regex SignalWindowStart=new(
        @"(?<![0-9])(?="+DatePattern+@"\s*(?:~|～|—|-|至|到)\s*"+DatePattern+@"\s*活动期间，限定S\s*级(?:代理人|音擎))",RegexOptions.None,Rx);

    private static string BannerNames(MatchCollection groups,string kind)=>string.Join('、',groups
        .Where(m=>m.Groups["kind"].Value==kind).SelectMany(m=>m.Groups["name"].Captures)
        .Select(c=>c.Value.Split(['(','（'],2)[0].Trim()).Where(s=>s.Length is >0 and <=35).Distinct().Take(5));

    internal static (string Key,string Version)? WarpTopic(JsonElement cms,List<EventInfo> events)
    {
        const string site="https://sr.mihoyo.com/news/";
        try
        {
            if(cms.At("list") is not {ValueKind:JsonValueKind.Array} list||list.GetArrayLength()>30)return null;
            var rows=list.EnumerateArray().Where(r=>r.ArrayOf("sChanId").Any(c=>
                c.ValueKind==JsonValueKind.String&&c.GetString()=="257")).ToArray();
            var articles=rows.ToLookup(r=>site+r.Str("iInfoId"),StringComparer.Ordinal);
            // WarpCards can replace a group title with individual pool names.
            // All displayed CMS cards must still point to one release.
            string? version=null;
            foreach(var row in events)
            {
                if(row.outside||row.feed!="banners"||row.category!="跃迁"||row.link is not {} link||
                    !link.StartsWith(site,StringComparison.Ordinal))continue;
                if(!BannerLink(link)||articles[link].Count()!=1)return null;
                var title=BannerTitle.Match(Plain(articles[link].Single().Str("sTitle")));
                if(!title.Success||title.Groups["kind"].Value!="活动跃迁")return null;
                var current=title.Groups["version"].Value;
                if(version!=null&&version!=current)return null;
                version=current;
            }
            if(version==null)return null;
            var previews=rows.Where(r=>WarpPreview.Match(Plain(r.Str("sTitle"))).Groups["version"].Value==version).ToArray();
            if(previews.Length!=1)return null;
            var preview=previews[0];
            string url=site+preview.Str("iInfoId"),html=preview.Str("sContent");
            if(!BannerLink(url)||articles[url].Count()!=1||html.Length is 0 or >160000)return null;
            string? key=null;
            foreach(Match anchor in WarpAnchor.Matches(html))
            {
                var names=anchor.Groups["attr"].Captures;
                var values=anchor.Groups["value"].Captures;
                string? href=null;
                for(int i=0;i<names.Count;i++)
                {
                    if(!names[i].Value.Equals("href",StringComparison.OrdinalIgnoreCase))continue;
                    if(href!=null)return null;
                    href=WebUtility.HtmlDecode(values[i].Value);
                }
                if(href==null||!href.StartsWith("https://act.mihoyo.com/puzzle/hkrpg/",StringComparison.Ordinal))continue;
                var topic=WarpAddress.Match(href);
                if(!topic.Success)return null;
                var query=topic.Groups["query"].Value.Split('&');
                if(!query.Contains("game_biz=hkrpg_cn")||query.Count(p=>p.StartsWith("game_biz=",StringComparison.Ordinal))!=1)
                    return null;
                var candidate=topic.Groups["key"].Value;
                if(key!=null&&key!=candidate)return null;
                key=candidate;
            }
            return key==null?null:(key,version);
        }
        catch(RegexMatchTimeoutException){return null;}
    }

    internal List<EventInfo> ParseBannerEvents(Product game,JsonElement data,DateTime today)
    {
        if(BannerUrl(game.Key)==null||game.Biz!=game.Key+"_cn")return [];
        bool rail=game.Key=="hkrpg";
        string channel=rail?"257":"279", site=rail?"https://sr.mihoyo.com/news/":"https://zzz.mihoyo.com/news/";
        var rows=data.ArrayOf("list").Take(30)
            .Where(e=>e.ArrayOf("sChanId").Any(c=>c.ValueKind==JsonValueKind.String&&c.GetString()==channel))
            .Select(e=>(Entry:e,Id:e.Str("iInfoId"),Title:Plain(e.Str("sTitle")),Html:e.Str("sContent"),Posted:Date(e.Str("dtStartTime"),false)))
            .Where(r=>BannerLink(site+r.Id)&&Eligible(r.Title)&&r.Html.Length is >0 and <=160000&&(r.Posted==null||r.Posted<=today))
            .Where(r=>BannerTitle.IsMatch(r.Title)||BannerRelease.IsMatch(r.Title))
            .Select(r=>(r.Entry,r.Id,r.Title,Body:Plain(r.Html),r.Posted)).ToArray();

        // The web publication date is never the opening date. Resolve "版本更新后"
        // only from an unambiguous update notice for the very same release.
        var days=new HashSet<(string Version,DateTime Day)>();
        foreach(var row in rows)
        {
            var update=BannerRelease.Match(row.Title);
            if(!update.Success)continue;
            var mark=BannerUpdateTime.Match(row.Body);
            if(mark.Success&&Date(mark.Groups["day"].Value,false) is DateTime start&&start<=today)
                days.Add((update.Groups["version"].Value,start.Date));
        }
        var releases=days.ToLookup(d=>d.Version,d=>d.Day);
        var labels=new Regex((rail?"跃迁时间":"调频活动时间")+@"\s*为?[：:\s]*",RegexOptions.None,Rx);
        var seen=new HashSet<(string Version,string Names,DateTime Start,DateTime End)>();
        List<EventInfo> result=[];
        foreach(var row in rows.OrderBy(r=>r.Posted))
        {
            var title=BannerTitle.Match(row.Title);
            if(!title.Success||title.Groups["kind"].Value!=(rail?"活动跃迁":"限时频段")||Exclude.IsMatch(row.Body)||row.Body.Contains("测试"))continue;
            string version=title.Groups["version"].Value;
            // One announcement may give several distinct end dates. Do not pick
            // up the trial stages or redemption windows repeated after the intro.
            string intro=row.Body.Split('▌',2)[0];
            var matches=labels.Matches(intro);
            // Some ZZZ notices put each interval directly before its S-rank names.
            // Stop at the footnotes, where the trial stages can repeat these dates.
            if(!rail&&matches.Count==0&&intro.Contains("调频活动包含如下内容"))
            {
                intro=intro.Split('※',2)[0];
                matches=SignalWindowStart.Matches(intro);
            }
            for(int i=0;i<matches.Count&&i<8;i++)
            {
                var label=matches[i];
                int at=label.Index+label.Length;
                var window=BannerWindow.Match(intro.Substring(at,Math.Min(128,intro.Length-at)));
                if(!window.Success)continue;
                string? note=null;
                DateTime? begin;
                if(window.Groups["version"].Success)
                {
                    if(version!=window.Groups["version"].Value)continue;
                    var known=releases[version].ToArray();
                    if(known.Length>1)continue;
                    if(window.Groups["day"].Success)
                    {
                        begin=Date(window.Groups["day"].Value,false);
                        if(known.Length==1&&begin!=known[0])continue;
                    }
                    else if(known.Length==1)begin=known[0];
                    else continue;
                    note=version+"版本更新后";
                }
                else begin=Date(window.Groups["start"].Value,false);
                if(begin is not DateTime from||Date(window.Groups["end"].Value,true) is not DateTime to||!Visible(from,to,today))continue;
                int left=rail?(i==0?0:matches[i-1].Index+matches[i-1].Length):at+window.Length;
                int right=rail?label.Index:(i+1<matches.Count?matches[i+1].Index:intro.Length);
                if(right<left)continue;
                var groups=(rail?WarpNames:SignalNames).Matches(intro[left..right]);
                string characters=BannerNames(groups,rail?"角色":"代理人");
                string kind=rail?"光锥":"音擎";
                string gear=BannerNames(groups,kind);
                if(!seen.Add((version,characters,from,to)))continue;
                string display=characters.Length==0?row.Title:row.Title+" · "+characters;
                string summary=gear.Length>0?kind+" · "+gear:(rail?"跃迁时间为":"调频活动时间为")+window.Value;
                string? picture=i==0&&(rail||matches.Count==1)?BannerCover(row.Entry,game.Key,row.Id):null;
                if(rail && picture==null)picture=WarpIllustration(row.Entry,row.Id,characters);
                if(picture!=null)allowed[picture]=1;
                result.Add(new(display,rail?"跃迁":"调频",Stamp(from),Stamp(to),summary,picture,false,site+row.Id,note));
            }
        }
        return result.OrderBy(e=>e.end,StringComparer.Ordinal).Take(56).ToList();
    }
}
