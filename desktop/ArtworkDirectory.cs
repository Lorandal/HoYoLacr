using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Lacr;

// One directory per game. The network sees only a fixed catalog URL, never a pull or a search term.
internal sealed class ArtworkDirectory
{
    private const string Wish="https://raw.githubusercontent.com/hugedog233/Wish/main/shared/src/commonMain/";
    private const string Meta=Wish+"kotlin/com/mt/wish/data/model/";
    private const string Rail="https://raw.githubusercontent.com/Mar-7th/StarRailRes/master/";
    private const string Characters=Rail+"index_new/cn/characters.json";
    private const string Cones=Rail+"index_new/cn/light_cones.json";
    private const string Honkai="https://api-static.mihoyo.com/common/blackboard/bh3_wiki/v1/home/content/list?app_sn=bh3_wiki&channel_id=17";
    private const string Miliastra="https://api-static.mihoyo.com/common/blackboard/ys_obc/v1/home/content/list?app_sn=ys_obc&channel_id=263";
    private const string Planet="https://wiki.biligame.com/xbgd/%E6%98%9F%E6%B5%B7%E5%94%A4%E8%88%9F";
    private const string Patch="https://patchwiki.biligame.com/images/xbgd/";
    private static readonly TimeSpan Budget=TimeSpan.FromMilliseconds(250);
    private static readonly JsonDocumentOptions Json=new(){MaxDepth=24,AllowDuplicateProperties=false};
    private static readonly Regex Excluded=new(@"测试服|测试招募|封闭测试|体验服|先行服|先锋服|开发服|内测|保密|海外服|国际服|beta|_test\b",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Budget);
    private readonly Dictionary<string,(string Kind,string Image)> byId=new(StringComparer.Ordinal);
    private readonly Dictionary<(string Kind,string Name),string?> byName=new();
    private readonly string game;
    private ArtworkDirectory(string game)=>this.game=game;
    internal bool Partial {get;private set;}

    internal string? Lookup(string item,string name,string category)
    {
        string kind=(game,category.Trim()) switch
        {
            ("bh3","角色" or "装甲")=>"女武神",("bh3","武装人偶")=>"人偶",("nap","角色")=>"代理人",
            _=>category.Trim()
        };
        if(item.Length!=0&&game is not ("bh3" or "hyg"))
            return byId.TryGetValue(item,out var hit)&&(kind==""||kind==hit.Kind)?hit.Image:null;
        // Never compare a wiki article identifier with a game item ID.
        return kind!=""&&byName.TryGetValue((kind,name.Trim()),out string? image)?image:null;
    }

    private void Add(string id,string title,string kind,string image)
    {
        title=title.Trim();
        if(title.Length>140||title.Any(char.IsControl)||title.Contains("://")||Excluded.IsMatch(title))return;
        if(id!=""&&!byId.TryAdd(id,(kind,image)))throw new InvalidDataException("图鉴编号重复。");
        if(!title.Any(c=>c is >= '\u3400' and <= '\u9fff'))return;
        var key=(kind,title);
        if(!byName.TryAdd(key,image)&&(id!=""||byName[key]!=image))byName[key]=null;
    }

