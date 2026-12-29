using System.IO;
using System.Text.Json;

namespace Lacr;

internal sealed record ForumBoard(string Key, string Title, int Id, int Mission)
{
    internal static readonly ForumBoard[] All = [
        new("hk4e", "原神", 2, 10),
        new("hkrpg", "崩坏：星穹铁道", 6, 65),
        new("nap", "绝区零", 8, 80),
        new("hyg", "星布谷地", 10, 104),
        new("bh3", "崩坏3", 1, 1),
        new("bh2", "崩坏学园2", 3, 19),
        new("wd", "未定事件簿", 4, 34),
        new("hna", "崩坏：因缘精灵", 9, 89),
        new("dby", "大别野", 5, 49)
    ];

    private const string Main = "https://bbs-api.mihoyo.com";
    internal const string Web = "https://bbs-api.miyoushe.com";
    internal const string WebProfile = Web + "/user/api/getUserFullInfo";
    internal CommunityRequest Request(bool web) =>
        new((web ? Web : Main) + "/apihub/api/getUserMissionsState?gids=" + Id,
            null, "Accept: application/json\r\nCache-Control: no-cache");

    internal static bool Allows(CommunityRequest request)
    {
        if(request.Body != null)return false;
        bool web = request.Uri.StartsWith(Web + "/", StringComparison.Ordinal);
        if(web && request == new CommunityRequest(WebProfile))return true;
        return All.Any(board => request == board.Request(web));
    }

    internal bool? Completed(JsonElement result)
    {
        if(result.Num("retcode") != 0 || result.At("data").At("states") is not { ValueKind: JsonValueKind.Array } states)
            return null;
        bool? value = null;
        foreach(var state in states.EnumerateArray())
        {
            if(state.Num("mission_id") is not int id || id <= 0)return null;
            if(id != Mission)continue;
            if(value != null || state.Num("process") is not (0 or 1))return null;
            value = state.Num("process") == 1;
        }
        return value ?? false;
    }
}

// Community progress is read-only. Game reward sign-in lives in Community.Sign.
internal sealed class ForumCheckin(ICommunityTransport session, Action progress, Func<DateOnly>? clock=null)
{
    private readonly Dictionary<string,string> status = [];
    private readonly Dictionary<string,string> boardCodes = [];
    private string serviceCode = "";
    private string? account;
    private string state = "unknown";
    private string? challengeBoard;
    private DateOnly? day;
    private DateOnly Today => clock?.Invoke() ?? Community.Day;
    private bool web;

    internal static bool ValidMask(string bits) => bits.Length == ForumBoard.All.Length &&
        bits.Contains('1') && bits.All(c => c is '0' or '1');

    internal object View(DateOnly today) => new {
        state=day==today ? state : "unknown",
        challengeBoard=day==today && state=="challenge" ? challengeBoard : null,
        code=day==today ? serviceCode : "",
        boards = ForumBoard.All.Select((b,i) => new {
            index=i, key=b.Key, title=b.Title,
            code=day==today ? boardCodes.GetValueOrDefault(b.Key,"") : "",
            status=day==today ? status.GetValueOrDefault(b.Key,"unknown") : "unknown"
        }).ToArray()
    };

    internal void Reset(string? id=null)
    {
        account = MysProfile.IsAccountId(id) ? id : null;
        status.Clear();
        boardCodes.Clear();
        serviceCode="";
        state = "unknown";
        challengeBoard=null;
        day = null;
        web = false;
    }

    private static string? Block(JsonElement response)
    {
        if(Community.Verify(response))return "challenge";
        if(Community.Expired(response.Num("retcode")))return "login";
        if(Community.Limited(response))return "limited";
        return null;
    }

