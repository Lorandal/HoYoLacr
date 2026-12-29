using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace Lacr;

// Only public release metadata, never account or game data, crosses this boundary.
// All state transitions return to the owning UI context.
internal sealed class LauncherUpdates : IDisposable
{
    private readonly Action<object> send;
    private readonly Action<ResourcePack> attach;
    private readonly Func<bool> canRestart;
    private readonly Action exit;
    private readonly string root,sourceFile,resources,downloads;
    private readonly Version installed;
    private readonly ReleaseFeed feed;
    private readonly FontOrigin fontOrigin;
    private readonly Action artworkReady;
    private ResourceCatalog? catalog;
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? transfer;
    private Task<ReleaseIndex>? latest;
    private ReleaseIndex? update;
    private ResourcePack? pinned;
    private string stage="idle",source="gitlab",resource="waiting",message="";
    private string? installer;
    private int progress;
    private bool started,checking,preparing,installing,disposed;

    internal LauncherUpdates(string root,Version installed,Action<object> send,Action<ResourcePack> attach,
        Func<bool> canRestart,Action exit,ReleaseFeed? client=null,FontOrigin? origin=null,Action? artworkReady=null)
    {
        this.root=root;
        this.installed=installed;
        this.send=send;
        this.attach=attach;
        this.canRestart=canRestart;
        this.exit=exit;
        sourceFile=Path.Combine(root,"update-source.txt");
        downloads=Path.Combine(root,"Updates");
        resources=Path.Combine(root,"Resources");
        feed=client??new();
        fontOrigin=origin??new();
        this.artworkReady=artworkReady??(()=>{});
        try
        {
            if(new FileInfo(sourceFile) is {Exists:true,Length:6} file &&
               !file.Attributes.HasFlag(FileAttributes.ReparsePoint)&&File.ReadAllText(sourceFile)=="github")source="github";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }

    private void Notify()
    {
        if(!disposed)send(new {type="appUpdate",source,stage,version=update?.Version??"",
            notes=update?.Notes??"",progress,resources=resource,message});
    }

    // Begin disk validation alongside WebView initialization. No download blocks navigation.
    internal void Warmup()=>_=Prepare(true);
    internal void Start()
    {
        if(started){Notify();return;}
        started=true;
        _=Check();
        if(!preparing&&(pinned==null||catalog==null))_=Prepare();
        else Notify();
    }
    internal void Reconnect()
    {
        if(!started||disposed||installing)return;
        var check=checking||stage=="failed"&&update==null;
        if(check&&!checking)_=Check();
        if(resource=="failed")_=Prepare(refresh:!check);
    }

    internal void Handle(string command)
    {
        if(disposed||!started||installing)return;
        switch(command)
        {
            case "appUpdate:resources" when !preparing&&(pinned==null||catalog==null):_=Prepare(refresh:true);return;
            case "appUpdate:cancel" when transfer!=null:transfer.Cancel();return;
            case "appUpdate:source:gitlab" or "appUpdate:source:github" when !checking && transfer==null:
                SetSource(command["appUpdate:source:".Length..]);return;
            case "appUpdate:check" when !checking && transfer==null && installer==null:_=Check();return;
            case "appUpdate:download" when update!=null&&transfer==null&&!checking&&installer==null:_=Download(update);return;
            case "appUpdate:install" when stage=="ready"&&installer!=null&&update!=null:_=Install(update,installer);return;
        }
        Notify();
    }

    private void SetSource(string value)
    {
        if(value==source){Notify();return;}
        string temp=sourceFile+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            Directory.CreateDirectory(root);
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                file.Write(System.Text.Encoding.ASCII.GetBytes(value));
            File.Move(temp,sourceFile,true);
            source=value;
            message="";
        }
        catch(Exception e) when(e is UnauthorizedAccessException or IOException)
        {
            try{File.Delete(temp);}catch{}
            message="更新源未保存，请检查磁盘空间或目录权限。";Notify();return;
        }
        if(installer==null)_=Check();
        else Notify();
        if(resource=="failed")_=Prepare(refresh:installer!=null);
    }

    private async Task Check()
    {
        if(disposed||checking)return;
        checking=true;
        stage="checking";update=null;message="";progress=0;
        try
        {
            latest=feed.Check(source,lifetime.Token);
            Notify();
            var index=await latest;
            if(new Version(index.Version)>installed){update=index;stage="available";}
            else stage="current";
        }
        catch(Exception e)
        {
            stage="failed";message=Failure(e,"检查更新");
        }
        finally{checking=false;Notify();}
    }

