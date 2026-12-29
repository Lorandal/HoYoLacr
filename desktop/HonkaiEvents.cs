using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;

namespace Lacr;

internal sealed partial class PublicContent
{
    // Public Chinese website, "最新". Each item already contains the full announcement.
    internal const string HonkaiNewsUrl="https://act-api-takumi-static.mihoyo.com/content_v2_user/app/b9d5f96cd69047eb/getContentList?iPageSize=60&iPage=1&iChanId=693&sLangKey=zh-cn";
    private const string HonkaiCdn="https://fastcdn.mihoyo.com/content-v2/bh3/";
    private const string HonkaiSite="https://www.bh3.com/news/693/";
    internal static bool HonkaiLink(string url)=>url.StartsWith(HonkaiSite,StringComparison.Ordinal)
        &&Regex.IsMatch(url[HonkaiSite.Length..],@"\A[1-9][0-9]{0,16}\z",RegexOptions.None,Rx);
    internal static bool HonkaiPicture(string url)=>url.StartsWith(HonkaiCdn,StringComparison.Ordinal)
        &&Regex.IsMatch(url[HonkaiCdn.Length..],@"\A[1-9][0-9]{0,16}/[a-f0-9]{32}_[0-9]{1,21}\.(?:png|jpg|jpeg|webp)\z",RegexOptions.None,Rx);

    private static string? HonkaiCover(JsonElement entry,string id)
    {
        var ext=entry.Str("sExt");
        if(ext.Length is 0 or >32768)return null;
        try
        {
            var media=Fields.Parse(ext);
            // A rerun may recycle another article's thumbnail. Prefer an image
            // belonging to this announcement, including its own banner if needed.
            foreach(var suffix in new[]{"_0","_1"})
            foreach(var channel in new[]{"696","697","694","695"})
            {
                var image=media.ArrayOf(channel+suffix).FirstOrDefault().Str("url");
                if(image.StartsWith(HonkaiCdn+id+"/",StringComparison.Ordinal)&&HonkaiPicture(image))return image;
            }
        }
        catch(JsonException){ /* An invalid optional cover must not hide the event. */ }
        return null;
    }

    private const string HonkaiDay=@"(?:20[0-9]{2}年)?[0-9]{1,2}月[0-9]{1,2}日";
    private const string HonkaiClock=@"[0-9]{1,2}:[0-9]{2}(?::[0-9]{2})?";
    private const string HonkaiMoment=HonkaiDay+@"(?:\s*"+HonkaiClock+@")?";
    private const string HonkaiSeparator=@"\s*(?:~|～|—|-|至|到)\s*";
    private static readonly Regex HonkaiLabel=new(
        @"(?:活动|开放|补给|开启|挑战|返场|售卖|兑换)时间[】〓：:\s]*",RegexOptions.None,Rx);
    private static readonly Regex HonkaiWindow=new(
        @"(?<start>"+HonkaiMoment+@"|(?<version>[0-9]{1,2}\.[0-9]{1,2})\s*版本更新后)"+HonkaiSeparator+
        @"(?<end>"+HonkaiMoment+@")(?![0-9:]|\s*[0-9]{1,2}[:时])",RegexOptions.None,Rx);
    private static readonly Regex HonkaiVersion=new(
        @"(?<version>[0-9]{1,2}\.[0-9]{1,2})\s*版本(?<type>维护通知|更新公告)",RegexOptions.None,Rx);
    private static readonly Regex HonkaiMaintenance=new(
        @"维护时间[】〓：:\s]*(?<day>"+HonkaiDay+@")\s*(?<begin>"+HonkaiClock+")"+HonkaiSeparator+
        @"(?<finish>"+HonkaiClock+@")(?![0-9:])",RegexOptions.None,Rx);

    // Missing years are inferred only close to the article's publication date. An end
    // without a year must be within one event window of the proven start, even over New Year.
    private static DateTime? HonkaiDate(string text,DateTime? anchor,bool end=false)
    {
        if(text.Contains('年'))return Date(text,end);
        if(anchor is not DateTime point||point.Year is <2000 or >2099)return null;
        for(int year=point.Year-1;year<=point.Year+1;year++)
        {
            if(Date(year+"年"+text,end) is not DateTime value)continue;
            if(end?value>point&&(value-point).TotalDays<=185:Math.Abs((value.Date-point.Date).Days)<=45)return value;
        }
        return null;
    }

