using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed partial class GiftCodes
{
    private const string PlanetPage="https://mumu-petitplanet.com/zh-cn/codes/";
    private const string PlanetFeed="https://petiti-planet.holyfox.net/api/codes";
    internal static bool PlanetUrl(string url)=>url is PlanetPage or PlanetFeed;

    internal static async Task<List<GiftCode>> PlanetCodes(Func<string,CancellationToken,Task<string>> get,
        DateTimeOffset now,CancellationToken ct,bool retainEnds=false)
    {
        ct.ThrowIfCancellationRequested();
        var pages=await Task.WhenAll(get(PlanetPage,ct),get(PlanetFeed,ct)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        try
        {
            var mainland=Planet.Mainland(pages[0],ct);
            var gifts=Planet.Intersection(pages[1],mainland,ct);
            ct.ThrowIfCancellationRequested();
            return DistinctCodes(gifts,now,retainEnds);
        }
        catch(Exception ex) when(ex is JsonException or RegexMatchTimeoutException)
        {throw new InvalidDataException(null,ex);}
    }

    // Holyfox does not identify the server. Its rows must agree with the
    // explicitly mainland section of the public page, including missing dates.
    private static class Planet
    {
        private static Regex Pattern(string expression)=>new(expression,
            RegexOptions.NonBacktracking|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(300));
        private static readonly Regex Ignore=Pattern(
            @"(?is)<!--.*?-->|<script\b.*?</script\s*>|<style\b.*?</style\s*>|<template\b.*?</template\s*>");
        private static readonly Regex Scope=Pattern(@" data-astro-cid-[a-z0-9]+");
        private static readonly Regex Count=Pattern("""<b data-cn-n>0</b> / ([0-9]{1,3})</p></div><ul class="codes">""");
        private static readonly Regex Entry=Pattern(
            """\A<li class="codebox" data-code="([^"]+)" data-exp(?:="([^"]+)")?><code>([^<]+)</code><div class="acts"><button type="button" class="pill-btn rough" data-copy="([^"]+)">复制</button></div>""");

        internal static Dictionary<string,DateTimeOffset?> Mainland(string page,CancellationToken ct)
        {
            if(page.Length>512*1024)throw new InvalidDataException();
            page=Scope.Replace(Ignore.Replace(page,""),"");
            const string start="""<section class="sec" aria-labelledby="cn" data-only="zh-CN"><div class="sec-head"><h2 id="cn">国服专用</h2>""";
            int pos=page.IndexOf(start,StringComparison.Ordinal);
            if(!page.Contains("<link rel=\"canonical\" href=\""+PlanetPage+"\">",StringComparison.Ordinal)||
                pos<0||page.LastIndexOf(start,StringComparison.Ordinal)!=pos)throw new InvalidDataException();
            int stop=page.IndexOf("</section>",pos,StringComparison.Ordinal);
            if(stop<0)throw new InvalidDataException();
            string section=page[pos..stop];
            var count=Count.Match(section);
            if(!count.Success||count.NextMatch().Success||section.IndexOf("<section",1,StringComparison.Ordinal)>=0||
                !section.EndsWith("</ul>",StringComparison.Ordinal))throw new InvalidDataException();
            int total=int.Parse(count.Groups[1].Value,CultureInfo.InvariantCulture);
            if(total>128)throw new InvalidDataException();
            string list=section[(count.Index+count.Length)..^5];
            var codes=new Dictionary<string,DateTimeOffset?>(StringComparer.Ordinal);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int offset=0;
            while(offset<list.Length)
            {
                ct.ThrowIfCancellationRequested();
                int end=list.IndexOf("</li>",offset,StringComparison.Ordinal);
                if(end<0||end-offset>8192||codes.Count>=total)throw new InvalidDataException();
                string row=list[offset..end];
                offset=end+5;
                var match=Entry.Match(row);
                if(!match.Success||row.IndexOf("<li",1,StringComparison.Ordinal)>=0||
                    row.Contains("</ul>",StringComparison.Ordinal))throw new InvalidDataException();
                var fields=match.Groups;
                string code=fields[1].Value;
                if(!Feeds.IsCode(code)||code!=fields[3].Value||code!=fields[4].Value||!seen.Add(code))
                    throw new InvalidDataException();
                DateTimeOffset? expires=null;
                if(fields[2].Success)
                {
                    if(!DateTimeOffset.TryParseExact(fields[2].Value,"yyyy-MM-dd'T'HH:mm:sszzz",CultureInfo.InvariantCulture,
                        DateTimeStyles.None,out var time)||time.Offset!=ChinaOffset)throw new InvalidDataException();
                    expires=time;
                }
                string shown=expires?.ToString("yyyy/M/d HH:mm（UTC+8）",CultureInfo.InvariantCulture)??"没公布";
                if(!row.Contains(">到期："+shown+" <em data-left>",StringComparison.Ordinal))throw new InvalidDataException();
                codes.Add(code,expires);
            }
            if(codes.Count!=total)throw new InvalidDataException();
            return codes;
        }

        internal static List<GiftCode> Intersection(string body,Dictionary<string,DateTimeOffset?> mainland,CancellationToken ct)
        {
            if(body.Length>128*1024)throw new InvalidDataException();
            using var doc=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=6,AllowDuplicateProperties=false});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||root.Str("author")!="MortalCat"||
                root.EnumerateObject().Any(p=>p.Name is not ("author" or "codes"))||
                !root.TryGetProperty("codes",out var rows)||rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()>128)
                throw new InvalidDataException();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<GiftCode> result=[];
            foreach(var item in rows.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                if(item.ValueKind!=JsonValueKind.Object||item.EnumerateObject().Count()!=4||
                    item.EnumerateObject().Any(p=>p.Value.ValueKind!=JsonValueKind.String||
                        p.Name is not ("code" or "reward" or "all_rewards" or "expires_at")))throw new InvalidDataException();
                string code=item.Str("code"),reward=item.Str("reward"),date=item.Str("expires_at");
                if(!Feeds.IsCode(code)||!seen.Add(code)||reward.Length==0||Feeds.Reward(reward)!=reward)
                    throw new InvalidDataException();
                DateTimeOffset? expires=null;
                if(date.Length!=0)
                {
                    if(!DateTime.TryParseExact(date,"yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture,
                        DateTimeStyles.None,out var local))throw new InvalidDataException();
                    expires=new DateTimeOffset(local,ChinaOffset);
                }
                if(mainland.TryGetValue(code,out var cutoff)&&cutoff==expires)
                    result.Add(new(code,"木木与 Holyfox",expires,reward.Replace('*','×'),true));
            }
            return result;
        }
    }
}
