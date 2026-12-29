using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace Lacr;

// The UI only sees immutable, already validated bytes. All disk operations, including
// startup and cold reads, run on the bounded worker queue.
internal sealed class ArtworkCache:IDisposable
{
    private const int Parallelism=3,QueueLimit=128,MaxFiles=8192,HotBytes=12*1024*1024;
    private readonly record struct Query(string Game,string Item,string Name,string Category,string? Source)
    {
        // Preserve the directory cache keys from earlier builds. A directory
        // fallback must never become the image for every alias of a failed URL.
        internal string Key=>Digest(Encoding.UTF8.GetBytes(string.Join('\0',Game,Item,Name,Category)));
        internal bool Searchable=>Item!=""||Name!=""&&Category!="";
    }
    private sealed record Image(byte[] Data,string Extension)
    {
        internal string Hash {get;}=Digest(Data);
        internal string File=>Hash[..24]+"."+Extension;
    }
    private static string Digest(byte[] data)=>Convert.ToHexStringLower(SHA256.HashData(data));
    private readonly ArtworkNetwork network;
    private readonly Store store;
    private readonly Action ready;
    private readonly CancellationTokenSource stop=new();
    private readonly SemaphoreSlim slots=new(Parallelism);
    private readonly SemaphoreSlim jobs=new(0,QueueLimit);
    private readonly object gate=new();
    private readonly LinkedList<Query> waiting=new();
    private readonly Dictionary<Query,LinkedListNode<Query>?> queued=[];
    private readonly Dictionary<string,Task<Image>> indexed=new(StringComparer.Ordinal);
    private readonly OrderedDictionary<Query,(long After,bool Transient)> retry=[];
    private readonly OrderedDictionary<Query,string> hits=[];
    private readonly OrderedDictionary<string,string> verifiedSources=new(StringComparer.Ordinal);
    private readonly OrderedDictionary<string,byte[]> hot=new(StringComparer.Ordinal);
    private readonly Dictionary<string,(Task<ArtworkDirectory> Load,long Until)> directories=[];
    private int bytes;
    private long connection;
    private Task? workers;
    private volatile bool disposed;

    internal ArtworkCache(string root,Action ready,HttpMessageHandler? handler=null)
    {
        this.ready=ready;
        network=new ArtworkNetwork(handler);
        store=new Store(Path.Combine(root,"artwork-v1"));
    }

    internal string? Lookup(string game,string item,string name,string category,string? knownSource=null)
    {
        if(game is not ("hk4e" or "hkrpg" or "nap" or "beyond" or "bh3" or "hyg")||
            item is not {Length:<=32}||name is not {Length:<=160}||category is not {Length:<=48})return null;
        // Keep the same ID/name distinction as ArtworkDirectory. In particular a wiki
        // article number must never be mistaken for the ID in a game record.
        if(game is "bh3" or "hyg")item="";
        if(item!=""&&!item.All(char.IsAsciiDigit))return null;
        name=item==""?name.Trim():"";category=category.Trim();
        if(name.Contains('\0')||category.Contains('\0'))return null;
        if(knownSource!=null&&!ArtworkNetwork.ImageUrl(knownSource))knownSource=null;
        var q=new Query(game,item,name,category,knownSource);
        if(!q.Searchable&&knownSource==null)return null;
        lock(gate)
        {
            if(disposed)return null;
            if(knownSource!=null&&verifiedSources.TryGetValue(knownSource,out string? verified)&&hot.ContainsKey(verified))
                return verified;
            if(hits.TryGetValue(q,out string? file))return file;
            Queue(q);
            return null;
        }
    }

    internal Stream? Read(string file)
    {
        if(file is not {Length:28 or 29})return null;
        lock(gate)
        {
            if(disposed)return null;
            if(hot.Remove(file,out var data))
            {
                hot.Add(file,data);
                return new MemoryStream(data,false);
            }
            // Never turn a caller's file name into a disk path. A cold read can
            // only requeue an exact address previously published by this cache.
            foreach(var (q,address) in hits)
                if(address==file){Queue(q);break;}
            return null;
        }
    }

