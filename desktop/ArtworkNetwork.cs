using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace Lacr;

// A separate anonymous client. Neither game sessions nor launcher account headers are reused here.
internal sealed class ArtworkNetwork(HttpMessageHandler? handler=null):IDisposable
{
    private const int DirectoryLimit=4*1024*1024,ImageLimit=3*1024*1024;
    private const string Wish="https://raw.githubusercontent.com/hugedog233/Wish/main/shared/src/commonMain/";
    private const string WishArchive="https://raw.githubusercontent.com/hugedog233/Wish/01bdb195e4cb5a3ee022d32626afab36217eee6c/shared/src/commonMain/composeResources/drawable/";
    private const string Meta=Wish+"kotlin/com/mt/wish/data/model/";
    private const string Rail="https://raw.githubusercontent.com/Mar-7th/StarRailRes/master/";
    private const string Avatar="https://act-webstatic.mihoyo.com/game_record/zzzv2/role_square_avatar/role_square_avatar_";
    private const string CosmeticParts="https://miliadex.com/img/iv/UI_Beyd_Avatar_";
    private const string Planet="https://wiki.biligame.com/xbgd/%E6%98%9F%E6%B5%B7%E5%94%A4%E8%88%9F";
    private static readonly UTF8Encoding Utf8=new(false,true);
    private readonly HttpClient client=new(handler??new SocketsHttpHandler
    {
        AllowAutoRedirect=false,UseCookies=false,Credentials=null,DefaultProxyCredentials=null,PreAuthenticate=false,
        ActivityHeadersPropagator=null,AutomaticDecompression=DecompressionMethods.All,MaxResponseHeadersLength=32,
        MaxConnectionsPerServer=4,ConnectTimeout=TimeSpan.FromSeconds(6)
    }){Timeout=Timeout.InfiniteTimeSpan};

    // Check the exact unparsed string first. URI normalization must not turn a path containing
    // credentials, escaped delimiters, dot segments, optional parameters or fragments into a match.
    private static bool DirectoryUrl(string url)=>url is
        Meta+"GachaMetaData.kt" or Meta+"UgcGachaMetaData.kt" or Meta+"ZzzGachaMetaData.kt" or
        Rail+"index_new/cn/characters.json" or Rail+"index_new/cn/light_cones.json" or
        "https://api-static.mihoyo.com/common/blackboard/ys_obc/v1/home/content/list?app_sn=ys_obc&channel_id=263" or
        "https://api-static.mihoyo.com/common/blackboard/bh3_wiki/v1/home/content/list?app_sn=bh3_wiki&channel_id=17" or Planet;

    internal static bool ImageUrl(string url)
    {
        if(url is not {Length:>0 and <=320})return false;
        bool Match(string prefix,string pattern)=>url.StartsWith(prefix,StringComparison.Ordinal)&&
            Regex.IsMatch(url.AsSpan(prefix.Length),pattern,RegexOptions.CultureInvariant);
        const string wiki=@"\A20[0-9]{2}/[0-9]{2}/[0-9]{2}/[0-9]{1,12}/[a-f0-9]{32}_[0-9]{1,20}\.png\z";
        return Match(Rail,@"\A(?:image/character_preview/[0-9]{4}|icon/light_cone/[0-9]{5})\.png\z")||
            Match(Wish+"composeResources/drawable/",@"\A(?:gi_character_[0-9]{8}|gi_weapon_[0-9]{5}|ugc_[a-z0-9_]{1,120})\.webp\z")||
            Match(WishArchive,@"\A(?:gi_character_[0-9]{8}|gi_weapon_[0-9]{5}|hsr_character_[0-9]{4}|hsr_light_cone_[0-9]{5}|ugc_[a-z0-9_]{1,120})\.webp\z")||
            Match(Avatar,@"\A[0-9]{4}\.png\z")||
            url=="https://act-upload.mihoyo.com/nap-obc-indep/2026/12/24/15559334/aad971b338456169cb36c06594ec37ff_6210651041066711691.png"||
            Match("https://act-webstatic.mihoyo.com/darkmatter/nap/prod_gf_cn/item_icon_u140pe/",@"\A[a-f0-9]{32}\.png\z")||
            Match("https://act-upload.mihoyo.com/bh3-wiki/",wiki)||Match("https://uploadstatic.mihoyo.com/bh3-wiki/",wiki)||
            Match("https://act-upload.mihoyo.com/wiki-user-upload/",wiki)||
            Match("https://patchwiki.biligame.com/images/xbgd/",@"\A[a-f0-9]/[a-f0-9]{2}/[a-z0-9]{24,40}\.png\z")||
            KnownCosmetic(url);
    }

