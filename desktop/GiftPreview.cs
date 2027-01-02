using System.Globalization;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;

namespace Lacr;

internal sealed partial class GiftCodes
{
    internal static async Task<List<GiftCode>> Live(string game,Func<string,string?,CancellationToken,Task<string>> get,
        DateTimeOffset now,CancellationToken ct,bool retainEnds=false)
    {
        ct.ThrowIfCancellationRequested();
        var (board,author)=game switch
        {
            "hk4e"=>("2","75276539"), "hkrpg"=>("6","288909600"), "nap"=>("8","152039148"), _=>("","")
        };
        if(board=="")return [];
        async Task<JsonElement> Read(string url,string? id=null)
        {
            ct.ThrowIfCancellationRequested();
            var body=await get(url,id,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var response=Preview.Parse(body);
            var data=response.At("data");
            if(response.Num("retcode")!=0||data.ValueKind!=JsonValueKind.Object)
                throw new InvalidDataException("米游社前瞻数据暂不可用。");
            return data;
        }

        var home=await Read($"https://bbs-api.miyoushe.com/apihub/api/home/new?gids={board}&parts=1%2C3%2C4").ConfigureAwait(false);
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var nav in Preview.List(home,"navigator"))
        {
            if(!Preview.Relevant(nav.Str("name")))continue;
            foreach(var field in new[]{"app_path","web_path","link"})
                if(Preview.Activity(nav.Str(field),game) is string id)ids.Add(id);
        }
        JsonElement[]? feed=null;
        async Task<JsonElement[]> OfficialPosts()=>feed??=await AuthorPosts(author,board,now,
            (url,token)=>get(url,null,token),ct).ConfigureAwait(false);
        if(ids.Count==0)
        {
            // The navigation shortcut may disappear before redemption closes. Only use the newest official announcement.
            var posts=await OfficialPosts().ConfigureAwait(false);
            var post=posts.Select(item=>item.At("post"))
                .Where(p=>Preview.IsAnnouncement(p,author,board))
                .OrderByDescending(p=>p.Num("created_at")).FirstOrDefault();
            var content=post.Str("structured_content");
            if(!string.IsNullOrWhiteSpace(content))
            {
                var parts=Preview.Parse(content);
                if(parts.ValueKind!=JsonValueKind.Array)throw new InvalidDataException();
                foreach(var part in parts.EnumerateArray())
                    if(Preview.Activity(part.At("attributes").Str("link"),game) is string id)ids.Add(id);
            }
            if(ids.Count==0)
            {
                return Preview.WithoutLiveLink(posts,game,board,author,now,retainEnds);
            }
        }
        if(ids.Count>3)throw new InvalidDataException();
        string current="";
        JsonElement index=default;
        var start=DateTimeOffset.MinValue;
        foreach(string id in ids)
        {
            var scene=await Read("https://api-takumi.mihoyo.com/event/miyolive/index",id).ConfigureAwait(false);
            var info=scene.At("live");
            if(scene.At("streamer").Str("aid")!=author||!Preview.Matches(info.Str("title"),game)
                ||!Preview.Source(scene,game,id)||!Preview.Source(info,game,id))
                throw new InvalidDataException("未能核实前瞻场次。");
            if(!DateTime.TryParseExact(info.Str("start"),"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out var local))throw new InvalidDataException();
            var time=new DateTimeOffset(local,TimeSpan.FromHours(8));
            if(time>start)(current,index,start)=(id,scene,time);
        }
        var live=index.At("live");
        if(start>now||live.Num("remain")>0)return [];
        var end=Preview.Deadline(index.At("template"),start)
            ??Preview.RecapDeadline(await OfficialPosts().ConfigureAwait(false),game,board,author,live.Str("title"),start,now);
        if(end.From>now||end.End<=now&&(!retainEnds||end.End<=now-SourceLookback))return [];
        string version=live.Str("code_ver");
        if(!Regex.IsMatch(version,@"\A[a-zA-Z0-9._-]{1,80}\z"))throw new InvalidDataException();
        var data=await Read($"https://api-takumi-static.mihoyo.com/event/miyolive/refreshCode?version={version}&time={now.ToUnixTimeSeconds()}",
            current).ConfigureAwait(false);
        if(!Preview.Source(data,game,current)||data.At("code_list") is {ValueKind:JsonValueKind.Array} list&&list.GetArrayLength()>32)
            throw new InvalidDataException();
        var result=new List<GiftCode>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var row in Preview.List(data,"code_list"))
        {
            ct.ThrowIfCancellationRequested();
            if(!Preview.Source(row,game,current)||row.At("code").ValueKind!=JsonValueKind.String)throw new InvalidDataException();
            var code=row.Str("code").Trim();
            if(code=="")continue;
            if(!Feeds.IsCode(code))throw new InvalidDataException();
            if(row.At("to_get_time").ValueKind!=JsonValueKind.Undefined)
            {
                // to_get_time is the release time, never a redemption deadline.
                if(!long.TryParse(row.Str("to_get_time"),NumberStyles.None,CultureInfo.InvariantCulture,out long release))
                    throw new InvalidDataException();
                if(release>0&&release<start.ToUnixTimeSeconds())throw new InvalidDataException("兑换码早于当前场次。");
                if(release>=end.End?.ToUnixTimeSeconds())throw new InvalidDataException("兑换码发放时间晚于截止时间。");
                if(release>now.ToUnixTimeSeconds())continue;
            }
            if(seen.Add(code))result.Add(new(code,"米游社前瞻",end.End,Preview.Reward(row.Str("title")),end.DayOnly,dateOnly:end.DayOnly));
        }
        return result;
    }

    private static class Preview
    {
        internal static JsonElement Parse(string body)
        {
            try{return Fields.Parse(body);}
            catch(JsonException ex){throw new InvalidDataException("米游社前瞻格式有变。",ex);}
        }
        internal static JsonElement.ArrayEnumerator List(JsonElement data,string name)=>
            data.At(name) is {ValueKind:JsonValueKind.Array} rows?rows.EnumerateArray():throw new InvalidDataException();
        internal static bool IsAnnouncement(JsonElement post,string author,string board)=>
            post.Str("uid")==author&&post.Str("game_id")==board&&!post.Yes("is_deleted")&&post.Num("is_deleted") is null or 0
            &&Matches(post.Str("subject"),board switch{"2"=>"hk4e","6"=>"hkrpg",_=>"nap"})
            &&Regex.IsMatch(post.Str("subject"),"预告|直播兑换码");
        internal static bool Relevant(string text,bool recap=false)=>text.Length<=256
            &&(Regex.IsMatch(text,"前瞻|特别节目|直播兑换码")||recap&&text.Contains("情报总览"))
            &&!Regex.IsMatch(text,@"海外|国际服|测试服|体验服|先行服|内测|保密|global|beta",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        internal static bool Matches(string title,string game,bool recap=false)
        {
            if(!Relevant(title,recap))return false;
            var named=Regex.Match(title,"原神|星穹铁道|星铁|崩铁|绝区零").Value;
            return named switch{"原神"=>game=="hk4e","星穹铁道" or "星铁" or "崩铁"=>game=="hkrpg","绝区零"=>game=="nap",_=>true};
        }
        internal static bool Source(JsonElement data,string game,string activity)
        {
            static bool Allows(JsonElement field,string value,string? alternative=null)=>field.ValueKind==JsonValueKind.Undefined
                ||field.ValueKind==JsonValueKind.String&&(field.GetString()==value||field.GetString()==alternative);
            return Allows(data.At("act_id"),activity)&&Allows(data.At("game_biz"),game,game+"_cn")
                &&Allows(data.At("server"),"cn")&&Allows(data.At("region"),"cn");
        }
        internal static string? Activity(string address,string game)
        {
            if(address.Length>2048||!Uri.TryCreate(address,UriKind.Absolute,out var page)||page.Scheme!="https"
                ||!page.IsDefaultPort||page.UserInfo!="")return null;
            if(!(page.Host=="webstatic.mihoyo.com"&&page.AbsolutePath=="/bbs/event/live/index.html")
                &&!(page.Host=="act.mihoyo.com"&&page.AbsolutePath.Contains("/live/",StringComparison.Ordinal)))return null;
            var query=HttpUtility.ParseQueryString(page.Query);
            if(query["game_biz"] is string biz&&biz!=game&&biz!=game+"_cn"
                ||query["server"] is not (null or "cn")||query["region"] is not (null or "cn"))return null;
            string? id=query["act_id"];
            return id!=null&&Regex.IsMatch(id,@"\A[a-zA-Z0-9_-]{1,80}\z")?id:null;
        }
        internal static string Plain(string text)
        {
            if(text.Length>2048)throw new InvalidDataException();
            return Regex.Replace(Regex.Replace(WebUtility.HtmlDecode(text),"<[^>]*>","",RegexOptions.NonBacktracking),@"\s+"," ").Trim();
        }
        internal static string Reward(string html)
        {
            if(html.Length>2048)throw new InvalidDataException();
            return Plain(Regex.Replace(html,@"</p>\s*<p\b","、<p",RegexOptions.IgnoreCase|RegexOptions.NonBacktracking)).Replace('*','×');
        }
        internal static Cutoff? Deadline(JsonElement template,DateTimeOffset start)
        {
            if(template.ValueKind==JsonValueKind.String)template=Parse(template.GetString()!);
            if(template.ValueKind!=JsonValueKind.Object||template.At("codeTipText").ValueKind
                is not (JsonValueKind.String or JsonValueKind.Null or JsonValueKind.Undefined))throw new InvalidDataException();
            var tip=Plain(template.Str("codeTipText"));
            if(tip.Length==0)return null;
            if(tip.Contains("兑换码")&&WrittenDeadline.TryRead(tip,start,out var end)&&end.End>start)return end;
            throw new InvalidDataException("未能核实前瞻兑换码有效期。");
        }

        // With a live link the recap supplies only the missing expiry. Never combine
        // a code list from one program with a different program's activity ID.
        private static string Version(string title)
        {
            var match=Regex.Match(title,@"(?<![0-9.])([0-9]{1,2}\.[0-9]{1,2})\s*(?:版本|前瞻)");
            return match.Success&&!match.NextMatch().Success?match.Groups[1].Value:"";
        }
        internal static Cutoff RecapDeadline(JsonElement[] feed,string game,string board,string author,string title,
            DateTimeOffset start,DateTimeOffset now)
        {
            var version=Version(title);
            if(version=="")throw new InvalidDataException("未能核实前瞻场次。");
            var ends=Recaps(feed,game,board,author,now,start,version).Select(r=>r.Deadline).Distinct().Take(2).ToArray();
            if(ends.Length!=1||ends[0].End<=start)throw new InvalidDataException("未能核实前瞻兑换码有效期。");
            return ends[0];
        }
        private sealed record Recap(string Version,Cutoff Deadline,string Title,string Body,int? Forum);
        private static readonly Regex RailGroup=new(
            @"本次前瞻特别节目兑换码(?:（星琼[*×]300）)?[：:][ \t]*\n(?<one>[a-zA-Z0-9]{12})\n(?<two>[a-zA-Z0-9]{12})\n(?<three>[a-zA-Z0-9]{12})\n[*]?兑换码将于",
            RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(100));

        internal static List<GiftCode> WithoutLiveLink(JsonElement[] posts,string game,string board,string author,
            DateTimeOffset now,bool history)
        {
            var result=new List<GiftCode>();
            foreach(var group in Recaps(posts,game,board,author,now).GroupBy(r=>r.Version))
            {
                var end=group.First().Deadline;
                if(end.From>now||end.End<=now&&(!history||game!="hkrpg"||end.End<=now-SourceLookback))continue;
                var codes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if(game=="hkrpg")
                {
                    // The official Star Rail summary publishes the three codes together.
                    // The 300 jade total is not the reward for each individual code.
                    foreach(var recap in group.Where(r=>r.Forum==53&&r.Title.Contains("前瞻节目速览")))
                    {
                        var match=RailGroup.Match(recap.Body);
                        if(!match.Success||match.NextMatch().Success)continue;
                        foreach(string name in new[]{"one","two","three"})codes.Add(match.Groups[name].Value);
                    }
                }
                if(codes.Count==0&&end.End<=now)continue;
                // Missing navigation during a confirmed active window is not a withdrawal.
                if(codes.Count!=3||group.Any(r=>r.Deadline!=end))throw new InvalidDataException("未能核实前瞻场次。");
                result.AddRange(codes.Select(code=>new GiftCode(code,"米游社前瞻",end.End,uncertain:end.DayOnly,dateOnly:end.DayOnly)));
            }
            return DistinctCodes(result,now,history);
        }

        private static IEnumerable<Recap> Recaps(JsonElement[] feed,string game,string board,string author,
            DateTimeOffset now,DateTimeOffset? start=null,string? version=null)
        {
            // Bind missing deadlines to the broadcast day. Standalone Star Rail
            // summaries also provide dated codes for the normal history window.
            var earliest=(start?.AddDays(-1)??now-(game=="hkrpg"?SourceLookback:Retain)).ToUnixTimeSeconds();
            var latest=Math.Min(now.ToUnixTimeSeconds(),start?.AddDays(1).ToUnixTimeSeconds()??long.MaxValue);
            foreach(var item in feed)
            {
                var p=item.At("post");
                var user=item.At("user");
                var subject=p.Str("subject");
                if(p.Str("uid")!=author||user.Str("uid")!=author||user.At("certification").Num("type")!=1
                    ||!p.At("post_status").Yes("is_official")||p.Str("game_id")!=board||p.Num("is_deleted")!=0
                    ||p.At("is_missing").ValueKind!=JsonValueKind.False||!Matches(subject,game,recap:true)
                    ||subject.Contains("预告")||Announcements.Restricted.IsMatch(subject)
                    ||!long.TryParse(p.Str("created_at"),out var posted)||posted<earliest||posted>latest)continue;
                var postVersion=Version(subject);
                if(postVersion==""||version!=null&&postVersion!=version)continue;
                var rich=p.Str("structured_content");
                if(rich.Length is 0 or >128*1024)continue;
                var body=Announcements.Body(rich);
                var anchor=start??DateTimeOffset.FromUnixTimeSeconds(posted).ToOffset(ChinaOffset);
                if(!Announcements.Restricted.IsMatch(body)&&!body.Contains("私信")&&body.Contains("兑换码")
                    &&WrittenDeadline.TryRead(body,anchor,out var end)&&end.End!=null)
                    yield return new(postVersion,end,subject,body,p.Num("f_forum_id"));
            }
        }
    }
}
