using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal interface IDailyCache
{
    void Save(string account,IReadOnlyList<Role> roles,DateOnly today);
    void Restore(string account,IReadOnlyList<Role> roles,DateOnly today);
    void Clear();
}

internal interface IAccountVault
{
    byte[]? Read();
    bool Save(byte[] data);
    void Clear();
}

// Only a user-confirmed desktop login may establish this session. No login
// material is sent to the launcher WebView, role storage, messages or logs.
internal interface IUnifiedSession
{
    string? AccountId { get; }
    bool RememberFailed { get; }
    bool HasWebGrant=>true;
    Task<JsonElement?> RoleList(CancellationToken ct)=>Task.FromResult<JsonElement?>(null);
    Task<string> LoginPc(string? expected,CancellationToken ct);
    void ForgetPc();
}

internal sealed class CommunityAccessException : IOException { }

internal interface IDailyConnection
{
    string Status(string? account);
    Task<string> Connect(string account,CancellationToken ct);
    Task<JsonElement> Widget(string account,CommunityRequest request,CancellationToken ct);
    void Reset();
    void Expire();
}

// Browser activation is not evidence of a login. A retained profile can
// redirect from the form to an existing account without any user input.
internal sealed class PassportChoice(bool freshProfile)
{
    private bool sawForm,canContinue=freshProfile;
    internal void Reload(){sawForm=false;canContinue=false;}
    internal bool Accept(string state,bool confirmed)
    {
        if(state=="form")sawForm=true;
        if(state!="account")return false;
        bool accept=confirmed||canContinue&&sawForm;
        canContinue=false;
        return accept;
    }
}

internal interface ICommunityTransport
{
    Task<bool> Login(CancellationToken ct);
    Task<bool> LoginSms(CancellationToken ct)=>Task.FromResult(false);
    bool LoginRequestedQr=>false;
    Task<bool> ConnectForum(CancellationToken ct);
    Task<JsonElement> PassportProfile(CancellationToken ct);
    Task<string?> Avatar(string url,CancellationToken ct);
    Task Logout(CancellationToken ct);
    Task<JsonElement> Request(CommunityRequest request, CancellationToken ct);
}

internal sealed record CommunityRequest(string Uri,string? Body=null,string Headers="Accept: application/json")
{
    internal string Method=>Body==null?"GET":"POST";
    internal bool Allowed()
    {
        if(!System.Uri.TryCreate(Uri,UriKind.Absolute,out var u)||u.Scheme!="https"||!u.IsDefaultPort||
            u.UserInfo.Length!=0||u.Fragment.Length!=0||Uri.Length>480)return false;
        if(u.Host is "bbs-api.mihoyo.com" or "bbs-api.miyoushe.com")
            return Body==null && (this==new CommunityRequest(MysProfile.Endpoint)||ForumBoard.Allows(this));
        if(Body!=null)return (u.Host,u.AbsolutePath) is ("api-takumi.mihoyo.com","/event/luna/sign")
            or ("act-nap-api.mihoyo.com","/event/luna/zzz/sign");
        return (u.Host,u.AbsolutePath) is
            ("api-takumi.mihoyo.com","/binding/api/getUserGameRolesByCookie" or "/event/luna/info"
                or "/event/game_record_hyg/api/hyg/role/basicInfo")
            or ("passport-api.mihoyo.com","/binding/api/getUserGameRolesByCookieToken")
            or ("act-nap-api.mihoyo.com","/event/luna/zzz/info")
            or ("api-takumi-record.mihoyo.com","/game_record/app/genshin/api/dailyNote" or "/game_record/app/hkrpg/api/note"
                or "/event/game_record_zzz/api/zzz/note")
            or ("act-api-takumi.mihoyo.com","/game_record/appv2/honkai3rd/api/note")
            || u.Query.Length==0 && (u.Host,u.AbsolutePath) is
                ("api-takumi-record.mihoyo.com","/game_record/app/genshin/aapi/widget/v2"
                    or "/game_record/app/hkrpg/aapi/widget" or "/event/game_record_zzz/api/zzz/widget");
    }
}

internal sealed record RoleBasics(List<string[]> rows)
{
    internal static RoleBasics? Read(JsonElement data)
    {
        List<string[]> rows=[];
        void Add(string key,string title,int min)
        {
            if(data.Num(key) is int value&&value>=min&&value<=1000000)rows.Add([title,value.ToString()]);
        }
        Add("level","角色等级",1);
        Add("planet_tree_level","星球树等级",1);
        Add("cumulative_login_days","累计登录天数",0);
        if(data.At("is_online").ValueKind is JsonValueKind.True or JsonValueKind.False)
            rows.Add(["刷新时状态",data.Yes("is_online")?"在线":"离线"]);
        return rows.Count==0?null:new(rows);
    }
}

