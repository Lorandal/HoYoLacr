using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed class GiftNetwork:IDisposable
{
    private const int Limit=2*1024*1024;
    private const string Home="https://bbs-api.miyoushe.com/apihub/api/home/new?gids=";
    private const string Posts="https://bbs-api.mihoyo.com/post/wapi/userPost?uid=";
    private const string Index="https://api-takumi.mihoyo.com/event/miyolive/index";
    private const string Refresh="https://api-takumi-static.mihoyo.com/event/miyolive/refreshCode?version=";
    private static readonly UTF8Encoding Utf8=new(false,true);
    private readonly HttpClient client;

    internal GiftNetwork(HttpMessageHandler? handler=null)
    {
        client=new HttpClient(handler??new SocketsHttpHandler{
            UseCookies=false,Credentials=null,DefaultProxyCredentials=null,PreAuthenticate=false,
            AllowAutoRedirect=false,ActivityHeadersPropagator=null,AutomaticDecompression=DecompressionMethods.All
        }){Timeout=TimeSpan.FromSeconds(6),MaxResponseContentBufferSize=Limit};
    }

    // Match the original strings before URI normalization. No caller-supplied account, offset or extra parameter.
    private static bool Allowed(string url,string? act)
    {
        if(url is not {Length:>0 and <=256})return false;
        if(act!=null)return Regex.IsMatch(act,@"\A[a-zA-Z0-9_-]{1,80}\z")&&
            (url==Index||url.StartsWith(Refresh,StringComparison.Ordinal)&&
                Regex.IsMatch(url[Refresh.Length..],@"\A[a-zA-Z0-9._-]{1,80}&time=[1-9][0-9]{9}\z"));
        if(GiftCodes.WikiUrl(url)||GiftCodes.PlanetUrl(url)||url is GiftCodes.ObservatoryUrl or GiftCodes.RailAssistantUrl)return true;
        if(url.StartsWith(Posts,StringComparison.Ordinal)&&Regex.IsMatch(url[Posts.Length..],
            @"\A(?:75276539|378227988|73565430)&size=50&offset=[1-9][0-9]{7,16}\z"))return true;
        return url is
            "https://cnb.cool/bettergi/genshin-redeem-code/-/git/raw/main/codes.json" or
            "https://raw.githubusercontent.com/babalae/genshin-redeem-code/main/codes.json" or
            "https://m7a.top/assets/config/redemption_codes.json" or
            "https://raw.githubusercontent.com/moesnow/March7thAssistant/main/assets/config/redemption_codes.json" or
            "https://gachage.win/zh/genshin/codes/" or
            "https://gachage.win/zh/hsr/codes/" or
            "https://gachage.win/zh/zzz/codes/" or
            Home+"2&parts=1%2C3%2C4" or Home+"6&parts=1%2C3%2C4" or Home+"8&parts=1%2C3%2C4" or
            Posts+"75276539&size=50&offset=0" or Posts+"288909600&size=50&offset=0" or Posts+"152039148&size=50&offset=0" or
            Posts+"73565533&size=50&offset=" or Posts+"73565430&size=50&offset=" or Posts+"378227988&size=50&offset=";
    }

    internal async Task<string> Get(string url,string? act,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!Allowed(url,act))throw new InvalidDataException("兑换码来源未通过核对。");
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        if(act!=null)
        {
            request.Headers.Add("x-rpc-act_id",act);
            request.Headers.Add("x-rpc-client_type","2");
            request.Headers.Referrer=new Uri("https://www.miyoushe.com/");
        }
        // ResponseContentRead keeps both the request timeout and the size cap active through decompression.
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseContentRead,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        response.EnsureSuccessStatusCode();
        if(response.StatusCode!=HttpStatusCode.OK||response.Content.Headers.ContentEncoding.Count!=0)
            throw new InvalidDataException("兑换码响应不完整。");
        byte[] bytes=await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if(bytes.Length is 0 or >Limit)throw new InvalidDataException("兑换码响应大小异常。");
        ct.ThrowIfCancellationRequested();
        try{return Utf8.GetString(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)?bytes.AsSpan(3):bytes);}
        catch(DecoderFallbackException ex){throw new InvalidDataException("兑换码响应编码异常。",ex);}
    }

    public void Dispose()=>client.Dispose();
}
