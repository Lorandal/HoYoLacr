using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace Lacr;

internal sealed partial class Community
{
    // This owner stays in the native process. Entries in the local draw library
    // may belong to a completely different account and are not proof of identity.
    internal WishIdentity? WishOwner(string key)
    {
        if(!WishRecovery.Supports(key))return null;
        string product=key=="beyond"?"hk4e":key;
        string region=product=="nap"?"prod_gf_cn":"cn_gf01";
        var pc=connection as DailyConnection;
        var primary=Unified?.AccountId;
        if(login!=null||logged&&noteAccount==null||
            primary!=null&&noteAccount!=null&&primary!=noteAccount)return null;
        var account=primary??noteAccount;
        var bound=roles.Where(r=>r.Game==product&&r.Region==region&&r.Selected)
            .Select(r=>r.Uid).Distinct().Take(2).ToArray();
        if(bound.Length>1)return null;
        return new WishIdentity(account,accountRevision,pc?.SessionRevision??0,
            logged&&!expired&&account!=null&&pc?.AccountId==account,bound.SingleOrDefault());
    }
}

internal sealed partial class DailyConnection
{
    internal int SessionRevision=>generation;

    // A QR sign-in for this one operation has a different in-memory session.
    // No vault, optional web permissions, account settings or sign-in side effects.
    internal async Task<PullExchange.PullBatch> ReadWishes(WishIdentity expected,bool reuse,
        OfficialHistory history,Action check,CancellationToken ct)
    {
        void Current()
        {
            ct.ThrowIfCancellationRequested();
            check();
        }

        Current();
        if(!WishRecovery.Supports(history.RecordKey)||Product.Find(history.ProductKey) is not {} game)
            throw new HistoryIssue("wishUnavailable");
        var region=game.Key=="nap"?"prod_gf_cn":"cn_gf01";
        if(reuse)
        {
            if(!expected.Reuse||expected.Account==null||expected.Session!=generation||AccountId!=expected.Account)
                throw new HistoryIssue("wishDifferentRole");
        }
        else
        {
            if(grant!=null||vault!=null||disposed)throw new HistoryIssue("wishUnavailable");
            string result=await Authorize(expected.Account,false,ct);
            Current();
            // The native dialog shows the reason and handles refresh in place.
            // Closing it must not immediately reopen a second error dialog.
            if(result!="dailyConnected")throw new HistoryIssue(result=="dailyCancelled"?"cancelled":"wishPromptClosed");
        }
        var session=grant;
        if(session==null||AccountId!=session.Id||expected.Account!=null&&expected.Account!=session.Id)
            throw new HistoryIssue("wishDifferentRole");
        int serial=generation;
        void CheckOwner()
        {
            Current();
            if(serial!=generation||grant!=session||AccountId!=session.Id)throw new HistoryIssue("wishDifferentRole");
        }
        // Fetch runs off the UI thread. Read the launcher's mutable role list
        // on its owning dispatcher before each page, including HTTP retries.
        var ui=SynchronizationContext.Current==null?null:TaskScheduler.FromCurrentSynchronizationContext();
        Task BeforePage()
        {
            if(ui!=null)return Task.Factory.StartNew(CheckOwner,ct,TaskCreationOptions.DenyChildAttach,ui);
            CheckOwner();
            return Task.CompletedTask;
        }

        var expired=reuse?"wishSessionExpired":"wishUnavailable";
        void CheckIdentity(JsonElement data)
        {
            foreach(string key in new[]{"aid","account_id"})
                if(data.At(key).ValueKind!=JsonValueKind.Undefined&&data.Str(key)!=session.Id)
                    throw new HistoryIssue("wishDifferentRole");
        }
        JsonElement Data(JsonElement reply)
        {
            CheckOwner();
            if(Community.Limited(reply))throw new HistoryIssue("historyLimit");
            if(Community.Verify(reply))throw new HistoryIssue("wishVerify");
            int? code=reply.Num("retcode");
            if(Community.Expired(code))throw new HistoryIssue(expired);
            if(code==1016)throw new HistoryIssue("wishDifferentRole");
            if(code!=0||reply.At("data").ValueKind!=JsonValueKind.Object)throw new HistoryIssue("wishUnavailable");
            var data=reply.At("data");
            CheckIdentity(reply);
            CheckIdentity(data);
            return data;
        }

        try
        {
            var roles=Data(await Roles(ct));
            if(roles.At("list").ValueKind!=JsonValueKind.Array)throw new HistoryIssue("wishUnavailable");
            var eligible=new HashSet<string>(StringComparer.Ordinal);
            foreach(var item in roles.ArrayOf("list"))
            {
                if(Role.Decode(game,item) is not {} r||!PullCatalog.Official(history.RecordKey,r.Uid))continue;
                CheckIdentity(item);
                eligible.Add(r.Uid);
            }
            if(eligible.Count==0)throw new HistoryIssue("wishNoRole");
            string? role=expected.Role??(eligible.Count==1?eligible.Single():null);
            if(role==null||!eligible.Contains(role))throw new HistoryIssue("wishDifferentRole");
            string device=clientId();
            if(!Guid.TryParseExact(device,"D",out _))throw new HistoryIssue("wishUnavailable");
            CheckOwner();
            var binding=game.Key=="nap"?"https://api-takumi.mihoyo.com/binding/api/genAuthKey":
                "https://api-takumi.miyoushe.com/binding/api/genAuthKey";
            using var request=new HttpRequestMessage(HttpMethod.Post,binding);
            request.Headers.Add("Accept","application/json");
            request.Headers.Add("x-rpc-client_type","5");
            request.Headers.Add("x-rpc-app_version",Community.CommunityWebVersion);
            request.Headers.Add("x-rpc-language","zh-cn");
            request.Headers.Add("x-rpc-device_id",device);
            request.Headers.Add("DS",Community.RequestSignature(null));
            request.Headers.Add("Cookie",session.RoleCookies());
            request.Content=JsonContent.Create(new {
                game_biz=game.Biz,game_uid=long.Parse(role,CultureInfo.InvariantCulture),
                region,auth_appid="webview_gacha"
            });
            await request.Content.LoadIntoBufferAsync(ct);
            CheckOwner();
            var data=Data(await Send(request,ct));
            if(data.Num("sign_type")!=2||data.Num("authkey_ver")!=1||
                data.At("authkey").ValueKind!=JsonValueKind.String)throw new HistoryIssue("wishUnavailable");
            foreach(var (key,value) in new[]{("game_uid",role),("region",region),("game_biz",game.Biz),("auth_appid","webview_gacha")})
                if(data.TryGetProperty(key,out _)&&data.Str(key)!=value)throw new HistoryIssue("wishDifferentRole");
            var batch=await history.FromWishAccount(role,data.Str("authkey"),ct,BeforePage);
            CheckOwner();
            return batch;
        }
        catch(HistoryIssue ex)when(ex.Reason is "oldPage" or "pageAuth")
        {throw new HistoryIssue("wishUnavailable");}
        catch(CommunityHttpException e)
        {
            throw new HistoryIssue(e.Status switch {
                401=>expired,403=>"historyDenied",429=>"historyLimit",>=500=>"historyUnavailable",_=>"wishUnavailable"});
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new HistoryIssue("wishDifferentRole");}
        catch(TimeoutException){throw new HistoryIssue("historyTimeout");}
        catch(CommunityResponseException e)when(e.Failure==CommunityFailure.Navigation){throw new HistoryIssue("historyNetwork");}
        catch(Exception e)when(Community.IsFailure(e)||e is InvalidOperationException or JsonException or InvalidDataException)
        {throw new HistoryIssue("wishUnavailable");}
    }
}
