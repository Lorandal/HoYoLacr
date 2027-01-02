using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lacr;

internal sealed record FontBackup(ReleaseFile Package,long Vf,long L3);
internal sealed record ReleaseIndex(string Version,string Notes,ReleaseFile Setup,ReleaseFile Resources,string Source,
    FontBackup? Backup=null);
internal sealed record ReleaseFile(string Name,long Size,string Sha256);

internal sealed class ReleaseFeed(HttpMessageHandler? handler=null):IDisposable
{
    private const string Project="Lorandal/HoYoLacr",Encoded="Lorandal%2FHoYoLacr";
    private const int IndexLimit=96*1024,SetupLimit=256*1024*1024,ResourceLimit=3*1024*1024;
    private static readonly JsonDocumentOptions JsonOptions=new(){MaxDepth=6,AllowDuplicateProperties=false};
    private static readonly UTF8Encoding Utf8=new(false,true);
    // Keep the signed identity out of the serialized record. A record cloned with
    // "with", reconstructed from web content, or signed by a different key is not a download ticket.
    private sealed record Verified(string Version,string Key,byte[] Proof);
    private static readonly ConditionalWeakTable<ReleaseFile,Verified> Issued=new();
    private readonly string key=ReleaseIdentity.PublicKey;
    private readonly HttpClient http=new(handler??new SocketsHttpHandler{
        AllowAutoRedirect=false,UseCookies=false,UseProxy=false,Credentials=null,PreAuthenticate=false,
        DefaultProxyCredentials=null,ActivityHeadersPropagator=null,AutomaticDecompression=DecompressionMethods.None,
        ConnectTimeout=TimeSpan.FromSeconds(8),MaxResponseHeadersLength=48
    }){Timeout=TimeSpan.FromSeconds(15)};

    // An isolated test transport can exercise the entire protocol with an ephemeral key pair.
    internal ReleaseFeed(HttpMessageHandler fixture,string publicKey):this(fixture??throw new ArgumentNullException(nameof(fixture)))
        =>key=publicKey;

