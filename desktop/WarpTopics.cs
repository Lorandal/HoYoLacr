using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed partial class PublicContent
{
    private const string TopicRoot="https://act.mihoyo.com/puzzle/hkrpg/";
    private const string TopicArtRoot="https://act-webstatic.mihoyo.com/puzzle/hkrpg/";

    // Read the one JSON assignment as data. Never execute a topic's scripts
    // or accept a script URL from a different site or edition.
    internal static string? WarpConfigSource(string html,string key)
    {
        if(html.Length>300000||!Regex.IsMatch(key,@"\Ae[A-Za-z0-9_]{1,63}\z",RegexOptions.None,Rx))return null;
        var pattern=@"<script\s+(?:defer(?:\s*=\s*(?:""defer""|'defer'))?\s+)?src\s*=\s*(?<q>[""'])(?<url>"+
            Regex.Escape(TopicRoot+key+"/")+@"config\.[a-f0-9]{6,32}\.js)\k<q>(?=[\s>])";
        var urls=Regex.Matches(html,pattern,RegexOptions.None,Rx).Select(m=>m.Groups["url"].Value).Distinct().Take(2).ToArray();
        return urls.Length==1?urls[0]:null;
    }

    internal static (string Language,JsonElement[] Pools)? WarpTemplate(string script,string key,string version)
    {
        if(script.Length>1200000)return null;
        var header=Regex.Match(script,@"\A\s*window\.PUZZLE_RENDER_CONFIG\s*=\s*window\.PUZZLE_CONFIG_"+
            Regex.Escape(key)+@"\s*=\s*",RegexOptions.None,Rx);
        if(!header.Success)return null;
        JsonElement page;
        try{page=Fields.Parse(script[header.Length..].TrimEnd().TrimEnd(';'));}
        catch(JsonException){return null;}
        var info=page.At("baseInfo");
        if(info.Str("publish_key")!=key||!info.ArrayOf("bizList").Any(x=>x.ValueKind==JsonValueKind.String&&x.GetString()=="hkrpg_cn")||
            !info.At("head").Str("seoTitle").StartsWith("《崩坏：星穹铁道》"+version+"版本",StringComparison.Ordinal))return null;
        var locale=info.At("mi18n");
        if(!locale.Yes("enable")||!Regex.IsMatch(locale.Str("key"),@"\Am[a-z0-9]{8,40}\z",RegexOptions.None,Rx))return null;
        var sections=page.At("h5").ArrayOf("nodes").Where(x=>x.Yes("enabled")&&x.Str("name")=="@puzzle/hkrpg-version")
            .SelectMany(x=>x.At("options").ArrayOf("treeData")).Where(x=>x.Str("type")=="PagePool").Take(2).ToArray();
        if(sections.Length!=1)return null;
        var pools=sections[0].At("pageData").ArrayOf("poolList").Take(17).ToArray();
        return pools.Length is >0 and <=16?(locale.Str("key"),pools):null;
    }

    // Template fields can contain names and dates left over from older
    // versions. Only the Chinese text actually rendered by the topic counts.
    internal List<EventInfo> WarpPictures(List<EventInfo> rows,string key,string version,JsonElement[] pools,JsonElement chinese)
    {
        var found=new Dictionary<int,string>();
        var images=new HashSet<string>(StringComparer.Ordinal);
        for(int i=0;i<pools.Length;i++)
        {
            string text(string field)=>Plain(chinese.Str("poolList_"+field+"_"+(i+1)));
            var title=Regex.Match(text("role"),@"\A「([^「」]{1,60})」角色活动跃迁\z",RegexOptions.None,Rx);
            var time=BannerWindow.Match(text("time"));
            if(!title.Success||!time.Success||Date(time.Groups["end"].Value,true) is not {} end)continue;
            bool after=time.Groups["version"].Success;
            if(after&&time.Groups["version"].Value!=version)continue;
            // Some editions (e.g. 4.7) say only "版本更新后" on the topic.
            // The CMS card already resolved the release date from the official notice.
            bool implicitDay=after&&!time.Groups["day"].Success;
            var start=Date(time.Groups[after?"day":"start"].Value,false);
            if(!implicitDay&&start==null)continue;
            bool SameStart(EventInfo row)=>implicitDay?
                row.startNote==version+"版本更新后"&&EventMoment(row.start)?.TimeOfDay==TimeSpan.Zero:
                start is {} day&&row.start==Stamp(day);
            var role=BannerNames(WarpNames.Matches(text("roleInfo")),"角色");
            var cone=BannerNames(WarpNames.Matches(text("coneInfo")),"光锥");
            if(role.Length==0||cone.Length==0)continue;
            var matches=rows.Select((row,n)=>(row,n)).Where(x=>!x.row.outside&&x.row.category=="跃迁"&&
                x.row.feed=="banners"&&x.row.title==title.Groups[1].Value&&SameStart(x.row)&&x.row.end==Stamp(end)&&
                x.row.lineup?.Any(u=>u.category=="角色"&&UnitName(u.name)==UnitName(role))==true&&
                x.row.lineup.Any(u=>u.category=="光锥"&&UnitName(u.name)==UnitName(cone))).Take(2).ToArray();
            if(matches.Length!=1)continue;
            string pic=pools[i].Str("pic"),prefix=TopicArtRoot+key+"/resource/puzzle/";
            if(pic.Length>255||!pic.StartsWith(prefix,StringComparison.Ordinal)||!Regex.IsMatch(pic[prefix.Length..],
                @"\A20[0-9]{2}/(?:0[1-9]|1[0-2])/(?:0[1-9]|[12][0-9]|3[01])/[a-f0-9]{32}_[0-9]{1,21}\.(?:png|jpg|webp)\z",RegexOptions.None,Rx))continue;
            if(!images.Add(pic)||!found.TryAdd(matches[0].n,pic))return rows;
        }
        if(found.Count==0)return rows;
        var output=rows.ToList();
        foreach(var (i,pic) in found)
        {
            allowed[pic]=1;
            output[i]=rows[i] with {image=pic,backupImage=rows[i].image};
        }
        return output;
    }

    internal async Task<List<EventInfo>> WarpTopicPictures(List<EventInfo> rows,JsonElement cms,CancellationToken ct,
        Func<string,CancellationToken,Task<string>>? get=null)
    {
        // The calendar retains recently ended pools. Resolve each official article
        // separately and share one download across phases of the same edition.
        var groups=new Dictionary<(string Key,string Version),List<int>>();
        foreach(var article in Enumerable.Range(0,rows.Count).Where(i=>rows[i] is
            {outside:false,feed:"banners",category:"跃迁",link:not null}).GroupBy(i=>rows[i].link))
        {
            if(WarpTopic(cms,[rows[article.First()]]) is not {} topic)continue;
            if(!groups.TryGetValue(topic,out var indices))groups.Add(topic,indices=[]);
            indices.AddRange(article);
        }
        if(groups.Count==0)return rows;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(3));
        get??=Http.GetStringAsync;
        Task<string> Fetch(string url)=>get(url,budget.Token);
        var result=rows.ToArray();
        async Task Load((string Key,string Version) topic,List<int> indices)
        {
            try
            {
                var html=await Fetch(TopicRoot+topic.Key+"/index.html?game_biz=hkrpg_cn").ConfigureAwait(false);
                if(WarpConfigSource(html,topic.Key) is not {} src)return;
                var script=await Fetch(src).ConfigureAwait(false);
                if(WarpTemplate(script,topic.Key,topic.Version) is not {} data)return;
                var zh=await Fetch($"https://fastcdn.mihoyo.com/mi18n/hkrpg_cn/{data.Language}/{data.Language}-zh-cn.json").ConfigureAwait(false);
                var cards=WarpPictures(indices.Select(i=>rows[i]).ToList(),topic.Key,topic.Version,data.Pools,Fields.Parse(zh));
                for(int i=0;i<indices.Count;i++)result[indices[i]]=cards[i];
            }
            catch(Exception ex) when(!ct.IsCancellationRequested&&ex is HttpRequestException or IOException or
                OperationCanceledException or JsonException or RegexMatchTimeoutException){ /* Keep this edition's article art. */ }
        }
        // Bound traffic to the latest two editions under one shared timeout.
        await Task.WhenAll(groups.OrderByDescending(g=>g.Value.Max(i=>rows[i].end),StringComparer.Ordinal)
            .Take(2).Select(g=>Load(g.Key,g.Value))).ConfigureAwait(false);
        return result.ToList();
    }
}