    // The legacy catalog references just these 55 static files. Do not allow the
    // rest of this community site, arbitrary slugs, its scripts or its directory.
    private static bool KnownCosmetic(string url)
    {
        const string icons="https://miliadex.com/img/ugc/";
        if(url.StartsWith(CosmeticParts,StringComparison.Ordinal))return url.AsSpan(CosmeticParts.Length) is
            "Boy_Face_P0355.png" or "Boy_Face_P0489.png" or "Boy_Face_P0490.png" or "Girl_Backwear_P0453.png" or
            "Girl_Eyebrow_P0351.png" or "Girl_Eyebrow_P0352.png" or "Girl_Eyebrow_P0353.png" or "Girl_Eyebrow_P0354.png" or
            "Girl_Eyebrow_P0485.png" or "Girl_Eyebrow_P0486.png" or "Girl_Eyebrow_P0487.png" or "Girl_Eyebrow_P0488.png" or
            "Girl_Eyebrow_P0530.png" or "Girl_Face_P0355.png" or "Girl_Face_P0489.png" or "Girl_Face_P0490.png" or
            "Girl_Face_P0531.png" or "Girl_FacialMakeup_P0454.png" or "Girl_FacialMakeup_P0533.png" or "Girl_Headwear_P0527.png" or
            "Girl_Lipstick_P0358.png" or "Girl_Mask_P0528.png" or "Girl_Mask_P0546.png" or "Girl_Pupil_P0356.png" or
            "Girl_Pupil_P0357.png" or "Girl_Pupil_P0491.png" or "Girl_Pupil_P0492.png" or "Girl_Pupil_P0532.png";
        return url.StartsWith(icons,StringComparison.Ordinal)&&url.AsSpan(icons.Length) is
            "blazing-hue.webp" or "cloud-veiled-peaks-frost-touched.webp" or "cloud-veiled-peaks-lightly-inked.webp" or
            "dawn-in-amber.webp" or "dew-kissed-osmanthus.webp" or "first-bloom-of-sweetness.webp" or
            "frost-at-moonrise-manekin.webp" or "frost-at-moonrise-manekina.webp" or "gaze-in-violet-haze.webp" or
            "gilded-petals-amber-veil.webp" or "gilded-petals-silken-mist.webp" or "gleam-of-osmanthus-manekin.webp" or
            "gleam-of-osmanthus-manekina.webp" or "golden-tenderness.webp" or "grace-in-soft-light.webp" or
            "greenleaf-gleam.webp" or "lustrous-moon-aloft.webp" or "moon-hazed-ornament-golden-osmanthus.webp" or
            "moon-hazed-ornament-silver-osmanthus.webp" or "morning-glow.webp" or "orchard-murmur-manekin.webp" or
            "orchard-murmur-manekina.webp" or "rainwashed-sky.webp" or "razorleaf-breeze.webp" or "shadow-of-dread.webp" or
            "unusual-hilichurl-mask.webp" or "vermilion-afterglow.webp";
    }