    private void Queue(Query q)
    {
        // Scrolling can cross several pages before the first GET completes.
        // Prioritize the most recently requested page, retaining active transfers.
        if(queued.TryGetValue(q,out var old))
        {
            if(old!=null){waiting.Remove(old);waiting.AddLast(old);}
            return;
        }
        if(retry.TryGetValue(q,out var wait)&&Environment.TickCount64<wait.After)return;
        if(waiting.Count==QueueLimit)
        {
            queued.Remove(waiting.First!.Value);
            waiting.RemoveFirst();
        }
        else jobs.Release();
        queued.Add(q,waiting.AddLast(q));retry.Remove(q);
        workers??=Task.Run(async()=>{
            store.Open(stop.Token);
            await Task.WhenAll(Enumerable.Range(0,Parallelism).Select(_=>Worker(stop.Token))).ConfigureAwait(false);
        });
    }
    // The page remembers misses until artworkReady. Wake it on reconnect,
    // without replaying offscreen requests or full-directory negative matches.
    internal void Reconnect()
    {
        lock(gate)
        {
            if(disposed)return;
            connection++;
            var failed=retry.Where(pair=>pair.Value.Transient).Select(pair=>pair.Key).ToArray();
            if(failed.Length==0)return;
            foreach(var q in failed)retry.Remove(q);
        }
        ForgetFailedDirectories();
        if(!disposed)ready();
    }

    private void ForgetFailedDirectories()
    {
        lock(directories)
        {
            foreach(var game in directories.Keys.ToArray())
            {
                var load=directories[game].Load;
                if(load.IsCompleted&&(!load.IsCompletedSuccessfully||load.Result.Partial))directories.Remove(game);
            }
        }
    }

    private void Defer(Query q,int delay,bool transient=false)
    {
        hits.Remove(q);
        retry[q]=(Environment.TickCount64+delay,transient);
        if(retry.Count>MaxFiles)retry.RemoveAt(0);
    }

    private async Task<T> Limited<T>(string url,Func<string,CancellationToken,Task<T>> get,CancellationToken ct)
    {
        await slots.WaitAsync(ct).ConfigureAwait(false);
        try{return await get(url,ct).ConfigureAwait(false);}
        finally{slots.Release();}
    }

