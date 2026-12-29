using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Lacr;

internal sealed class HistoryIssue(string reason) : Exception(reason)
{
    internal string Reason { get; } = reason;
    internal bool FirstPage { get; init; }
}

internal sealed class OfficialHistory
{
    private const int LinkLimit=16384;
    private static readonly HttpClient Client=new(new SocketsHttpHandler
    {
        AllowAutoRedirect=false,UseCookies=false,UseProxy=false,ActivityHeadersPropagator=null,
        AutomaticDecompression=DecompressionMethods.All,ConnectTimeout=TimeSpan.FromSeconds(9),
        PooledConnectionLifetime=TimeSpan.FromMinutes(2)
    }) { Timeout=TimeSpan.FromSeconds(16),MaxResponseContentBufferSize=512*1024 };

    private readonly string key;
    internal string RecordKey=>key;
    private readonly string business;
    private readonly string region;
    private readonly string endpoint;
    private readonly string page;
    private readonly string[] pools;
    private readonly HttpClient http;
    private readonly IProgress<object>? progress;
    private readonly int interval;
    private readonly int size;
    private readonly PullBook[] local;
    private readonly Func<string[],CancellationToken,Task<int?>>? activity;
    private readonly Func<string[],CancellationToken,Task<int?>>? manualActivity;
    private bool CompareVisits=>key is "hk4e" or "hkrpg";
    private const string NapCommon="https://public-operation-common.mihoyo.com/common/gacha_record/api/getGachaLog";
    private readonly record struct PageQuery(string Query,long? TimestampMs,long? VisitMs=null,long PageOffset=-1,bool Common=false)
    {
        public override string ToString()=>"正式服记录页";

        // A reused cache slot may contain a much older URL at a higher offset.
        // Compare like clocks first. A missing timestamp is less conclusive
        // than a recent timestamp but beats a demonstrably stale one.
        internal bool Follows(PageQuery? previous,long? now)
        {
            if(previous is not {} prior)return true;
            if(now is long utc)
            {
                if(VisitMs!=prior.VisitMs)
                {
                    if(VisitMs is long a&&prior.VisitMs is long b)return a>b;
                    if(Current(VisitMs,utc)!=Current(prior.VisitMs,utc))return Current(VisitMs,utc);
                }
                int Tier(long? t)=>t==null?1:Current(t,utc)?2:0;
                int rank=Tier(TimestampMs).CompareTo(Tier(prior.TimestampMs));
                if(rank!=0)return rank>0;
            }
            return prior.TimestampMs is not long earlier||TimestampMs is not long current||current>=earlier;
        }
        private static bool Current(long? stamp,long now)=>stamp>=now-7200000&&stamp<=now+60000;

        internal bool NewerThan(PageQuery rejected,long since,long? priorFileLength)
        {
            // The normalized query ends with the authorization and a fixed
            // language. Changing unrelated fields never permits resubmission.
            static ReadOnlySpan<char> Authorization(string q)=>q.AsSpan(q.LastIndexOf("&authkey=",StringComparison.Ordinal));
            if(Authorization(Query).SequenceEqual(Authorization(rejected.Query)))return false;
            long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if(VisitMs is long visit)
                return Current(visit,now)&&visit>(rejected.VisitMs??rejected.TimestampMs??since);
            if(TimestampMs==null&&priorFileLength is >0&&PageOffset>=priorFileLength)return true;
            return Current(TimestampMs,now)&&TimestampMs>(rejected.VisitMs??rejected.TimestampMs??since);
        }
    }

    internal static bool Supported(string key)=>key is "hk4e" or "beyond" or "hkrpg" or "nap";
    internal static bool SupportsManualActivity(string key)=>key is "hk4e" or "beyond" or "hkrpg" or "nap";
    internal static bool IsUpdate(string[] parts)=>
        (parts is ["ledger","update" or "link",_] or ["ledger","update" or "link",_,"all"])&&Supported(parts[2]);
    internal string ProductKey {get;}