    private static bool Accepts(string url,bool image,string? mime)
    {
        // Raw file hosts sometimes use the generic binary MIME type. The body is always checked separately.
        if(mime is null or "application/octet-stream")return true;
        if(image&&url.StartsWith(CosmeticParts,StringComparison.Ordinal))return mime is "image/webp" or "image/png";
        if(image)return mime==(url.EndsWith(".webp",StringComparison.Ordinal)?"image/webp":"image/png");
        if(url==Planet)return mime=="text/html";
        return mime=="text/plain"||(url.StartsWith(Meta,StringComparison.Ordinal)?mime=="application/x-kotlin":mime=="application/json");
    }

    private static CancellationTokenSource Deadline(CancellationToken ct)
    {
        var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        return deadline;
    }

    private async Task<byte[]> Fetch(string url,bool image,CancellationToken token,bool cleanAvatar=false)
    {
        token.ThrowIfCancellationRequested();
        if(!(image?ImageUrl(url):DirectoryUrl(url))||cleanAvatar&&!url.StartsWith(Avatar,StringComparison.Ordinal))
            throw new InvalidDataException("素材来源未通过核对。");
        int limit=image?ImageLimit:DirectoryLimit;
        string address=cleanAvatar?url+"?x-oss-process=image/format,png":url;
        using var request=new HttpRequestMessage(HttpMethod.Get,address);
        // MiliaDex keeps the legacy .png URLs but negotiates a WebP representation.
        bool negotiates=image&&url.StartsWith(CosmeticParts,StringComparison.Ordinal);
        if(negotiates)request.Headers.Accept.ParseAdd("image/webp, image/png");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        response.EnsureSuccessStatusCode();
        var headers=response.Content.Headers;
        var mime=headers.ContentType?.MediaType?.ToLowerInvariant();
        if(response.StatusCode!=HttpStatusCode.OK||response.RequestMessage?.RequestUri is {} final&&final.OriginalString!=address||
            headers.ContentRange!=null||headers.ContentEncoding.Count!=0||!Accepts(url,image,mime))
            throw new InvalidDataException("素材响应不完整或格式不受支持。");
        long? size=headers.ContentLength;
        if(size is <=0||size>limit)throw new InvalidDataException("素材大小异常。");
        // Limit the decoded stream too, including chunked bodies without Content-Length.
        await response.Content.LoadIntoBufferAsync(limit,token).ConfigureAwait(false);
        var bytes=await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if(bytes.Length==0||bytes.Length>limit||size!=null&&size!=bytes.Length)
            throw new InvalidDataException("素材长度不符。");
        if(negotiates&&mime is ("image/png" or "image/webp")&&PngSignature(bytes)!=(mime=="image/png"))
            throw new InvalidDataException("素材响应类型与图片不符。");
        return bytes;
    }

    internal async Task<string> GetDirectory(string url,CancellationToken ct)
    {
        using var deadline=Deadline(ct);
        byte[] data=await Fetch(url,false,deadline.Token).ConfigureAwait(false);
        string text;
        try{text=Utf8.GetString(data.AsSpan().StartsWith(Encoding.UTF8.Preamble)?data.AsSpan(3):data);}
        catch(DecoderFallbackException e){throw new InvalidDataException("素材目录编码错误。",e);}
        deadline.Token.ThrowIfCancellationRequested();
        var content=text.AsSpan().TrimStart();
        if(content.IsEmpty||text.Contains('\0')||(url==Planet?content[0]!='<':url.StartsWith(Meta,StringComparison.Ordinal)?
            !content.StartsWith("package com.mt.wish.data.model",StringComparison.Ordinal):content[0] is not ('{' or '[')))
            throw new InvalidDataException("素材目录格式不符。");
        return text;
    }

    internal async Task<byte[]> GetImage(string url,CancellationToken ct)
    {
        using var deadline=Deadline(ct);
        byte[] data=await Fetch(url,true,deadline.Token).ConfigureAwait(false);
        // Some official ZZZ avatars have trailing bytes after a valid PNG end marker.
        // Never store a truncated prefix. Ask that same endpoint once for a full-size PNG;
        // the fixed server-side format option is never accepted from catalog input.
        if(url.StartsWith(Avatar,StringComparison.Ordinal)&&PngSignature(data)&&Png(data.AsSpan(8),out int extra)&&extra>0)
            data=await Fetch(url,true,deadline.Token,cleanAvatar:true).ConfigureAwait(false);
        if(Extension(data) is not {} ext||!url.EndsWith("."+ext,StringComparison.Ordinal)&&
            !(ext=="webp"&&url.StartsWith(CosmeticParts,StringComparison.Ordinal)))
            throw new InvalidDataException("图片格式或尺寸异常。");
        deadline.Token.ThrowIfCancellationRequested();
        return data;
    }

