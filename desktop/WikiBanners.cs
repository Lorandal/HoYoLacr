using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed partial class PublicContent
{
    private sealed record WikiPoolSource(string App,string Category,string Page,string Style,
        (int Id,string Kind)[] Catalogues);

    private static WikiPoolSource? PoolSource(string key)=>key switch
    {
        "hk4e"=>new("ys_obc","祈愿","https://baike.mihoyo.com/ys/obc/content/","bbs_presentation_style=no_header",[(25,"角色")]),
        "hkrpg"=>new("sr_wiki","跃迁","https://bbs.mihoyo.com/sr/wiki/content/","bbs_presentation_style=no_header",[(18,"角色")]),
        "nap"=>new("zzz_wiki","调频","https://baike.mihoyo.com/zzz/wiki/content/","mhy_presentation_style=fullscreen",[(43,"代理人"),(45,"音擎")]),
        _=>null
    };

    private static readonly Regex PoolPortrait=new(
        @"\Ahttps://act-upload\.mihoyo\.com/(?<folder>ys-obc|sr-wiki|nap-obc-indep)/20[0-9]{2}/(?:0[1-9]|1[0-2])/(?:0[1-9]|[12][0-9]|3[01])/[1-9][0-9]{0,17}/[a-f0-9]{32}_[0-9]{1,21}\.(?:png|jpg|jpeg|webp)\z",
        RegexOptions.None,Rx);
    internal static bool WikiImage(string url)=>url.Length<=200&&PoolPortrait.IsMatch(url);
    private static string? PoolWikiId(WikiPoolSource source,string url)
    {
        if(!url.StartsWith(source.Page,StringComparison.Ordinal)||url.Length>180)return null;
        var pieces=url[source.Page.Length..].Split('/',2);
        return pieces.Length==2&&(pieces[1]=="detail"||pieces[1]=="detail?"+source.Style)&&
            Regex.IsMatch(pieces[0],@"\A[1-9][0-9]{0,11}\z",RegexOptions.None,Rx)?pieces[0]:null;
    }

    internal async Task<List<EventInfo>?> WikiBanners(Product game,DateTime now,CancellationToken ct)
    {
        if(Product.Find(game.Key)!=game||PoolSource(game.Key) is not {} source)return [];
        string root=$"https://act-api-takumi-static.mihoyo.com/common/blackboard/{source.App}/v1/";
        async Task<JsonElement> Read(string query,CancellationToken token)
        {
            try{return await Get(root+query,token).ConfigureAwait(false);}
            catch(Exception e) when(!ct.IsCancellationRequested&&e is HttpRequestException or IOException or
                OperationCanceledException or JsonException or InvalidDataException){return default;}
        }
        // The wiki IDs are not game item IDs. Only look up names through this
        // game's fixed public catalogues, never fetch a URL from a pool row.
        using var optional=CancellationTokenSource.CreateLinkedTokenSource(ct);
        optional.CancelAfter(TimeSpan.FromMilliseconds(1500));
        var list=Read("gacha_pool?app_sn="+source.App,ct);
        var channels=source.Catalogues.Select(c=>Read($"home/content/list?app_sn={source.App}&channel_id={c.Id}",optional.Token));
        var pages=await Task.WhenAll(channels.Prepend(list)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return ParseWikiBanners(game.Key,pages[0],pages[1..],now);
    }

    internal List<EventInfo>? ParseWikiBanners(string key,JsonElement data,JsonElement[] channels,DateTime now)
    {
        if(PoolSource(key) is not {} source||data.At("list").ValueKind!=JsonValueKind.Array)return null;
        var names=channels.SelectMany(d=>d.ArrayOf("list")).Where(c=>source.Catalogues.Contains((c.Num("id")??0,c.Str("name"))))
            .SelectMany(c=>c.ArrayOf("list").Take(1000).Select(item=>(Id:item.Str("content_id"),Name:item.Str("title"),Kind:c.Str("name"))))
            .Distinct().ToLookup(x=>x.Id);
        string folder=key switch{"hk4e"=>"ys-obc","hkrpg"=>"sr-wiki",_=>"nap-obc-indep"};
        string prefix=$"https://www.miyoushe.com/{ArticleGame(Product.Find(key)!)}/article/";
        List<EventInfo> result=[];
        foreach(var row in data.ArrayOf("list").Take(32))
        {
            string title=row.Str("title").Trim();
            string notice=row.Str("content_before_act");
            if(row.Num("id") is not >0||!Eligible(title)||title.Length>80||title.Any(char.IsControl)||
                title.Contains('<')||title.Contains('>')||notice.Length>120||
                Regex.IsMatch(title+notice,@"永久|长期|常驻|常时|待定|抽奖|抽选|有奖|直播|征集|测试",RegexOptions.None,Rx)||
                !DateTime.TryParseExact(row.Str("start_time"),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var from)||
                !DateTime.TryParseExact(row.Str("end_time"),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var to)||
                !Visible(from,to,now)||(to-from).TotalDays>62)continue;
            var slots=row.ArrayOf("pool").Take(12).Select(x=>(Id:PoolWikiId(source,x.Str("url")),Icon:x.Str("icon")))
                .Where(x=>x.Id!=null).ToArray();
            if(slots.Length==0)continue;
            List<EventUnit> units=[];
            foreach(var (id,icon) in slots)
            {
                var hits=names[id!].Take(2).ToArray();
                if(hits.Length!=1||hits[0].Name is not {Length:>0 and <=80} name||
                    name.Any(char.IsControl)||name.Contains('<')||name.Contains('>')||!Eligible(name))continue;
                string? art=WikiImage(icon)&&PoolPortrait.Match(icon).Groups["folder"].Value==folder?icon:null;
                if(art!=null)allowed[art]=1;
                units.Add(new("",name,hits[0].Kind,art));
            }
            string link=row.Str("activity_url");
            bool official=link.StartsWith(prefix,StringComparison.Ordinal)&&
                Regex.IsMatch(link[prefix.Length..],@"\A[1-9][0-9]{0,16}/?\z",RegexOptions.None,Rx);
            result.Add(new(title,source.Category,Stamp(from),Stamp(to),"",null,link:official?link:null,feed:"banners",
                lineup:units.Count==0?null:units.DistinctBy(x=>(x.category,UnitName(x.name))).ToArray()));
        }
        return result.DistinctBy(x=>(x.title,x.start,x.end)).ToList();
    }

    internal static List<EventInfo>? MergeWikiBanners(string key,List<EventInfo>? cms,List<EventInfo>? wiki)
    {
        if(PoolSource(key) is not {} source)return cms;
        if(wiki is not {Count:>0})return cms??wiki;
        if(cms is not {Count:>0})return wiki;
        var result=cms.ToList();
        var posted=cms.Select((row,i)=>(Row:row,Index:i,Names:AnnouncedUnits(key,row).ToArray()))
            .Where(x=>!x.Row.outside&&x.Row.category==source.Category).ToArray();
        foreach(var pool in wiki)
        {
            var phase=posted.Where(x=>SameDay(x.Row,pool)&&Overlaps(x.Row,pool)).ToArray();
            if(phase.Length==0){result.Add(pool);continue;}
            // A single article can have several deadlines. Keep the official
            // notice's dates and attach art only to an unambiguous group.
            var named=phase.Where(x=>x.Row.title==pool.title||x.Names.Any(n=>pool.lineup?.Any(u=>
                (n.Kind==""||u.category==n.Kind)&&UnitName(u.name)==UnitName(n.Name))==true)).ToArray();
            var matches=named.Length==0?phase.Where(x=>x.Names.Length==0&&x.Row.end.Length>=16&&
                pool.end.Length>=16&&x.Row.end[..16]==pool.end[..16]).ToArray():named;
            if(matches.Length!=1)
            {
                if(key=="hk4e"&&named.Length==0)result.Add(pool);
                continue;
            }
            int index=matches[0].Index;
            var previous=result[index];
            var units=(previous.lineup??[]).Concat(pool.lineup??[]).DistinctBy(u=>(u.category,UnitName(u.name))).ToArray();
            result[index]=previous with {link=previous.link??pool.link,lineup=units.Length==0?null:units};
        }
        return result;
    }

    private static bool SignalNotice(EventInfo row)=>!row.outside&&row.category=="调频"&&
        row.link is {} url&&url.StartsWith("https://zzz.mihoyo.com/news/",StringComparison.Ordinal)&&BannerLink(url);

    private static bool MissingPost(JsonElement post)=>post.Yes("is_missing")||post.Yes("is_deleted")||post.Num("is_deleted")>0;

    internal static JsonElement SignalEntry(JsonElement news,string subject)
    {
        // The official list sometimes reports game_id=0. The detail must always specify game 8.
        var entries=news.ArrayOf("list").Where(e=>e.At("post").Str("subject")==subject&&
            e.At("post").Num("game_id") is 0 or 8).Take(2).ToArray();
        if(entries.Length!=1)return default;
        var post=entries[0].At("post");
        return !MissingPost(post)&&post.Num("created_at") is >0&&
            Regex.IsMatch(post.Str("post_id"),@"\A[1-9][0-9]{0,16}\z",RegexOptions.None,Rx)?entries[0]:default;
    }

    private const string SignalArticle="https://www.miyoushe.com/zzz/article/";
    private static bool SignalWiki(EventInfo row)=>!row.outside&&row.category=="调频"&&row.feed=="banners"&&
        row.link is {} url&&url.StartsWith(SignalArticle,StringComparison.Ordinal)&&Link.IsMatch(url);

    internal static JsonElement[] SignalEntries(JsonElement news,List<EventInfo> rows)
    {
        var subjects=rows.Where(SignalNotice).Select(r=>r.title.Split(" · ",2)[0]).ToHashSet(StringComparer.Ordinal);
        var links=rows.Where(SignalWiki).Select(r=>r.link!.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
        return news.ArrayOf("list").Take(30).Select(e=>e.At("post")).Where(p=>
                subjects.Contains(p.Str("subject"))||links.Contains(SignalArticle+p.Str("post_id")))
            .Select(p=>p.Str("subject")).Where(s=>BannerTitle.Match(s).Groups["kind"].Value=="限时频段")
            .Distinct().Select(s=>SignalEntry(news,s)).Where(e=>e.ValueKind==JsonValueKind.Object)
            .DistinctBy(e=>e.At("post").Str("post_id")).Take(8).ToArray();
    }

    private static async Task<(JsonElement Entry,JsonElement Post)[]> ReadSignalPosts(
        Task<List<EventInfo>?> banners,Task<List<EventInfo>?> wiki,DateTime now,CancellationToken ct)
    {
        var sources=await Task.WhenAll(banners,wiki).ConfigureAwait(false);
        string stamp=Stamp(now);
        var rows=sources.SelectMany(source=>source??[]).Where(r=>
            SignalNotice(r)&&string.CompareOrdinal(r.end,stamp)>=0||
            SignalWiki(r)&&string.CompareOrdinal(r.end,0,stamp,0,16)>=0).ToList();
        if(rows.Count==0)return [];
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(3));
        const string host="https://bbs-api.miyoushe.com";
        bool Optional(Exception e)=>!ct.IsCancellationRequested&&e is HttpRequestException or IOException or
            OperationCanceledException or JsonException or RegexMatchTimeoutException or InvalidDataException;
        async Task<(JsonElement Entry,JsonElement Post)> Read(JsonElement entry)
        {
            try
            {
                string id=entry.At("post").Str("post_id");
                using var request=new HttpRequestMessage(HttpMethod.Get,host+"/post/wapi/getPostFull?gids=8&post_id="+id+"&read=1");
                request.Headers.Referrer=new Uri("https://www.miyoushe.com/");
                request.Headers.Add("Origin","https://www.miyoushe.com");
                using var response=await Http.SendAsync(request,budget.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var root=Fields.Parse(await response.Content.ReadAsStringAsync(budget.Token).ConfigureAwait(false));
                return root.Num("retcode")==0?(entry,root.At("data").At("post").At("post")):default;
            }
            catch(Exception ex) when(Optional(ex)){return default;}
        }
        try
        {
            var news=await Get(host+"/painter/wapi/getNewsList?gids=8&type=1&page_size=30&last_id=",budget.Token).ConfigureAwait(false);
            return await Task.WhenAll(SignalEntries(news,rows).Select(Read)).ConfigureAwait(false);
        }
        catch(Exception ex) when(Optional(ex)){return [];}
    }

    private static readonly Regex SignalHeading=new(@"(?:\A|\n)\s*「(?<title>[^「」<>\r\n]{1,60})」调频活动\s*\z",RegexOptions.None,Rx);
    private static bool SignalPeriod(EventInfo row,Match window,DateTime end,string version)
    {
        // The wiki records :00, while CMS minute-only end times run through :59.
        string until=window.Groups["end"].Value;
        if(Stamp(end)!=row.end&&
            !(SignalWiki(row)&&until.Count(c=>c==':')==1&&Stamp(end.AddSeconds(-59))==row.end))return false;
        if(!window.Groups["version"].Success)
            return Date(window.Groups["start"].Value,false) is {} start&&Stamp(start)==row.start;
        return window.Groups["version"].Value==version&&(row.startNote==version+"版本更新后"||SignalWiki(row))&&
            (!window.Groups["day"].Success||Date(window.Groups["day"].Value,false) is {} day&&
                row.start.StartsWith(Stamp(day)[..10],StringComparison.Ordinal));
    }

    // Match structured heading -> adjacent banner -> featured S rank. The image list alone
    // has no association with a pool and also contains an overview illustration.
    internal List<EventInfo> SignalCards(List<EventInfo> events,JsonElement entry,JsonElement post)
    {
        try
        {
            var listed=entry.At("post");
            string id=listed.Str("post_id"),subject=listed.Str("subject");
            var title=BannerTitle.Match(subject);
            if(title.Groups["kind"].Value!="限时频段"||post.Num("game_id")!=8||listed.Num("game_id") is not (0 or 8)||
                MissingPost(listed)||MissingPost(post)||post.Str("subject")!=subject||post.Str("post_id")!=id||
                !Regex.IsMatch(id,@"\A[1-9][0-9]{0,16}\z",RegexOptions.None,Rx)||listed.Num("created_at") is not >0||
                post.Num("created_at")!=listed.Num("created_at")||post.Str("structured_content") is not {Length:>0 and <=160000} body)return events;
            string link=SignalArticle+id;
            var rows=events.Where(r=>r.feed=="banners"&&
                (SignalNotice(r)&&r.title.Split(" · ",2)[0]==subject||SignalWiki(r)&&r.link!.TrimEnd('/')==link)).ToArray();
            if(rows.Length==0)return events;
            var images=new HashSet<string>(StringComparer.Ordinal);
            foreach(var media in entry.ArrayOf("image_list"))
            {
                string url=media.Str("url");
                if(media.Str("entity_type")!="IMG_ENTITY_POST"||media.Str("entity_id")!=id||MissingPost(media)||
                    media.Num("width") is not int w||media.Num("height") is not int h||w is <300 or >8192||
                    h is <100 or >4096||w<1.5*h||w>3*h||!CommunityPicture(url)||!images.Add(url))return events;
            }
            if(images.Count is <2 or >11)return events;
            foreach(var article in new[]{listed,post})
            {
                var manifest=article.ArrayOf("images").Select(x=>x.ToString()).ToArray();
                if(manifest.Length!=images.Count||!images.SetEquals(manifest))return events;
            }
            var ops=Fields.Parse(body);
            if(ops.ValueKind!=JsonValueKind.Array||ops.GetArrayLength()>512)return events;
            List<(string Before,string Url)> blocks=[];
            StringBuilder buffer=new();
            foreach(var op in ops.EnumerateArray())
            {
                var insert=op.At("insert");
                if(insert.ValueKind==JsonValueKind.String){buffer.Append(insert.GetString());continue;}
                string url=insert.Str("image");
                if(!images.Remove(url))return events;
                blocks.Add((buffer.ToString(),url));
                buffer.Clear();
            }
            if(images.Count!=0||!string.IsNullOrWhiteSpace(blocks[0].Before))return events;
            var intro=blocks[1].Before;
            var label=Regex.Match(intro,@"调频活动时间\s*为?[：:\s]*",RegexOptions.None,Rx);
            var shared=label.Success?BannerWindow.Match(intro[(label.Index+label.Length)..]):Match.Empty;
            List<(string Pool,string Kind,string Name,string Image,Match Window,DateTime End)> sections=[];
            for(int i=1;i<blocks.Count;i++)
            {
                var heading=SignalHeading.Match(blocks[i].Before);
                string pool=heading.Groups["title"].Value;
                string caption=i+1<blocks.Count?blocks[i+1].Before:buffer.ToString();
                var local=Regex.Match(caption,@"\A\s*活动时间\s*为?[：:\s]*",RegexOptions.None,Rx);
                if(local.Success==label.Success)return events;
                var window=local.Success?BannerWindow.Match(caption[local.Length..]):shared;
                if(!window.Success||Date(window.Groups["end"].Value,true) is not {} end)return events;
                if(local.Success)caption=caption[(local.Length+window.Length)..];
                var featured=SignalNames.Match(caption);
                if(!Eligible(pool)||pool.Any(char.IsControl)||sections.Any(c=>c.Pool==pool)||
                    featured.Groups["name"].Captures.Count!=1||caption[..featured.Index].Trim()!="活动期间，限定")return events;
                string kind=featured.Groups["kind"].Value;
                string name=featured.Groups["name"].Value.Split(['(','（'],2)[0].Trim();
                if(!Eligible(name)||name.Any(char.IsControl)||name.Contains('<')||name.Contains('>'))return events;
                sections.Add((pool,kind,name,blocks[i].Url,window,end));
            }
            // A phase can outlive another one in the same article. Match each
            // remaining group independently, never by article or image order.
            string version=title.Groups["version"].Value;
            HashSet<string> used=[];
            var result=events.ToList();
            foreach(var row in rows)
            {
                bool wiki=SignalWiki(row);
                var names=AnnouncedUnits("nap",row).Select(u=>(u.Kind,Name:UnitName(u.Name))).ToHashSet();
                if(!wiki&&names.Count is <1 or >10)continue;
                var matches=sections.Where(s=>SignalPeriod(row,s.Window,s.End,version)&&(wiki?
                    row.title==s.Pool||row.title=="「"+s.Pool+"」":names.Contains((s.Kind,UnitName(s.Name))))).ToArray();
                if(matches.Length!=(wiki?1:names.Count)||matches.DistinctBy(s=>(s.Kind,UnitName(s.Name))).Count()!=matches.Length)continue;
                List<EventInfo> cards=[];
                foreach(var section in matches)
                {
                    var unit=row.lineup?.FirstOrDefault(u=>u.category==section.Kind&&UnitName(u.name)==UnitName(section.Name));
                    if(wiki&&row.lineup is {Length:>0}&&unit==null)break;
                    cards.Add(row with {title=section.Pool,text="",image=section.Image,link=link,end=Stamp(section.End),
                        lineup=[unit??new EventUnit("",section.Name,section.Kind,null)]});
                }
                if(cards.Count==0)continue;
                if(cards.Any(c=>!used.Add(c.image!)))return events;
                int index=result.IndexOf(row);
                result.RemoveAt(index);
                result.InsertRange(index,cards);
            }
            foreach(var image in used)allowed[image]=1;
            return result;
        }
        catch(Exception ex) when(ex is JsonException or RegexMatchTimeoutException){return events;}
    }

    // One Star Rail announcement can contain several separate character + light cone banners.
    // The image above the light cone caption is a table, not a second banner.
    private static readonly Regex WarpHeading=new(
        @"\A\s*「(?<title>[^「」<>]{1,60})」\s*「(?<cone>[^「」<>]{1,60})」\s*活动跃迁\s*●?\s*「\k<title>」角色活动跃迁期间",
        RegexOptions.None,Rx);

    internal List<EventInfo> WarpCards(List<EventInfo> events,JsonElement cms,List<EventInfo>? wiki)
    {
        const string site="https://sr.mihoyo.com/news/";
        var articles=cms.ArrayOf("list").Take(30).Where(r=>r.ArrayOf("sChanId").Any(c=>
            c.ValueKind==JsonValueKind.String&&c.GetString()=="257")).ToLookup(r=>site+r.Str("iInfoId"));
        List<EventInfo> result=[];
        foreach(var row in events)
        {
            result.Add(row);
            if(row.outside||row.feed!="banners"||row.category!="跃迁"||row.link is not {} url||
                !BannerLink(url)||articles[url].Take(2).Count()!=1)continue;
            var article=articles[url].First();
            if(article.Str("sContent") is not {Length:>0 and <=160000} html||
                Plain(article.Str("sTitle"))!=row.title.Split(" · ",2)[0])continue;
            var names=AnnouncedUnits("hkrpg",row).Select(u=>(u.Kind,Name:UnitName(u.Name))).ToHashSet();
            if(names.Count==0)continue;
            List<EventInfo> cards=[];
            foreach(var section in Plain(html).Split('▌').Skip(1).Take(24))
            {
                var heading=WarpHeading.Match(section);
                if(!heading.Success)continue;
                string title=heading.Groups["title"].Value;
                int split=section.IndexOf("「"+heading.Groups["cone"].Value+"」光锥活动跃迁期间",heading.Length,StringComparison.Ordinal);
                if(split<0||!Eligible(title))continue;
                string role=BannerNames(WarpNames.Matches(section[..split]),"角色");
                string cone=BannerNames(WarpNames.Matches(section[split..]),"光锥");
                if(!names.Contains(("角色",UnitName(role)))||!names.Contains(("光锥",UnitName(cone)))||
                    WarpIllustration(article,article.Str("iInfoId"),role,title) is not {} image)continue;
                names.Remove(("角色",UnitName(role)));
                names.Remove(("光锥",UnitName(cone)));
                var pools=(wiki??[]).Where(p=>p.title.Trim('「','」')==title&&SameDay(p,row)&&Overlaps(p,row)&&
                    p.lineup?.Any(u=>u.category=="角色"&&UnitName(u.name)==UnitName(role))==true).Take(2).ToArray();
                EventUnit[] units=pools.Length==1?pools[0].lineup!:[new("",role,"角色",null)];
                cards.Add(row with {title=title,image=image,text="",lineup=[..units,new("",cone,"光锥",null)]});
            }
            // Never repeat a group picture, drop a performer or assign a section from another interval.
            if(names.Count!=0||cards.Count==0||cards.DistinctBy(c=>c.image).Count()!=cards.Count||
                cards.DistinctBy(c=>c.title).Count()!=cards.Count)continue;
            result.RemoveAt(result.Count-1);
            foreach(var card in cards){allowed[card.image!]=1;result.Add(card);}
        }
        return result;
    }
}