    internal OfficialHistory(string game,IProgress<object>? progress=null,
        PullBook[]? saved=null,bool readAll=false)
    {
        key=game;
        ProductKey=game=="beyond"?"hk4e":game;
        business=ProductKey+"_cn";
        region=ProductKey=="hk4e"?"cn_gf01":"prod_gf_cn";
        (string web,string route,string[] types)=game switch
        {
            "hk4e"=>("e20190909gacha","gacha_info/api/getGachaLog",new[]{"301","302","500","200","100"}),
            "beyond"=>("e20250716gacha","gacha_info/api/getBeyondGachaLog",new[]{"1000","2000"}),
            "hkrpg"=>("e20211215gacha","common/hkrpg_gacha_record/api/getGachaLog",new[]{"11","12","1","2","21","22"}),
            "nap"=>("e20230424gacha","common/gacha_record/api/getGachaLog",new[]{"2","3","1","5","102","103"}),
            _=>throw new HistoryIssue("unsupported")
        };
        pools=types;
        page="https://webstatic.mihoyo.com/"+ProductKey+"/event/"+web;
        endpoint="https://public-operation-"+ProductKey+".mihoyo.com/"+route;
        this.progress=progress;
        http=Client;
        interval=520;
        manualActivity=HistoryActivity.Locate;
        if(CompareVisits)activity=manualActivity;
        size=game=="beyond"?5:20;
        local=readAll?[]:saved??[];
    }

    private bool AllowedPath(string path)
    {
        if(path==endpoint||key=="nap"&&path==NapCommon)return true;
        if(key=="hkrpg"&&(path==endpoint.Replace("getGachaLog","getLdGachaLog")
            ||path==endpoint.Replace("hkrpg_gacha_record","gacha_record")))return true;
        if(!path.StartsWith(page,StringComparison.Ordinal))return false;
        string tail=path[page.Length..];
        if(tail is "" or "/" or "/index.html" or "-v2/index.html" or "-v3/index.html" or "-v4/index.html")return true;
        // New client builds can bump the numbered page without changing the
        // event. Keep the origin, exact event and destination API pinned.
        if(!CompareVisits||!tail.StartsWith("-v",StringComparison.Ordinal))return false;
        int slash=tail.IndexOf('/');
        return slash is 3 or 4&&tail[2]!='0'&&tail[2..slash].All(char.IsAsciiDigit)&&tail[slash..] is "/" or "/index.html";
    }

