using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace Lacr;

// A desktop sign-in initiated by the user. The PC grant is kept in the native
// process, independent of WebView cookies. The optional vault is per Windows user.
internal sealed partial class DailyConnection : IDailyConnection,IDisposable
{
    internal delegate Task<bool> Prompt(Func<Action<string,string?>,CancellationToken,Task<bool>> generate,
        CancellationToken ct);

    private const string Passport="https://passport-api.mihoyo.com/account/ma-cn-passport/app/";
    private const string Record="https://api-takumi-record.mihoyo.com";
    private const string PcChannel="ddxf5dufpuyo";
    private readonly HttpClient http;
    private readonly Prompt prompt;
    private readonly Func<string> clientId;
    private readonly Func<CancellationToken,Task> pause;
    private Grant? grant;
    private string? account=>grant?.Id;
    internal string? AccountId=>state=="connected"&&!disposed?account:null;
    private string state="none";
    private int generation;
    private bool disposed;

    internal DailyConnection(Prompt prompt,Func<string> clientId,HttpMessageHandler? handler=null,
        Func<CancellationToken,Task>? pause=null,IAccountVault? vault=null,Func<bool>? remember=null)
    {
        this.prompt=prompt;
        this.clientId=clientId;
        this.vault=vault;
        this.remember=remember;
        this.pause=pause??(ct=>Task.Delay(2300,ct));
        http=new(handler??new HttpClientHandler {
            UseCookies=false,AllowAutoRedirect=false,UseDefaultCredentials=false,
            AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate|DecompressionMethods.Brotli
        }){Timeout=Timeout.InfiniteTimeSpan};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("HOYO-LACR-Plus/0.3 (Windows; desktop)");
        http.DefaultRequestHeaders.CacheControl=new(){NoCache=true,NoStore=true};
        Restore();
    }

    public string Status(string? expected)
    {
        if(disposed||!MysProfile.IsAccountId(expected))return "unavailable";
        return account!=null&&account!=expected?"mismatch":state;
    }
    public void Reset(){generation++;grant=null;state="none";RememberFailed=false;}
    public void Expire(){Forget();state="expired";}
    public void Dispose(){Reset();disposed=true;http.Dispose();}