    internal List<EventInfo> ParseHonkaiEvents(JsonElement data,DateTime today)
    {
        var rows=data.ArrayOf("list").Take(60)
            .Where(e=>e.ArrayOf("sChanId").Any(x=>x.ValueKind==JsonValueKind.String&&x.GetString() is "694" or "695" or "696" or "697"))
            .Select(e=>(Entry:e,Title:Plain(e.Str("sTitle")),Id:e.Str("iInfoId"),Body:e.Str("sContent"),Posted:Date(e.Str("dtStartTime"),false)))
            .Where(x=>Eligible(x.Title)&&!CommunityTitle.IsMatch(x.Title)&&HonkaiLink(HonkaiSite+x.Id)&&x.Body.Length is >0 and <=160000)
            .Select(x=>(x.Entry,x.Title,x.Id,Body:Plain(x.Body).Replace('：',':'),x.Posted))
            .Where(x=>(x.Posted==null||x.Posted<=today)&&!Exclude.IsMatch(x.Body)).ToArray();

        // dtStartTime/dtEndTime describe the web page, never the event. A relative
        // start needs both a maintenance notice and a same-version, same-day release.
        var maintenance=new HashSet<(string Version,DateTime Day)>();
        var releases=new HashSet<(string Version,DateTime Day)>();
        foreach(var row in rows)
        {
            var match=HonkaiVersion.Match(row.Title);
            if(!match.Success||row.Posted is not DateTime posted)continue;
            string version=match.Groups["version"].Value;
            if(match.Groups["type"].Value=="更新公告"){releases.Add((version,posted.Date));continue;}
            var time=HonkaiMaintenance.Match(row.Body);
            if(time.Success&&HonkaiDate(time.Groups["day"].Value,posted) is DateTime day&&
               TimeOnly.TryParse(time.Groups["begin"].Value,CultureInfo.InvariantCulture,out var start)&&
               TimeOnly.TryParse(time.Groups["finish"].Value,CultureInfo.InvariantCulture,out var end)&&end>start)
                maintenance.Add((version,day));
        }
        releases.IntersectWith(maintenance);
        var releaseDays=releases.GroupBy(x=>x.Version).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single().Day);
        List<EventInfo> result=[];
        foreach(var row in rows)
        {
            if(HonkaiVersion.IsMatch(row.Title))continue;
            // 696 and 697 are the event and supply feeds. Some outfit reruns appear
            // only in 694 (news). 695 service notices can mention unrelated dates.
            var channels=row.Entry.ArrayOf("sChanId").Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()).ToArray();
            if(!channels.Any(x=>x is "696" or "697")&&
                !(channels.Contains("694")&&!channels.Contains("695")&&Participates.IsMatch(row.Title)))continue;
            // A missing main end date must not be replaced by a later prize-exchange window.
            var label=HonkaiLabel.Match(row.Body);
            if(!label.Success)continue;
            int at=label.Index+label.Length;
            var window=HonkaiWindow.Match(row.Body,at,Math.Min(128,row.Body.Length-at));
            if(!window.Success||window.Index!=at)continue;
            string? note=null;
            var start=window.Groups["start"].Value;
            DateTime? begin;
            if(window.Groups["version"].Success)
            {
                if(!releaseDays.TryGetValue(window.Groups["version"].Value,out var release))continue;
                begin=release;note=start;
            }
            else begin=HonkaiDate(start,row.Posted);
            if(begin is not DateTime from||HonkaiDate(window.Groups["end"].Value,from,true) is not DateTime to||!Visible(from,to,today))continue;
            // Channel 697 includes titles such as 跃升武装. An ordinary login
            // campaign may award 补给卡 without opening any supply at all.
            bool supply=channels.Contains("697") ||
                Regex.IsMatch(row.Title,@"补给(?!卡|券|箱|道具|物资)",RegexOptions.None,Rx);
            string category=supply?"补给":row.Title.Contains("作战凭证")?"作战凭证":"限时活动";
            var image=HonkaiCover(row.Entry,row.Id);
            if(image!=null)allowed[image]=1;
            var summary=Plain(row.Entry.Str("sIntro"));
            if(summary.Length==0||Exclude.IsMatch(summary))summary=row.Body;
            if(summary.Length>190)summary=summary[..190]+"…";
            result.Add(new(row.Title,category,Stamp(from),Stamp(to),summary,image,false,HonkaiSite+row.Id,note));
        }
        return result.DistinctBy(e=>e.link).OrderBy(e=>e.end,StringComparer.Ordinal).Take(56).ToList();
    }
}