internal sealed record Daily(string label,int? current,int? max,int seconds,List<string[]> rows,bool widget=false)
{
    internal static Daily? Read(string g,JsonElement d)
    {
        List<string[]> values=[];
        static int? Count(int? value)=>value is >=0 and <=10000000?value:null;
        void Add(string title,int? value,int? limit=null)
        {
            if(Count(value) is not int number)return;
            values.Add([title,Count(limit) is >0?$"{number} / {limit}":number.ToString()]);
        }
        // Widget flags may be booleans, strings or 0/1. Unknown values must stay unknown.
        static bool? State(JsonElement obj,string key)
        {
            var value=obj.At(key);
            if(value.ValueKind is JsonValueKind.True or JsonValueKind.False)return value.GetBoolean();
            return obj.Str(key) switch{"1"=>true,"0"=>false,var raw when bool.TryParse(raw,out var state)=>state,_=>null};
        }
        void Flag(bool? state,string title,string yes,string no)
        {
            if(state.HasValue)values.Add([title,state.Value?yes:no]);
        }
        void Expeditions(string title,int? current,int? max,string timer)
        {
            int? sent=Count(current),slots=Count(max);
            Add(title,sent,slots);
            var trips=d.At("expeditions");
            if(trips.ValueKind!=JsonValueKind.Array)return;
            int total=trips.GetArrayLength(),finished=0;
            // A partial roster cannot establish how many of the dispatched teams are done.
            if(total==0||sent!=null&&sent!=total||slots>0&&total>slots)return;
            foreach(var trip in trips.EnumerateArray())
            {
                switch(trip.Str("status"))
                {
                    case "Finished":finished++;break;
                    case "Ongoing":break;
                    case "" when trip.At("status").ValueKind is (JsonValueKind.Undefined or JsonValueKind.Null)
                        &&Count(trip.Num(timer)) is int remaining:
                        if(remaining==0)finished++;
                        break;
                    default:return;
                }
            }
            if(sent==null)Add(title,total,slots);
            Add("派遣已完成",finished,total);
        }
        // Never borrow a maximum from another period or another schema.
        static bool Open(JsonElement section)=>section.Yes("is_open")&&
            (!long.TryParse(section.Str("schedule_end"),out var end)||end<=0||end>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        string name;
        int? amount,cap,seconds;
        switch(g)
        {
            case "hk4e":
                name="原粹树脂";amount=d.Num("current_resin");cap=d.Num("max_resin");seconds=d.Num("resin_recovery_time");
                var task=d.At("daily_task");
                var daily=d.At("daily");
                (int? done,int? total)[] tasks=[
                    (task.Num("finished_num"),task.Num("total_num")),
                    (task.Num("finished_task_num"),task.Num("total_task_num")),
                    (daily.Num("finished_num"),daily.Num("total_num")),
                    (daily.Num("finished_task_num"),daily.Num("total_task_num")),
                    (d.Num("finished_task_num"),d.Num("total_task_num"))];
                var pair=tasks.FirstOrDefault(t=>Count(t.done)!=null&&Count(t.total)>0);
                if(pair.done==null)pair=tasks.FirstOrDefault(t=>Count(t.done)!=null);
                Add("每日委托",pair.done,pair.total);
                const string reward="is_extra_task_reward_received";
                Flag(State(task,reward)??State(daily,reward)??State(d,reward),"委托额外奖励","已领取","未领取");
                Expeditions("探索派遣",d.Num("current_expedition_num"),d.Num("max_expedition_num"),"remained_time");
                Add("洞天宝钱",d.Num("current_home_coin"),d.Num("max_home_coin"));
                Add("周本折扣剩余",d.Num("remain_resin_discount_num"),d.Num("resin_discount_num_limit"));
                var transformer=d.At("transformer");
                if(State(transformer,"obtained")==true)
                    Flag(State(transformer.At("recovery_time"),"reached"),"参量质变仪","可使用","冷却中");
                var weekly=d.At("week_active_progress");
                if(State(weekly,"unlock")==true&&State(weekly,"is_active_period")==true)
                    Add("本周砺行",weekly.Num("progress_current"),weekly.Num("progress_total"));
                break;
            case "hkrpg":
                name="开拓力";amount=d.Num("current_stamina");cap=d.Num("max_stamina");seconds=d.Num("stamina_recover_time");
                if(seconds is not (>0 and <31536000)&&long.TryParse(d.Str("stamina_full_ts"),out var full)&&full>0)
                {
                    if(full>=10_000_000_000L)full/=1000;
                    long delta=full-DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    if(delta is >0 and <31536000)seconds=(int)delta;
                }
                if(Count(d.Num("current_train_score"))!=null)Add("每日实训",d.Num("current_train_score"),d.Num("max_train_score"));
                else Add("每日实训",d.Num("current_training_score"),d.Num("max_training_score"));
                Expeditions("委托派遣",d.Num("accepted_epedition_num")??d.Num("accepted_expedition_num")??d.Num("current_expedition_num"),
                    d.Num("total_expedition_num"),"remaining_time");
                int? reserve=Count(d.Num("current_reserve_stamina")),reserveMax=Count(d.Num("max_reserve_stamina"));
                if(reserve>0&&reserveMax is not >0&&State(d,"is_reserve_stamina_full")==true)
                    values.Add(["后备开拓力",$"{reserve} · 已满"]);
                else Add("后备开拓力",reserve,reserveMax);
                Add("历战余响剩余",d.Num("weekly_cocoon_cnt"),d.Num("weekly_cocoon_limit"));
                Add("周期积分",d.Num("period_score"),d.Num("period_max_score"));
                int? grid=Count(d.Num("grid_fight_weekly_cur")),gridMax=Count(d.Num("grid_fight_weekly_max"));
                if(grid!=null&&gridMax>0)Add("货币战争",grid,gridMax);
                else if(Count(d.Num("max_rogue_score"))>0)
                    Add("模拟宇宙积分",d.Num("current_rogue_score"),d.Num("max_rogue_score"));
                if(State(d,"rogue_tourn_weekly_unlocked")==true)
                    Add("差分宇宙拟合值",d.Num("rogue_tourn_weekly_cur"),d.Num("rogue_tourn_weekly_max"));
                break;
            case "nap":
                var energy=d.At("energy");
                var battery=energy.At("progress");
                if(battery.ValueKind!=JsonValueKind.Object)battery=energy;
                name="电量";amount=battery.Num("current");cap=battery.Num("max");seconds=energy.Num("restore");
                Add("今日活跃度",d.At("vitality").Num("current"),d.At("vitality").Num("max"));
                string card=d.Str("card_sign");
                Flag(card switch{
                    "CardSignDone" or "ScratchCardDone"=>true,"CardSignNo" or "CardSignNotDone"=>false,
                    _=>State(d.At("card_sign"),"is_sign")},"刮刮卡","已完成","未完成");
                static string? Sale(string state)=>state switch
                {
                    "SaleStateNo"=>"待营业","SaleStateDoing"=>"营业中","SaleStateDone"=>"待结算",_=>null
                };
                var sale=Sale(d.Str("video_store_state"))??Sale(d.At("vhs_sale").Str("sale_state"));
                if(sale!=null)values.Add(["录像店",sale]);
                var bounty=d.At("bounty_commission");
                // Some widgets include a 0/0 placeholder alongside the S2 progress.
                // Choose one section, preserving explicit locks and real zero counts.
                var s2=d.At("s2_bounty_commission");
                bool completeS2=Count(s2.Num("num"))!=null&&Count(s2.Num("total"))>0;
                if(State(bounty,"unlock")!=false&&
                    (Count(bounty.Num("num"))==null||completeS2&&Count(bounty.Num("total")) is not >0))
                    bounty=s2;
                if(Count(bounty.Num("num"))==null&&State(bounty,"unlock")!=false)
                    bounty=d.At("hollow_zero").At("bounty_commission");
                if(State(bounty,"unlock")==false)values.Add(["悬赏委托","未解锁"]);
                else Add("悬赏委托",bounty.Num("num"),bounty.Num("total"));
                var survey=d.At("hollow_zero").At("survey_points");
                if(Count(survey.Num("num"))==null)survey=d.At("survey_points");
                Add("调查点数",survey.Num("num"),survey.Num("total"));
                Add("丽都周纪",d.At("weekly_task").Num("cur_point"),d.At("weekly_task").Num("max_point"));
                break;
            case "bh3":
                name="体力";amount=d.Num("current_stamina");cap=d.Num("max_stamina");seconds=d.Num("stamina_recover_time");
                if(Count(d.Num("current_train_score"))!=null)Add("每日历练值",d.Num("current_train_score"),d.Num("max_train_score"));
                else Add("每日任务",d.Num("current_duty"),d.Num("max_duty"));
                foreach(var (field,title) in new[]{("battle_field","记忆战场"),("god_war","往世乐土"),("greedy_endless","量子流形")})
                {
                    var section=d.At(field);
                    if(!Open(section))continue;
                    Add(title,section.Num("cur_reward"),section.Num("max_reward"));
                    if(field=="battle_field"&&section.Num("max_sss_reward")>0)
                        Add("战场 SSS 奖励",section.Num("cur_sss_reward"),section.Num("max_sss_reward"));
                }
                if(Open(d.At("ultra_endless")))Add("超弦空间挑战分",d.At("ultra_endless").Num("challenge_score"));
                break;
            default:return null;
        }
        amount=Count(amount);
        cap=Count(cap) is >0?cap:null;
        if(amount==null&&cap==null&&values.Count==0)return null;
        return new(name,amount,cap,amount<cap&&seconds is >0 and <31536000?seconds.Value:0,values);
    }
}

internal sealed record Role(string Game,string Region,string Uid,string Name,string Server)
{
    internal string Fingerprint=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Game+"|"+Region+"|"+Uid)));
    internal bool Selected=true;
    internal string Status="unknown",Issue="",NoteIssue="",SignAction="";
    internal bool OfferRecord,NeedsVerification;
    internal bool FromCache=false;
    internal int? Days;
    internal Daily? Note;
    internal RoleBasics? Basics;
    internal long NoteTime;
    // Reference only the successful fallback from this read. The widget
    // payload itself is account-scoped and must never enter the role cache.
    internal long DefaultWidgetAt;
    internal DateOnly? NoteDay;
    internal void CheckDay(DateOnly today)
    {
        if(NoteDay==today)return;
        Note=null;Basics=null;NoteTime=DefaultWidgetAt=0;NoteIssue="";OfferRecord=NeedsVerification=FromCache=false;NoteDay=today;
    }
    internal void KeepToday(Role previous,DateOnly today)
    {
        if(previous.Checked==today&&previous.Fingerprint==Fingerprint)
        {
            Checked=today;Days=previous.Days;Status=previous.Status;Issue=previous.Issue;SignAction=previous.SignAction;
        }
        if(previous.NoteDay!=today||previous.Fingerprint!=Fingerprint)return;
        Note=previous.Note;Basics=previous.Basics;NoteTime=previous.NoteTime;DefaultWidgetAt=previous.DefaultWidgetAt;
        NoteIssue=previous.NoteIssue;OfferRecord=previous.OfferRecord;NeedsVerification=previous.NeedsVerification;FromCache=previous.FromCache;NoteDay=today;
    }
    internal DateOnly? Checked;
    internal static Role? Decode(Product expected,JsonElement user)
    {
        if(user.Str("game_biz")!=expected.Biz)return null;
        string region=user.Str("region"),uid=user.Str("game_uid");
        bool valid=expected.Key switch{
            "hk4e"=>region=="cn_gf01",
            "hkrpg" or "nap" or "hyg"=>region=="prod_gf_cn",
            "bh3"=>region is "android01" or "ios01" or "pc01" or "hun01",
            _=>false
        };
        if(!valid||uid.Length is <5 or >14||uid[0]=='0'||!uid.All(char.IsAsciiDigit))return null;
        static string NameOf(string text,string fallback) =>
            string.IsNullOrWhiteSpace(text)||text.Length>48||text.Any(char.IsControl)?fallback:text.Trim();
        return new(expected.Key,region,uid,NameOf(user.Str("nickname"),"旅行者"),NameOf(user.Str("region_name"),"国服"));
    }
}