    internal async Task<ReleaseIndex> Check(string preferred,CancellationToken ct,Version? known=null)
    {
        var first=await Index(null,preferred,ct).ConfigureAwait(false);
        // The two Beta branches and their caches may advance at different times.
        // If the preferred mirror offered nothing new, consult the other once.
        // A failure fallback has already visited both. Never race pinned tags.
        var version=new Version(first.Version);
        if(known==null||version>known||first.Source!=preferred)return first;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var other=await FetchIndex(null,preferred=="gitlab"?"github":"gitlab",budget.Token).ConfigureAwait(false);
            if(new Version(other.Version)>version)return other;
        }
        catch(Exception e) when(!ct.IsCancellationRequested&&e is HttpRequestException or
            InvalidDataException or OperationCanceledException){}
        ct.ThrowIfCancellationRequested();
        return first;
    }

    internal Task<ReleaseIndex> Read(string version,string preferred,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ValidateVersion(version);
        return Index(version,preferred,ct);
    }

    private Task<ReleaseIndex> Index(string? pinned,string preferred,CancellationToken ct)=>
        Mirrors(preferred,(source,token)=>FetchIndex(pinned,source,token),ct);

    private async Task<ReleaseIndex> FetchIndex(string? pinned,string source,CancellationToken token)
    {
        try
        {
            string reference=pinned==null?"Beta":"Beta."+pinned;
            var url=source=="gitlab"?
                $"https://gitlab.com/api/v4/projects/{Encoded}/repository/files/release.json/raw?ref={reference}":
                $"https://raw.githubusercontent.com/{Project}/refs/{(pinned==null?"heads":"tags")}/{reference}/release.json";
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var response=await Open(url,source,null,null,timeout.Token).ConfigureAwait(false);
            using var buffer=new MemoryStream();
            await Copy(response,buffer,null,null,timeout.Token).ConfigureAwait(false);
            var result=Verify(buffer.ToArray(),source,pinned);
            timeout.Token.ThrowIfCancellationRequested();
            return result;
        }
        // An interrupted response here is a network failure. Never apply this
        // conversion to a disk error while writing an actual package.
        catch(IOException error){throw new HttpRequestException(null,error);}
    }

    internal Task<string> Download(ReleaseFile file,string preferred,string directory,IProgress<long>? progress,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(file==null||!Issued.TryGetValue(file,out var verified)||verified.Key!=key)throw Invalid();
        string tag="Beta."+verified.Version;
        return Mirrors(preferred,async (source,token)=>{
            string url;
            if(file.Name.EndsWith("-resources.json",StringComparison.Ordinal))
                url=source=="gitlab"?
                    $"https://gitlab.com/api/v4/projects/{Encoded}/repository/files/{file.Name}/raw?ref={tag}":
                    $"https://raw.githubusercontent.com/{Project}/refs/tags/{tag}/{file.Name}";
            else url=source=="gitlab"?$"https://gitlab.com/{Project}/-/releases/{tag}/downloads/{file.Name}":
                $"https://github.com/{Project}/releases/download/{tag}/{file.Name}";
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            progress?.Report(0);
            using var response=await Open(url,source,verified.Version,file,timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            string folder=NewFolder(directory);
            string target=Path.Combine(folder,file.Name),partial=target+".partial";
            bool written=false,committed=false;
            try
            {
                await using(var stream=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,
                    65536,FileOptions.Asynchronous|FileOptions.SequentialScan))
                {
                    written=true;
                    await Copy(response,stream,file,progress,timeout.Token).ConfigureAwait(false);
                    await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
                }
                timeout.Token.ThrowIfCancellationRequested();
                File.Move(partial,target,overwrite:false);
                committed=true;
                return target;
            }
            finally
            {
                // Never recursively clean a caller-owned path or remove an existing destination.
                if(!committed)
                {
                    if(written)File.Delete(partial);
                    Directory.Delete(folder,recursive:false);
                }
            }
        },ct);
    }

    private static string NewFolder(string directory)
    {
        if(!Path.IsPathFullyQualified(directory))throw new IOException("下载目录不可用。");
        var root=new DirectoryInfo(Path.GetFullPath(directory));
        if(OperatingSystem.IsWindows()&&root.Root.FullName.Length!=3)throw new IOException("请选择本地下载目录。");
        var ancestors=new Stack<DirectoryInfo>();
        for(var item=root;item!=null;item=item.Parent)ancestors.Push(item);
        foreach(var item in ancestors)
        {
            if(!item.Exists)item.Create();
            if((item.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("下载目录不能使用重定向。");
        }
        var folder=new DirectoryInfo(Path.Combine(root.FullName,Guid.NewGuid().ToString("N")));
        if(folder.Exists)throw new IOException("无法新建下载目录。");
        folder.Create();
        if((folder.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("下载目录不可用。");
        return folder.FullName;
    }

    private static async Task<T> Mirrors<T>(string preferred,Func<string,CancellationToken,Task<T>> attempt,CancellationToken ct)
    {
        bool invalid=false;
        string first=preferred=="github"?"github":"gitlab";
        foreach(string source in new[]{first,first=="gitlab"?"github":"gitlab"})
        {
            ct.ThrowIfCancellationRequested();
            try{return await attempt(source,ct).ConfigureAwait(false);}
            catch(InvalidDataException){invalid=true;}
            catch(HttpRequestException){}
            catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
        }
        ct.ThrowIfCancellationRequested();
        if(invalid)throw Invalid();
        throw new HttpRequestException("暂时无法连接更新源，请检查网络后重试。");
    }

    private async Task<HttpResponseMessage> Open(string url,string source,string? version,ReleaseFile? file,CancellationToken ct)
    {
        // The initial URL is built from constants and signed metadata. Each allowed
        // redirect starts a new anonymous request, without forwarding headers or cookies.
        for(int hop=0;;hop++)
        {
            ct.ThrowIfCancellationRequested();
            using var request=new HttpRequestMessage(HttpMethod.Get,url);
            if(file==null)request.Headers.CacheControl=new(){NoCache=true};
            var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                if(response.StatusCode==HttpStatusCode.OK)
                {
                    var headers=response.Content.Headers;
                    if(headers.ContentEncoding.Count!=0||headers.ContentRange!=null||
                        headers.ContentLength is long size&&(file==null?size is <=0 or >IndexLimit:size!=file.Size))throw Invalid();
                    return response;
                }
                if(response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
                    HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                {
                    if(response.IsSuccessStatusCode)throw Invalid();
                    throw new HttpRequestException();
                }
                if(file==null||file.Name.EndsWith(".json",StringComparison.Ordinal)||hop>=2||!response.Headers.NonValidated.TryGetValues("Location",out var locations)||
                    locations.Count!=1)throw Invalid();
                url=Redirect(locations.First(),source,hop,version!,file.Name);
            }
            catch{response.Dispose();throw;}
            response.Dispose();
        }
    }

    private static string Redirect(string location,string source,int hop,string version,string name)
    {
        if(location.Length is 0 or >8192||location.Any(c=>c is <'!' or >'~' or '#' or '\\'))throw Invalid();
        if(location.StartsWith('/')&&!location.StartsWith("//",StringComparison.Ordinal)&&source=="gitlab"&&hop==0)
            location="https://gitlab.com"+location;
        if(!Uri.TryCreate(location,UriKind.Absolute,out var uri)||uri.Scheme!="https"||!uri.IsDefaultPort||
            uri.UserInfo!=""||uri.Fragment!="")throw Invalid();
        var path=location.Split('?',2)[0];
        if(source=="github")
        {
            if(hop==0&&Regex.IsMatch(path,@"\Ahttps://(?:release-assets|objects)\.githubusercontent\.com/github-production-release-asset/[1-9][0-9]{0,19}/[a-zA-Z0-9_-]{1,160}\z"))
                return location;
        }
        else if(hop==0)
        {
            const string prefix="https://gitlab.com/api/v4/projects/";
            var suffix=$"/packages/generic/hoyolacr/{version}/{name}";
            if(location.StartsWith(prefix,StringComparison.Ordinal)&&location.EndsWith(suffix,StringComparison.Ordinal)&&
                location.Length>prefix.Length+suffix.Length)
            {
                var id=location[prefix.Length..^suffix.Length];
                if(id=="90856189"||id.Equals(Encoded,StringComparison.OrdinalIgnoreCase))return location;
            }
        }
        else if(hop==1&&Regex.IsMatch(path,@"\Ahttps://(?:storage\.googleapis\.com/gitlab-gprd-package-repo|gitlab-gprd-package-repo\.storage\.googleapis\.com)/[a-zA-Z0-9/_.-]+\z")&&
            !path.Contains("/../",StringComparison.Ordinal)&&!path.Contains("/./",StringComparison.Ordinal)&&
            path.EndsWith("/"+name,StringComparison.Ordinal))return location;
        throw Invalid();
    }

    private static async Task Copy(HttpResponseMessage response,Stream output,ReleaseFile? file,IProgress<long>? progress,CancellationToken ct)
    {
        long total=0,limit=file?.Size??IndexLimit,nextReport=0;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var hash=file==null?null:IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[65536];
        await using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        for(;;)
        {
            int count;
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try{count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(limit-total+1,buffer.Length)),timeout.Token).ConfigureAwait(false);}
            catch(IOException){throw new HttpRequestException();}
            ct.ThrowIfCancellationRequested();
            if(count==0)break;
            total+=count;
            if(total>limit)throw Invalid();
            hash?.AppendData(buffer,0,count);
            await output.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);
            if(progress!=null&&total<limit&&Environment.TickCount64>=nextReport)
            {
                progress.Report(total);
                nextReport=Environment.TickCount64+100;
            }
        }
        if(total==0||response.Content.Headers.ContentLength is long length&&total!=length)throw Invalid();
        if(file!=null&&(total!=file.Size||!CryptographicOperations.FixedTimeEquals(
            hash!.GetHashAndReset(),Convert.FromHexString(file.Sha256))))throw Invalid();
        progress?.Report(total);
        ct.ThrowIfCancellationRequested();
    }

    internal byte[] Proof(ReleaseFile file) =>
        Issued.TryGetValue(file,out var proof)&&proof.Key==key ? (byte[])proof.Proof.Clone() : throw Invalid();

    internal ReleaseIndex VerifyCached(byte[] proof,string version)=>Verify(proof,"local",version);

    private ReleaseIndex Verify(byte[] envelope,string source,string? pinned)
    {
        try
        {
            using var outer=Parse(envelope,2);
            var message=outer.RootElement;
            var payload=Base64(message.GetProperty("payload").GetString(),65536);
            var signature=Base64(message.GetProperty("signature").GetString(),1024);
            using var rsa=RSA.Create();
            var spki=Base64(key,2048);
            rsa.ImportSubjectPublicKeyInfo(spki,out int consumed);
            if(consumed!=spki.Length||rsa.KeySize<2048||!rsa.VerifyData(payload,signature,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                throw Invalid();
            using var inner=Parse(payload,4,true);
            var data=inner.RootElement;
            var version=data.GetProperty("version").GetString()??throw Invalid();
            ValidateVersion(version);
            if(pinned!=null&&pinned!=version)throw Invalid();
            var notes=data.GetProperty("notes").GetString();
            if(notes==null||notes.Length>16384||notes.Any(c=>char.IsControl(c)&&c is not ('\t' or '\n' or '\r')))throw Invalid();
            var setup=Metadata(data.GetProperty("setup"),$"HoYoLacr-{version}-x64-Setup.exe",SetupLimit);
            var resources=Metadata(data.GetProperty("resources"),$"HoYoLacr-{version}-resources.json",ResourceLimit);
            var proof=new Verified(version,key,envelope);
            FontBackup? backup=null;
            if(data.GetPropertyCount()==5)
            {
                var full=data.GetProperty("withFonts");
                if(full.GetPropertyCount()!=3)throw Invalid();
                var package=Metadata(full.GetProperty("package"),$"HoYoLacr-{version}-x64-Fonts-Setup.exe",SetupLimit);
                long vf=full.GetProperty("vf").GetInt64(),l3=full.GetProperty("l3").GetInt64();
                if(vf<1024||l3<1024||vf>=package.Size||l3>=package.Size||vf==l3)throw Invalid();
                backup=new(package,vf,l3);
                Issued.Add(package,proof);
            }
            Issued.Add(setup,proof);Issued.Add(resources,proof);
            return new(version,notes,setup,resources,source,backup);
        }
        catch(Exception e) when(e is JsonException or InvalidOperationException or KeyNotFoundException or
            ArgumentException or FormatException or CryptographicException){throw Invalid();}
    }

    private static JsonDocument Parse(byte[] raw,int fields,bool optionalBackup=false)
    {
        var json=Utf8.GetString(raw.AsSpan().StartsWith(Encoding.UTF8.Preamble)?raw.AsSpan(3):raw);
        var doc=JsonDocument.Parse(json,JsonOptions);
        if(doc.RootElement.ValueKind==JsonValueKind.Object&&(doc.RootElement.GetPropertyCount()==fields||
           optionalBackup&&doc.RootElement.GetPropertyCount()==fields+1))return doc;
        doc.Dispose();
        throw Invalid();
    }

    private static byte[] Base64(string? text,int max)
    {
        if(string.IsNullOrEmpty(text)||text.Length>((max+2)/3)*4)throw Invalid();
        var bytes=Convert.FromBase64String(text);
        if(bytes.Length is 0||bytes.Length>max||Convert.ToBase64String(bytes)!=text)throw Invalid();
        return bytes;
    }

    private static ReleaseFile Metadata(JsonElement file,string expected,int limit)
    {
        if(file.GetPropertyCount()!=3||file.GetProperty("name").GetString()!=expected||
            !file.GetProperty("size").TryGetInt64(out long size)||size<=0||size>limit||
            file.GetProperty("sha256").GetString() is not {Length:64} hash||!hash.All(Uri.IsHexDigit))throw Invalid();
        return new(expected,size,hash.ToUpperInvariant());
    }

    private static void ValidateVersion(string version)
    {
        if(version is not {Length:>=7 and <=23}||!Version.TryParse(version,out var value)||value.Revision is <50 or >99||
            value.ToString(4)!=version||value<new Version(0,5,0,50)||
            Math.Max(Math.Max(value.Major,value.Minor),Math.Max(value.Build,value.Revision))>65534)throw Invalid();
    }
    private static InvalidDataException Invalid()=>new("更新来源、签名或文件内容校验未通过。");
    public void Dispose()=>http.Dispose();
}
