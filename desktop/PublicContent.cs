using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal static class Fields
{
    internal static JsonElement At(this JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var child) ? child : default;
    internal static string Str(this JsonElement e, string key)
    {
        var field=e.At(key);
        return field.ValueKind is JsonValueKind.Number or JsonValueKind.String ? field.ToString() : "";
    }
    internal static int? Num(this JsonElement e, string key) => int.TryParse(e.Str(key),out var n) ? n : null;
    internal static bool Yes(this JsonElement e, string key) => e.At(key).ValueKind==JsonValueKind.True;
    internal static IEnumerable<JsonElement> ArrayOf(this JsonElement e, string key) =>
        e.At(key) is {ValueKind:JsonValueKind.Array} items ? items.EnumerateArray() : [];
    internal static JsonElement Parse(string data)
    {
        using var doc=JsonDocument.Parse(data,new JsonDocumentOptions{MaxDepth=32});
        return doc.RootElement.Clone();
    }
}

internal sealed record Edition(string? image=null, string? theme=null, string? url=null, bool? baked=null, string? choice=null);
internal sealed record Headline(string title, string link, string date);
internal sealed record Banner(string url,string link);
internal sealed record Bulletin(List<Headline>[] groups,List<Banner> pictures);
internal sealed record EventUnit(string item,string name,string category,string? art);
internal sealed record EventInfo(string title, string category, string start, string end, string text, string? image,
    bool outside=false,string? link=null,string? startNote=null,string feed="game",EventUnit[]? lineup=null,string? backupImage=null);
internal sealed record EventPage(List<EventInfo> events,bool gameOffline,bool communityOffline,bool bannersOffline);

internal sealed partial class PublicContent
{
    internal const string Cdn="https://launcher-webstatic.mihoyo.com";
    internal const string EventCdn="https://sdk-webstatic.mihoyo.com";
    private const string Api="https://hyp-api.mihoyo.com/hyp/hyp-connect/api/";
    private const string Query="?launcher_id=jGHBHlcOq1&language=zh-cn";
    private static TimeSpan Rx => TimeSpan.FromMilliseconds(190);
    private static readonly Regex Exclude=new(@"保密|测试服|测试招募|开发服|招募测试|封闭测试|内测|体验服|先行服|先锋服|beta|_test\b|测试资格",RegexOptions.IgnoreCase,Rx);
    private static readonly Regex Link=new(@"\Ahttps://www\.miyoushe\.com/(?:ys|sr|zzz|planet|bh3)/article/\d{1,17}/?\z",RegexOptions.None,Rx);
    private static readonly HttpClient Http=new(new HttpClientHandler{
        AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false,
        AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
    }){Timeout=TimeSpan.FromSeconds(8),MaxResponseContentBufferSize=3*1024*1024};
    private readonly ConcurrentDictionary<string,byte> allowed=new(StringComparer.Ordinal);
    private readonly SemaphoreSlim backgroundGate=new(1);
    private JsonElement background;
    private string? groupArt;
    private long backgroundTime;
    internal bool Available(string uri) => allowed.ContainsKey(uri);

    internal static bool Image(string uri) =>
        (uri.StartsWith(Cdn+"/launcher-public/",StringComparison.Ordinal)||uri.StartsWith(EventCdn+"/upload/ann/",StringComparison.Ordinal))
        && Regex.IsMatch(uri,@"\Ahttps://[a-z.-]+/[\w/-]{1,220}\.(?:jpg|png|webp|jpeg)\z",RegexOptions.IgnoreCase,Rx);
    internal static bool Video(string uri) => uri.StartsWith(Cdn+"/launcher-public/",StringComparison.Ordinal)
        && Regex.IsMatch(uri,@"\Ahttps://[a-z.-]+/launcher-public/\d{4}/\d\d/\d\d/[a-f0-9]{32}_\d{1,21}\.webm\z",RegexOptions.None,Rx);

