using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Lacr;

// The signed manifest supplies only the position of a raw DEFLATE member.
// The launcher pins the origin and the complete uncompressed font separately.
internal sealed class FontOrigin(HttpMessageHandler? handler=null) : IDisposable
{
    private readonly HttpClient client=new(handler??new SocketsHttpHandler
    {
        AllowAutoRedirect=false,UseCookies=false,UseProxy=false,PreAuthenticate=false,
        Credentials=null,DefaultProxyCredentials=null,ActivityHeadersPropagator=null,
        AutomaticDecompression=DecompressionMethods.None,MaxResponseHeadersLength=32,
        MaxResponseDrainSize=0,ConnectTimeout=TimeSpan.FromSeconds(8)
    }){Timeout=TimeSpan.FromSeconds(15)};

    private static InvalidDataException Invalid()=>new("字体下载范围或内容与当前版本不匹配。");

    internal async Task Fetch(string name,long offset,int compressed,long total,Stream target,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string url=name switch
        {
            "MiSansVF.ttf"=>"https://hyperos.mi.com/font-download/MiSans.zip",
            "MiSansL3.otf"=>"https://hyperos.mi.com/font-download/MiSans_L3.zip",
            _=>throw Invalid()
        };
        if(target is not {CanWrite:true}||total is <=0 or >512*1024*1024||
            compressed is <=0 or >24*1024*1024||offset<=0||offset>=total-compressed)throw Invalid();
        var pin=ResourceIdentity.Files.FirstOrDefault(f=>f.Name==name);
        if(pin.Size is <=0 or >64*1024*1024||pin.Sha256 is not {Length:64}||
            !pin.Sha256.All(Uri.IsHexDigit)||ResourceIdentity.Files.Count(f=>f.Name==name)!=1)throw Invalid();

        // ResponseHeadersRead keeps an ignored range from buffering the whole
        // archive. This second deadline also covers body reads and output writes.
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var token=timeout.Token;
        long end=offset+compressed-1;
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.Range=new RangeHeaderValue(offset,end);
        request.Headers.AcceptEncoding.Add(new("identity"));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var headers=response.Content.Headers;
        if(response.StatusCode!=HttpStatusCode.PartialContent||
            response.RequestMessage?.RequestUri is {} final&&final.OriginalString!=url||
            response.Headers.TransferEncoding.Count!=0||headers.Contains("Content-Encoding")||
            headers.ContentType?.MediaType?.ToLowerInvariant() is not (null or "application/zip" or "application/octet-stream")||
            !headers.NonValidated.TryGetValues("Content-Range",out var ranges)||ranges.Count!=1||
            headers.ContentRange is not {} range||!range.Unit.Equals("bytes",StringComparison.OrdinalIgnoreCase)||
            range.From!=offset||range.To!=end||range.Length!=total||
            !headers.NonValidated.TryGetValues("Content-Length",out var lengths)||lengths.Count!=1||
            headers.ContentLength!=compressed)throw Invalid();

        using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var body=new Member(input,compressed);
        using var decoder=new DeflateStream(body,CompressionMode.Decompress);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[65536];
        long remaining=pin.Size;
        while(true)
        {
            int n=await decoder.ReadAsync(buffer,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(n==0)break;
            if(n>remaining)throw Invalid();
            hash.AppendData(buffer,0,n);
            await target.WriteAsync(buffer.AsMemory(0,n),token).ConfigureAwait(false);
            remaining-=n;
        }
        if(remaining!=0||body.Remaining!=0||
            await ReadBody(input,buffer.AsMemory(0,1),token).ConfigureAwait(false)!=0||
            !Convert.ToHexString(hash.GetHashAndReset()).Equals(pin.Sha256,StringComparison.OrdinalIgnoreCase))throw Invalid();
        token.ThrowIfCancellationRequested();
    }

    // With ResponseHeadersRead a connection reset can surface as an IOException
    // after SendAsync succeeded. Translate only network reads, never disk writes.
    private static async ValueTask<int> ReadBody(Stream input,Memory<byte> buffer,CancellationToken ct)
    {
        try { return await input.ReadAsync(buffer,ct).ConfigureAwait(false); }
        catch(IOException e)
        {
            ct.ThrowIfCancellationRequested();
            throw new HttpRequestException("字体下载中断。",e);
        }
    }

    // DeflateStream may read ahead or tolerate an unexpectedly short source.
    // Keep the last byte separate so an early end marker cannot hide trailing
    // bytes. A decoder asking for more after this range is always truncated.
    private sealed class Member(Stream input,int length) : Stream
    {
        internal int Remaining {get;private set;}=length;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            if(buffer.Length==0)return 0;
            if(Remaining==0)throw Invalid();
            int limit=Math.Min(buffer.Length,Remaining>1?Remaining-1:1);
            int n=await ReadBody(input,buffer[..limit],ct).ConfigureAwait(false);
            if(n<=0||n>limit)throw Invalid();
            Remaining-=n;
            return n;
        }
        public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken ct)=>
            ReadAsync(buffer.AsMemory(offset,count),ct).AsTask();
        public override bool CanRead=>true;
        public override bool CanSeek=>false;
        public override bool CanWrite=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush(){}
        public override int Read(byte[] b,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] b,int offset,int count)=>throw new NotSupportedException();
    }

    public void Dispose()=>client.Dispose();
}
