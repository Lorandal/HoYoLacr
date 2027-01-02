using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed partial class GiftCodes
{
    // 米游社公告里的公开码。公告原文链接同时作为离线条目的出处。
    // https://www.miyoushe.com/bh3/article/80431254 及 /80088724（生日礼物，不含讨论抽奖）
    // https://www.miyoushe.com/planet/article/80185205 及 /79969394（冬日赠礼、米游社特别头像）
    // The launch post gives the reward. The official program's description gives the exact end.
    // https://www.miyoushe.com/planet/article/79270201 · https://www.bilibili.com/video/BV1KDxW62EJH/
    private static readonly GiftCode PlanetLaunch=Announcements.Gift("hyg","79270201","XBGD1204",
        new(2027,1,3,10,0,0,Announcements.China),"奇物海哨×10");
    internal static IEnumerable<GiftCode> Published(string game)=>game switch
    {
        "bh3"=>[
            Announcements.Gift("bh3","80431254","GRISEO261221",new(2027,1,20,12,0,0,Announcements.China),"体力药水×1+星石×500+吼吼休假券×2"),
            Announcements.Gift("bh3","80088724","KIANA261207",new(2027,1,7,12,0,0,Announcements.China),"体力药水×1+星石×500+吼吼休假券×2")
        ],
        "hyg"=>[
            PlanetLaunch,
            Announcements.Gift("hyg","79937744","XBGD1204CC",null,"暖心小礼"),
            Announcements.Gift("hyg","80185205","XBGDGOGO",new(2027,1,5,23,59,0,Announcements.China),"奇物海哨×5"),
            Announcements.Gift("hyg","79969394","XBGDmysGZ",null,"米游社特别头像")
        ],
        _=>[]
    };

    private const string Bh3Assistant="73565430";
    // A birthday gift can expire a month after publication. The extra lookback
    // is only for dated history, never for rediscovering undated active codes.
    private static TimeSpan BirthdayLookback=>SourceLookback+TimeSpan.FromDays(32);

    private static bool OfficialPost(JsonElement row,string publisher,int gid,int forum)
    {
        var post=row.At("post");
        var author=row.At("user");
        return post.Str("uid")==publisher&&author.Str("uid")==publisher&&author.At("certification").Num("type")==1&&
            post.At("post_status").Yes("is_official")&&post.Num("game_id")==gid&&post.Num("f_forum_id")==forum&&
            post.Num("is_deleted")==0&&post.At("is_missing").ValueKind==JsonValueKind.False;
    }

    // Follow at most one extra page when the cursor matches the final post.
    private static async Task<JsonElement[]> AuthorPosts(string publisher,string board,DateTimeOffset now,
        Func<string,CancellationToken,Task<string>> get,CancellationToken ct)
    {
        async Task<JsonElement> Page(string offset)
        {
            ct.ThrowIfCancellationRequested();
            var json=await get($"https://bbs-api.mihoyo.com/post/wapi/userPost?uid={publisher}&size=50&offset={offset}",ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var response=Preview.Parse(json);
            var data=response.At("data");
            if(response.Num("retcode")!=0||data.At("list").ValueKind!=JsonValueKind.Array)
                throw new InvalidDataException("米游社公告暂时无法读取。");
            return data;
        }
        var page=await Page(board is "10" or "1"?"":"0").ConfigureAwait(false);
        var rows=page.ArrayOf("list").Take(50).ToArray();
        if(publisher is not ("75276539" or "378227988" or Bh3Assistant)||rows.Length!=50||page.At("is_last").ValueKind!=JsonValueKind.False)
            return rows;
        if(publisher==Bh3Assistant&&!OfficialPost(rows[^1],publisher,1,6))return rows;
        var tail=rows[^1].At("post");
        var offset=page.Str("next_offset");
        var lookback=publisher==Bh3Assistant?BirthdayLookback:SourceLookback;
        if(tail.Str("uid")!=publisher||tail.Str("game_id")!=board||tail.Str("post_id")!=offset
            ||offset.Length is <8 or >17||offset[0]=='0'||!offset.All(char.IsAsciiDigit)
            ||!long.TryParse(tail.Str("created_at"),out var date)||date<(now-lookback).ToUnixTimeSeconds()
            ||date>now.ToUnixTimeSeconds())return rows;
        if(board=="2"&&rows.Any(item=>Preview.IsAnnouncement(item.At("post"),publisher,board)))return rows;
        var second=await Page(offset).ConfigureAwait(false);
        return [..rows,..second.ArrayOf("list").Take(50)];
    }

    internal static Task<List<GiftCode>> Posts(string game,Func<string,CancellationToken,Task<string>> get,
        DateTimeOffset now,CancellationToken ct,bool retainEnds=false)=>
        ReadPosts(game,get,now,ct,retainEnds,assistant:false);

    internal static Task<List<GiftCode>> AssistantPosts(string game,Func<string,CancellationToken,Task<string>> get,
        DateTimeOffset now,CancellationToken ct,bool retainEnds=false)=>
        ReadPosts(game,get,now,ct,retainEnds,assistant:true);

    private static async Task<List<GiftCode>> ReadPosts(string game,Func<string,CancellationToken,Task<string>> get,
        DateTimeOffset now,CancellationToken ct,bool retainEnds,bool assistant)
    {
        ct.ThrowIfCancellationRequested();
        // The selected game fixes both the publisher and the forum.
        var (publisher,gid,forum)=(game,assistant) switch
        {
            ("bh3",true)=>(Bh3Assistant,1,6), ("bh3",false)=>("73565533",1,6),
            ("hyg",false)=>("378227988",10,949), _=>("",0,0)
        };
        if(gid==0)return [];
        var lookback=assistant&&retainEnds?BirthdayLookback:SourceLookback;
        var list=await AuthorPosts(publisher,gid.ToString(System.Globalization.CultureInfo.InvariantCulture),now,get,ct).ConfigureAwait(false);
        List<GiftCode> gifts=[];
        foreach(var row in list)
        {
            ct.ThrowIfCancellationRequested();
            var post=row.At("post");
            if(post.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("米游社公告列表格式异常。");
            var id=post.Str("post_id");
            if(!OfficialPost(row,publisher,gid,forum)||
                id.Length is <1 or >17||id[0]=='0'||!id.All(char.IsAsciiDigit)||
                !long.TryParse(post.Str("created_at"),out long date)||date>now.ToUnixTimeSeconds()||
                date<(now-lookback).ToUnixTimeSeconds()&&!(game=="hyg"&&id=="79270201"&&PlanetLaunch.expires>now-SourceLookback))continue;

            // content is a short summary. Only the author's text inserts carry the full code and the correct deadline.
            var rich=post.Str("structured_content");
            if(rich.Length==0||rich.Length>128*1024)continue;
            string text;
            try{text=Announcements.Body(rich);}
            catch(JsonException e){throw new InvalidDataException("米游社公告正文格式异常。",e);}
            var created=DateTimeOffset.FromUnixTimeSeconds(date).ToOffset(ChinaOffset);
            string title=post.Str("subject");
            if(assistant&&(title.Contains("私信")||text.Contains("私信")))continue;
            if(Announcements.Extract(game,id,title,text,created,now) is not {} gift)continue;
            if(assistant)
            {
                if(gift.expires<=created||gift.expires<=now-SourceLookback)continue;
                if(created<now-SourceLookback&&(gift.expires==null||gift.expires>now||gift.dateOnly))continue;
                gift=gift with{source="爱酱小跟班"};
            }
            gifts.Add(gift);
        }
        ct.ThrowIfCancellationRequested();
        return DistinctCodes(gifts,now,retainEnds);
    }

    private static class Announcements
    {
        internal static readonly TimeSpan China=TimeSpan.FromHours(8);
        private static readonly TimeSpan Timeout=TimeSpan.FromMilliseconds(100);
        internal static readonly Regex Restricted=new(
            @"国际服|海外|外服|港澳台|日服|美服|韩服|非国服|渠道服|B服|国服不|Global|测试服|体验服|先行服|内测|测试资格|保密|星空码|邀请码|一次性|单人码|[每一]人一码|仅限(?:回归|新|指定|获奖|中奖)|专属兑换码|个人兑换码|私信(?:发放|查收|领取)|单独发放|专用码|获奖者专用|请勿(?:分享|转发)|限量兑换|先到先得",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Timeout);
        private static readonly Regex CodeLine=new(
            @"^[ \t]*(?:国服)?(?:通用)?(?:兑换码|礼包码)[ \t]*[：:][ \t]*(?:\n[ \t]*)?(?<code>[^\s()（）]{3,64})(?:[ \t]*[（(](?<reward>[\u4e00-\u9fff0-9*×+、， ]{1,70})[）)])?[ \t]*$",
            RegexOptions.Multiline,Timeout);
        private static readonly Regex Instructions=new(
            @"\A(?:暂无|暂未|未公布|敬请期待|请(?:前往|查看|见|参考|点击|在|先|登录|复制|关注|查收|领取|勿)|见(?:图|上图|下图|下方|上方|附件)|详见|扫描|仅限|点击(?:领取|查看)|前往游戏|游戏内领取|每人限|无兑换码)",
            RegexOptions.NonBacktracking,Timeout);
        private static readonly Regex Present=new(@"赠礼[：:][ \t]*「(?<item>[\u4e00-\u9fff]{1,16})」[×*](?<count>[0-9]{1,6})[ \t]*\n[ \t]*兑换码[：:]",RegexOptions.None,Timeout);

        private static readonly Regex SmallGift=new(@"掉落一份暖心小礼[：:]\s*(?<code>XBGD[A-Za-z0-9]{2,28})，公测后可前往游戏内兑换",
            RegexOptions.NonBacktracking,Timeout);

        internal static GiftCode Gift(string game,string id,string code,DateTimeOffset? expires,string reward,bool dateOnly=false)=>
            new(code,"米游社公告",expires,reward,expires==null||dateOnly,
                link:$"https://www.miyoushe.com/{(game=="bh3"?"bh3":"planet")}/article/{id}",dateOnly:dateOnly);

        internal static string Body(string rich)
        {
            using var doc=JsonDocument.Parse(rich,new JsonDocumentOptions{MaxDepth=20});
            if(doc.RootElement.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("米游社公告正文格式异常。");
            var text=new StringBuilder();
            foreach(var part in doc.RootElement.EnumerateArray())
            {
                var insert=part.At("insert");
                if(insert.ValueKind==JsonValueKind.String)text.Append(insert.GetString());
                // An inline object cannot terminate a partial code or connect its label to the next text run.
                else text.Append('\uFFFC').Append('\n');
            }
            return text.ToString().ReplaceLineEndings("\n");
        }

        internal static GiftCode? Extract(string game,string id,string title,string text,DateTimeOffset created,DateTimeOffset now)
        {
            if(Restricted.IsMatch(title)||Restricted.IsMatch(text))return null;
            if(game=="hyg")
            {
                if(id=="79270201"&&text.Contains("公测前瞻特别兑换码："+PlanetLaunch.code+"，兑换可得「奇物海哨」*10")
                    &&!text.Contains("失效")&&!text.Contains("有效期"))return PlanetLaunch;
            }
            var line=CodeLine.Match(text);
            bool smallGift=game=="hyg"&&!line.Success;
            if(smallGift)line=SmallGift.Match(text);
            if(!line.Success||line.NextMatch().Success)return null;
            string code=line.Groups["code"].Value;
            if(!Feeds.IsCode(code,announcement:true)||Instructions.IsMatch(code))return null;
            text=text.Replace('\uFFFC','\n');
            if(!WrittenDeadline.TryRead(text,created,out var deadline)||deadline.From>now)return null;
            if(deadline.End==null&&(text.Contains("有效期")||text.Contains("截止")||text.Contains("失效")||text.Contains("过期")||
                text.Contains("兑换时间")||text.Contains("兑换方式")||text.Contains("限时")))
                return null;
            string reward=smallGift?"暖心小礼":line.Groups["reward"].Value.Replace('*','×');
            if(game=="hyg"&&reward.Length==0)
            {
                var present=Present.Match(text);
                if(present.Success)reward=present.Groups["item"].Value+"×"+present.Groups["count"].Value;
                else if(text.Contains("米游社特别头像"))reward="米游社特别头像";
            }
            return Gift(game,id,code,deadline.End,reward,deadline.DayOnly);
        }
    }
}