    private async Task<string?> Identify(bool connect, CancellationToken ct)
    {
        if(account==null)
        {
            var passport=await session.PassportProfile(ct);
            if(!MysProfile.IsAccountId(passport.Str("uid")))return "identity";
            account=passport.Str("uid");
        }
        if(connect)
        {
            if(!await session.ConnectForum(ct))return "cancelled";
            web=true;
        }
        var result=await session.Request(new(web ? ForumBoard.WebProfile : MysProfile.Endpoint),ct);
        // A valid passport session can read its own progress even if the
        // optional profile endpoint on that domain reports a signed-out user.
        if(!web && Block(result)=="login")return null;
        if(Block(result) is string denied){serviceCode=Community.Code(result);return denied;}
        if(result.Num("retcode")!=0){serviceCode=Community.Code(result);return "unavailable";}
        var id=result.At("data").At("user_info").Str("uid");
        if(!MysProfile.IsAccountId(id))return "login";
        return id==account ? null : "mismatch";
    }

    internal async Task<string> Run(bool connect, string? mask, CancellationToken ct)
    {
        if(mask!=null && !ValidMask(mask))return "invalid";
        var date=Today;
        if(day!=date){day=date;status.Clear();boardCodes.Clear();serviceCode="";state="unknown";challengeBoard=null;}
        string? current=null;
        string Stop(string reason)
        {
            if(current!=null)status.Remove(current);
            if(date!=Today){reason="newDay";day=Today;boardCodes.Clear();serviceCode="";}
            if(reason=="cancelled")return reason;
            if(reason is "newDay" or "login" or "identity" or "mismatch" || current==null)
            {
                status.Clear();
                boardCodes.Clear();
            }
            challengeBoard=reason=="challenge"?current:null;
            state=reason;
            return "forum";
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            serviceCode="";
            if(await Identify(connect,ct) is string denied)return Stop(denied);
            // A fresh query must not present stale rows as this query's results.
            status.Clear();
            boardCodes.Clear();
            state="ready";
            challengeBoard=null;
            bool first=true;
            for(int i=0;i<ForumBoard.All.Length;i++)
            {
                if(mask!=null && mask[i]!='1')continue;
                ct.ThrowIfCancellationRequested();
                if(date!=Today)return Stop("newDay");
                var board=ForumBoard.All[i];
                current=board.Key;
                status[current]="checking";
                progress();
                var reply=await session.Request(board.Request(web),ct);
                if(date!=Today)return Stop("newDay");
                if(first && !web && Block(reply)=="login")
                {
                    web=true;
                    if(await Identify(false,ct) is string refused){current=null;return Stop(refused);}
                    ct.ThrowIfCancellationRequested();
                    if(date!=Today)return Stop("newDay");
                    reply=await session.Request(board.Request(web),ct);
                }
                ct.ThrowIfCancellationRequested();
                if(date!=Today)return Stop("newDay");
                if(Block(reply) is string reason)
                {
                    serviceCode=Community.Code(reply);
                    boardCodes[current]=serviceCode;
                    return Stop(reason);
                }
                status[current]=board.Completed(reply) switch { true=>"done", false=>"pending", _=>"unknown" };
                if(status[current]=="unknown"){state="partial";boardCodes[current]=Community.Code(reply);}
                current=null;
                first=false;
            }
            return date==Today ? "forum" : Stop("newDay");
        }
        catch(Exception ex)when(!ct.IsCancellationRequested &&
            (Community.IsFailure(ex) || ex is JsonException or InvalidDataException or OperationCanceledException))
        {
            if(ex is CommunityHttpException http)
            {
                serviceCode=$"HTTP {http.Status}";
                if(current!=null)boardCodes[current]=serviceCode;
            }
            return Stop(ex switch {
                CommunityHttpException {Status:401} => "login",
                CommunityHttpException {Status:403} => "forbidden",
                CommunityHttpException {Status:429} => "limited",
                CommunityHttpException {Status:404 or 405} => "unavailable",
                _ => "network"
            });
        }
        finally
        {
            if(current!=null)status.Remove(current);
        }
    }
}