    private PageQuery? Parse(string link)
    {
        if(link.Length is <50 or >LinkLimit||link.Any(c=>c<'!'||c>'~'||c is '\\' or '"' or '<' or '>'))return null;
        var pos=link.IndexOf('?');
        if(pos<0||!AllowedPath(link[..pos]))return null;
        string query=link[(pos+1)..].Split('#',2)[0];
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string pair in query.Split('&',StringSplitOptions.RemoveEmptyEntries))
        {
            int eq=pair.IndexOf('=');
            if(eq<1)continue;
            string k=pair[..eq];
            if(k.Length>64||!k.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_'))return null;
            string encoded=pair[(eq+1)..];
            for(int i=0;i<encoded.Length;i++)
                if(encoded[i]=='%'&&(i+2>=encoded.Length||!Uri.IsHexDigit(encoded[i+1])||!Uri.IsHexDigit(encoded[i+2])))return null;
            string value=Uri.UnescapeDataString(encoded);
            if(value.Any(char.IsControl)||!fields.TryAdd(k,value))return null;
        }
        string Get(string field)=>fields.GetValueOrDefault(field,"");
        if(Get("game_biz")!=business||Get("region")!=region||
            Get("auth_appid")!="webview_gacha"||Get("authkey").Length is <8 or >12288||
            Get("authkey").Any(c=>c<'!'||c>'~'))return null;
        // The page timestamp orders candidates. It does not tell us when its
        // authorization expires. A freshly written page can carry an old value.
        long? time=null;
        if(Get("timestamp") is {Length:>0} stamp)
        {
            if(!long.TryParse(stamp,NumberStyles.None,CultureInfo.InvariantCulture,out var raw)||raw>9999999999999)return null;
            if(raw>0)time=raw>9999999999?raw:raw*1000;
        }
        var safe=new List<string>();
        foreach(string name in new[]{"authkey_ver","sign_type","auth_appid","init_type","gacha_id","timestamp","device_type",
            "game_version","plat_type","win_mode","region","game_biz","authkey"})
        {
            if(!fields.TryGetValue(name,out var value))continue;
            if(name!="authkey"&&(value.Length>90||!value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '-' or '_')))return null;
            safe.Add(name+"="+Uri.EscapeDataString(value));
        }
        safe.Add("lang=zh-cn");
        return new(string.Join('&',safe),time,Common:key=="nap"&&link[..pos]==NapCommon);
    }

    private readonly record struct Partition(FileInfo File,DateTime Marker);
    private Partition[] Sources(string executable,bool manual=false)
    {
        var game=Product.Find(ProductKey)!;
        if(!Path.IsPathFullyQualified(executable)||executable.StartsWith(@"\\")||
            !game.Exe.Equals(Path.GetFileName(executable),StringComparison.OrdinalIgnoreCase))throw new HistoryIssue("noInstall");
        var root=Path.Join(Path.GetDirectoryName(executable),Path.GetFileNameWithoutExtension(game.Exe)+"_Data","webCaches");
        // The installation and the actual Windows probe both verify the drive.
        if(manual&&!HistoryActivity.ValidLayout([Path.Join(root,"Cache","Cache_Data")]))throw new HistoryIssue("noInstall");
        if(!PullExchange.IsFolder(root))throw new HistoryIssue("noPage");
        var versions=Directory.EnumerateDirectories(root)
            .Where(p=>Version.TryParse(Path.GetFileName(p),out _)&&PullExchange.IsFolder(p));
        DateTime Activity(string dir)
        {
            if(manual||!CompareVisits)return DateTime.MinValue;
            DateTime Time(string name)
            {
                var f=new FileInfo(Path.Combine(dir,name));
                if(!f.Exists||f.Length==0)return DateTime.MinValue;
                if(f.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new HistoryIssue("pageBusy");
                return f.LastWriteTimeUtc;
            }
            var index=Time("index");
            var entries=Time("data_1");
            return index>entries?index:entries;
        }
        // Include an active folder before the page file appears. Falling back
        // to a previous install while the current one loads can select another UID.
        var folders=versions.Prepend(root).Select(p=>Path.Join(p,"Cache","Cache_Data")).Where(PullExchange.IsFolder);
        // Never truncate to a subset that might exclude the active partition.
        if(manual)folders=folders.Take(HistoryActivity.MaxFolders+1);
        var files=folders
            .Select(dir=>new Partition(new FileInfo(Path.Join(dir,"data_2")),Activity(dir)))
            .Where(p=>manual||CompareVisits||p.File.Exists&&!p.File.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .OrderByDescending(p=>p.File.Exists?p.File.LastWriteTimeUtc:DateTime.MinValue).ToArray();
        if(files.Length==0)throw new HistoryIssue("noPage");
        return files;
    }

    private PageQuery MostRecent(FileInfo file,CancellationToken ct,bool activeFolder,bool manual=false)
    {
        if(file.Length<=0)throw new HistoryIssue("noPage");
        bool oldFile=file.LastWriteTimeUtc<DateTime.UtcNow.AddHours(-2);
        if(oldFile&&!activeFolder)throw new HistoryIssue("pageNotUpdated");
        using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,
            4096,FileOptions.SequentialScan);
        if(!WindowsTrust.SamePath(stream)||stream.Length>256L*1024*1024)throw new HistoryIssue("noPage");
        var clock=CompareVisits||manual?HistoryBlockClock.Read(stream,ct):null;
        long? now=CompareVisits||manual?DateTimeOffset.UtcNow.ToUnixTimeMilliseconds():null;
        var web=Encoding.ASCII.GetBytes(page);
        var api=Encoding.ASCII.GetBytes(endpoint[..endpoint.LastIndexOf('/')]+"/get");
        var alias=key switch {
            "hkrpg"=>Encoding.ASCII.GetBytes(endpoint.Replace("hkrpg_gacha_record","gacha_record")),
            "nap"=>Encoding.ASCII.GetBytes(NapCommon),_=>null
        };
        var buffer=new byte[128*1024+LinkLimit];
        PageQuery? bestPage=null,bestApi=null;
        bool stale=oldFile;
        int carry=0;
        try
        {
            long left=stream.Length;
            while(left>0)
            {
                ct.ThrowIfCancellationRequested();
                int count=(int)Math.Min(left,buffer.Length-carry);
                stream.ReadExactly(buffer,carry,count);
                left-=count;
                var data=buffer.AsSpan(0,carry+count);
                long origin=stream.Position-data.Length;
                int upto=left==0?data.Length:data.Length-LinkLimit;
                for(int i=0;i<upto;)
                {
                    int start=data[i..upto].IndexOf((byte)'h');
                    if(start<0)break;
                    i+=start;
                    var tail=data[i..];
                    i++;
                    bool isPage=tail.StartsWith(web);
                    if(!isPage&&((bestPage!=null&&clock==null)||!tail.StartsWith(api)&&(alias==null||!tail.StartsWith(alias))))continue;
                    int end=0;
                    while(end<tail.Length&&end<=LinkLimit&&tail[end] is >=33 and <=126 and not 34 and not 39 and not 60 and not 62)end++;
                    if(end>LinkLimit)continue;
                    long? visit=null;
                    if(clock!=null&&!clock.Match(origin+i-1,end,out visit))continue;
                    var parsed=Parse(Encoding.ASCII.GetString(tail[..end]));
                    if(parsed is not {} item)continue;
                    if(visit<now-7200000||oldFile&&visit==null){stale=true;continue;}
                    item=item with {VisitMs=visit,PageOffset=isPage?origin+i-1:-1};
                    if(isPage)
                    {
                        if(item.Follows(bestPage,now))bestPage=item;
                    }
                    else if(item.Follows(bestApi,now))bestApi=item;
                }
                carry=data.Length-upto;
                data[upto..].CopyTo(buffer);
            }
        }
        finally{CryptographicOperations.ZeroMemory(buffer);}
        // Only direct, comparable evidence of a newer visit can outrank a
        // record page. An arbitrary API timestamp is not enough.
        if(bestPage?.VisitMs is long pageTime&&bestApi?.VisitMs is long apiTime&&apiTime>pageTime
            &&apiTime>=now-7200000)return bestApi.Value;
        return bestPage??bestApi??throw new HistoryIssue(stale?"pageNotUpdated":"noPage");
    }

    // An explicit choice makes one metadata comparison before opening any
    // page. A failed comparison must never select the first folder by default.
    internal async Task<PullExchange.PullBatch> FromGameActivity(string executable,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!SupportsManualActivity(key))throw new HistoryIssue("unsupported");
        PageQuery query;
        try
        {
            var files=Sources(executable,manual:true);
            var folders=files.Select(p=>p.File.DirectoryName!).ToArray();
            if(manualActivity==null||!HistoryActivity.ValidLayout(folders))throw new HistoryIssue("activityUnavailable");
            progress?.Report(new{type="ledgerProgress",key,acquiring=true});
            int? pick=await manualActivity(folders,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(pick is not int index||(uint)index>=(uint)files.Length)throw new HistoryIssue("activityUnavailable");
            var file=files[index].File;
            file.Refresh();
            if(!file.Exists||file.Attributes.HasFlag(FileAttributes.ReparsePoint)||
                !PullExchange.IsFolder(file.DirectoryName!))throw new HistoryIssue("noPage");
            query=MostRecent(file,ct,activeFolder:true,manual:true);
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException)
        {
            ct.ThrowIfCancellationRequested();
            throw new HistoryIssue("pageBusy");
        }
        ct.ThrowIfCancellationRequested();
        return await Fetch(query,ct).ConfigureAwait(false);
    }

    internal async Task<PullExchange.PullBatch> FromGame(string executable,CancellationToken ct)
    {
        const int attempts=5;
        long started=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        HistoryIssue? failure=null;
        PageQuery? rejected=null;
        (string Path,long Size,DateTime Written,DateTime Marker)? scanned=null;
        (string Path,long Size)? refusedFile=null;
        // One user action, at most five local observations and a single
        // independent folder check. Do not poll the network for a fresh grant.
        for(int step=0;step<=attempts;step++)
        {
            ct.ThrowIfCancellationRequested();
            if(step==1)progress?.Report(new{type="ledgerProgress",key,acquiring=true});
            bool backup=step==attempts;
            if(step>0&&!backup&&interval>0)await Task.Delay(125*step,ct).ConfigureAwait(false);
            PageQuery query;
            FileInfo file;
            try
            {
                var files=Sources(executable);
                int selected=0;
                if(backup)
                {
                    int? pick=await activity!(files.Select(p=>p.File.DirectoryName!).ToArray(),ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if(pick is not int index||(uint)index>=(uint)files.Length)break;
                    selected=index;
                }
                else if(CompareVisits&&files.Length>1)
                {
                    var newest=files[0];
                    var since=DateTime.UtcNow.AddHours(-2);
                    if(files.Skip(1).Any(p=>p.Marker>=since&&p.Marker>=newest.Marker||
                        p.File.Exists&&p.File.LastWriteTimeUtc==newest.File.LastWriteTimeUtc&&p.Marker==newest.Marker))
                        throw new HistoryIssue("pageBusy");
                }
                file=files[selected].File;
                file.Refresh();
                if(!file.Exists||file.Attributes.HasFlag(FileAttributes.ReparsePoint)||
                    !PullExchange.IsFolder(file.DirectoryName!))throw new HistoryIssue("noPage");
                var stamp=(file.FullName,file.Length,file.LastWriteTimeUtc,files[selected].Marker);
                // The game may rewrite an open file in place, without a new
                // filesystem timestamp. Always inspect it again on check five.
                if(step<attempts-1&&scanned==stamp)continue;
                scanned=stamp;
                query=MostRecent(file,ct,backup);
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException||
                e is HistoryIssue {Reason:"noPage" or "pageBusy" or "pageNotUpdated"})
            {
                var error=e as HistoryIssue??new HistoryIssue("pageBusy");
                if(activity==null)throw error;
                if(rejected==null)failure=error;
                if(error.Reason=="pageBusy")scanned=null;
                continue;
            }
            long? prior=refusedFile is {} f&&f.Path.Equals(file.FullName,StringComparison.OrdinalIgnoreCase)?f.Size:null;
            if(rejected is {} old&&!query.NewerThan(old,started,prior))continue;
            ct.ThrowIfCancellationRequested();
            try{return await Fetch(query,ct).ConfigureAwait(false);}
            catch(HistoryIssue e)when(e is {Reason:"oldPage",FirstPage:true}&&
                activity!=null&&rejected==null&&!backup)
            {
                rejected=query;
                refusedFile=(file.FullName,file.Length);
                failure=e;
            }
        }
        ct.ThrowIfCancellationRequested();
        throw failure??new HistoryIssue("noPage");
    }

    // This public statistics page identifies the game, not an authorized
    // record request. Only recognize its literal clipboard forms. Never add
    // the event host to the record reader or scan for it in game caches.
    private static bool NapStatisticsPage(string link)
    {
        const string basic="https://act.mihoyo.com/zzz/event/gacha-record/index.html?game_biz=nap_cn";
        const string view=basic+"&mhy_auth_required=1&mhy_presentation_style=fullscreen";
        if(link==basic)return true;
        if(!link.StartsWith(view,StringComparison.Ordinal))return false;
        var suffix=link.AsSpan(view.Length);
        foreach(var field in new[]{"&utm_source=media","&utm_medium=mys","&utm_campaign=icon"})
            if(suffix.StartsWith(field,StringComparison.Ordinal))suffix=suffix[field.Length..];
        return suffix.IsEmpty;
    }

    internal Task<PullExchange.PullBatch> FromOfficialPage(string link,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        link=link.Trim();
        if(key=="nap"&&NapStatisticsPage(link))throw new HistoryIssue("napStatistics");
        return Fetch(Parse(link)??throw new HistoryIssue("wrongPage"),ct);
    }

    // The account service returns a short-lived value, not a URL. The only
    // destination is the official mainland history route pinned for this game.
    internal Task<PullExchange.PullBatch> FromWishAccount(string role,string permission,CancellationToken ct,Func<Task> beforePage)
    {
        ct.ThrowIfCancellationRequested();
        if(key is not ("hk4e" or "beyond" or "nap")||!PullCatalog.Official(key,role)||permission.Length is <8 or >12288||
           permission.Any(c=>c<'!'||c>'~'))throw new HistoryIssue("wishUnavailable");
        var query=$"authkey_ver=1&sign_type=2&auth_appid=webview_gacha&lang=zh-cn&game_biz={business}&region={region}&authkey="+
            Uri.EscapeDataString(permission);
        return Fetch(new PageQuery(query,null,Common:key=="nap"),ct,role,beforePage);
    }

    private static bool ReportsExpiredAuthorization(string message)
    {
        // Do not mislabel unrelated expiry notices (for example, an event ending).
        var text=message.TrimEnd('.', '。', '!', '！');
        if(text.Equals("authkey timeout",StringComparison.OrdinalIgnoreCase)||
           text.Equals("authkey expired",StringComparison.OrdinalIgnoreCase)||
           text.Equals("authkey is expired",StringComparison.OrdinalIgnoreCase))return true;
        return text.Contains("授权已过期")||text.Contains("授权过期")||text.Contains("凭证已过期")||
            text.Contains("authkey已过期",StringComparison.OrdinalIgnoreCase);
    }

    private static string Channel(string pool)=>pool switch {
        "1"=>"1001","2"=>"2001","3"=>"3001","5"=>"5001","102"=>"12001","103"=>"13001",
        _=>throw new HistoryIssue("historyInvalid")
    };

    // The common route may return a channel ID, the base group or the
    // actual (including rerun) pool. Never turn an unrelated record into a match.
    private static string CheckChannel(JsonElement row,string pool)
    {
        if(row.ValueKind!=JsonValueKind.Object)throw new HistoryIssue("historyInvalid");
        string raw=PullExchange.Field(row,"gacha_type"),actual=PullExchange.Field(row,"real_gacha_type");
        if(row.TryGetProperty("real_gacha_type",out _)&&actual!=pool)throw new HistoryIssue("historyInvalid");
        if(raw==pool||raw==Channel(pool)||actual==pool&&(pool,raw) is ("102","2") or ("103","3"))return pool;
        throw new HistoryIssue("historyInvalid");
    }

    private async Task<JsonDocument> Page(PageQuery grant,string pool,int pageIndex,string cursor,CancellationToken ct,Func<Task>? beforePage)
    {
        var route=key=="hkrpg"&&pool is "21" or "22"?endpoint.Replace("getGachaLog","getLdGachaLog"):endpoint;
        var field=key=="nap"?"real_gacha_type":"gacha_type";
        var extra=grant.Common?"&gacha_type="+Channel(pool):"";
        if(grant.Common)route=NapCommon;
        string address=$"{route}?{grant.Query}&{field}={pool}{extra}&page={pageIndex}&size={size}&end_id={cursor}";
        for(int tries=0;tries<3;tries++)
        {
            if(tries>0&&interval!=0)await Task.Delay(tries*1800,ct).ConfigureAwait(false);
            if(beforePage!=null)await beforePage().ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            using var request=new HttpRequestMessage(HttpMethod.Get,address);
            request.Headers.CacheControl=new(){NoCache=true,NoStore=true};
            using var reply=await http.SendAsync(request,ct).ConfigureAwait(false);
            if(reply.StatusCode==HttpStatusCode.TooManyRequests)continue;
            if(reply.StatusCode==HttpStatusCode.Unauthorized)throw new HistoryIssue("pageAuth");
            if(reply.StatusCode==HttpStatusCode.Forbidden)throw new HistoryIssue("historyDenied");
            if((int)reply.StatusCode>=500)throw new HistoryIssue("historyUnavailable");
            if(reply.StatusCode!=HttpStatusCode.OK)throw new HistoryIssue("historyHttp");
            var data=await reply.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if(data.Length is 0 or >524288)throw new HistoryIssue("historyInvalid");
            var json=JsonDocument.Parse(data,new JsonDocumentOptions{MaxDepth=16,AllowDuplicateProperties=false});
            var root=json.RootElement;
            string status=PullExchange.Field(root,"retcode");
            if(status=="0")return json;
            var reason=PullExchange.Field(root,"message");
            json.Dispose();
            if(!int.TryParse(status,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _))
                throw new HistoryIssue("historyInvalid");
            if(status=="-110"||reason.Contains("frequent",StringComparison.OrdinalIgnoreCase)||reason.Contains("频繁"))continue;
            if(ReportsExpiredAuthorization(reason))throw new HistoryIssue("oldPage");
            if(status is "-101" or "-100" or "-104" or "-10001"||reason.Contains("authkey",StringComparison.OrdinalIgnoreCase)||
                reason.Contains("授权失效")||reason.Contains("凭证失效"))throw new HistoryIssue("pageAuth");
            throw new HistoryIssue("historyRejected");
        }
        throw new HistoryIssue("historyLimit");
    }

    private bool MatchesOrigin(JsonElement obj)
    {
        if(obj.ValueKind!=JsonValueKind.Object)return false;
        if(obj.TryGetProperty("game_biz",out var biz)&&
            (biz.ValueKind!=JsonValueKind.String||biz.GetString()!=business))return false;
        if(obj.TryGetProperty("region",out var server)&&(server.ValueKind!=JsonValueKind.String||server.GetString()!=region))return false;
        return !obj.TryGetProperty("uid",out var uid)||uid.ValueKind is JsonValueKind.String or JsonValueKind.Number
            &&PullCatalog.Official(key,PullExchange.Field(obj,"uid"));
    }

    private bool InPool(string type,string pool)=>type==pool||(key,pool) switch
    {
        ("hk4e","301")=>type=="400",
        ("beyond","2000")=>type is "20011" or "20012" or "20021" or "20022",
        _=>false
    };

    private async Task<PullExchange.PullBatch> Fetch(PageQuery grant,CancellationToken ct,string? expectedRole=null,Func<Task>? beforePage=null)
    {
        string uid="";
        Dictionary<(string Pool,string Id),Pull>? known=null;
        void VerifyAccount(string current)
        {
            if(!PullCatalog.Official(key,current))throw new HistoryIssue("historyInvalid");
            if(expectedRole!=null&&current!=expectedRole)throw new HistoryIssue("wishDifferentRole");
            if(uid!=""&&uid!=current)throw new HistoryIssue("historyChanged");
            if(uid!="")return;
            uid=current;
            // Only the official response identifies the account. The account
            // selected in the launcher might belong to another player.
            foreach(var book in local)
            {
                if(book.Game!=key||book.Uid!=uid||!string.IsNullOrEmpty(book.Region)&&book.Region!=region)continue;
                known??=new();
                foreach(var row in book.Rows)
                {
                    ct.ThrowIfCancellationRequested();
                    if(!string.IsNullOrEmpty(row.Id))known[(row.Pool,row.Id)]=row;
                }
            }
        }
        var batch=new PullExchange.PullBatch();
        int requests=0;
        try
        {
            for(int slot=0;slot<pools.Length;slot++)
            {
                string pool=pools[slot],cursor="0";
                var seen=new HashSet<string>(StringComparer.Ordinal);
                for(int pageIndex=1;;pageIndex++)
                {
                    ct.ThrowIfCancellationRequested();
                    if(++requests>1200)throw new HistoryIssue("historyLimit");
                    progress?.Report(new{type="ledgerProgress",key,pool,slot=slot+1,total=pools.Length,page=pageIndex,received=batch.Count});
                    if(requests!=1&&interval>0)await Task.Delay(interval,ct).ConfigureAwait(false);
                    using var json=await Page(grant,pool,pageIndex,cursor,ct,beforePage).ConfigureAwait(false);
                    var envelope=json.RootElement;
                    if(!MatchesOrigin(envelope)||!envelope.TryGetProperty("data",out var data)||
                        !MatchesOrigin(data)||
                        !data.TryGetProperty("list",out var list)||list.ValueKind!=JsonValueKind.Array||
                        list.GetArrayLength()>size)throw new HistoryIssue("historyInvalid");
                    string owner=PullExchange.Field(data,"uid");
                    if(owner!="")VerifyAccount(owner);
                    bool unchanged=local.Length!=0;
                    int countBefore=batch.Count;
                    foreach(var row in list.EnumerateArray())
                    {
                        if(!MatchesOrigin(row))throw new HistoryIssue("historyInvalid");
                        string id=PullExchange.Field(row,"uid");
                        VerifyAccount(id==""?owner:id);
                        var pull=PullExchange.ObjectRow(row,key,uid,8,validatedPool:grant.Common?CheckChannel(row,pool):null);
                        if(pull==null||pull.Id is "" or "0"||!InPool(pull.Pool,pool)||
                            pull.Name.Contains("://")||pull.Category.Contains("://"))throw new HistoryIssue("historyInvalid");
                        if(unchanged&&(known==null||!known.TryGetValue((pull.Pool,pull.Id),out var before)||
                            PullExchange.PullBatch.Combine(before,pull)!=before))unchanged=false;
                        batch.Add(key,uid,"zh-cn",pull,region);
                        if(batch.Conflicts!=0)throw new HistoryIssue("historyChanged");
                        cursor=pull.Id;
                    }
                    if(list.GetArrayLength()<size)break;
                    if(!seen.Add(cursor))throw new HistoryIssue("historyInvalid");
                    // One duplicate is not a boundary. Require an entire page
                    // of distinct local records, including the actual pool ID.
                    // Never stop the other pools, which paginate independently.
                    if(unchanged&&batch.Count-countBefore==size)break;
                }
            }
            ct.ThrowIfCancellationRequested();
            return batch;
        }
        catch(HistoryIssue e)when(e.Reason=="oldPage"&&requests==1){throw new HistoryIssue("oldPage"){FirstPage=true};}
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new HistoryIssue("historyTimeout");}
        catch(Exception ex)when(ex is HttpRequestException or IOException){throw new HistoryIssue("historyNetwork");}
        catch(Exception ex)when(PullExchange.Rejected(ex)){throw new HistoryIssue("historyInvalid");}
    }
}