    private Task<ArtworkDirectory> DirectoryFor(string game,CancellationToken ct)
    {
        lock(directories)
        {
            long now=Environment.TickCount64;
            if(directories.TryGetValue(game,out var entry)&&(!entry.Load.IsCompleted||now<entry.Until))return entry.Load;
            var task=ArtworkDirectory.Load(game,(url,token)=>Limited(url,network.GetDirectory,token),ct);
            directories[game]=(task,long.MaxValue);
            _=task.ContinueWith(done=>{
                int ttl=!done.IsCompletedSuccessfully?5000:done.Result.Partial?30000:3600000;
                lock(directories)if(!disposed&&directories.GetValueOrDefault(game).Load==done)
                    directories[game]=(done,Environment.TickCount64+ttl);
            },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            return task;
        }
    }

    private async Task<Image> Download(string url,CancellationToken ct)
    {
        // GetImage enforces the source-specific MIME and format rules. Some
        // approved PNG addresses negotiate WebP, so store the verified format.
        var data=await Limited(url,network.GetImage,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return new(data,ArtworkNetwork.Extension(data)??throw new InvalidDataException("物品图格式异常。"));
    }

    private async Task<Image> Indexed(string url,CancellationToken ct)
    {
        Task<Image> task;
        lock(indexed)
        {
            if(!indexed.TryGetValue(url,out task!))
            {
                task=Task.Run(async()=>{
                    string key=Digest(Encoding.UTF8.GetBytes("index-v1\0"+url));
                    if(store.Load(key) is {} saved)return saved;
                    var image=await Download(url,ct).ConfigureAwait(false);
                    store.Save(key,image);
                    return image;
                },ct);
                indexed.Add(url,task);
            }
        }
        try{return await task.ConfigureAwait(false);}
        finally
        {
            lock(indexed)if(indexed.GetValueOrDefault(url)==task)indexed.Remove(url);
        }
    }

    private static bool Recoverable(Exception e)=>e is IOException or InvalidDataException or HttpRequestException or
        OperationCanceledException or TimeoutException or UnauthorizedAccessException;

    private async Task Worker(CancellationToken ct)
    {
        while(true)
        {
            await jobs.WaitAsync(ct).ConfigureAwait(false);
            Query q;
            long started;
            lock(gate)
            {
                if(disposed)return;
                started=connection;
                q=waiting.Last!.Value;
                waiting.RemoveLast();
                queued[q]=null;
            }
            Image? image=null;
            bool fromIndex=false,transient=true;
            int delay=5000;
            try
            {
                if(q.Source!=null)
                {
                    try
                    {
                        image=await Indexed(q.Source,ct).ConfigureAwait(false);
                        fromIndex=true;
                    }
                    catch(Exception e) when(Recoverable(e)){ct.ThrowIfCancellationRequested();}
                }
                if(image==null&&q.Searchable)
                {
                    string key=q.Key;
                    image=store.Load(key);
                    if(image==null)
                    {
                        var directory=await DirectoryFor(q.Game,ct).ConfigureAwait(false);
                        if(directory.Lookup(q.Item,q.Name,q.Category) is {} url&&url!=q.Source)
                        {
                            image=await Download(url,ct).ConfigureAwait(false);
                            store.Save(key,image);
                        }
                        else if(q.Source==null)
                        {
                            transient=directory.Partial;
                            delay=directory.Partial?30000:3600000;
                        }
                    }
                }
            }
            catch(Exception e) when(Recoverable(e)){ }
            ct.ThrowIfCancellationRequested();
            lock(gate)
            {
                if(disposed)return;
                queued.Remove(q);
                if(image==null)
                {
                    if(!transient||started==connection)
                    {
                        Defer(q,delay,transient);
                        continue;
                    }
                    // Reconnect raced the old transfer. A visible portrait gets
                    // one new lookup, while a second failure enters cooldown.
                    hits.Remove(q);
                }
                else
                {
                    string file=image.File;
                    if(fromIndex)
                    {
                        verifiedSources[q.Source!]=file;
                        if(verifiedSources.Count>MaxFiles)verifiedSources.RemoveAt(0);
                    }
                    hits[q]=file;
                    // A very long ledger may request more than a whole cache on
                    // every redraw. Do not let an eviction immediately trigger itself.
                    if(hits.Count>MaxFiles)Defer(hits.GetAt(0).Key,60000);
                    if(hot.Remove(file,out var previous))bytes-=previous.Length;
                    hot.Add(file,image.Data);bytes+=image.Data.Length;
                    while(bytes>HotBytes||hot.Count>MaxFiles)
                    {
                        bytes-=hot.GetAt(0).Value.Length;hot.RemoveAt(0);
                    }
                }
            }
            if(image==null)ForgetFailedDirectories();
            try{if(!disposed)ready();}catch(Exception){/* UI teardown must not stop the other downloads. */}
        }
    }

    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;
            disposed=true;hot.Clear();hits.Clear();verifiedSources.Clear();queued.Clear();retry.Clear();waiting.Clear();
        }
        _=Finish();
    }

    private async Task Finish()
    {
        try
        {
            await stop.CancelAsync().ConfigureAwait(false);
            if(workers!=null)await workers.ConfigureAwait(false);
        }
        catch(OperationCanceledException){ }
        finally
        {
            lock(directories)directories.Clear();
            network.Dispose();stop.Dispose();slots.Dispose();jobs.Dispose();
        }
    }

