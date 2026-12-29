using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed record MysProfile(string name,string? photo)
{
    internal const string Endpoint="https://bbs-api.mihoyo.com/user/api/getUserFullInfo";
    internal const int MaxImage=2097152;
    private static readonly HttpClient Http=new(new HttpClientHandler{
        UseCookies=false,UseDefaultCredentials=false,AllowAutoRedirect=false
    }){Timeout=TimeSpan.FromSeconds(4),MaxResponseContentBufferSize=MaxImage};
    internal static bool IsAccountId(string? id)=>id is {Length:>0 and <=12}&&id[0]!='0'&&id.All(char.IsAsciiDigit);
    internal static JsonElement OwnUser(JsonElement result,string id)
    {
        if(!IsAccountId(id)||result.Num("retcode")!=0)return default;
        var user=result.At("data").At("user_info");
        return user.Str("uid")==id?user:default;
    }
    internal static async Task<JsonElement> Lookup(string id,CancellationToken ct)
    {
        if(!IsAccountId(id))return default;
        using var response=await Http.GetAsync(Endpoint+"?uid="+id,ct).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode||response.Content.Headers.ContentType?.MediaType!="application/json")return default;
        return OwnUser(Fields.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)),id);
    }
    internal static string? ImageUrl(string value)
    {
        if(value.StartsWith("//",StringComparison.Ordinal))value="https:"+value;
        if(value.Length>600||!Uri.TryCreate(value,UriKind.Absolute,out var u)||u.Scheme!="https"
            ||u.UserInfo.Length!=0||!u.IsDefaultPort||u.Fragment.Length>0)return null;
        if(u.Host is not ("img-static.mihoyo.com" or "img-static.miyoushe.com" or "upload-bbs.mihoyo.com"
            or "upload-bbs.miyoushe.com" or "bbs-static.mihoyo.com" or "bbs-static.miyoushe.com"
            or "act-webstatic.mihoyo.com" or "act-webstatic.miyoushe.com" or "webstatic.mihoyo.com"
            or "webstatic.miyoushe.com" or "act-upload.mihoyo.com" or "uploadstatic.mihoyo.com"))return null;
        if(!Regex.IsMatch(u.AbsolutePath,@"\A/[a-z0-9_/-][a-z0-9_.-]*(?:/[a-z0-9_.-]+)*\.(?:webp|png|jpe?g|gif)\z",
            RegexOptions.IgnoreCase|RegexOptions.NonBacktracking))return null;
        return u.GetLeftPart(UriPartial.Path);
    }
    internal static string? Location(JsonElement source)
    {
        var url=ImageUrl(source.Str("avatar_url"))??ImageUrl(source.Str("cur_head_icon_url"))??
            ImageUrl(source.Str("avatarUrl"))??ImageUrl(source.Str("avatar"))??ImageUrl(source.At("avatar").Str("url"));
        if(url!=null)return url;
        var id=source.Str("avatar");
        return id.Length is >0 and <=10&&id[0]!='0'&&id.All(char.IsAsciiDigit)?
            "https://img-static.mihoyo.com/avatar/avatar"+id+".png":null;
    }
    internal static string? Data(byte[] b)
    {
        if(b.Length is <24 or >MaxImage)return null;
        ReadOnlySpan<byte> data=b;
        string? type=data.StartsWith((ReadOnlySpan<byte>)[137,80,78,71,13,10,26,10])?"png":
            data.StartsWith((ReadOnlySpan<byte>)[255,216,255])?"jpeg":
            data.StartsWith("RIFF"u8)&&data[8..].StartsWith("WEBP"u8)?"webp":
            data.StartsWith("GIF89a"u8)||data.StartsWith("GIF87a"u8)?"gif":null;
        return type==null?null:"data:image/"+type+";base64,"+Convert.ToBase64String(b);
    }
    internal static async Task<byte[]?> Download(string url,CancellationToken ct)
    {
        if(ImageUrl(url)!=url)return null;
        using var response=await Http.GetAsync(url,ct).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode||response.Content.Headers.ContentType?.MediaType is not
            ("image/png" or "image/jpeg" or "image/gif" or "image/webp" or "application/octet-stream"))return null;
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }
    internal static string Nickname(JsonElement user)
    {
        string value=user.Str("nickname").Trim();
        return value.Length is >0 and <=48&&!value.Any(char.IsControl)?value:"";
    }
}
