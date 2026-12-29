using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lacr;

internal sealed partial class DailyConnection
{
    private readonly IAccountVault? vault;
    private readonly Func<bool>? remember;
    internal bool RememberFailed {get;private set;}
    internal bool HasWebGrant=>grant?.Community!=null||grant?.Web!=null;
    private const string RolesUri="https://api-takumi.miyoushe.com/binding/api/getUserGameRolesByStoken";
    private const string ExchangeUri="https://passport-api.mihoyo.com/account/ma-cn-session/app/exchange";

    // A class rather than a record: neither debugger output nor an exception
    // should serialize a session by accident. It never goes through the UI bridge.
    private sealed class Grant
    {
        public string Id {get;init;}="";
        public string Mid {get;init;}="";
        public string Session {get;init;}="";
        public string? Community {get;set;}
        public string? Web {get;set;}
        internal bool Valid()=>MysProfile.IsAccountId(Id)&&Mid!=null&&Session!=null&&SafeValue(Mid)&&
            SafeValue(Session)&&(Community==null||SafeValue(Community))&&(Web==null||SafeValue(Web));
        // The PC role service has no use for website or community grants.
        internal string RoleCookies()=>$"mid={Mid}; stoken={Session}; stuid={Id}";
        internal string Cookies(bool includePc)
        {
            var parts=new List<string>();
            if(includePc)parts.Add(RoleCookies());
            if(Community!=null)parts.AddRange(["ltmid_v2="+Mid,"ltuid_v2="+Id,"ltoken_v2="+Community]);
            if(Web!=null)parts.AddRange(["account_mid_v2="+Mid,"account_id_v2="+Id,"cookie_token_v2="+Web]);
            return string.Join("; ",parts);
        }
    }

    private void Restore()
    {
        if(vault?.Read() is not { } bytes)return;
        try
        {
            if(bytes.Length is >0 and <=65536&&JsonSerializer.Deserialize<Grant>(bytes) is { } saved&&saved.Valid())
            {grant=saved;state="connected";return;}
        }
        catch(JsonException){}
        finally{CryptographicOperations.ZeroMemory(bytes);}
        vault.Clear();
    }

    private void Persist()
    {
        RememberFailed=false;
        if(vault==null)return;
        if(remember?.Invoke()!=true||grant==null){vault.Clear();return;}
        var bytes=JsonSerializer.SerializeToUtf8Bytes(grant);
        try{RememberFailed=!vault.Save(bytes);}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }

    internal void Forget()
    {
        Reset();
        vault?.Clear();
    }

    // Request app-owned credentials for the same consent only. Never take a
    // browser cookie, import a session, or retry a refusal with another identity.
    private async Task<string?> ServiceGrant(Grant current,int type,string id,CancellationToken ct)
    {
        using var message=new HttpRequestMessage(HttpMethod.Post,ExchangeUri);
        message.Headers.Add("x-rpc-app_id",PcChannel);
        message.Headers.Add("x-rpc-client_type","3");
        message.Headers.Add("x-rpc-device_id",id);
        message.Content=JsonContent.Create(new {dst_token_type=type,src_token=new {token=current.Session,token_type=1},mid=current.Mid});
        await message.Content.LoadIntoBufferAsync(ct).ConfigureAwait(false);
        var result=await Send(message,ct).ConfigureAwait(false);
        if(Community.Limited(result))throw new CommunityHttpException(429);
        if(Community.Verify(result)||result.Num("retcode") is 10034 or 10035)
            throw new CommunityHttpException(403);
        if(result.Num("retcode")!=0)return null;
        var data=result.At("data");
        var identity=data.At("user_info");
        var issued=data.At("token");
        if(new[]{"aid","uid","account_id"}.Any(key=>identity.Str(key) is {Length:>0} aid&&aid!=current.Id)
            ||identity.Str("mid") is {Length:>0} mid&&mid!=current.Mid
            ||issued.Num("token_type") is int kind&&kind!=type)
            throw new InvalidDataException();
        string value=issued.Str("token");
        return SafeValue(value)?value:null;
    }

    internal async Task<JsonElement> Roles(CancellationToken ct)
    {
        var current=grant??throw new InvalidOperationException();
        int serial=generation;
        string id=clientId();
        if(!Guid.TryParseExact(id,"D",out _))throw new InvalidDataException();
        using var call=new HttpRequestMessage(HttpMethod.Get,RolesUri);
        call.Headers.Add("Accept","application/json");
        call.Headers.Add("x-rpc-client_type","3");
        call.Headers.Add("x-rpc-device_id",id);
        call.Headers.Add("Cookie",current.RoleCookies());
        var result=await Send(call,ct);
        ct.ThrowIfCancellationRequested();
        if(serial!=generation||current!=grant)throw new OperationCanceledException();
        return result;
    }

    internal async Task<JsonElement> Request(CommunityRequest request,CancellationToken ct)
    {
        if(AccountId==null||grant==null||!request.Allowed()||
            !Uri.TryCreate(request.Uri,UriKind.Absolute,out var uri)||request.Uri!=uri.AbsoluteUri||
            uri.Host is not ("api-takumi-record.mihoyo.com" or "bbs-api.mihoyo.com" or "api-takumi.mihoyo.com"
              or "passport-api.mihoyo.com" or "act-nap-api.mihoyo.com" or "act-api-takumi.mihoyo.com"))
            throw new InvalidDataException();
        using var call=new HttpRequestMessage(request.Body==null?HttpMethod.Get:HttpMethod.Post,uri);
        if(request.Body!=null)call.Content=new StringContent(request.Body,Encoding.UTF8,"application/json");
        foreach(string header in request.Headers.Split("\r\n",StringSplitOptions.RemoveEmptyEntries))
        {
            var pair=header.Split(':',2);
            if(pair.Length!=2||header.Any(char.IsControl)||pair[0] is not ("Accept" or "x-rpc-client_type"
                or "x-rpc-app_version" or "x-rpc-language" or "x-rpc-device_id" or "DS" or "Referer"
                or "Accept-Language" or "Cache-Control" or "Content-Type" or "x-rpc-signgame"))
                throw new InvalidDataException();
            if(pair[0] is not ("Cache-Control" or "Content-Type"))call.Headers.Add(pair[0],pair[1].Trim());
        }
        // Only send the service grants to ordinary web requests. Endpoints
        // consuming the PC session are limited to role discovery and widgets.
        string cookies=grant.Cookies(false);
        if(cookies.Length==0)throw new CommunityAccessException();
        call.Headers.Add("Cookie",cookies);
        int serial=generation;
        var result=await Send(call,ct);
        ct.ThrowIfCancellationRequested();
        if(serial!=generation)throw new OperationCanceledException();
        return result;
    }
}