    private async Task<JsonElement> Send(HttpRequestMessage request,CancellationToken ct)
    {
        using var scope=CancellationTokenSource.CreateLinkedTokenSource(ct);
        scope.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,scope.Token).ConfigureAwait(false);
            if(response.Content.Headers.ContentLength>CommunityResponse.MaxBytes)
                throw new CommunityResponseException(CommunityFailure.TooLarge);
            return await CommunityResponse.ReadWebReply((int)response.StatusCode,response.Content.Headers.ContentType?.MediaType,
                async ()=>await response.Content.ReadAsStreamAsync(scope.Token).ConfigureAwait(false),scope.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new TimeoutException();}
        catch(HttpRequestException){throw new CommunityResponseException(CommunityFailure.Navigation);}
    }

    private async Task<JsonElement> LoginMessage(string id,string? ticket,CancellationToken ct)
    {
        using var call=new HttpRequestMessage(HttpMethod.Post,Passport+(ticket==null?"createQRLogin":"queryQRLoginStatus"));
        call.Headers.Add("x-rpc-app_id",PcChannel);
        call.Headers.Add("x-rpc-client_type","3");
        call.Headers.Add("x-rpc-device_id",id);
        call.Content=ticket==null?JsonContent.Create(new{}):JsonContent.Create(new{ticket});
        await call.Content.LoadIntoBufferAsync(ct).ConfigureAwait(false);
        var result=await Send(call,ct).ConfigureAwait(false);
        if(Community.Limited(result))throw new CommunityHttpException(429);
        if(Community.Verify(result)||result.Num("retcode") is 10034 or 10035)
            throw new CommunityHttpException(403);
        if(result.Num("retcode")!=0||result.At("data").ValueKind!=JsonValueKind.Object)
            throw new InvalidDataException();
        return result.At("data");
    }

    // Never render an arbitrary URL supplied in a server message. The server's
    // ticket and the official sign-in link must describe the very same request.
    private static bool ValidLink(string text,string ticket)
    {
        if(ticket.Length is <12 or >256||!ticket.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_')||
            text.Length is <24 or >1500||text.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)||c=='\\')||
            !Uri.TryCreate(text,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.Host!="user.mihoyo.com"||
            uri.UserInfo!=""||!uri.IsDefaultPort)return false;
        var values=uri.Query.TrimStart('?').Split('&').Select(s=>s.Split('=',2))
            .Where(pair=>pair[0] is "tk" or "ticket").ToArray();
        return values.Length==1&&values[0].Length==2&&values[0][1]==ticket;
    }

    private static bool SafeValue(string text)=>text.Length is >0 and <=4096&&
        text.All(c=>c is >= '!' and <= '~' && c is not ('"' or ',' or ';' or '\\'));

    private static Grant? Session(JsonElement result,string? expected,out bool mismatch)
    {
        mismatch=false;
        var user=result.At("user_info");
        var ids=new[]{"aid","uid","account_id"}.Select(field=>user.Str(field)).Where(id=>id!="").ToArray();
        if(ids.Length==0||ids.Any(id=>!MysProfile.IsAccountId(id)))return null;
        if(ids.Any(id=>id!=(expected??ids[0]))){mismatch=true;return null;}
        var tokens=result.ArrayOf("tokens").Where(t=>t.Num("token_type")==1).Take(2).ToArray();
        if(tokens.Length!=1)return null;
        string token=tokens[0].Str("token"),mid=user.Str("mid");
        if(!SafeValue(token)||!SafeValue(mid))return null;
        string? Issued(int type)
        {
            var items=result.ArrayOf("tokens").Where(t=>t.Num("token_type")==type).Take(2).ToArray();
            return items.Length==1&&SafeValue(items[0].Str("token"))?items[0].Str("token"):null;
        }
        return new(){Id=ids[0],Mid=mid,Session=token,Community=Issued(2),Web=Issued(4)};
    }

    public Task<string> Connect(string expected,CancellationToken ct)=>
        MysProfile.IsAccountId(expected)?Authorize(expected,false,ct):Task.FromResult("dailyUnavailable");

    internal Task<string> LoginPc(string? expected,CancellationToken ct)=>Authorize(expected,true,ct);

    private async Task<string> Authorize(string? expected,bool unified,CancellationToken ct)
    {
        if(disposed||expected!=null&&!MysProfile.IsAccountId(expected))return "dailyUnavailable";
        int current=++generation;
        Grant? candidate=null;
        string outcome="dailyCancelled";
        async Task<bool> Attempt(Action<string,string?> update,CancellationToken cancelled)
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancelled,ct);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            var token=deadline.Token;
            bool Fail(string phase,string result="dailyUnavailable")
            {
                outcome=result;
                if(!cancelled.IsCancellationRequested&&!ct.IsCancellationRequested)update(phase,null);
                return false;
            }
            try
            {
                token.ThrowIfCancellationRequested();
                string id=clientId();
                if(!Guid.TryParseExact(id,"D",out _))return Fail("error");
                var start=await LoginMessage(id,null,token).ConfigureAwait(false);
                string ticket=start.Str("ticket"),url=start.Str("url");
                if(!ValidLink(url,ticket))return Fail("error");
                token.ThrowIfCancellationRequested();
                update("code",url);
                bool scanned=false;
                for(int i=0;i<52;i++)
                {
                    await pause(token).ConfigureAwait(false);
                    var data=await LoginMessage(id,ticket,token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if(data.Str("app_id") is {Length:>0} app&&app!=PcChannel||
                        data.Str("ticket") is {Length:>0} echoed&&echoed!=ticket)return Fail("error");
                    switch(data.Str("status"))
                    {
                        case "Created" or "Init" or "Unscanned":break;
                        case "Scanned":
                            if(!scanned){update("scanned",null);scanned=true;}
                            break;
                        case "Confirmed":
                            update("checking",null);
                            var session=Session(data,expected,out bool mismatch);
                            if(mismatch)return Fail("mismatch","dailyMismatch");
                            if(session==null)return Fail("error");
                            if(unified)
                            {
                                // One explicit PC authorization for all supported account
                                // features. Missing optional grants never trigger another QR.
                                session.Web??=await ServiceGrant(session,4,id,token).ConfigureAwait(false);
                                session.Community??=await ServiceGrant(session,2,id,token).ConfigureAwait(false);
                            }
                            token.ThrowIfCancellationRequested();
                            candidate=session;
                            return true;
                        case "Expired":return Fail("expired");
                        case "Cancelled" or "Canceled":return Fail("error","dailyCancelled");
                        default:return Fail("error");
                    }
                }
                return Fail("expired");
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested||cancelled.IsCancellationRequested)
            {outcome="dailyCancelled";return false;}
            catch(OperationCanceledException){return Fail("expired");}
            catch(CommunityHttpException ex)when(ex.Status==429){return Fail("limited","dailyLimited");}
            catch(CommunityHttpException ex)when(ex.Status is 401 or 403)
            {return Fail("challenge","dailyChallenge");}
            catch(Exception ex)when(Community.IsFailure(ex)||ex is InvalidDataException or FormatException or JsonException)
            {return Fail("error");}
        }
        bool accepted=await prompt(Attempt,ct);
        ct.ThrowIfCancellationRequested();
        if(disposed||current!=generation)return "dailyCancelled";
        if(!accepted||candidate==null)
        {
            if(outcome=="dailyMismatch"&&grant==null)state="mismatch";
            return outcome;
        }
        grant=candidate;
        // A request may have started on the previous grant while the prompt
        // was open. Invalidate those readers too, even on same-account renewal.
        generation++;
        state="connected";
        if(unified)Persist();
        return "dailyConnected";
    }

    public async Task<JsonElement> Widget(string expected,CommunityRequest request,CancellationToken ct)
    {
        int current=generation;
        var source=grant;
        if(Status(expected)!="connected"||source==null||source.Id!=expected)throw new InvalidOperationException();
        if(request.Body!=null||request.Uri is not (
            Record+"/game_record/app/genshin/aapi/widget/v2" or Record+"/game_record/app/hkrpg/aapi/widget" or
            Record+"/event/game_record_zzz/api/zzz/widget"))throw new InvalidDataException();
        using var call=new HttpRequestMessage(HttpMethod.Get,request.Uri);
        foreach(var entry in request.Headers.Split("\r\n",StringSplitOptions.RemoveEmptyEntries))
        {
            var pair=entry.Split(':',2);
            if(pair.Length!=2||pair[0] is not ("Accept" or "x-rpc-client_type" or "x-rpc-app_version" or
                "x-rpc-language" or "x-rpc-device_id" or "DS" or "Referer" or "Accept-Language" or "Cache-Control")||
                entry.Any(char.IsControl))throw new InvalidDataException();
            if(pair[0]!="Cache-Control")call.Headers.Add(pair[0],pair[1].Trim());
        }
        call.Headers.Add("Cookie",source.Cookies(true));
        var result=await Send(call,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if(current!=generation||source!=grant)throw new OperationCanceledException();
        return result;
    }
}
