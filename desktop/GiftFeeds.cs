using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Lacr;

internal sealed partial class GiftCodes
{
    internal const string ObservatoryUrl="https://act-api-takumi-static.mihoyo.com/hoyowiki/genshin/wapi/entry_page?entry_page_id=501526";

    internal static async Task<List<GiftCode>> Observatory(string game,Func<string,CancellationToken,Task<string>> get,
        DateTimeOffset now,CancellationToken ct,bool retainEnds=false)
    {
        ct.ThrowIfCancellationRequested();
        if(game!="hk4e")return [];
        string body=await get(ObservatoryUrl,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if(body.Length>512*1024)throw new InvalidDataException();
        var options=new JsonDocumentOptions{MaxDepth=16,AllowDuplicateProperties=false};
        using var doc=JsonDocument.Parse(body,options);
        var page=doc.RootElement.At("data").At("page");
        var modules=page.At("modules");
        if(doc.RootElement.Num("retcode")!=0||page.Str("id")!="501526"||page.Str("name")!="【观测枢】原神兑换码查询"||
            page.Str("status")!="Online"||page.At("beta").ValueKind!=JsonValueKind.False||
            modules.ValueKind!=JsonValueKind.Array||modules.GetArrayLength()>64)throw new InvalidDataException();
        const string permanent="国服永久兑换码",limited="国服限时兑换码";
        HashSet<string> sections=[];
        List<GiftCode> gifts=[];
        foreach(var module in modules.EnumerateArray())
        {
            var name=module.Str("name");
            if(name is not (permanent or limited)||module.Yes("is_hidden"))continue;
            if(module.At("is_hidden").ValueKind!=JsonValueKind.False||!sections.Add(name)||
                module.ArrayOf("components").ToArray() is not [var entry]||entry.Str("component_id")!="copy_base_info")
                throw new InvalidDataException();
            using var component=JsonDocument.Parse(entry.Str("data"),options);
            var list=component.RootElement.At("list");
            if(list.ValueKind!=JsonValueKind.Array||list.GetArrayLength()>128)throw new InvalidDataException();
            DateTimeOffset? end=null;
            foreach(var row in list.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                if(row.At("value").ValueKind!=JsonValueKind.String||row.At("key").ValueKind!=JsonValueKind.String||
                    row.Str("key").Length>2048)throw new InvalidDataException();
                string key=Regex.Replace(row.Str("key"),@"</?p>|</?span(?: style=""[^""]*"")?>","",
                    RegexOptions.NonBacktracking,TimeSpan.FromMilliseconds(100)).Trim();
                if(key.Contains('<')||key.Contains('>'))throw new InvalidDataException();
                // The blank code row starts a group. A missing or malformed group
                // deadline must never turn a limited code into a permanent one.
                if(name==limited&&row.Str("value")=="")
                {
                    const string prefix="有效期至";
                    if(!key.StartsWith(prefix,StringComparison.Ordinal)||!DateTime.TryParseExact(key[prefix.Length..].Trim(),
                        ["yyyy年M月d日H:mm:ss","yyyy年M月d日 H:mm:ss","yyyy年M月d日H:mm","yyyy年M月d日 H:mm"],
                        CultureInfo.InvariantCulture,DateTimeStyles.None,out var stamp))throw new InvalidDataException();
                    end=new DateTimeOffset(stamp,ChinaOffset);
                    continue;
                }
                if(name==limited&&end==null)throw new InvalidDataException();
                if(Announcements.Restricted.IsMatch(key))continue;
                gifts.Add(new(Feeds.Code(row.Str("value")),"观测枢",end,Feeds.Reward(key.Replace('*','×')),uncertain:true));
            }
        }
        if(!sections.Contains(permanent))throw new InvalidDataException();
        return DistinctCodes(gifts,now,retainEnds);
    }

    internal static async Task<List<GiftCode>> Lists(string game,Func<string,CancellationToken,Task<string>> get,
        DateTimeOffset now,CancellationToken ct,bool retainEnds=false)
    {
        ct.ThrowIfCancellationRequested();
        var (primary,mirror)=game switch
        {
            "hk4e"=>("https://cnb.cool/bettergi/genshin-redeem-code/-/git/raw/main/codes.json",
                     "https://raw.githubusercontent.com/babalae/genshin-redeem-code/main/codes.json"),
            "hkrpg"=>("https://m7a.top/assets/config/redemption_codes.json",
                      "https://raw.githubusercontent.com/moesnow/March7thAssistant/main/assets/config/redemption_codes.json"),
            _=>("","")
        };
        if(primary=="")return [];
        async Task<List<GiftCode>> Read(string url)
        {
            ct.ThrowIfCancellationRequested();
            string body=await get(url,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            try{return Feeds.ParseList(body,game,now,ct,retainEnds);}
            catch(JsonException ex){throw new InvalidDataException("兑换码清单格式有变。",ex);}
        }
        try{return await Read(primary).ConfigureAwait(false);}
        catch(Exception ex) when(ex is HttpRequestException or IOException or InvalidDataException or TimeoutException
            or TaskCanceledException {InnerException:TimeoutException})
        {
            // An empty or fully expired list is authoritative. Only try the same project's mirror on failure.
            return await Read(mirror).ConfigureAwait(false);
        }
    }

    internal static async Task<List<GiftCode>> CommunityCodes(string game,Func<string,CancellationToken,Task<string>> get,
        DateTimeOffset now,CancellationToken ct,bool retainEnds=false)
    {
        ct.ThrowIfCancellationRequested();
        string url=game switch
        {
            "hk4e"=>"https://gachage.win/zh/genshin/codes/",
            "hkrpg"=>"https://gachage.win/zh/hsr/codes/",
            "nap"=>"https://gachage.win/zh/zzz/codes/",
            _=>""
        };
        if(url=="")return [];
        string page=await get(url,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        try{return Feeds.ParsePanel(page,url,now,ct,retainEnds);}
        catch(Exception ex) when(ex is XmlException or RegexMatchTimeoutException)
        {throw new InvalidDataException("国服兑换码页面格式有变。",ex);}
    }

    // Gachage's CN panels as read on 2026-12-29. No guaranteed lifetime or verification of redemption.
    internal static IEnumerable<GiftCode> Bundled(string game)=>game switch
    {
        "hk4e"=>[new("yuanshen","Gachage",null,"原石×50、大英雄的经验×3",true)],
        "hkrpg"=>[
            new("SR8888","Gachage",null,"星琼×50、冒险记录×3、凝缩以太×3、信用点×10000",true),
            new("OMEGA","Gachage",null,"星琼×60、燃料×1",true),
            new("CREATIONNYMPH","Gachage",null,"星琼×60、燃料×1",true),
            new("FAREWELL","Gachage",null,"星琼×60、燃料×1",true),
            new("IFYOUAREREADINGTHIS","Gachage",null,"星琼×60、燃料×1",true)
        ],
        "nap"=>[new("ZZZ888","Gachage",null,"菲林×50",true)],
        _=>[]
    };

    private static class Feeds
    {
        private static readonly TimeSpan China=TimeSpan.FromHours(8);
        // March7th uses this exact instant for its ongoing list. Other dates, years and feeds are independent.
        private static readonly DateTimeOffset MarchPlaceholder=new(2099,12,31,23,59,59,China);
        private static readonly TimeSpan Limit=TimeSpan.FromMilliseconds(250);
        private static readonly Regex OtherRegion=new(
            @"国际|國際|海外|外服|台服|港澳|日服|韩服|美服|欧服|亚服|东南亚|全球服|非国服|渠道服|测试服|体验服|先行服|内测|保密|Global|Overseas|Beta|\b(?:OS|US|EU|JP|KR|TW|SEA|Asia)\b|星穹铁道|绝区零",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Limit);

        internal static string Code(string? value)
        {
            string code=value?.Trim()??"";
            if(!IsCode(code))throw new InvalidDataException("兑换码格式异常。");
            return code;
        }

        // Use Unicode scalar values throughout. UTF-16 character classes split supplementary Han characters.
        internal static bool IsCode(string code,bool announcement=false)
        {
            if(code.Length is <3 or >64||code is "暂无兑换码" or "暂未公布" or "未公布" or "待公布" or "敬请期待" or "无兑换码" or "已失效" or "已过期")return false;
            bool han=false,letter=false,digit=false;
            int length=0;
            foreach(var rune in code.EnumerateRunes())
            {
                length++;
                if(rune.IsAscii)
                {
                    if(char.IsAsciiLetter((char)rune.Value))letter=true;
                    else if(char.IsAsciiDigit((char)rune.Value))digit=true;
                    else if(rune.Value is not ('-' or '_'))return false;
                }
                else if(rune.Value is >=0x3400 and <=0x4dbf or >=0x4e00 and <=0x9fff or >=0x20000 and <=0x323af
                    &&Rune.IsLetter(rune))han=true;
                else return false;
            }
            if(length<3)return false;
            // Free-text posts need a stronger signal than structured code fields. Short Han phrases are common.
            return announcement?length<=32&&(han||letter&&length>=6):han||letter||digit;
        }

        internal static string Reward(string value)
        {
            value=value.Trim();
            return value.Length<=160&&!value.Any(c=>char.IsControl(c)||c is '<' or '>')?value:"";
        }

        private static string Field(JsonElement row,string name,bool required=false)
        {
            if(row.TryGetProperty(name,out var field)&&field.ValueKind!=JsonValueKind.Null)
            {
                if(field.ValueKind==JsonValueKind.String&&field.GetString()?.Trim() is {} text&&(!required||text.Length>0))return text;
                throw new InvalidDataException();
            }
            return required?throw new InvalidDataException():"";
        }

        private static Cutoff Deadline(string text,bool chinaClock=false)
        {
            if(text=="")return default;
            if(DateOnly.TryParseExact(text,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day))
                return Cutoff.Day(day);
            if(chinaClock&&DateTime.TryParseExact(text,["yyyy-MM-dd HH:mm","yyyy-MM-dd HH:mm:ss"],
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var local))
                return new(new DateTimeOffset(local,China));
            if(!DateTimeOffset.TryParseExact(text,["yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK","yyyy-MM-dd'T'HH:mm:ssK"],
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var value)||
                !(text.EndsWith('Z')||text.Length>=25&&text[^6] is '+' or '-'))throw new InvalidDataException("兑换码到期时间异常。");
            return new(value);
        }

        internal static List<GiftCode> ParseList(string body,string game,DateTimeOffset now,CancellationToken ct,bool retainEnds)
        {
            if(body.Length>512*1024)throw new InvalidDataException();
            using var doc=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=8,AllowDuplicateProperties=false});
            var rows=doc.RootElement;
            if(rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()>1024)throw new InvalidDataException();
            List<GiftCode> result=[];
            foreach(var row in rows.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                if(row.ValueKind!=JsonValueKind.Object)throw new InvalidDataException();
                if(game=="hkrpg")
                {
                    if(Field(row,"server",true)!="cn")continue;
                    var end=Deadline(Field(row,"expires_at"));
                    if(end.End==MarchPlaceholder)end=default;
                    result.Add(new(Code(Field(row,"code",true)),"三月七助手",end.End,
                        uncertain:end.End==null||end.DayOnly,dateOnly:end.DayOnly));
                    continue;
                }

                // BetterGI tags overseas groups in the title. A new explicit server field takes precedence.
                string title=Field(row,"title",true);
                if(row.TryGetProperty("server",out _)&&Field(row,"server",true)!="cn"||
                   row.TryGetProperty("region",out _)&&Field(row,"region",true)!="cn"||
                   OtherRegion.IsMatch(title)||OtherRegion.IsMatch(Field(row,"tag")))continue;
                if(!row.TryGetProperty("codes",out var codes)||codes.ValueKind!=JsonValueKind.Array||codes.GetArrayLength()>64)
                    throw new InvalidDataException();
                string published=Field(row,"time");
                if(published!="")
                {
                    if(!DateTime.TryParseExact(published,["yyyy-MM-dd HH:mm","yyyy-MM-dd HH:mm:ss"],
                        CultureInfo.InvariantCulture,DateTimeStyles.None,out var local))throw new InvalidDataException();
                    if(new DateTimeOffset(local,China)>now)continue;
                }
                var cutoff=Deadline(Field(row,"valid"),true);
                string reward=Reward(Field(row,"content").Replace('*','×'));
                if(reward!=""&&codes.GetArrayLength()>1)reward="整组共 "+reward;
                foreach(var code in codes.EnumerateArray())
                {
                    if(code.ValueKind!=JsonValueKind.String)throw new InvalidDataException();
                    result.Add(new(Code(code.GetString()),"BetterGI",cutoff.End,reward,
                        cutoff.End==null||cutoff.DayOnly,dateOnly:cutoff.DayOnly));
                }
            }
            ct.ThrowIfCancellationRequested();
            return DistinctCodes(result,now,retainEnds);
        }

        private static readonly Regex Ignored=new(@"<!--.*?-->|<script\b.*?</script\s*>|<style\b.*?</style\s*>|<template\b.*?</template\s*>",
            RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking,Limit);
        private static readonly Regex CnPanel=new("""<section\b[^>]*\sdata-panel\s*=\s*["']国服["'][^>]*>""",
            RegexOptions.NonBacktracking,Limit);
        private static readonly Regex Canonical=new("""<link\b[^>]*\srel\s*=\s*["']canonical["'][^>]*>""",
            RegexOptions.NonBacktracking,Limit);
        private static bool Has(XElement el,string name)=>((string?)el.Attribute("class"))?.Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries).Contains(name)==true;

        internal static List<GiftCode> ParsePanel(string page,string url,DateTimeOffset now,CancellationToken ct,bool retainEnds)
        {
            if(page.Length>512*1024)throw new InvalidDataException();
            // Never render or run HTML. Accept a single well-formed CN section for the requested game.
            string markup=Ignored.Replace(page,"");
            var canonical=Canonical.Match(markup);
            if(!canonical.Success||canonical.NextMatch().Success||
                !canonical.Value.Contains($" href=\"{url}\"",StringComparison.Ordinal))
                throw new InvalidDataException("兑换码页面与所选游戏不一致。");
            var open=CnPanel.Match(markup);
            if(!open.Success||open.NextMatch().Success)throw new InvalidDataException();
            int close=markup.IndexOf("</section>",open.Index+open.Length,StringComparison.Ordinal);
            if(close<0)throw new InvalidDataException();
            var fragment=markup[open.Index..(close+10)];
            // The site emits HTML boolean attributes. Normalize them only inside the selected fragment.
            fragment=Regex.Replace(fragment,@"\s(data-expires|hidden)(?=\s|>)"," $1=\"\"",RegexOptions.None,Limit);
            using var reader=XmlReader.Create(new StringReader(fragment),new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=256*1024});
            var panel=XElement.Load(reader);
            if((string?)panel.Attribute("data-panel")!="国服"||!Has(panel,"region-panel")||
               panel.Elements("h3").FirstOrDefault(x=>Has(x,"region-heading"))?.Value.Trim()!="国服"||
               panel.Elements("div").Where(x=>Has(x,"code-list")).ToArray() is not [var list])throw new InvalidDataException();
            List<GiftCode> result=[];
            foreach(var row in list.Elements())
            {
                ct.ThrowIfCancellationRequested();
                if(row.Name!="div"||!Has(row,"code-row"))throw new InvalidDataException();
                bool closed=Has(row,"is-expired")||row.Descendants("span").Any(x=>Has(x,"expired-tag")&&x.Attribute("hidden")==null);
                if(closed&&!retainEnds)continue;
                var end=Deadline((string?)row.Attribute("data-expires")??"");
                // Only a visible, dedicated cutoff tag may supplement a missing attribute.
                if(end.End==null)
                {
                    var dates=row.Descendants("span").Where(x=>Has(x,"tag")&&!x.HasElements&&x.Attribute("hidden")==null)
                        .Select(x=>Regex.Match(x.Value.Trim(),@"\A截止\s*[：:]?\s*(20[0-9]{2}-.+)\z",RegexOptions.None,Limit))
                        .Where(x=>x.Success).Select(x=>Deadline(x.Groups[1].Value,true)).Distinct().ToArray();
                    if(dates.Length>1)throw new InvalidDataException();
                    if(dates.Length==1)end=dates[0];
                }
                if(closed&&(end.End==null||end.End>now))continue;
                string code=Code((string?)row.Attribute("data-code-row"));
                if(row.Descendants("div").Where(x=>Has(x,"code")).ToArray() is not [var label]||
                   label.HasElements||label.Value.Trim()!=code||row.Descendants("button").Attributes("data-code").Any(a=>a.Value!=code))
                    throw new InvalidDataException();
                string reward=Reward(row.Descendants("div").FirstOrDefault(x=>Has(x,"rewards"))?.Value??"");
                bool uncertain=end.End==null||end.DayOnly||row.Descendants("span").Any(x=>Has(x,"unverified"));
                result.Add(new(code,"Gachage",end.End,reward,uncertain,dateOnly:end.DayOnly));
            }
            ct.ThrowIfCancellationRequested();
            return DistinctCodes(result,now,retainEnds);
        }
    }
}