    // Structural and pixel-budget checks are shared with disk reads. Do not decode or transform
    // third-party artwork in the launcher process. A decoder error still requires the UI fallback.
    internal static string? Extension(byte[] bytes)
    {
        if(bytes is not {Length:>=12 and <=ImageLimit})return null;
        ReadOnlySpan<byte> data=bytes;
        if(data.StartsWith("RIFF"u8)&&data[8..12].SequenceEqual("WEBP"u8))return Webp(data)?"webp":null;
        if(PngSignature(data))return Png(data[8..],out int extra)&&extra==0?"png":null;
        if(data[0]==0xff&&data[1]==0xd8)return Jpeg(data[2..])?"jpg":null;
        return null;
    }

    private static bool Fits(int width,int height)=>width is >0 and <=4096&&height is >0 and <=4096&&width*height<=4194304;
    private static int U24(ReadOnlySpan<byte> data)=>data[0]|data[1]<<8|data[2]<<16;
    private static bool Webp(ReadOnlySpan<byte> b)
    {
        if(BinaryPrimitives.ReadUInt32LittleEndian(b[4..])!=b.Length-8)return false;
        int width=0,height=0;
        bool found=false,alpha=false;
        for(int pos=12;pos<b.Length;)
        {
            if(b.Length-pos<8)return false;
            var tag=b.Slice(pos,4);
            int length=BinaryPrimitives.ReadInt32LittleEndian(b[(pos+4)..]);
            if(length<=0||length>b.Length-pos-8)return false;
            var value=b.Slice(pos+8,length);
            if(tag.SequenceEqual("VP8X"u8))
            {
                if(pos!=12||length!=10||(value[0]&0xc3)!=0||U24(value[1..])!=0)return false;
                width=U24(value[4..])+1;height=U24(value[7..])+1;
                if(!Fits(width,height))return false;
            }
            else if(tag.SequenceEqual("VP8 "u8)||tag.SequenceEqual("VP8L"u8))
            {
                if(found)return false;
                int w,h;
                if(tag[3]=='L')
                {
                    if(alpha||length<6||value[0]!=0x2f||(value[4]&0xe0)!=0)return false;
                    uint bits=BinaryPrimitives.ReadUInt32LittleEndian(value[1..]);
                    w=(int)(bits&16383)+1;h=(int)((bits>>14)&16383)+1;
                }
                else
                {
                    if(length<=10||(value[0]&17)!=16||U24(value[3..])!=0x2a019d||U24(value)>>5>length-10)return false;
                    w=BinaryPrimitives.ReadUInt16LittleEndian(value[6..])&16383;
                    h=BinaryPrimitives.ReadUInt16LittleEndian(value[8..])&16383;
                }
                if(!Fits(w,h)||width!=0&&(w!=width||h!=height))return false;
                found=true;
            }
            else if(width==0)return false;
            else if(tag.SequenceEqual("ALPH"u8))
            {
                if(found||alpha||length<2)return false;
                alpha=true;
            }
            else if(!tag.SequenceEqual("ICCP"u8)&&!tag.SequenceEqual("EXIF"u8)&&!tag.SequenceEqual("XMP "u8))return false;
            pos+=8+length;
            if((length&1)!=0&&(pos>=b.Length||b[pos++]!=0))return false;
        }
        return found;
    }

    private static readonly uint[] CrcTable=Enumerable.Range(0,256).Select(value=>{
        uint n=(uint)value;
        for(int i=0;i<8;i++)n=(n&1)==0?n>>1:(n>>1)^0xedb88320u;
        return n;
    }).ToArray();