    internal static async Task<ArtworkDirectory> Load(string game,Func<string,CancellationToken,Task<string>> get,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string[] sources=game switch
        {
            "hk4e"=>[Meta+"GachaMetaData.kt"],"nap"=>[Meta+"ZzzGachaMetaData.kt"],
            "beyond"=>[Meta+"UgcGachaMetaData.kt",Miliastra],"hkrpg"=>[Characters,Cones],
            "bh3"=>[Honkai],"hyg"=>[Planet],_=>[]
        };
        // Build each source in isolation. A truncated response must not donate its first few valid rows.
        async Task<ArtworkDirectory> Read(string url)
        {
            ct.ThrowIfCancellationRequested();
            string text=await get(url,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(text.Length is 0 or >2097152)throw new InvalidDataException("图鉴目录大小异常。");
            var source=new ArtworkDirectory(game);
            try
            {
                switch(url)
                {
                    case Characters:case Cones:source.RailRows(text,url==Characters,ct);break;
                    case Honkai:case Miliastra:source.WikiRows(text,ct);break;
                    case Planet:source.PlanetRows(text,ct);break;
                    default:source.WishRows(text,url[Meta.Length..^3],ct);break;
                }
            }
            catch(Exception e) when(e is JsonException or XmlException or RegexMatchTimeoutException or InvalidOperationException
                or KeyNotFoundException or FormatException)
            {throw new InvalidDataException("图鉴目录格式有变。",e);}
            ct.ThrowIfCancellationRequested();
            if(source.byId.Count==0&&source.byName.Count==0)throw new InvalidDataException("未找到可核对的物品图。");
            return source;
        }
        var tasks=sources.Select(Read).ToArray();
        try{await Task.WhenAll(tasks).ConfigureAwait(false);}
        catch(Exception e) when(e is InvalidDataException or IOException or HttpRequestException or TimeoutException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            if(!tasks.Any(task=>task.IsCompletedSuccessfully))throw;
        }
        ct.ThrowIfCancellationRequested();
        var result=new ArtworkDirectory(game);
        foreach(var task in tasks)
        {
            if(!task.IsCompletedSuccessfully){result.Partial=true;continue;}
            var source=await task.ConfigureAwait(false);
            foreach(var (id,asset) in source.byId)result.byId.Add(id,asset);
            foreach(var (key,image) in source.byName)
                if(!result.byName.TryAdd(key,image))result.byName[key]=null;
        }
        ct.ThrowIfCancellationRequested();
        return result;
    }

    // Read the public literal table as text. Never execute Kotlin, follow an import or evaluate a template.
    private void WishRows(string text,string file,CancellationToken ct)
    {
        string open=game=="hk4e"?"val giNames: Map<String, String> = mapOf(":"val rows: String = \"\"\"";
        string end=game=="hk4e"?")":"\"\"\".trimIndent()";
        using var input=new StringReader(text);
        if(input.ReadLine()?.Trim()!="package com.mt.wish.data.model")throw new InvalidDataException();
        bool scope=false,table=false;
        while(input.ReadLine() is string raw)
        {
            ct.ThrowIfCancellationRequested();
            string line=raw.Trim();
            if(!scope){scope=line=="internal object "+file+" {";continue;}
            if(!table){table=line==open;continue;}
            if(line==end)return;
            if(line=="")continue;
            if(line.Length>512)throw new InvalidDataException();
            if(game=="hk4e")
            {
                var pair=Regex.Match(line,"\\A\"(1[0-9]{4}(?:[0-9]{3})?)\" to \"([^\"\\\\]+)\",?\\z",RegexOptions.None,Budget);
                if(!pair.Success)throw new InvalidDataException();
                string item=pair.Groups[1].Value;
                bool role=item.Length==8;
                Add(item,pair.Groups[2].Value,role?"角色":"武器",
                    Wish+"composeResources/drawable/"+(role?"gi_character_":"gi_weapon_")+item+".webp");
                continue;
            }
            var parts=line.Split('|');
            string id=parts[0];
            if(game=="beyond")
            {
                if(parts.Length!=5||!Regex.IsMatch(id,@"\A2[5-8][0-9]{4}\z")||
                    parts[2] is not ("装扮部件" or "装扮套装" or "装扮形录" or "互动表情" or "互动动作")||
                    !Regex.IsMatch(parts[4],@"\Augc_[a-z0-9_]{1,120}\z"))throw new InvalidDataException();
                Add(id,parts[1],parts[2],Wish+"composeResources/drawable/"+parts[4]+".webp");
                continue;
            }
            if(parts.Length!=3||!Regex.IsMatch(id,@"\A(?:1[0-9]{3}|[15][0-9]{4})\z"))throw new InvalidDataException();
            string icon=parts[2];
            if(id.Length==4?icon!=$"https://act-webstatic.mihoyo.com/game_record/zzzv2/role_square_avatar/role_square_avatar_{id}.png"
                :!Regex.IsMatch(icon,@"\Ahttps://act-webstatic\.mihoyo\.com/darkmatter/nap/prod_gf_cn/item_icon_u140pe/[a-f0-9]{32}\.png\z"))
                throw new InvalidDataException();
            Add(id,parts[1],id.Length==4?"代理人":id[0]=='5'?"邦布":"音擎",icon);
        }
        throw new InvalidDataException("缺少完整的物品清单。");
    }

    private void RailRows(string text,bool role,CancellationToken ct)
    {
        using var doc=JsonDocument.Parse(text,Json);
        foreach(var entry in doc.RootElement.EnumerateObject())
        {
            ct.ThrowIfCancellationRequested();
            string id=entry.Name;
            string path=role?$"image/character_preview/{id}.png":$"icon/light_cone/{id}.png";
            if(!Regex.IsMatch(id,role?@"\A[18][0-9]{3}\z":@"\A2[0-9]{4}\z")||
                entry.Value.GetProperty("id").GetString()!=id||entry.Value.GetProperty(role?"preview":"icon").GetString()!=path)
                throw new InvalidDataException("星铁图鉴编号与资源不符。");
            Add(id,entry.Value.GetProperty("name").GetString()??"",role?"角色":"光锥",Rail+path);
        }
    }

    private void WikiRows(string text,CancellationToken ct)
    {
        using var doc=JsonDocument.Parse(text,Json);
        var root=doc.RootElement;
        if(root.GetProperty("retcode").GetInt32()!=0)throw new InvalidDataException();
        var lists=root.GetProperty("data").GetProperty("list");
        bool beyond=game=="beyond";
        if(lists.GetArrayLength()!=1||lists[0].GetProperty("id").GetInt32()!=(beyond?263:17)
            ||lists[0].GetProperty("name").GetString()!=(beyond?"千星奇域":"图鉴"))
            throw new InvalidDataException();
        string origin=beyond?@"act-upload\.mihoyo\.com/wiki-user-upload":@"(?:act-upload|uploadstatic)\.mihoyo\.com/bh3-wiki";
        string allowed=@"\Ahttps://"+origin+@"/20[0-9]{2}/[0-9]{2}/[0-9]{2}/[0-9]{1,12}/[a-f0-9]{32}_[0-9]{1,20}\.png\z";
        foreach(var section in lists[0].GetProperty("children").EnumerateArray())
        {
            int id=section.GetProperty("id").GetInt32();
            string kind=beyond
                ?id switch{264=>"衣装套装",265=>"典藏模板",266=>"衣装部件",267=>"道具",268=>"互动表情与动作",270=>"妆容",_=>""}
                :id switch{18=>"女武神",19=>"圣痕",20=>"武器",21=>"人偶",38=>"材料",218=>"协同者",_=>""};
            if(kind==""||section.GetProperty("name").GetString()!=kind)continue;
            foreach(var row in section.GetProperty("list").EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                string icon=row.GetProperty("icon").GetString()??"";
                if(!Regex.IsMatch(icon,allowed,RegexOptions.None,Budget))continue;
                Add("",row.GetProperty("title").GetString()??"",kind,icon);
            }
        }
    }

    private void PlanetRows(string page,CancellationToken ct)
    {
        const RegexOptions html=RegexOptions.Singleline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
        page=Regex.Replace(page,@"<!--.*?-->|<script\b.*?</script\s*>|<style\b.*?</style\s*>|<template\b.*?</template\s*>","",html,Budget);
        if(!page.Contains("<title>星海唤舟 - 星布谷地WIKI_BWIKI_哔哩哔哩</title>",StringComparison.Ordinal))throw new InvalidDataException();
        int body=page.IndexOf("<div class=\"mw-parser-output\">",StringComparison.Ordinal);
        if(body<0)throw new InvalidDataException();
        foreach(Match match in Regex.Matches(page[body..],@"<tr\b[^>]*>.*?</tr>",html,Budget))
        {
            ct.ThrowIfCancellationRequested();
            if(match.Length>32768||!match.Value.Contains("xbgd-icon-disc",StringComparison.Ordinal))continue;
            using var reader=XmlReader.Create(new StringReader(match.Value),new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=32768});
            var cells=XElement.Load(reader).Elements("td").Take(2).ToArray();
            if(cells.Length!=2)continue;
            static XElement? Icon(XElement cell)=>cell.Descendants("span")
                .FirstOrDefault(el=>(string?)el.Attribute("class")=="xbgd-icon-disc")?.Element("a");
            var item=Icon(cells[0]);
            var coin=Icon(cells[1]);
            string? title=(string?)item?.Attribute("title"),currency=(string?)coin?.Attribute("title");
            if(title==null||title!=(string?)item?.Element("img")?.Attribute("alt")||currency!=(string?)coin?.Element("img")?.Attribute("alt"))continue;
            string kind=currency switch{"奇物星布" or "小星线"=>"服饰","奇物积木" or "小积木"=>"家具",_=>""};
            if(kind=="")continue;
            string url=(string?)item?.Element("img")?.Attribute("src")??"";
            var image=Regex.Match(url,@"\Ahttps://patchwiki\.biligame\.com/images/xbgd/(?:thumb/)?([a-f0-9]/[a-f0-9]{2}/[a-z0-9]{24,40}\.png)(?:/[0-9]{1,4}px-[^?#/\s]+\.png)?\z",RegexOptions.None,Budget);
            if(image.Success)Add("",title,kind,Patch+image.Groups[1].Value);
        }
    }
}