    private static async Task<JsonElement> Get(string uri,CancellationToken ct)
    {
        string json=await Http.GetStringAsync(uri,ct).ConfigureAwait(false);
        var root=Fields.Parse(json);
        if(root.Num("retcode")!=0)throw new InvalidDataException();
        return root.At("data");
    }

    internal Bulletin? ParseNews(Product game,JsonElement data)
    {
        var content=data.At("content");
        if(content.At("game").Str("biz")!=game.Biz||content.At("game").Str("id")!=game.Id)return null;
        var groups=new[]{new List<Headline>(),new List<Headline>(),new List<Headline>()};
        var pictures=new List<Banner>();
        string path=$"https://www.miyoushe.com/{ArticleGame(game)}/article/";
        bool Article(string url)=>url.StartsWith(path,StringComparison.Ordinal)&&Link.IsMatch(url);
        var posts=content.ArrayOf("posts").Take(60).ToArray();
        var banners=content.ArrayOf("banners").Take(16).ToArray();
        var blocked=posts.Where(p=>Exclude.IsMatch(p.Str("title"))).Select(p=>p.Str("link").TrimEnd('/'))
            .Concat(banners.Where(b=>Exclude.IsMatch(b.Str("title"))||Exclude.IsMatch(b.At("image").Str("title")))
                .Select(b=>b.At("image").Str("link").TrimEnd('/'))).ToHashSet(StringComparer.Ordinal);
        foreach(var post in posts)
        {
            int tab=post.Str("type") switch{"POST_TYPE_ACTIVITY"=>0,"POST_TYPE_ANNOUNCE"=>1,"POST_TYPE_INFO"=>2,_=>-1};
            var title=post.Str("title").Trim();
            var link=post.Str("link");
            string date=post.Str("date");
            if(tab<0||groups[tab].Count>=6||!Article(link)||title.Length is 0 or > 180||blocked.Contains(link.TrimEnd('/'))
                ||!Regex.IsMatch(date,@"\A\d\d?/\d\d?\z"))continue;
            groups[tab].Add(new(title,link,date));
        }
        if(!groups.Any(g=>g.Count>0))return null;
        foreach(var item in banners)
        {
            var banner=item.At("image");
            string url=banner.Str("url"),link=banner.Str("link");
            if(!Image(url)||!Article(link)||blocked.Contains(link.TrimEnd('/'))||pictures.Any(p=>p.url==url))continue;
            pictures.Add(new(url,link));allowed[url]=1;
            if(pictures.Count>=6)break;
        }
        return new(groups,pictures);
    }

    internal async Task<Bulletin?> News(Product game,CancellationToken ct) =>
        ParseNews(game,await Get(Api+"getGameContent"+Query+"&game_id="+game.Id,ct).ConfigureAwait(false));

    internal static bool OnlyVideo(ReadOnlySpan<byte> header)
    {
        if(header.Length<32||!header.StartsWith([ (byte)0x1a, (byte)0x45, (byte)0xdf, (byte)0xa3 ]))return false;
        int offset=header.LastIndexOf([(byte)0x16,(byte)0x54,(byte)0xae,(byte)0x6b]);
        if(offset<0)return false;
        header=header[(offset+4)..];
        static int Number(ref ReadOnlySpan<byte> span,bool id)
        {
            if(span.IsEmpty||span[0]==0)return -1;
            int mask=128,count=1;
            while((span[0]&mask)==0){mask>>=1;count++;}
            // Matroska can reserve eight bytes for a tiny TrackEntry length.
            if(count>(id?4:8)||count>span.Length)return -1;
            long result=id?span[0]:span[0]&(mask-1);
            for(int i=1;i<count;i++)result=result*256+span[i];
            span=span[count..];
            return result<=int.MaxValue?(int)result:-1;
        }
        int size=Number(ref header,false);
        if(size<1||size>header.Length)return false;
        var tracks=header[..size];
        int videos=0;
        while(!tracks.IsEmpty)
        {
            int id=Number(ref tracks,true),n=Number(ref tracks,false);
            if(id<0||n<0||n>tracks.Length)return false;
            var track=tracks[..n];tracks=tracks[n..];
            if(id is 0xbf or 0xec)continue;
            if(id!=0xae)return false;
            bool video=false,codec=false;
            while(!track.IsEmpty)
            {
                int field=Number(ref track,true),len=Number(ref track,false);
                if(field<0||len<0||len>track.Length)return false;
                var bytes=track[..len];track=track[len..];
                if(field==0x83){if(len!=1||bytes[0]!=1)return false;video=true;}
                if(field==0x86)codec=bytes.SequenceEqual("V_VP9"u8)||bytes.SequenceEqual("V_VP8"u8)||bytes.SequenceEqual("V_AV1"u8);
                if(field==0xe1)return false;
            }
            if(!video||!codec)return false;
            videos++;
        }
        return videos==1;
    }