    // One atomic image per lookup, with full SHA-256 digests of the lookup and
    // the image in the file name. No search text, URL, account or sidecar index.
    private sealed class Store(string folder)
    {
        private const int Limit=256*1024*1024,MaxImage=3*1024*1024;
        private sealed record Entry(string Path,long Size,DateTime Stamp);
        private readonly Dictionary<string,Entry> files=new(StringComparer.Ordinal);
        private long total;
        private static bool Safe(FileSystemInfo entry)=>(entry.Attributes&FileAttributes.ReparsePoint)==0;
        private static bool DiskError(Exception e)=>e is IOException or UnauthorizedAccessException or NotSupportedException;
        private static bool Hex(string s)=>s.Length==64&&s.All(char.IsAsciiHexDigitLower);
        private bool Available(bool create)
        {
            var dir=new DirectoryInfo(folder);
            if(dir.Parent is not {} parent||parent.Exists&&!Safe(parent))return false;
            if(!dir.Exists&&create)dir.Create();
            return dir.Exists&&Safe(dir);
        }
        internal void Open(CancellationToken ct)
        {
            try
            {
                if(!Available(false))return;
                foreach(var info in new DirectoryInfo(folder).EnumerateFiles())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var parts=info.Name.Split('.');
                        if(parts is [_, "tmp"]&&Guid.TryParseExact(parts[0],"N",out _)&&Safe(info))
                        {
                            try{info.Delete();}catch(Exception e) when(DiskError(e)){ }
                            continue;
                        }
                        if(parts.Length!=3||!Hex(parts[0])||!Hex(parts[1])||
                            parts[2] is not ("png" or "jpg" or "webp")||!Safe(info))continue;
                        if(info.Length is <12 or >MaxImage||files.ContainsKey(parts[0])){info.Delete();continue;}
                        Reserve(info.Length);
                        files.Add(parts[0],new(info.FullName,info.Length,info.LastWriteTimeUtc));total+=info.Length;
                    }
                    catch(Exception e) when(DiskError(e))
                    {
                        // A single locked or read-only damaged file must not hide later cached images.
                    }
                }
            }
            catch(Exception e) when(DiskError(e)){ }
        }
        private void Remove(string key)
        {
            var entry=files[key];
            File.Delete(entry.Path);total-=entry.Size;files.Remove(key);
        }
        private void Reserve(long size)
        {
            while(files.Count>=MaxFiles||total+size>Limit)
                Remove(files.MinBy(pair=>pair.Value.Stamp).Key);
        }
        internal Image? Load(string key)
        {
            lock(files)
            {
                try
                {
                    if(!files.TryGetValue(key,out var entry)||!Available(false)||!Safe(new FileInfo(entry.Path)))return null;
                    using var source=new FileStream(entry.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    if(source.Length!=entry.Size||source.Length is <12 or >MaxImage)return null;
                    var data=new byte[(int)source.Length];source.ReadExactly(data);
                    if(ArtworkNetwork.Extension(data) is not {} ext)return null;
                    var image=new Image(data,ext);
                    if(Path.GetFileName(entry.Path)!=key+"."+image.Hash+"."+ext)return null;
                    files[key]=entry with{Stamp=DateTime.UtcNow};
                    return image;
                }
                catch(Exception e) when(DiskError(e)){return null;}
            }
        }
        internal void Save(string key,Image image)
        {
            lock(files)
            {
                try
                {
                    if(!Available(true))return;
                    string file=Path.Combine(folder,key+"."+image.Hash+"."+image.Extension);
                    if(files.ContainsKey(key))Remove(key);
                    Reserve(image.Data.Length);
                    string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
                    var sink=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    try
                    {
                        using(sink)sink.Write(image.Data);
                        File.Move(temp,file);
                        files.Add(key,new(file,image.Data.Length,DateTime.UtcNow));total+=image.Data.Length;
                    }
                    finally{File.Delete(temp);}
                }
                catch(Exception e) when(DiskError(e)){/* A read-only cache can still serve this session. */}
            }
        }
    }
}
