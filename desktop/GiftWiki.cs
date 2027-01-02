using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Lacr;

internal sealed partial class GiftCodes
{
    private const string WikiPlanet="https://wiki.biligame.com/xbgd/%E7%A6%8F%E5%88%A9%E5%85%91%E6%8D%A2%E7%A0%81";
    private const string WikiZzz="https://wiki.biligame.com/zzz/%E5%85%91%E6%8D%A2%E7%A0%81";
    private const string WikiRail="https://wiki.biligame.com/sr/api.php?action=query&prop=revisions&titles=%E5%85%91%E6%8D%A2%E7%A0%81&rvprop=content&rvslots=main&format=json";
    internal static bool WikiUrl(string url)=>url is WikiPlanet or WikiZzz or WikiRail;

    internal static async Task<List<GiftCode>> WikiCodes(string game,Func<string,CancellationToken,Task<string>> get,
        DateTimeOffset now,CancellationToken ct,bool retainEnds=false)
    {
        ct.ThrowIfCancellationRequested();
        string url=game switch {"nap"=>WikiZzz,"hyg"=>WikiPlanet,"hkrpg"=>WikiRail,_=>""};
        if(url=="")return [];
        string body=await get(url,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        try
        {
            if(url==WikiRail)return DistinctCodes(RailWikiRows(body,now,ct),now,retainEnds);
            var section=WikiSection(body,url);
            List<GiftCode> gifts=[];
            HashSet<string> groups=[];
            string region="";
            foreach(var element in section.Elements())
            {
                ct.ThrowIfCancellationRequested();
                if(element.Name=="p")continue;
                if(element.Name=="h3"&&region=="")
                {
                    region=element.Value.Trim();
                    if((region!="国服"&&(game!="nap"||region!="通用"))||!groups.Add(region)||
                        !element.Elements("span").Any(x=>(string?)x.Attribute("id")==region&&x.Value==region))
                        throw new InvalidDataException();
                    continue;
                }
                if(element.Name!="table"||region==""||element.Attribute("hidden")!=null||
                    ((string?)element.Attribute("class"))?.Split(' ').Contains("wikitable")!=true)
                    throw new InvalidDataException();
                WikiRows(element,region,game=="hyg",now,gifts,ct);
                region="";
            }
            if(region!=""||!groups.Contains("国服"))throw new InvalidDataException();
            return DistinctCodes(gifts,now,retainEnds);
        }
        catch(XmlException ex){throw new InvalidDataException(null,ex);}
        catch(JsonException ex){throw new InvalidDataException(null,ex);}
    }

    // Star Rail supplies the five-column China table in MediaWiki's public revision.
    // Stop at its own table boundary even if other sections also have "通用" rows.
    private static List<GiftCode> RailWikiRows(string body,DateTimeOffset now,CancellationToken ct)
    {
        if(body.Length>512*1024)throw new InvalidDataException();
        using var doc=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=12,AllowDuplicateProperties=false});
        var page=doc.RootElement.At("query").At("pages").At("265");
        if(page.Num("pageid")!=265||page.Num("ns")!=0||page.Str("title")!="兑换码"||
            page.ArrayOf("revisions").ToArray() is not [var revision])throw new InvalidDataException();
        var content=revision.At("slots").At("main").Str("*");
        var lines=content.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        int start=Array.IndexOf(lines,"==可使用==");
        if(start<0||start+5>=lines.Length||Array.LastIndexOf(lines,"==可使用==")!=start||
            lines[start+1]!="===国服==="||!lines[start+2].StartsWith("""{| class="wikitable" """,StringComparison.Ordinal)||
            lines[start+3]!="|-"||lines[start+4].Replace(" ","")!="!兑换码!!来源!!奖励!!区服!!有效期")
            throw new InvalidDataException();
        List<GiftCode> gifts=[];
        for(int i=start+5;i<lines.Length&&i<=start+5+2*128;i+=2)
        {
            ct.ThrowIfCancellationRequested();
            if(lines[i]=="|}")return gifts;
            if(lines[i]!="|-"||i+1>=lines.Length||!lines[i+1].StartsWith('|'))throw new InvalidDataException();
            var fields=lines[i+1][1..].Split("||",StringSplitOptions.TrimEntries);
            if(fields.Length!=5)throw new InvalidDataException();
            if(fields[3] is not ("国服" or "通用")||Announcements.Restricted.IsMatch(lines[i+1])||
                !WikiExpiry(fields[4],"暂无",now,out var end))continue;
            // Treat templates as inert text. Only read exact item/count pairs.
            var items=Regex.Matches(fields[2],@"\{\{图标\|([\u4e00-\u9fff]{1,20})\|([1-9][0-9]{0,6})\}\}",
                RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(100));
            string reward=items.Sum(x=>x.Length)==fields[2].Length?
                string.Join("、",items.Select(x=>x.Groups[1].Value+"×"+x.Groups[2].Value)):"";
            gifts.Add(new(Feeds.Code(fields[0]),"BWIKI",end,Feeds.Reward(reward),uncertain:true));
        }
        throw new InvalidDataException();
    }

    private static bool WikiExpiry(string label,string undated,DateTimeOffset now,out DateTimeOffset? end)
    {
        end=null;
        if(label==undated)return true;
        if(!DateTime.TryParseExact(label,["yyyy-M-d H:mm","yyyy-M-d H:mm:ss","yyyy/M/d H:mm","yyyy/M/d H:mm:ss"],
            CultureInfo.InvariantCulture,DateTimeStyles.None,out var local))return false;
        end=new DateTimeOffset(local,ChinaOffset);
        // An active table can carry the previous preview's date. Never contribute
        // that expired date to another source's history.
        return end>now;
    }

    // Parse only the requested game's active CN section. Tables below the first
    // archive header contain removal dates, not reliable redemption deadlines.
    private static XElement WikiSection(string page,string url)
    {
        if(page.Length>1024*1024)throw new InvalidDataException();
        page=Regex.Replace(page,@"<!--.*?-->|<script\b.*?</script\s*>|<style\b.*?</style\s*>|<template\b.*?</template\s*>","",
            RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking,
            TimeSpan.FromMilliseconds(400));
        string meta=$"""<meta property="og:url" content="{url}"/>""";
        const string property="<meta property=\"og:url\"";
        int identity=page.IndexOf(meta,StringComparison.Ordinal);
        int main=page.IndexOf("<div id=\"mw-content-text\"",StringComparison.Ordinal);
        if(identity<0||main<identity||page.IndexOf(property,StringComparison.Ordinal)!=identity||
            page.LastIndexOf(property,StringComparison.Ordinal)!=identity)throw new InvalidDataException();
        string title=url==WikiPlanet?"兑换码":"可使用";
        string heading=$"""<span class="mw-headline" id="{title}">{title}</span></h2>""";
        int start=page.IndexOf(heading,main,StringComparison.Ordinal);
        if(start<0||page.LastIndexOf(heading,StringComparison.Ordinal)!=start)throw new InvalidDataException();
        start+=heading.Length;
        int stop=page.IndexOf("""<span class="mw-headline" id="国际服">国际服</span></h3>""",start,StringComparison.Ordinal);
        if(stop<0)throw new InvalidDataException();
        stop=page.LastIndexOf("<h3>",stop,StringComparison.Ordinal);
        if(stop<=start||stop-start>256*1024)throw new InvalidDataException();
        int archived=page.IndexOf("<h4>",start,stop-start,StringComparison.Ordinal);
        if(archived>=0)stop=archived;
        using var reader=XmlReader.Create(new StringReader("<section>"+page[start..stop]+"</section>"),
            new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=260*1024});
        return XElement.Load(reader);
    }

    private static void WikiRows(XElement table,string region,bool planet,DateTimeOffset now,List<GiftCode> gifts,CancellationToken ct)
    {
        string[] expected=planet?["兑换码","奖励","有效期"]:["兑换码","来源","奖励","区服","有效期","备注"];
        if(table.Elements().ToArray() is not [var body]||body.Name!="tbody"||
            body.Elements().ToArray() is not [var head,.. var rows]||head.Name!="tr"||rows.Length>128||
            !head.Elements("th").Select(x=>x.Value.Trim()).SequenceEqual(expected))throw new InvalidDataException();
        foreach(var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var cells=row.Elements().ToArray();
            if(row.Name!="tr"||cells.Length!=expected.Length||cells.Any(x=>x.Name!="td"))throw new InvalidDataException();
            if(row.HasAttributes||cells.Any(x=>x.HasAttributes))throw new InvalidDataException();
            if(cells.Any(x=>Announcements.Restricted.IsMatch(x.Value)))continue;
            if(!planet&&(cells[3].Value.Trim()!=region||cells[5].Value.Trim()!=""))continue;
            var key=cells[0];
            if(planet)
            {
                if(key.Elements().ToArray() is not [var code]||code.Name!="code"||code.HasAttributes||
                    code.Value!=key.Value.Trim())throw new InvalidDataException();
                key=code;
            }
            var expiry=cells[planet?2:4];
            if(key.HasElements||expiry.HasElements)throw new InvalidDataException();
            if(!WikiExpiry(expiry.Value.Trim(),planet?"未公布":"永久有效",now,out var end))continue;
            string reward=cells[planet?1:2].Value.Trim().Replace("\u00a0","");
            gifts.Add(new(Feeds.Code(key.Value),"BWIKI",end,Feeds.Reward(reward),uncertain:true));
        }
    }
}