    private async Task Prepare(bool diskOnly=false,bool refresh=false)
    {
        if(disposed||preparing||pinned!=null&&catalog!=null)return;
        preparing=true;
        var ct=lifetime.Token;
        ResourcePack? opened=null;
        string? path=null;
        try
        {
            if(!diskOnly){resource="fetching";Notify();}
            var version=installed.ToString(4);
            if(pinned==null)
            {
                opened=await ResourcePack.Open(resources,ct)??await InstalledFonts(resources,ct);
                ct.ThrowIfCancellationRequested();
                if(opened!=null){attach(opened);pinned=opened;opened=null;}
            }
            if(catalog==null)
            {
                var saved=await Task.Run(()=>ResourceCatalog.Cached(feed,resources,version,ct),ct);
                if(saved!=null)UseCatalog(saved,ct);
            }
            if(!started&&diskOnly&&(catalog==null||pinned==null))return;
            // Share an in-flight check on startup, reconnect and source changes.
            // A manual retry explicitly reads the installed tag again.
            ReleaseIndex? index=null;
            if(!refresh&&(catalog==null||pinned==null)&&latest is {IsFaulted:false,IsCanceled:false} task)
            {
                try{index=await task;}catch(Exception) when(!ct.IsCancellationRequested){}
            }
            if(catalog==null||refresh||pinned==null&&index?.Version==version&&
                (index.Resources.Sha256!=catalog.Digest||index.Backup!=catalog.Backup))
            {
                resource="fetching";Notify();
                if(index?.Version!=version)
                {
                    try{index=await feed.Read(version,source,ct);}
                    catch(System.Net.Http.HttpRequestException) when(catalog!=null){index=null;}
                }
                if(index!=null&&(catalog?.Digest!=index.Resources.Sha256||catalog.Backup!=index.Backup))
                {
                    path=await feed.Download(index.Resources,source,downloads,null,ct);
                    var current=await Task.Run(()=>ResourceCatalog.Read(feed,index,path,resources,ct),ct);
                    UseCatalog(current,ct);
                }
            }
            if(pinned==null)
            {
                resource="fetching";Notify();
                var current=catalog!;
                try { opened=await ResourcePack.Deploy(resources,(name,stream,token)=>current.Fetch(fontOrigin,name,stream,token),ct); }
                catch(Exception e) when(!ct.IsCancellationRequested&&current.Backup!=null&&
                    e is System.Net.Http.HttpRequestException or InvalidDataException or OperationCanceledException)
                {
                    opened=await RecoverFonts(current.Backup,ct);
                }
                ct.ThrowIfCancellationRequested();
                attach(opened);
                pinned=opened;
                opened=null;
            }
            resource="ready";
        }
        catch(Exception){resource="failed";}
        finally
        {
            opened?.Dispose();
            if(path!=null)Discard(path);
            preparing=false;
            Notify();
        }
    }

    private static async Task<ResourcePack?> InstalledFonts(string root,CancellationToken ct)
    {
        // The optional, fully installable edition ships the original two fonts.
        // Never open arbitrary files from a web message or accept an unverified local copy.
        var folder=new DirectoryInfo(Path.Combine(AppContext.BaseDirectory,"Fonts"));
        if(!folder.Exists||folder.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
        try
        {
            return await ResourcePack.Deploy(root,async (name,target,token)=>{
                var file=new FileInfo(Path.Combine(folder.FullName,name));
                if(!file.Exists||file.Attributes.HasFlag(FileAttributes.ReparsePoint)||
                   file.Length!=ResourceIdentity.Files.Single(f=>f.Name==name).Size)throw new InvalidDataException();
                await using var input=file.OpenRead();
                await input.CopyToAsync(target,token);
            },ct);
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException){return null;}
    }

    // The backup is a normal, signed installation package. Treat it strictly as
    // data here. Only the two separately pinned, unmodified fonts may be read.
    private async Task<ResourcePack> RecoverFonts(FontBackup backup,CancellationToken ct)
    {
        var path=await feed.Download(backup.Package,source,downloads,null,ct);
        try
        {
            using var file=await VerifyInstaller(path,backup.Package,ct);
            return await ResourcePack.Deploy(resources,(name,target,token)=>CopyFont(file,backup,name,target,token),ct);
        }
        finally{Discard(path);}
    }

    internal static async Task CopyFont(FileStream file,FontBackup backup,string name,Stream target,CancellationToken ct)
    {
        long pos=name switch
        {
            "MiSansVF.ttf"=>backup.Vf,
            "MiSansL3.otf"=>backup.L3,
            _=>throw new InvalidDataException()
        };
        var font=ResourceIdentity.Files.Single(f=>f.Name==name);
        if(pos<1024||pos>file.Length-font.Size||file.Length!=backup.Package.Size)throw new InvalidDataException();
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long left=font.Size;
        byte[] buffer=new byte[65536];
        while(left>0)
        {
            int read=await RandomAccess.ReadAsync(file.SafeFileHandle,buffer.AsMemory(0,(int)Math.Min(buffer.Length,left)),pos,ct);
            if(read<=0)throw new EndOfStreamException();
            pos+=read;left-=read;
            hash.AppendData(buffer,0,read);
            await target.WriteAsync(buffer.AsMemory(0,read),ct);
        }
        if(!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(),Convert.FromHexString(font.Sha256)))
            throw new InvalidDataException();
    }