internal static class CommunityFiles
{
    internal static string? Local(string root,string name)
    {
        if(!Path.IsPathFullyQualified(root)||!RegisteredInstallations.OrdinaryFolder(root))return null;
        var file=new FileInfo(Path.Combine(root,name));
        if(file.LinkTarget!=null||Directory.Exists(file.FullName)||file.Exists&&file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return null;
        return file.FullName;
    }

    // A random identifier for this local web profile only. Never derive it from hardware or account details.
    internal static string GetClientId(string root)
    {
        var id=Guid.NewGuid();
        try
        {
            if(Local(root,"mys-client.id") is string path)
            {
                if(!File.Exists(path))ComponentFile.Write(path,id.ToByteArray(),false);
                using var stream=RegisteredInstallations.OpenFile(path,16);
                Span<byte> bytes=stackalloc byte[16];
                stream.ReadExactly(bytes);
                var saved=new Guid(bytes);
                if(saved!=Guid.Empty)id=saved;
            }
        }
        catch(Exception ex)when(InstallPolicy.SafeFailure(ex)){}
        return id.ToString("D");
    }
    internal static void ForgetClientId(string root)
    {
        try{if(Local(root,"mys-client.id") is string path)File.Delete(path);}
        catch(Exception ex)when(InstallPolicy.SafeFailure(ex)){}
    }
}

internal sealed partial class Community(ICommunityTransport session,string root,Action<object> reply,IDailyCache? cache=null,
    IDailyConnection? connection=null)
{
    private sealed record AccountWidget(string game,Daily note,long at,bool fromCache=false);
    private const string DefaultWidgetNotice="小组件只提供账号默认角色数据";
    private static bool FreshRoleNote(Role role)=>role.Note!=null&&role.NoteIssue==""&&!role.FromCache;
    // Some widget responses have no role ID. Keep them separate from role
    // snapshots, in memory only, while the verified account is still current.
    private readonly Dictionary<string,AccountWidget> widgets=[];
    private IUnifiedSession? Unified=>session as IUnifiedSession;
    private bool HasPc=>Unified?.AccountId!=null;
    private bool canRetryRoles,needsSelection,renewNotes,roleSaveFailed;
    private DateOnly widgetDay=Day;
    private string DailyAuth=>logged&&!expired&&noteAccount!=null&&connection!=null?
        (renewNotes&&HasPc?"expired":connection.Status(noteAccount)):"unavailable";
    private void ResetDaily()
    {
        renewNotes=false;
        widgets.Clear();
        if(!HasPc)connection?.Reset();
    }
    private readonly List<Role> roles=[];
    private readonly string file=Path.Combine(root,"roles.json");
    private string? device;
    private bool busy,logged,expired,partial;
    internal bool HasUnfinishedWork => busy;
    private int? roleCode;
    private CancellationTokenSource? login;
    internal void CancelLogin()=>login?.Cancel();
    private MysProfile? profile;
    private string? noteAccount;
    // This session-local counter carries no stable account identifier.
    private int accountRevision;
    private TaskCompletionSource? restoringRoles;
    internal Task PendingRoleRestore=>restoringRoles?.Task??Task.CompletedTask;
    private ForumCheckin? forum;
    private ForumCheckin Forums=>forum??=new(session,()=>Send("progress"));
    internal static DateOnly Day=>DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));
    internal static bool Allowed(string message)=>message is "mys:state" or "mys:login" or "mys:loginSms" or "mys:loginWeb" or "mys:out" or "mys:roles"
        or "mys:read" or "mys:sign" or "mys:daily" or "mys:dailyMissing" or "mys:connectDaily" or "mys:disconnectDaily"
        or "mys:forums" or "mys:connectForum" or "mys:renewAccount" ||
        (message.Split(':') is ["mys", "forums" or "connectForum", var mask] && ForumCheckin.ValidMask(mask)) ||
        message.Split(':') is ["mys","daily" or "dailyMissing","hk4e" or "hkrpg" or "nap" or "hyg" or "bh3"]
            or ["mys","connectDaily","hk4e" or "hkrpg" or "nap"] ||
        Regex.IsMatch(message,@"\Amys:(?:sign:[0-9]{1,2}|(?:daily|read):(?:[0-9]|1[0-9])|select:[01]{1,20})\z");

    private void ClearExpired()
    {
        accountRevision++;
        logged=canRetryRoles=needsSelection=partial=false;
        roles.Clear();
        Unified?.ForgetPc();
        if(noteAccount!=null)cache?.Clear();
        ResetDaily();
        noteAccount=null;profile=null;forum?.Reset();
    }
    private void Send(string result)
    {
        // Rendering the current state must never revoke a login in flight.
        var today=Day;
        if(widgetDay!=today){widgets.Clear();widgetDay=today;}
        foreach(var role in roles)role.CheckDay(today);
        reply(new {type="mys",result,busy,logged,expired,partial,accountRevision,remembered=Remembered,
            roleCode=result=="roleAccess"?roleCode:null,
            unifiedAvailable=Unified!=null,smsAvailable=Unified!=null,unified=HasPc,rememberFailed=Unified?.RememberFailed==true,
            canRetryRoles=canRetryRoles||HasPc,needsSelection,roleSaveFailed,
            dailyAuth=DailyAuth,
            widgets=widgets.Values.Where(w=>roles.Any(r=>r.Selected&&r.Game==w.game&&!FreshRoleNote(r))).ToArray(),
            user=result is "state" or "ready" or "empty"?profile:null,
            day=today.ToString("yyyy-MM-dd"),forum=Forums.View(today),roles=roles.Select((r,i)=>new{
                index=i,g=r.Game,uid=r.Uid,nick=r.Name,region=r.Server,selected=r.Selected,
                days=r.Checked?.Year==today.Year&&r.Checked?.Month==today.Month?r.Days:null,status=r.Checked==today?r.Status:"unknown",error=r.Checked==today?r.Issue:"",
                signAction=r.Selected&&r.Checked==today?r.SignAction:"",
                note=r.Note,basics=r.Basics,noteError=r.NoteIssue,at=r.NoteTime,fromCache=r.FromCache,
                defaultWidgetOnly=r.Note==null&&r.Basics==null&&r.DefaultWidgetAt>0&&
                    widgets.TryGetValue(r.Game,out var fallback)&&!fallback.fromCache&&fallback.at==r.DefaultWidgetAt,
                noteAction=!r.Selected||!logged||expired?"":r.NeedsVerification?"verify":
                    r.OfferRecord&&DailyAuth is "none" or "expired" or "mismatch"?"authorize":""
            }).ToArray()});
    }
    private sealed record Choices(bool Desktop,HashSet<string> Keys,string? Owner=null);
    private string? ChoicesOwner=>noteAccount==null?null:
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("choices|"+noteAccount)));
    private Choices? saved;
    private bool loadedChoices;
    private bool Remembered=>HasPc||ChoicesOnDisk() is {Desktop:false};
    private Choices? ChoicesOnDisk()
    {
        if(loadedChoices)return saved;
        loadedChoices=true;
        try
        {
            if(CommunityFiles.Local(root,"roles.forget") is not string marker||File.Exists(marker))return null;
            if(CommunityFiles.Local(root,"roles.json")==null||!File.Exists(file)||new FileInfo(file).Length>8192)return null;
            string text=File.ReadAllText(file);
            var parsed=text.TrimStart().StartsWith('[')?
                new Choices(false,JsonSerializer.Deserialize<HashSet<string>>(text)??[]):JsonSerializer.Deserialize<Choices>(text);
            if(parsed?.Keys is {Count:>0 and <=20} keys&&keys.All(k=>k is {Length:64}&&k.All(char.IsAsciiHexDigit)))
                saved=parsed;
        }
        catch(Exception e)when(e is JsonException or IOException or UnauthorizedAccessException){}
        return saved;
    }
    private string ChoiceKey(Role role)=>noteAccount==null?role.Fingerprint:
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("mys|"+noteAccount+"|"+role.Fingerprint)));
    private bool Save(IReadOnlyList<Role>? selected=null)
    {
        try{return StoreChoices(selected);}
        catch(Exception ex)when(IsFailure(ex)){roleSaveFailed=true;return false;}
    }
    private bool StoreChoices(IReadOnlyList<Role>? selected)
    {
        Directory.CreateDirectory(root);
        var next=new Choices(HasPc,(selected??roles.Where(r=>r.Selected).ToList()).Select(ChoiceKey).ToHashSet(),ChoicesOwner);
        if(next.Keys.Count==0)return false;
        // A partial refresh is not evidence that a role was removed. Preserve
        // only unobserved keys from the same account, never merge strangers.
        if(partial&&ChoicesOnDisk() is {} old)
        {
            if(next.Owner==null||old.Owner==null)return false;
            if(next.Owner==old.Owner)
                next.Keys.UnionWith(old.Keys.Except(roles.Select(ChoiceKey)));
            if(next.Keys.Count>20)return false;
        }
        if(CommunityFiles.Local(root,"roles.json")==null||CommunityFiles.Local(root,"roles.forget") is not string marker)
            throw new IOException();
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            ComponentFile.Write(temp,JsonSerializer.SerializeToUtf8Bytes(next),false);
            File.Move(temp,file,true);
            File.Delete(marker);
            loadedChoices=true;saved=next;
            return true;
        }
        finally{try{File.Delete(temp);}catch(Exception ex)when(IsFailure(ex)){}}
    }
    private bool ClearChoices()
    {
        saved=null;loadedChoices=true;
        try
        {
            if(!Directory.Exists(root))return true;
            if(CommunityFiles.Local(root,"roles.forget") is not string marker)return false;
            if(CommunityFiles.Local(root,"roles.json") is not string path)return false;
            try{File.Delete(path);}
            catch(Exception ex)when(IsFailure(ex))
            {
                if(!File.Exists(marker))ComponentFile.Write(marker,[],false);
                return false;
            }
            File.Delete(marker);
            return true;
        }
        catch(Exception ex)when(IsFailure(ex)){return false;}
    }
    internal static bool Expired(int? code)=>code is -100 or -101 or -107 or -10001 or 10001 or -10002;
    private static bool HasChallenge(JsonElement data)=>data.Num("risk_code") is >0||data.Str("gt").Length>0||
        data.Str("challenge").Length>0||data.Yes("is_risk");
    internal static bool Verify(JsonElement result)=>result.Num("retcode") is 1034 or -5005 or 1035 or 10034 or 10035||
        HasChallenge(result)||HasChallenge(result.At("data"));
    internal static bool Limited(JsonElement result)=>result.Num("retcode") is -110 or 429||
        result.Num("retcode")!=0 && result.Str("message").Contains("频繁");

    private async Task LoadProfile(string? rolePicture,bool sameAccount,CancellationToken token)
    {
        using var limited=CancellationTokenSource.CreateLinkedTokenSource(token);
        limited.CancelAfter(TimeSpan.FromSeconds(login==null?10:5));
        var tried=new HashSet<string>();
        string nickname="";
        string? account=Unified?.AccountId;
        async Task<string?> Picture(string? url)
        {
            if(url==null||!tried.Add(url)||limited.IsCancellationRequested)return null;
            try{return await session.Avatar(url,limited.Token);}
            catch(Exception ex)when(!token.IsCancellationRequested&&(IsFailure(ex)||ex is OperationCanceledException or InvalidDataException)){return null;}
        }

        string? image=null;
        foreach(bool passport in new[]{false,true})
        {
            if(limited.IsCancellationRequested)break;
            try
            {
                JsonElement user;
                if(passport)user=await session.PassportProfile(limited.Token);
                else
                {
                    using var direct=CancellationTokenSource.CreateLinkedTokenSource(limited.Token);
                    direct.CancelAfter(TimeSpan.FromSeconds(2.5));
                    var result=await session.Request(new(MysProfile.Endpoint),direct.Token);
                    if(Verify(result))break;
                    if(result.Num("retcode")!=0)continue;
                    user=result.At("data").At("user_info");
                }
                if(MysProfile.IsAccountId(user.Str("uid")))
                {
                    if(account!=null&&account!=user.Str("uid"))
                    {
                        // Do not combine two accounts even if their selected role list overlaps.
                        account=null;nickname="";image=null;sameAccount=false;break;
                    }
                    account=user.Str("uid");
                }
                var name=MysProfile.Nickname(user);
                if(name.Length>0)nickname=name;
                image=await Picture(MysProfile.Location(user));
                if(image!=null)break;
            }
            catch(Exception ex)when(!token.IsCancellationRequested&&(IsFailure(ex)||ex is OperationCanceledException or JsonException or InvalidDataException)){}
        }
        token.ThrowIfCancellationRequested();
        if(sameAccount&&profile!=null&&account!=null&&account==noteAccount)
        {
            if(nickname.Length==0)nickname=profile.name;
            image??=profile.photo;
        }
        image??=await Picture(rolePicture);
        token.ThrowIfCancellationRequested();
        profile=new(nickname,image);
        noteAccount=account;
        Forums.Reset(account);
    }

    private async Task<string> ReadRoles(CancellationToken token)
    {
        roleCode=null;
        var next=new List<Role>();
        int ok=0,failed=0,lapsed=0;
        bool usePassport=false;
        string? picture=null;
        int? refused=null;
        string AccessIssue(int? code)
        {
            canRetryRoles=true;
            roleCode=code is >-1000000 and <1000000 and not 0?code:null;
            return "roleAccess";
        }
        JsonElement? native=null;
        if(HasPc)
        {
            try{native=await Unified!.RoleList(token);}
            catch(CommunityHttpException ex)when(ex.Status==429){return "dailyLimited";}
            catch(CommunityHttpException ex)when(ex.Status==403){return "challenge";}
            catch(CommunityHttpException ex)when(ex.Status==401)
            {
                refused=401;
                if(!Unified!.HasWebGrant)return AccessIssue(refused);
            }
        }
        if(native is JsonElement list)
        {
            if(Verify(list))return "challenge";
            if(Limited(list))return "dailyLimited";
            // A rejected role list is scoped to this service. Only use grants
            // from the very same PC login for independent per-game lookups.
            if(Expired(list.Num("retcode")))refused=list.Num("retcode");
            if(list.Num("retcode")==0&&list.At("data").At("list").ValueKind==JsonValueKind.Array)
            {
                foreach(var item in list.At("data").ArrayOf("list"))
                {
                    var game=Product.All.FirstOrDefault(g=>g.Biz==item.Str("game_biz"));
                    if(game==null||Role.Decode(game,item) is not Role r||next.Any(o=>o.Fingerprint==r.Fingerprint))continue;
                    picture??=MysProfile.Location(item);
                    next.Add(r);
                    if(next.Count==20)break;
                }
                ok++;
            }
            else if(!Unified!.HasWebGrant)return refused!=null?AccessIssue(refused):"dailyUnavailable";
        }
        if(ok==0)foreach(var game in Product.All)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                async Task<JsonElement> Query(bool passport)
                {
                    using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
                    if(login!=null)limit.CancelAfter(TimeSpan.FromSeconds(3.5));
                    try
                    {
                        return await session.Request(new((passport?
                    "https://passport-api.mihoyo.com/binding/api/getUserGameRolesByCookieToken?game_biz=":
                    "https://api-takumi.mihoyo.com/binding/api/getUserGameRolesByCookie?game_biz=")+game.Biz),limit.Token);
                    }
                    catch(OperationCanceledException)when(!token.IsCancellationRequested){throw new TimeoutException();}
                }
                var response=await Query(usePassport);
                if(Expired(response.Num("retcode"))&&!usePassport)
                {
                    if(Verify(response))return "challenge";
                    if(Limited(response))return "dailyLimited";
                    response=await Query(true);
                    if(response.Num("retcode")==0)usePassport=true;
                }
                if(Verify(response))return "challenge";
                if(Limited(response))return "dailyLimited";
                if(Expired(response.Num("retcode")))
                {refused=response.Num("retcode");lapsed++;if(lapsed==2&&ok==0)break;continue;}
                if(response.Num("retcode")!=0||response.At("data").At("list").ValueKind!=JsonValueKind.Array)
                {failed++;continue;}
                ok++;
                foreach(var entry in response.At("data").ArrayOf("list").Take(20))
                {
                    var r=Role.Decode(game,entry);
                    if(r==null||next.Any(o=>o.Fingerprint==r.Fingerprint))continue;
                    picture??=MysProfile.Location(entry);
                    next.Add(r);
                }
            }
            catch(CommunityHttpException ex)when(ex.Status==429){return "dailyLimited";}
            catch(CommunityHttpException ex)when(ex.Status==403){return "challenge";}
            catch(CommunityHttpException ex)when(ex.Status==401)
            {refused=401;lapsed++;if(lapsed==2&&ok==0)break;}
            catch(Exception ex)when(IsFailure(ex)){failed++;if(failed>=2&&ok==0)break;}
        }
        if(ok==0)
        {
            if(refused!=null&&(HasPc||login!=null||canRetryRoles&&!logged))return AccessIssue(refused);
            if(lapsed>0&&failed==0){expired=true;return "expired";}
            return "network";
        }
        partial=(failed+lapsed)>0;
        bool sameAccount=logged&&!expired&&roles.Any(r=>next.Any(o=>o.Fingerprint==r.Fingerprint));
        var previousAccount=noteAccount;
        if(login!=null)reply(new{type="qr",state="profile"});
        await LoadProfile(picture,sameAccount,token);
        if(HasPc&&noteAccount!=Unified!.AccountId)
        {
            Unified.ForgetPc();roles.Clear();logged=false;profile=null;canRetryRoles=false;cache?.Clear();
            ResetDaily();noteAccount=null;forum?.Reset();
            return "dailyMismatch";
        }
        sameAccount&=previousAccount!=null&&previousAccount==noteAccount;
        if(!sameAccount)
        {
            accountRevision++;
            ResetDaily();
        }
        if(previousAccount!=null&&noteAccount!=null&&previousAccount!=noteAccount)
        {
            sameAccount=false;
            cache?.Clear();
        }
        if(sameAccount)
        {
            var today=Day;
            var previous=roles.ToDictionary(role=>role.Fingerprint);
            foreach(var role in next)
                if(previous.TryGetValue(role.Fingerprint,out var old))role.KeepToday(old,today);
        }
        roles.Clear();roles.AddRange(next.Take(20));logged=true;expired=false;
        var choices=ChoicesOnDisk();
        var owner=ChoicesOwner;
        // A legacy role key identifies the game and UID, but not the owner.
        // Accept it only with matching owner metadata. Older account-scoped
        // hashes already prove ownership even if the wrapper has no Owner.
        bool sameOwner=owner!=null&&choices?.Owner==owner;
        foreach(var r in roles)
            r.Selected=owner!=null&&choices!=null&&(choices.Owner==null||sameOwner)&&
                (choices.Keys.Contains(ChoiceKey(r))||sameOwner&&choices.Keys.Contains(r.Fingerprint));
        bool single=!partial&&roles.Count==1;
        if(single)roles[0].Selected=true;
        needsSelection=roles.Count>0&&!roles.Any(r=>r.Selected);
        canRetryRoles=true;
        if(login==null&&noteAccount!=null)cache?.Restore(noteAccount,roles,Day);
        if(!partial&&roles.Any(r=>r.Selected))Save();
        return roles.Count==0?"empty":"ready";
    }

    private static readonly Dictionary<string,string> Calendar=new(){
        ["hk4e"]="e202311201442471",["hkrpg"]="e202304121516551",["nap"]="e202406242138391",
        ["bh3"]="e202306201626331",["hyg"]="e202611241658231"
    };

    internal const string CommunityWebVersion="2.106.2";
    internal static string RequestSignature(string? noteQuery)
    {
        long time=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string nonce=noteQuery==null?Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant():
            RandomNumberGenerator.GetInt32(100000,1000000).ToString();
        string protocol=noteQuery==null?$"salt=G1ktdwFL4IyGkHuuWSmz0wUe9Db9scyK&t={time}&r={nonce}":
            $"salt=xV8v4Qu54lUKrEYFZkJhB8cuOh9Asafs&t={time}&r={nonce}&b=&q={noteQuery}";
        var digest=Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(protocol))).ToLowerInvariant();
        return $"{time},{nonce},{digest}";
    }

    private string Headers(Role role,string? noteQuery,bool post=false)
    {
        string version=noteQuery==null?CommunityWebVersion:"2.119.2";
        device??=CommunityFiles.GetClientId(root);
        string headers=$"Accept: application/json\r\nx-rpc-client_type: 5\r\nx-rpc-app_version: {version}\r\nx-rpc-language: zh-cn\r\nx-rpc-device_id: {device}\r\nDS: {RequestSignature(noteQuery)}";
        if(noteQuery!=null)
        {
            var origin=role.Game is "bh3" or "nap"?"act":"webstatic";
            headers+=$"\r\nReferer: https://{origin}.mihoyo.com/\r\nAccept-Language: zh-CN,zh;q=0.9\r\nCache-Control: no-cache, no-store";
        }
        if(noteQuery==null&&role.Game is "hk4e" or "nap" or "hyg")
            headers+="\r\nx-rpc-signgame: "+(role.Game=="nap"?"zzz":role.Game);
        if(post)headers+="\r\nContent-Type: application/json;charset=UTF-8";
        return headers;
    }

    private CommunityRequest SignRequest(Role r,bool post)
    {
        string url=r.Game=="nap"?"https://act-nap-api.mihoyo.com/event/luna/zzz/":"https://api-takumi.mihoyo.com/event/luna/";
        string id=Calendar[r.Game];
        return post?new(url+"sign",JsonSerializer.Serialize(new{act_id=id,region=r.Region,uid=r.Uid}),Headers(r,null,true)):
            new(url+$"info?lang=zh-cn&act_id={id}&region={r.Region}&uid={r.Uid}",null,Headers(r,null));
    }

    internal static string Code(JsonElement response)
    {
        var code=response.Num("retcode");
        if(code==0)code=response.At("data").Num("risk_code")??response.Num("risk_code");
        return code is int n&&n!=0&&n is >-1000000 and <1000000?$"错误码 {n}":"";
    }
    private static string WithCode(string message,JsonElement response)=>
        Code(response) is {Length:>0} code?$"{message}（{code}）":message;
    // A barrier ends this user action at any stage, including the status
    // confirmation after a POST. Do not advance to another selected role.
    private static string StopSign(Role r,string result,string issue)
    {
        r.Status="error";r.Issue=issue;
        r.SignAction=result switch{"challenge"=>"verify","signAccess"=>"authorize",_=>""};
        return result;
    }
    private string? SignBarrier(Role r,JsonElement response)
    {
        if(Verify(response))return StopSign(r,"challenge",WithCode("需要在米游社完成验证",response));
        if(Limited(response))return StopSign(r,"signLimited",WithCode("请求过于频繁，请稍后重查",response));
        var code=response.Num("retcode");
        if(Expired(code))
        {
            if(HasPc)return StopSign(r,"signAccess",WithCode("签到授权已失效，请更新登录授权",response));
            expired=true;
            return StopSign(r,"expired",WithCode("登录已失效",response));
        }
        return code==9999?StopSign(r,"signForbidden",WithCode("米游社拒绝了签到请求",response)):null;
    }
    private async Task<string?> Status(Role r,CancellationToken ct)
    {
        r.SignAction="";
        if(HasPc&&Unified?.HasWebGrant==false)
            return StopSign(r,"signAccess","本次登录未获得签到权限");
        var result=await session.Request(SignRequest(r,false),ct);
        if(SignBarrier(r,result) is string stopped)return stopped;
        var data=result.At("data");
        if(result.Num("retcode")!=0||data.At("is_sign").ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            r.Issue=WithCode("尚未确认签到状态",result);
            r.Status="error";
            return null;
        }
        r.Days=data.Num("total_sign_day");
        r.Status=data.Yes("is_sign")?"done":"pending";
        return null;
    }
    private async Task<string?> Sign(Role r,bool submit,CancellationToken ct)
    {
        if(submit&&r.Checked==Day&&r.Status=="done")return null;
        var date=Day;
        r.Checked=date;r.Status="loading";r.Issue="";r.SignAction="";
        Send("progress");
        var stopped=await Status(r,ct);
        if(stopped!=null||!submit||r.Status!="pending"||date!=Day)return stopped;
        var response=await session.Request(SignRequest(r,true),ct);
        if(SignBarrier(r,response) is string blocked)return blocked;
        if(response.Num("retcode") is not (0 or -5003))
        {
            r.Status="error";r.Issue=WithCode("签到未完成，可稍后重试",response);return null;
        }
        stopped=await Status(r,ct);
        if(r.Status=="pending"){r.Status="error";r.Issue="米游社尚未确认，请稍后刷新";}
        return stopped;
    }
    private CommunityRequest NoteRequest(Role r,bool widget)
    {
        const string record="https://api-takumi-record.mihoyo.com";
        var api=(r.Game,widget) switch{
            ("hk4e",false)=>record+"/game_record/app/genshin/api/dailyNote",
            ("hkrpg",false)=>record+"/game_record/app/hkrpg/api/note",
            ("nap",false)=>record+"/event/game_record_zzz/api/zzz/note",
            ("hk4e",true)=>record+"/game_record/app/genshin/aapi/widget/v2",
            ("hkrpg",true)=>record+"/game_record/app/hkrpg/aapi/widget",
            ("nap",true)=>record+"/event/game_record_zzz/api/zzz/widget",
            ("hyg",false)=>"https://api-takumi.mihoyo.com/event/game_record_hyg/api/hyg/role/basicInfo",
            ("bh3",false)=>"https://act-api-takumi.mihoyo.com/game_record/appv2/honkai3rd/api/note",
            _=>throw new InvalidDataException()
        };
        var query=widget?"":r.Game=="hyg"?"region="+r.Region+"&uid="+r.Uid:"role_id="+r.Uid+"&server="+r.Region;
        return new(widget?api:api+"?"+query,null,Headers(r,query));
    }
    // No UID means an account-level result, not permission to infer which
    // in-game role was returned. Conflicting identifiers always take priority.
    private enum Identity { Conflict, Unspecified, Match }
    private static Identity Identify(Role r,JsonElement data)
    {
        bool found=false;
        foreach(var obj in new[]{data,data.At("role"),data.At("game_role"),data.At("role_info"),
            data.At("gameRole"),data.At("roleInfo")})
        {
            foreach(var field in new[]{"game_uid","role_id","uid","gameUid","roleId"})
            {
                string id=obj.Str(field);
                if(obj.At(field).ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)continue;
                if(id!=r.Uid)return Identity.Conflict;
                found=true;
            }
            foreach(var field in new[]{"region","server"})
                if(obj.Str(field) is {Length:>0} region&&region!=r.Region)return Identity.Conflict;
            foreach(var field in new[]{"game_biz","gameBiz"})
                if(obj.Str(field) is {Length:>0} biz&&biz!=Product.Find(r.Game)?.Biz)return Identity.Conflict;
        }
        return found?Identity.Match:Identity.Unspecified;
    }
    private static string DataError(JsonElement response)=>WithCode(Limited(response)?"请求过于频繁，请稍后刷新":response.Num("retcode") switch
    {
        5003=>"本次便笺读取未通过米游社校验",
        10041=>"米游社限制了本次读取，请稍后刷新",
        10101 or 10102=>"请在米游社确认角色绑定与战绩数据权限",
        9999=>"本次请求未获授权，已停止读取",
        null=>"米游社响应缺少状态码",
        _=>"米游社未返回数据"
    },response);
    private static string TransportError(Exception ex)=>ex switch
    {
        CommunityResponseException issue=>issue.Failure switch
        {
            CommunityFailure.Empty=>"米游社返回了空白内容（HTTP 200）",
            CommunityFailure.Html=>"米游社返回了网页，请检查登录状态（HTTP 200）",
            CommunityFailure.TooLarge=>"米游社返回的数据过大（HTTP 200）",
            CommunityFailure.Format=>"米游社返回的数据格式异常（HTTP 200）",
            CommunityFailure.Redirect=>"米游社请求发生跳转，请检查登录状态",
            CommunityFailure.NameResolution=>"无法解析米游社域名，请检查网络",
            CommunityFailure.ReadFailed=>"无法读取米游社响应，请稍后刷新",
            _=>"连接米游社失败，请检查网络"
        },
        CommunityHttpException{Status:>=300 and <400} h=>$"米游社请求发生跳转（HTTP {h.Status}）",
        CommunityHttpException{Status:204}=>"米游社未返回内容（HTTP 204）",
        CommunityHttpException{Status:401 or 403} h=>$"米游社拒绝了读取请求（HTTP {h.Status}）",
        CommunityHttpException{Status:429}=>"请求过于频繁，请稍后刷新（HTTP 429）",
        CommunityHttpException h=>$"米游社服务暂不可用（HTTP {h.Status}）",
        TimeoutException=>"读取超时，请稍后刷新",
        InvalidDataException or JsonException=>"米游社未返回有效的数据格式",
        _=>"连接失败，请检查网络后刷新"
    };
    // One default-role endpoint per game per user action, even for accounts
    // with several selected roles. Never keep the raw payload between actions.
    private sealed class DailyBatch
    {
        internal readonly Dictionary<string,JsonElement> Responses=[];
        internal readonly HashSet<string> Attempted=[];
    }
    private async Task<string?> Note(Role r,CancellationToken token,DailyBatch batch)
    {
        bool hasRecord=RecordGuide.Address(r.Game)!=null;
        bool withLogin=DailyAuth=="connected";
        bool hasWidget=hasRecord&&(withLogin||connection==null);
        r.OfferRecord=r.NeedsVerification=false;
        r.DefaultWidgetAt=0;
        if(r.NoteTime>0)r.FromCache=true;
        string primary="";
        bool widgetOnly=HasPc&&Unified?.HasWebGrant==false;
        if(widgetOnly&&!hasWidget)
        {
            r.OfferRecord=hasRecord;
            r.NoteIssue=hasRecord&&renewNotes?"便笺授权不可用，账号仍已登录":"本次登录未获得此游戏的读取权限";return null;
        }
        for(int attempt=widgetOnly?1:0;attempt<(hasWidget?2:1);attempt++)
        {
            bool widget=attempt!=0;
            token.ThrowIfCancellationRequested();
            JsonElement result;
            try
            {
                if(widget&&withLogin)
                {
                    if(!batch.Responses.TryGetValue(r.Game,out result))
                    {
                        if(!batch.Attempted.Add(r.Game))
                        {
                            r.NoteIssue=primary+"小组件本次读取未完成";
                            return null;
                        }
                        result=await connection!.Widget(noteAccount!,NoteRequest(r,true),token);
                        batch.Responses[r.Game]=result;
                    }
                }
                else result=await session.Request(NoteRequest(r,widget),token);
                token.ThrowIfCancellationRequested();
            }
            catch(CommunityHttpException ex)when(!widget&&hasWidget&&ex.Status is 404 or 410)
            {primary=$"完整便笺 HTTP {ex.Status}，";continue;}
            catch(OperationCanceledException)when(!token.IsCancellationRequested)
            {
                r.NoteIssue=primary+"读取超时，请稍后刷新";
                return null;
            }
            catch(Exception ex)when(IsFailure(ex)||ex is InvalidDataException or JsonException)
            {
                r.NoteIssue=primary+(widget?"小组件":"")+TransportError(ex);
                return ex is CommunityHttpException {Status:401 or 403 or 429} or
                    CommunityResponseException {Failure:CommunityFailure.Html or CommunityFailure.Redirect}?"dailyStopped":null;
            }
            var code=result.Num("retcode");
            if(Verify(result))
            {
                r.NoteIssue=primary+WithCode("请在米游社完成验证后刷新",result);
                r.NeedsVerification=hasRecord;
                return "challenge";
            }
            if(Expired(code))
            {
                if(widget)
                {
                    if(withLogin&&HasPc)renewNotes=true;
                    else if(withLogin)connection!.Expire();
                    r.OfferRecord=hasRecord;
                    r.NoteIssue=primary+WithCode("便笺授权不可用，账号仍已登录",result);
                    return null;
                }
                if(HasPc)
                {
                    if(hasWidget){primary="完整便笺授权已失效，";continue;}
                    r.NoteIssue=WithCode("此游戏的读取授权已失效",result);return null;
                }
                expired=true;r.NoteIssue=WithCode("登录已失效",result);return "expired";
            }
            if(code!=0)
            {
                bool limited=Limited(result);
                if(!widget&&hasRecord&&(code is 5003 or 10041)&&!limited)
                {
                    r.OfferRecord=!withLogin;
                    if(withLogin&&hasWidget)
                    {
                        primary=$"完整便笺错误码 {code}，";
                        continue;
                    }
                }
                r.NoteIssue=primary+(widget?"小组件":"")+DataError(result);
                return Limited(result)||code==9999?"dailyStopped":null;
            }
            var data=result.At("data");
            if(data.ValueKind!=JsonValueKind.Object||!data.EnumerateObject().Any())
            {
                if(!widget&&hasWidget){primary="完整便笺为空，";continue;}
                r.NoteIssue=primary+(widget?"小组件未返回内容":r.Game=="hyg"?"未返回角色基础资料":"米游社未返回便笺数据");
                return null;
            }
            var identity=Identify(r,data);
            if(identity==Identity.Conflict||widget&&!withLogin&&identity!=Identity.Match)
            {
                r.NoteIssue=primary+(widget?"小组件未能确认当前角色":"米游社返回的角色信息不一致");
                return null;
            }
            if(r.Game=="hyg")
            {
                var basics=RoleBasics.Read(data);
                if(basics==null){r.NoteIssue="米游社未返回角色基础资料";return null;}
                r.Basics=basics;
            }
            else
            {
                var note=Daily.Read(r.Game,data);
                if(note==null)
                {
                    if(!widget&&hasWidget){primary="便笺字段不完整，";continue;}
                    r.NoteIssue=primary+(widget?"小组件数据不完整":"米游社未返回完整的实时便笺");
                    return null;
                }
                note=note with{widget=widget};
                if(widget&&identity==Identity.Unspecified)
                {
                    if(!widgets.TryGetValue(r.Game,out var current)||current.fromCache)
                        widgets[r.Game]=current=new(r.Game,note,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    r.DefaultWidgetAt=current.at;
                    r.NoteIssue=primary+DefaultWidgetNotice;
                    return null;
                }
                r.Note=note;
            }
            r.OfferRecord=false;
            r.NoteTime=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            r.NoteIssue="";r.FromCache=false;
            return null;
        }
        return null;
    }
    internal static bool IsFailure(Exception ex)=>InstallPolicy.SafeFailure(ex)||ex is TimeoutException or System.Runtime.InteropServices.COMException
        or System.Net.Http.HttpRequestException or System.Net.WebException;
    internal async Task Run(string message,CancellationToken ct)
    {
        if(!Allowed(message))return;
        if(message=="mys:state"){Send("state");return;}
        if(busy){Send("busy");return;}
        roleSaveFailed=false;
        string result="updated";
        bool wasExpired=expired;
        var action=message.Split(':');
        busy=true;
        if(action[1]=="roles")restoringRoles=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Send("progress");
        try
        {
            if(action[1]=="out")
            {
                accountRevision++;
                bool complete=true;
                void Clean(Action clear)
                {
                    try{clear();}
                    catch(Exception ex)when(IsFailure(ex)||ex is InvalidOperationException){complete=false;}
                }
                Clean(()=>Unified?.ForgetPc());
                Clean(ResetDaily);
                Clean(()=>cache?.Clear());
                noteAccount=null;profile=null;forum?.Reset();
                device=null;Clean(()=>CommunityFiles.ForgetClientId(root));
                canRetryRoles=needsSelection=false;
                roles.Clear();expired=logged=partial=false;
                if(!ClearChoices())complete=false;
                try{await session.Logout(ct);}
                catch(Exception ex)when(IsFailure(ex)||ex is InvalidOperationException){complete=false;}
                result=complete?"out":"outIncomplete";
                return;
            }
            if(action[1] is "roles" or "login" or "loginWeb" or "loginSms")
            {
                if(action[1]!="roles")
                {
                    using var pending=login=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    bool confirmed=false;
                    try
                    {
                        var method=action[1];
                        while(true)
                        {
                            pending.Token.ThrowIfCancellationRequested();
                            if(method=="loginSms")
                            {
                                if(Unified==null){result="accountSmsUnavailable";return;}
                                bool ok;
                                try{ok=await session.LoginSms(pending.Token);}
                                catch(Exception ex)when(IsFailure(ex)||ex is InvalidOperationException)
                                {result="accountSmsUnavailable";return;}
                                pending.Token.ThrowIfCancellationRequested();
                                if(!ok&&session.LoginRequestedQr){method="login";continue;}
                                if(!ok){result="accountSmsCancelled";return;}
                                Unified.ForgetPc();
                            }
                            else if(method=="login"&&Unified!=null)
                            {
                                var outcome=await Unified.LoginPc(null,pending.Token);
                                if(outcome=="switchToSms"){method="loginSms";continue;}
                                if(outcome!="dailyConnected"){result=outcome=="dailyCancelled"?"cancelled":outcome;return;}
                            }
                            else
                            {
                                if(!await session.Login(pending.Token)){result="cancelled";return;}
                                Unified?.ForgetPc();
                            }
                            break;
                        }
                        pending.Token.ThrowIfCancellationRequested();
                        confirmed=true;
                        canRetryRoles=true;needsSelection=false;
                        ResetDaily();
                        cache?.Clear();noteAccount=null;
                        logged=expired=partial=false;profile=null;roles.Clear();forum?.Reset();
                        using var limit=CancellationTokenSource.CreateLinkedTokenSource(pending.Token);
                        limit.CancelAfter(TimeSpan.FromSeconds(16));
                        result=await ReadRoles(limit.Token);
                    }
                    catch(OperationCanceledException)when(!ct.IsCancellationRequested)
                    {
                        result=pending.IsCancellationRequested?(confirmed?"roleReadCancelled":"cancelled"):"loginTimeout";
                    }
                    finally {login=null;}
                    return;
                }
                else if(!Remembered&&!canRetryRoles&&!logged){result="guest";return;}
                result=await ReadRoles(ct);
                return;
            }
            if(!logged||expired){result=expired?"expired":"guest";return;}
            if(action[1]=="renewAccount")
            {
                if(!HasPc||noteAccount==null||Unified!.AccountId!=noteAccount||
                    !roles.Any(r=>r.Selected&&r.Checked==Day&&r.SignAction=="authorize"))
                {result="invalid";return;}
                result=await Unified.LoginPc(noteAccount,ct);
                ct.ThrowIfCancellationRequested();
                if(result!="dailyConnected")return;
                if(Unified.AccountId!=noteAccount){result="dailyMismatch";return;}
                renewNotes=false;
                if(!Unified.HasWebGrant){result="dailyUnavailable";return;}
                foreach(var r in roles.Where(r=>r.SignAction=="authorize"))
                {r.SignAction="";r.Status="unknown";r.Issue="";}
                result="accountRenewed";return;
            }
            if(action[1]=="disconnectDaily")
            {
                if(HasPc){result="invalid";return;}
                ResetDaily();
                result="dailyDisconnected";return;
            }
            if(action[1] is "forums" or "connectForum")
            {
                result=await Forums.Run(action[1]=="connectForum",action.Length==3?action[2]:null,ct);
                return;
            }
            if(action[1]=="select")
            {
                if(action[2].Length!=roles.Count||!action[2].Contains('1')){result="invalid";return;}
                bool persisted=Save(roles.Where((r,i)=>action[2][i]=='1').ToList());
                for(int i=0;i<roles.Count;i++)roles[i].Selected=action[2][i]=='1';
                // Send filters hidden games. Keep the account's same-day reading
                // for reselection without persisting it or issuing another read.
                needsSelection=false;result=persisted?"selected":"selectedTemporary";return;
            }
            // Events can only request one game. Resolve the current user's
            // selection here; never accept a UID or role list from the page.
            var scope=action.Length==3&&char.IsAsciiLetter(action[2][0])?action[2]:null;
            int single=action.Length==3&&scope==null?int.Parse(action[2]):-1;
            var targets=roles.Where((r,i)=>r.Selected&&(single<0||single==i)&&(scope==null||r.Game==scope)).ToList();
            bool connecting=action[1]=="connectDaily";
            if(connecting)targets.RemoveAll(r=>RecordGuide.Address(r.Game)==null);
            if(targets.Count==0){result="unselected";return;}
            if(connecting)
            {
                if(connection==null||noteAccount==null||!MysProfile.IsAccountId(noteAccount))
                {result="dailyUnavailable";return;}
                try
                {
                    result=Unified!=null?await Unified.LoginPc(noteAccount,ct):await connection.Connect(noteAccount,ct);
                    ct.ThrowIfCancellationRequested();
                    if(result!="dailyConnected")return;
                    renewNotes=false;
                    if(DailyAuth!="connected"){result="dailyUnavailable";return;}
                    if(HasPc&&!partial)Save();
                    if(scope==null)widgets.Clear();else widgets.Remove(scope);
                }
                catch(OperationCanceledException)when(!ct.IsCancellationRequested){result="dailyCancelled";return;}
                catch(Exception ex)when(IsFailure(ex)||ex is InvalidOperationException or NotSupportedException)
                {result="dailyUnavailable";return;}
            }
            bool daily=action[1] is "daily" or "dailyMissing" || connecting;
            if(action[1]=="dailyMissing")
            {
                // A role with a failed read already has an outcome. A selection change
                // must not retry its request or clear the result of another role.
                targets.RemoveAll(r=>r.NoteIssue!=""||(!r.FromCache&&(r.Note!=null||r.Basics!=null)));
                if(targets.Count==0)return;
            }
            int failures=0;
            var batch=new DailyBatch();
            if(daily)
                foreach(var game in targets.Select(r=>r.Game).Distinct())
                    if(widgets.TryGetValue(game,out var previous))widgets[game]=previous with{fromCache=true};
            foreach(var r in targets)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if(daily)
                    {
                        var stopped=await Note(r,ct,batch);
                        if(stopped!=null)
                        {
                            result=stopped;
                            foreach(var remaining in targets.SkipWhile(x=>!ReferenceEquals(x,r)).Skip(1))
                            {
                                if(remaining.OfferRecord)continue;
                                remaining.DefaultWidgetAt=0;
                                remaining.NoteIssue="本次读取已中止，请稍后刷新";
                            }
                            break;
                        }
                    }
                    else if(await Sign(r,action[1]=="sign",ct) is string stop){result=stop;break;}
                    Send("progress");
                }
                catch(CommunityHttpException ex)when(!daily&&ex.Status is 401 or 403 or 429 or (>=300 and <400))
                {
                    result=ex.Status switch {
                        429=>StopSign(r,"signLimited","请求过于频繁，请稍后重查（HTTP 429）"),
                        401 when HasPc=>StopSign(r,"signAccess","请更新签到授权（HTTP 401）"),
                        _=>StopSign(r,"signForbidden",$"米游社拒绝了签到请求（HTTP {ex.Status}）")
                    };
                    break;
                }
                catch(CommunityAccessException)when(!daily&&HasPc)
                {
                    result=StopSign(r,"signAccess","请更新签到授权");
                    break;
                }
                catch(CommunityResponseException ex)when(!daily&&ex.Failure is CommunityFailure.Html or CommunityFailure.Redirect)
                {
                    result=StopSign(r,"signForbidden",TransportError(ex));
                    break;
                }
                catch(Exception ex)when(IsFailure(ex))
                {
                    if(daily)r.NoteIssue="连接失败，请稍后刷新";
                    else{r.Status="error";r.Issue=ex is CommunityHttpException http?$"请刷新签到状态（HTTP {http.Status}）":"尚未确认，请先刷新签到状态";}
                    if(++failures>=2){result="network";break;}
                }
            }
            if(daily)
                foreach(var game in targets.Select(r=>r.Game).Distinct())
                    if(roles.Where(r=>r.Selected&&r.Game==game).All(FreshRoleNote))
                        widgets.Remove(game);
            if(daily&&!expired&&noteAccount!=null&&targets.Any(r=>r.NoteTime>0&&!r.FromCache&&r.NoteIssue==""))
                cache?.Save(noteAccount,roles,Day);
            if(connecting&&result=="dailyConnected")
            {
                // An anonymous widget is useful account data, but cannot confirm
                // a read for any selected role, even the only one in its game.
                if(DailyAuth=="expired")result="dailySessionExpired";
                else if(!targets.All(FreshRoleNote))
                    result=targets.Any(FreshRoleNote)||widgets.Values.Any(w=>!w.fromCache&&(scope==null||scope==w.game))
                        ?"dailySomeData":"dailyNoData";
            }
            if(daily&&result=="updated"&&targets.Any(r=>r.NoteIssue.Length>0||
                r.Note is {current:null} or {max:null}||r.Note==null&&r.Basics==null))result="dailyPartial";
        }
        catch(Exception ex)when(IsFailure(ex)){result="network";}
        finally
        {
            busy=false;
            if(expired&&!wasExpired)ClearExpired();
            restoringRoles?.TrySetResult();
            restoringRoles=null;
            if(!ct.IsCancellationRequested)Send(result);
        }
    }
}
