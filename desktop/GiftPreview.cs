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
        DateTimeOffset now,CancellationToken ct)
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
        if(ids.Count==0)
        {
            // The navigation shortcut may disappear before redemption closes. Only use the newest official announcement.
            var feed=await Read($"https://bbs-api.mihoyo.com/post/wapi/userPost?uid={author}&size=50&offset=0").ConfigureAwait(false);
            var post=Preview.List(feed,"list").Select(item=>item.At("post"))
                .Where(p=>p.Str("uid")==author&&p.Str("game_id")==board&&!p.Yes("is_deleted")
                    &&Preview.Relevant(p.Str("subject"))&&Regex.IsMatch(p.Str("subject"),"预告|直播兑换码"))
                .OrderByDescending(p=>p.Num("created_at")).FirstOrDefault();
            var content=post.Str("structured_content");
            if(string.IsNullOrWhiteSpace(content))return [];
            var parts=Preview.Parse(content);
            if(parts.ValueKind!=JsonValueKind.Array)throw new InvalidDataException();
            foreach(var part in parts.EnumerateArray())
                if(Preview.Activity(part.At("attributes").Str("link"),game) is string id)ids.Add(id);
        }
        if(ids.Count==0)return [];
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
        var end=Preview.Deadline(index.At("template"),start);
        if(end<=now)return [];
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
            if(!Regex.IsMatch(code,@"\A[\p{L}\p{N}_-]{3,64}\z"))throw new InvalidDataException();
            if(row.At("to_get_time").ValueKind!=JsonValueKind.Undefined)
            {
                // to_get_time is the release time, never a redemption deadline.
                if(!long.TryParse(row.Str("to_get_time"),NumberStyles.None,CultureInfo.InvariantCulture,out long release))
                    throw new InvalidDataException();
                if(release>0&&release<start.ToUnixTimeSeconds())throw new InvalidDataException("兑换码早于当前场次。");
                if(release>now.ToUnixTimeSeconds())continue;
            }
            if(seen.Add(code))result.Add(new(code,"米游社前瞻",end,Preview.Plain(row.Str("title"))));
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
        internal static bool Relevant(string text)=>text.Length<=256&&Regex.IsMatch(text,"前瞻|特别节目|直播兑换码")
            &&!Regex.IsMatch(text,@"海外|国际服|测试服|体验服|先行服|内测|保密|global|beta",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        internal static bool Matches(string title,string game)
        {
            if(!Relevant(title))return false;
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
        internal static DateTimeOffset Deadline(JsonElement template,DateTimeOffset start)
        {
            if(template.ValueKind==JsonValueKind.String)template=Parse(template.GetString()!);
            var tip=Plain(template.Str("codeTipText"));
            const string pattern=@"(?:(\d{4})[年/-])?(\d{1,2})[月/-](\d{1,2})日?\s*(\d{1,2})[:：时](\d{1,2})(?:[:：分](\d{1,2}))?";
            foreach(string sentence in tip.Split('。','！','？'))
            {
                if(!sentence.Contains("兑换码")||!Regex.IsMatch(sentence,"失效|截止|过期|有效期|有效至|有效时间"))continue;
                var dates=Regex.Matches(sentence,pattern,RegexOptions.NonBacktracking);
                if(dates.Count==0)continue;
                var values=dates[^1].Groups;
                int Part(int i)=>values[i].Success?int.Parse(values[i].Value,CultureInfo.InvariantCulture):0;
                int month=Part(2);
                int year=values[1].Success?Part(1):start.Year+(start.Month==12&&month==1?1:0);
                try
                {
                    var end=new DateTimeOffset(year,month,Part(3),Part(4),Part(5),Part(6),TimeSpan.FromHours(8));
                    if(end<=start)throw new InvalidDataException();
                    return end;
                }
                catch(ArgumentOutOfRangeException ex){throw new InvalidDataException("前瞻有效期有误。",ex);}
            }
            throw new InvalidDataException("未能核实前瞻兑换码有效期。");
        }
    }
}