    private void UseCatalog(ResourceCatalog incoming,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Artwork.Shared.AttachSources(incoming.Images);
        catalog=incoming;
        artworkReady();
    }

    private async Task Download(ReleaseIndex candidate)
    {
        var file=candidate.Setup;
        using var session=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        transfer=session;
        stage="fetching";progress=0;message="";Notify();
        string? path=null;
        try
        {
            var report=new Progress<long>(bytes=>{
                if(disposed||transfer!=session||session.IsCancellationRequested)return;
                int percent=(int)Math.Clamp(bytes*100/file.Size,0,99);
                if(progress!=percent){progress=percent;Notify();}
            });
            path=await feed.Download(file,source,downloads,report,session.Token);
            session.Token.ThrowIfCancellationRequested();
            installer=path;path=null;
            progress=100;stage="ready";
        }
        catch(OperationCanceledException) when(session.IsCancellationRequested)
        {stage="available";progress=0;}
        catch(Exception e){stage="failed";message=Failure(e,"下载更新");}
        finally
        {
            if(path!=null)Discard(path);
            transfer=null;Notify();
        }
    }

    private async Task Install(ReleaseIndex candidate,string path)
    {
        installing=true;
        message="";
        try
        {
            if(!canRestart()){message="请先完成或取消当前操作，再安装更新。";return;}
            using var locked=await VerifyInstaller(path,candidate.Setup,lifetime.Token);
            if(disposed)return;
            if(!canRestart()){message="请先完成或取消当前操作，再安装更新。";return;}
            var start=new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)!};
            start.ArgumentList.Add("/LACRUPDATE");
            start.Environment["LACR_UPDATE_SOURCE"]=Environment.ProcessPath!;
            using var process=Process.Start(start)??throw new IOException();
            installer=null;
            exit();
        }
        catch(Exception e)
        {
            if(e is InvalidDataException or FileNotFoundException or CryptographicException)
            {
                installer=null;stage="failed";
                message="安装包校验未通过，请重新下载。";
            }
            else message="未能打开安装程序，请检查系统提示后重试。";
        }
        finally{installing=false;Notify();}
    }

    // Keep the file locked from the final signed-manifest digest check through CreateProcess.
    internal static async Task<FileStream> VerifyInstaller(string path,ReleaseFile file,CancellationToken ct)
    {
        var info=new FileInfo(path);
        if(info.Name!=file.Name||info.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        for(var d=info.Directory;d!=null;d=d.Parent)
            if(d.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
        try
        {
            if(stream.Length!=file.Size||
               !Convert.ToHexString(await SHA256.HashDataAsync(stream,ct)).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            SetupIdentity.Check(stream);
            ct.ThrowIfCancellationRequested();
            return stream;
        }
        catch{stream.Dispose();throw;}
    }

    private static string Failure(Exception error,string action)=>error switch
    {
        InvalidDataException or CryptographicException=>"更新校验未通过，已停止。请稍后重试。",
        IOException or UnauthorizedAccessException=>"无法保存文件，请检查可用空间和目录权限。",
        _=>action+"失败，请检查网络或切换更新源。"
    };

    private static void Discard(string path)
    {
        // Only a file just returned by this instance in a fresh, dedicated download directory.
        try{File.Delete(path);Directory.Delete(Path.GetDirectoryName(path)!,false);}catch{}
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        lifetime.Cancel();
        feed.Dispose();
        fontOrigin.Dispose();
        pinned?.Dispose();
        if(installer!=null&&!installing)Discard(installer);
        lifetime.Dispose();
    }
}