    internal async Task<Edition> Wallpaper(Product game,CancellationToken ct)
        => DefaultBackground(await Backgrounds(game,ct).ConfigureAwait(false));

    internal static Edition DefaultBackground(Edition[] choices)
    {
        if(choices.Length==0)return new();
        var first=choices[0];
        var video=first.choice=="group"?choices.FirstOrDefault(b=>b.theme==first.theme&&b.url!=null)?.url:first.url;
        return first with {choice=null,url=video};
    }

    internal async Task<Edition[]> Backgrounds(Product game,CancellationToken ct)
    {
        if(Product.Find(game.Key)!=game)return [];
        await backgroundGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(background.ValueKind==JsonValueKind.Undefined||Environment.TickCount64-backgroundTime>900000)
            {
                string query=Query+string.Concat(Product.All.Select(g=>"&game_ids%5B%5D="+g.Id));
                var data=await Get(Api+"getAllGameBasicInfo"+query,ct).ConfigureAwait(false);
                background=data;
                groupArt=null;
                backgroundTime=Environment.TickCount64;
            }
            if(game.Key=="hk4e"&&groupArt==null)
            {
                try
                {
                    var games=await Get(Api+"getGames"+Query+"&game_ids%5B%5D="+game.Id,ct).ConfigureAwait(false);
                    groupArt=GroupArt(game,games)??"";
                }
                catch(Exception ex)when(!ct.IsCancellationRequested&&(InstallPolicy.SafeFailure(ex)||ex is HttpRequestException or OperationCanceledException))
                { groupArt=""; }
            }
            return ParseBackgrounds(game,background,groupArt);
        }
        finally { backgroundGate.Release(); }
    }

    internal static string? GroupArt(Product game, JsonElement games)
    {
        if(game!=Product.Find("hk4e"))return null;
        var row=games.ArrayOf("games").FirstOrDefault(e=>e.Str("id")==game.Id&&e.Str("biz")==game.Biz);
        var url=row.At("display").At("background").Str("url");
        return Poster(url)?url:null;
    }

    internal static bool Poster(string url)=>url.StartsWith(Cdn+"/launcher-public/",StringComparison.Ordinal)&&Image(url);
    internal static bool ValidChoice(string? id)=>id is {Length:>0 and <=24}&&id.All(char.IsAsciiLetterOrDigit);
    internal static Edition ParseWallpaper(Product game, JsonElement background)
        =>DefaultBackground(ParseBackgrounds(game,background,null));

    internal static Edition[] ParseBackgrounds(Product game, JsonElement background, string? group)
    {
        if(Product.Find(game.Key)!=game)return [];
        var entry=background.ArrayOf("game_info_list").FirstOrDefault(e=>e.At("game").Str("id")==game.Id&&e.At("game").Str("biz")==game.Biz);
        var result=new List<Edition>();
        foreach(var bg in entry.ArrayOf("backgrounds").Take(8))
        {
            string id=bg.Str("id"),image=bg.At("background").Str("url"),theme=bg.At("theme").Str("url"),video=bg.At("video").Str("url");
            if(!ValidChoice(id)||id is "auto" or "group"||!Poster(image)||result.Any(b=>b.choice==id||b.image==image))continue;
            bool movie=bg.Str("type")=="BACKGROUND_TYPE_VIDEO"&&Video(video);
            result.Add(new(image,Poster(theme)?theme:null,movie?video:null,game.Key=="hk4e"||!Poster(theme),id));
        }
        if(game.Key=="hk4e"&&group is {Length:>0}&&Poster(group)&&!result.Any(b=>b.image==group))
        {
            var primary=result.FirstOrDefault(b=>b.theme!=null)??new Edition();
            result.Insert(0,primary with {image=group,baked=false,url=null,choice="group"});
        }
        return result.ToArray();
    }

    private static readonly Regex Tags=new(@"<[^>]{0,1000}>",RegexOptions.None,Rx);
    private static readonly Regex Spaces=new(@"\s+",RegexOptions.None,Rx);
    private const string DatePattern=@"20\d\d(?:年|/|-)\d{1,2}(?:月|/|-)\d{1,2}日?(?:\s*\d{1,2}:\d\d(?::\d\d)?)?";
    private static readonly Regex Times=new(@"(?<begin>"+DatePattern+@"|(?<version>\d{1,2}\.\d{1,2})\s*版本更新后)\s*(?:[（(][^）)]{1,16}[）)]\s*)?(?<open>公测开服后)?\s*(?:-|~|～|—|至|到)\s*(?<end>"+DatePattern+")",RegexOptions.None,Rx);
    private static readonly Regex UpdateTitle=new(@"(?<version>\d{1,2}\.\d{1,2})\s*版本.{0,38}更新(?:说明|公告|维护)",RegexOptions.None,Rx);
    private static readonly Regex UpdateTime=new(@"更新(?:开始)?时间[】〓：:\s]*(?<begin>"+DatePattern+")",RegexOptions.None,Rx);
    private static readonly Regex Participates=new(@"活动|征集|祈愿|跃迁|抽取|调频|任务|通行|纪行|赛季|赛程|季卡|特惠|装扮|上新|限时|签到|大赛|联动|服饰|福利|补给|勋礼|频段|城募",RegexOptions.None,Rx);
    private static readonly Regex CommunityTitle=new(@"米游社|米游币|签到有奖|社区|网页活动|网页小活动|投稿|征集|有奖话题|激励计划|创作赛|绘画大赛|话题活动|同人赛|创作大赛",RegexOptions.None,Rx);
    private static string Plain(string html) => Spaces.Replace(Tags.Replace(WebUtility.HtmlDecode(html)," ")," ").Trim();
    private static DateTime? Date(string input,bool end)
    {
        string text=input.Replace("年","/").Replace("月","/").Replace("日"," ").Trim();
        text=Spaces.Replace(text," ");
        if(!DateTime.TryParseExact(text,["yyyy/M/d H:mm:ss","yyyy/M/d H:mm","yyyy/M/d","yyyy-M-d H:mm:ss","yyyy-M-d H:mm","yyyy-M-d"],
            System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AllowWhiteSpaces,out var date))return null;
        if(end&&!text.Contains(':'))return date.AddDays(1).AddSeconds(-1);
        return end&&text.Count(c=>c==':')==1?date.AddSeconds(59):date;
    }

    private static string EventKind(string title,bool outside)
    {
        if(outside)return title.Contains("兑换")?"米游币兑换":title.Contains("话题")?"话题互动":
            title.Contains("攻略")?"攻略征集":title.Contains("征集")||title.Contains("创作")?"创作征集":
            title.Contains("网页")?"网页活动":title.Contains("签到")?"签到福利":"限时参与";
        return title.Contains("祈愿")?"祈愿":title.Contains("跃迁")?"跃迁":
            title.Contains("调频")||title.Contains("频段")?"调频":title.Contains("季卡")?"购买时间":
            title.Contains("赛季")?"赛季":title.Contains("勋礼")||title.Contains("纪行")?"通行证":"限时活动";
    }

    private static bool Eligible(string title)=>title.Length is >0 and <=180&&!Exclude.IsMatch(title)
        &&!title.Contains("测试")&&!title.Contains("已知问题")&&!title.Contains("已开奖");
    private static bool Visible(DateTime start,DateTime end,DateTime today)=>start<end
        &&end>=today.Date.AddDays(-4)&&start<today.Date.AddDays(14)&&(end-start).TotalDays<=185;
    private static string Stamp(DateTime time)=>time.ToString("yyyy-MM-dd'T'HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture)+"+08:00";
    private static string ArticleGame(Product game)=>game.Key switch{
        "hk4e"=>"ys","hkrpg"=>"sr","nap"=>"zzz","hyg"=>"planet","bh3"=>"bh3",_=>throw new InvalidDataException()};
    private static int CommunityId(Product game)=>game.Key switch{
        "hk4e"=>2,"hkrpg"=>6,"nap"=>8,"hyg"=>10,"bh3"=>1,_=>throw new InvalidDataException()};
    private static DateTime? LocalDate(string input)=>long.TryParse(input,out long seconds)
        &&seconds is >=946684800 and <4102444800 ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime.AddHours(8):null;

    internal List<EventInfo> ParseCommunity(Product game,JsonElement data,DateTime today)
    {
        List<EventInfo> result=[];
        foreach(var entry in data.ArrayOf("list").Take(50))
        {
            var post=entry.At("post");
            var meta=entry.At("news_meta");
            var title=Plain(post.Str("subject"));
            string id=post.Str("post_id");
            if(!Eligible(title)||post.Yes("is_deleted")||post.Yes("is_missing")
                ||post.Num("game_id") is int gid&&gid!=0&&gid!=CommunityId(game)
                ||!Regex.IsMatch(id,@"\A[1-9][0-9]{0,16}\z",RegexOptions.None,Rx)
                ||LocalDate(meta.Str("start_at_sec"))is not DateTime begin
                ||LocalDate(meta.Str("end_at_sec"))is not DateTime end||!Visible(begin,end,today))continue;
            string link=$"https://www.miyoushe.com/{ArticleGame(game)}/article/{id}";
            string image=post.Str("cover");
            if(!CommunityPicture(image))image=entry.ArrayOf("image_list").FirstOrDefault().Str("url");
            if(CommunityPicture(image))allowed[image]=1;else image="";
            string summary=Plain(post.Str("summary"));
            if(summary.Length==0)summary=Plain(entry.Str("text_summary"));
            if(summary.Length>190)summary=summary[..190]+"…";
            if(Exclude.IsMatch(summary))continue;
            result.Add(new(title,EventKind(title,true),Stamp(begin),Stamp(end),summary,
                image.Length==0?null:image,true,link,feed:"community"));
        }
        return result.DistinctBy(e=>e.link).ToList();
    }

    private static bool CommunityPicture(string url)=>Regex.IsMatch(url,
        @"\Ahttps://upload-bbs\.mi(?:hoyo|youshe)\.com/upload/[0-9]{4}/[0-9]{2}/[0-9]{2}/(?:[0-9]{1,18}/)?[a-zA-Z0-9_-]{12,128}\.(?:png|jpg|jpeg|webp)\z",RegexOptions.None,Rx);
    internal List<EventInfo> ParseEvents(JsonElement data,DateTime today)
    {
        List<EventInfo> events=[];
        var articles=data.ArrayOf("list").Take(160).Select(e=>(Title:Plain(e.Str("title")),Entry:e))
            .Where(x=>Eligible(x.Title)&&x.Entry.Str("content").Length<=160000).ToArray();
        Dictionary<string,DateTime> releases=[];
        foreach(var item in articles)
        {
            var m=UpdateTitle.Match(item.Title);
            if(!m.Success)continue;
            var time=UpdateTime.Match(Plain(item.Entry.Str("content")));
            if(time.Success&&Date(time.Groups["begin"].Value,false) is DateTime mark&&mark.Date<=today.Date)
                releases[m.Groups["version"].Value]=mark.Date;
        }
        var blocks=articles.SelectMany(x=>
        {
            var article=Plain(x.Entry.Str("content"));
            if(!UpdateTitle.IsMatch(x.Title))
                return HasEventWindow(x.Title,article)?new[]{(x.Title,x.Entry,Text:article)}:[];
            return article.Split('■',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
                .Where(text=>text.Contains("活动时间")&&text.Length<3200)
                .Select(text=>(Title:text.Split(' ',2)[0],Entry:x.Entry,Text:text))
                .Where(q=>q.Title.Length is >=2 and <=38&&Eligible(q.Title)&&!q.Title.Contains("版本")&&!q.Title.Contains("说明"))
                .ToArray();
        });
        foreach(var (title,entry,content) in blocks)
        {
            if(TryGenshinWish(title,content,entry,releases,today,events))continue;
            var anchor=Regex.Match(content,@"(?:活动|开启|开放|赛季|祈愿|跃迁|调频|展出|签到|售卖|购买)时间",RegexOptions.None,Rx);
            int start=anchor.Success?anchor.Index:0;
            foreach(Match m in Times.Matches(content,start))
            {
                string? note=null;
                DateTime? begin=Date(m.Groups["begin"].Value,false);
                if(m.Groups["version"].Success&&releases.TryGetValue(m.Groups["version"].Value,out var date))
                {
                    begin=date;
                    note=m.Groups["begin"].Value;
                }
                if(m.Groups["open"].Success)note="公测开服后";
                if(begin is not DateTime from||Date(m.Groups["end"].Value,true)is not DateTime to||!Visible(from,to,today))continue;
                string picture=entry.Str("banner");
                if(Image(picture))allowed[picture]=1;else picture="";
                bool outside=CommunityTitle.IsMatch(title)||content.Contains("前往米游社参与活动");
                string excerpt=content[Math.Max(0,m.Index-18)..Math.Min(content.Length,m.Index+m.Length+156)];
                if(Exclude.IsMatch(excerpt)||excerpt.Contains("测试"))continue;
                events.Add(new(title,EventKind(title,outside),Stamp(from),Stamp(to),excerpt,
                    picture.Length==0?null:picture,outside,null,note));
                break;
            }
        }
        return events.DistinctBy(e=>(e.title,e.start,e.end)).OrderBy(e=>e.end,StringComparer.Ordinal).Take(56).ToList();
    }

    internal async Task<EventPage> EventSources(Product game,CancellationToken ct)
    {
        var now=DateTime.UtcNow.AddHours(8);
        async Task<List<EventInfo>?> Read(string url,Func<JsonElement,List<EventInfo>> parse)
        {
            try
            {
                var data=await Get(url,ct).ConfigureAwait(false);
                if(data.At("list").ValueKind!=JsonValueKind.Array)return null;
                return parse(data);
            }
            catch(Exception ex) when(!ct.IsCancellationRequested && ex is HttpRequestException or IOException or TaskCanceledException or JsonException or RegexMatchTimeoutException or InvalidDataException){return null;}
        }
        string server=game.Key=="hk4e"?"cn_gf01":"prod_gf_cn";
        string host=game.Key switch{"hk4e"=>"hk4e-api","hkrpg"=>"hkrpg-api","nap"=>"announcement-api","hyg"=>"hyg-api",_=>""};
        string url=$"https://{host}.mihoyo.com/common/{game.Biz}/announcement/api/getAnnContent?game={game.Key}&game_biz={game.Biz}"
            +$"&lang=zh-cn&bundle_id={game.Biz}&level=60&platform=pc&region={server}&uid=0";
        var local=game.Key=="bh3" ? Read(HonkaiNewsUrl,d=>ParseHonkaiEvents(d,now)) :
            host.Length==0 ? Task.FromResult<List<EventInfo>?>(null) :
            Read(url,d=>game.Key=="hyg"?ParsePlanetEvents(d,now):ParseEvents(d,now));
        var social=Read($"https://bbs-api.miyoushe.com/painter/wapi/getNewsList?gids={CommunityId(game)}&type=2&page_size=30&last_id=",d=>ParseCommunity(game,d,now));
        JsonElement cmsData=default;
        var banners=game.Key=="hyg"?PlanetBanners(game,now,ct):
            BannerUrl(game.Key) is string cms ? Read(cms,d=>{cmsData=d;return ParseBannerEvents(game,d,now);}) :
            Task.FromResult<List<EventInfo>?>([]);
        var wiki=WikiBanners(game,now,ct);
        var activities=WikiActivities(game,now,ct);
        var signals=game.Key=="nap"?ReadSignalPosts(banners,wiki,now,ct):null;
        await Task.WhenAll(local,social,banners,wiki,activities).ConfigureAwait(false);
        var a=await local;
        var b=await banners;
        if(game.Key=="hyg")(a,b)=MergePlanetEvents(a,b);
        if(game.Key is "hk4e" or "hkrpg" or "nap"){
            if(cmsData.ValueKind==JsonValueKind.Object)a=MergeWikiActivityCms(game,a,cmsData,now);
            a=MergeWikiActivities(game.Key,a,await activities);
            b=MergeWikiBanners(game.Key,b,await wiki);
        }
        var page=CombineSources(a,await social,b,now);
        // Match duplicate notices under their original title before splitting the illustrated sections.
        if(signals!=null)
        {
            foreach(var (entry,post) in await signals.ConfigureAwait(false))
                if(post.ValueKind==JsonValueKind.Object)
                    page=page with {events=SignalCards(page.events,entry,post)};
            return page;
        }
        if(game.Key!="hkrpg"||cmsData.ValueKind!=JsonValueKind.Object)return page;
        var warps=WarpCards(page.events,cmsData,await wiki);
        return page with {events=await WarpTopicPictures(warps,cmsData,ct).ConfigureAwait(false)};
    }

    internal static EventPage CombineSources(List<EventInfo>? ann,List<EventInfo>? community,
        List<EventInfo>? banners,DateTime now)
    {
        if(ann==null && community==null && banners is not {Count:>0})throw new InvalidDataException();
        // Prefer official card-pool entries with source links when an identical
        // period also occurs in the general announcement feed.
        var pools=(banners??[]).Select(e=>e with {feed="banners"}).ToArray();
        // An announcement can record an update day, while the encyclopedia
        // gives the actual opening time. The two simultaneous wishes are
        // distinct, so a date match alone must never remove one of them.
        var merged=new HashSet<EventInfo>();
        for(int i=0;i<pools.Length;i++)
        {
            var pool=pools[i];
            if(pool.category!="祈愿"||pool.outside)continue;
            var matches=(ann??[]).Where(e=>!e.outside&&e.category==pool.category&&
                SameDay(e,pool)&&e.end==pool.end&&(e.start==pool.start||e.startNote!=null)&&
                (e.title==pool.title||e.title.StartsWith(pool.title+"：",StringComparison.Ordinal)||
                 e.title.StartsWith(pool.title+":",StringComparison.Ordinal))).Take(2).ToArray();
            if(matches.Length!=1||!merged.Add(matches[0]))continue;
            var match=matches[0];
            pools[i]=pool with {text=match.text,image=pool.image??match.image,link=pool.link??match.link};
        }
        bool HasDetails(EventInfo e) => merged.Contains(e)||!e.outside && e.category is "跃迁" or "调频" &&
            pools.Any(p=>p.category==e.category && p.start==e.start && p.end==e.end &&
                p.title.StartsWith(e.title+" · ",StringComparison.Ordinal));
        var game=pools.Concat((ann??[]).Where(e=>!HasDetails(e)));
        return new(MergeEvents(game,community??[],now),ann==null,community==null,banners==null);
    }
    internal async Task<List<EventInfo>> Events(Product game,CancellationToken ct)=>(await EventSources(game,ct)).events;
}