    private static bool PngSignature(ReadOnlySpan<byte> b)=>b.Length>=8&&b[0]==0x89&&b[1..8].SequenceEqual("PNG\r\n\u001a\n"u8);
    private static bool Png(ReadOnlySpan<byte> b,out int extra)
    {
        extra=0;
        bool header=false,data=false,palette=false,indexed=false;
        while(b.Length>=12)
        {
            int n=BinaryPrimitives.ReadInt32BigEndian(b);
            if(n<0||n>b.Length-12)return false;
            uint crc=uint.MaxValue;
            foreach(byte value in b.Slice(4,n+4))crc=CrcTable[(crc^value)&255]^(crc>>8);
            if(~crc!=BinaryPrimitives.ReadUInt32BigEndian(b[(8+n)..]))return false;
            var tag=b[4..8];
            if(!header)
            {
                if(n!=13||!tag.SequenceEqual("IHDR"u8)||!Fits(BinaryPrimitives.ReadInt32BigEndian(b[8..]),
                    BinaryPrimitives.ReadInt32BigEndian(b[12..]))||b[18]!=0||b[19]!=0||b[20]>1)return false;
                int depth=b[16];
                if(!(b[17] switch{0=>depth is 1 or 2 or 4 or 8 or 16,3=>depth is 1 or 2 or 4 or 8,
                    2 or 4 or 6=>depth is 8 or 16,_=>false}))return false;
                header=true;indexed=b[17]==3;
            }
            else if(tag.SequenceEqual("IDAT"u8))data|=n!=0;
            else if(tag.SequenceEqual("PLTE"u8))
            {
                if(data||palette||n is 0 or >768||n%3!=0)return false;
                palette=true;
            }
            else if(tag.SequenceEqual("IEND"u8))
            {
                extra=b.Length-12;
                return data&&(!indexed||palette)&&n==0;
            }
            else if((tag[0]&32)==0||tag.SequenceEqual("acTL"u8)||tag.SequenceEqual("fcTL"u8)||tag.SequenceEqual("fdAT"u8))return false;
            b=b[(12+n)..];
        }
        return false;
    }

    private static bool Jpeg(ReadOnlySpan<byte> b)
    {
        int components=0;
        bool scan=false;
        while(b.Length>=2)
        {
            if(b[0]!=0xff)return false;
            while(!b.IsEmpty&&b[0]==0xff)b=b[1..];
            if(b.IsEmpty)return false;
            int tag=b[0];b=b[1..];
            if(tag==0xd9)return scan&&b.IsEmpty;
            if(b.Length<2)return false;
            int n=BinaryPrimitives.ReadUInt16BigEndian(b);
            if(n<2||n>b.Length)return false;
            if(tag is 0xc0 or 0xc1 or 0xc2)
            {
                if(components!=0||n<11||b[2]!=8||!Fits(BinaryPrimitives.ReadUInt16BigEndian(b[5..]),
                    BinaryPrimitives.ReadUInt16BigEndian(b[3..])))return false;
                components=b[7];
                if(components is <1 or >4||n!=8+3*components)return false;
            }
            else if(tag==0xda)
            {
                if(n<8||b[2]==0||b[2]>components||n!=6+2*b[2])return false;
                b=b[n..];
                // Skip byte-stuffed scan data and restart markers, then validate the next segment.
                int i=0;
                while(i+1<b.Length)
                {
                    if(b[i]!=0xff){i++;continue;}
                    if(b[i+1] is 0 or >=0xd0 and <=0xd7){i+=2;continue;}
                    break;
                }
                if(i==0)return false;
                scan=true;b=b[i..];continue;
            }
            else if(tag is not (0xc4 or 0xdb or 0xdd or 0xfe or >=0xe0 and <=0xef))return false;
            b=b[n..];
        }
        return false;
    }

    public void Dispose()=>client.Dispose();
}
