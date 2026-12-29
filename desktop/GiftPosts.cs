using System.Globalization;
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
    internal static IEnumerable<GiftCode> Published(string game)=>game switch
    {
        "bh3"=>[
            Announcements.Gift("bh3","80431254","GRISEO261221",new(2027,1,20,12,0,0,Announcements.China),"体力药水×1+星石×500+吼吼休假券×2"),
            Announcements.Gift("bh3","80088724","KIANA261207",new(2027,1,7,12,0,0,Announcements.China),"体力药水×1+星石×500+吼吼休假券×2")
        ],
        "hyg"=>[
            Announcements.Gift("hyg","80185205","XBGDGOGO",new(2027,1,5,23,59,0,Announcements.China),"奇物海哨×5"),
            Announcements.Gift("hyg","79969394","XBGDmysGZ",null,"米游社特别头像")
        ],
        _=>[]
    };

    internal static async Task<List<GiftCode>> Posts(string game,Func<string,CancellationToken,Task<string>> get,
        DateTimeOffset now,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Only the two public, verified publishers. No player ID, article URL or next_offset comes from the UI or feed.
        var (publisher,gid,forum)=game switch
        {
            "bh3"=>("73565533",1,6), "hyg"=>("378227988",10,949), _=>("",0,0)
        };
        if(gid==0)return [];
        string json=await get($"https://bbs-api.mihoyo.com/post/wapi/userPost?uid={publisher}&size=50&offset=",ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        JsonElement root;
        try{root=Fields.Parse(json);}
        catch(JsonException e){throw new InvalidDataException("米游社公告格式异常。",e);}
        var list=root.At("data").At("list");
        if(root.Num("retcode")!=0||list.ValueKind!=JsonValueKind.Array)
            throw new InvalidDataException("米游社公告暂时无法读取。");
        List<GiftCode> gifts=[];
        foreach(var row in list.EnumerateArray().Take(50))
        {
            ct.ThrowIfCancellationRequested();
            var post=row.At("post");
            var author=row.At("user");
            if(post.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("米游社公告列表格式异常。");
            var id=post.Str("post_id");
            if(post.Str("uid")!=publisher||author.Str("uid")!=publisher||author.At("certification").Num("type")!=1||
                !post.At("post_status").Yes("is_official")||post.Num("game_id")!=gid||post.Num("f_forum_id")!=forum||
                post.Num("is_deleted")!=0||post.At("is_missing").ValueKind!=JsonValueKind.False||
                id.Length is <1 or >17||id[0]=='0'||!id.All(char.IsAsciiDigit)||
                !long.TryParse(post.Str("created_at"),out long date)||date>now.ToUnixTimeSeconds()||
                date<now.AddDays(-60).ToUnixTimeSeconds())continue;

            // content is a short summary. Only the author's text inserts carry the full code and the correct deadline.
            var rich=post.Str("structured_content");
            if(rich.Length==0||rich.Length>128*1024)continue;
            string text;
            try{text=Announcements.Body(rich);}
            catch(JsonException e){throw new InvalidDataException("米游社公告正文格式异常。",e);}
            if(Announcements.Extract(game,id,post.Str("subject"),text,now) is {} gift)gifts.Add(gift);
        }
        ct.ThrowIfCancellationRequested();
        return gifts.DistinctBy(g=>g.code,StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static class Announcements
    {
        internal static readonly TimeSpan China=TimeSpan.FromHours(8);
        private static readonly TimeSpan Timeout=TimeSpan.FromMilliseconds(100);
        private static readonly Regex Restricted=new(
            @"国际服|海外|外服|港澳台|日服|美服|韩服|非国服|渠道服|B服|国服不|Global|测试服|体验服|先行服|内测|测试资格|保密|星空码|邀请码|一次性|单人码|[每一]人一码|仅限(?:回归|新|指定|获奖|中奖)|专属兑换码|个人兑换码|私信(?:发放|查收|领取)|单独发放|专用码|获奖者专用|请勿(?:分享|转发)|限量兑换|先到先得",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,Timeout);
        private static readonly Regex CodeLine=new(
            @"^[ \t]*(?:国服)?(?:通用)?(?:兑换码|礼包码)[ \t]*[：:][ \t]*(?:\n[ \t]*)?(?<code>[a-zA-Z0-9]{6,32})(?:[ \t]*[（(](?<reward>[\u4e00-\u9fff0-9*×+、， ]{1,70})[）)])?[ \t]*$",
            RegexOptions.Multiline,Timeout);
        private static readonly Regex Deadline=new(
            @"(?:(?:兑换码|礼包码)(?:有效期至|有效期截止至|将于)|兑换方式[：:])\s*(?<date>20[0-9]{2}年[0-9]{1,2}月[0-9]{1,2}日[ \t]*[0-9]{1,2}:[0-9]{2}(?::[0-9]{2})?)(?![0-9:])",
            RegexOptions.None,Timeout);
        private static readonly Regex Present=new(@"赠礼[：:][ \t]*「(?<item>[\u4e00-\u9fff]{1,16})」[×*](?<count>[0-9]{1,6})[ \t]*\n[ \t]*兑换码[：:]",RegexOptions.None,Timeout);

        internal static GiftCode Gift(string game,string id,string code,DateTimeOffset? expires,string reward)=>
            new(code,"米游社公告",expires,reward,expires==null,link:$"https://www.miyoushe.com/{(game=="bh3"?"bh3":"planet")}/article/{id}");

        internal static string Body(string rich)
        {
            using var doc=JsonDocument.Parse(rich,new JsonDocumentOptions{MaxDepth=20});
            if(doc.RootElement.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("米游社公告正文格式异常。");
            var text=new StringBuilder();
            foreach(var part in doc.RootElement.EnumerateArray())
            {
                var insert=part.At("insert");
                if(insert.ValueKind==JsonValueKind.String)text.Append(insert.GetString());
                else text.Append('\n');
            }
            return text.ToString().ReplaceLineEndings("\n");
        }

        internal static GiftCode? Extract(string game,string id,string title,string text,DateTimeOffset now)
        {
            if(Restricted.IsMatch(title)||Restricted.IsMatch(text))return null;
            var line=CodeLine.Match(text);
            if(!line.Success||line.NextMatch().Success)return null;
            string code=line.Groups["code"].Value;
            if(!code.Any(char.IsAsciiLetter))return null;
            var deadline=Deadline.Match(text.Replace('：',':'));
            DateTimeOffset? expires=null;
            if(deadline.Success)
            {
                string stamp=deadline.Groups["date"].Value.Replace(" ","").Replace("\t","");
                if(deadline.NextMatch().Success||!DateTime.TryParseExact(stamp,["yyyy年M月d日H:mm","yyyy年M月d日H:mm:ss"],
                    CultureInfo.InvariantCulture,DateTimeStyles.None,out var local))return null;
                expires=new DateTimeOffset(local,China);
                if(expires<=now)return null;
            }
            else if(text.Contains("有效期")||text.Contains("截止")||text.Contains("失效")||text.Contains("过期")||
                text.Contains("兑换时间")||text.Contains("兑换方式")||text.Contains("限时"))
                return null;
            string reward=line.Groups["reward"].Value.Replace('*','×');
            if(game=="hyg"&&reward.Length==0)
            {
                var present=Present.Match(text);
                if(present.Success)reward=present.Groups["item"].Value+"×"+present.Groups["count"].Value;
                else if(text.Contains("米游社特别头像"))reward="米游社特别头像";
            }
            return Gift(game,id,code,expires,reward);
        }
    }
}
