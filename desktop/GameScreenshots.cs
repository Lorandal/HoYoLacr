using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Lacr;

// The host obtains the EXE from the verified installation service. No path,
// filename, output directory or shell command is accepted from the WebView.
internal sealed class GameScreenshots
{
    private const long MaxBytes=96L*1024*1024;
    private const int ThumbEdge=640;
    internal const int MaxItems=30000;
    private readonly object sync=new();
    private long generation;
    private string key="",folder="";
    private Dictionary<string,Entry> ids=new(StringComparer.Ordinal);
    private sealed record Entry(string Id,string Name,string Mime,long Bytes,long Written,uint Volume,ulong Index);
    private sealed record PreviousScan(string Game,string Folder,Dictionary<string,Entry> Entries);
    private PreviousScan? previous;
    private static readonly SemaphoreSlim Decoders=new(2);

    internal GameScreenshots(){}

    // BY_HANDLE_FILE_INFORMATION. A fresh handle is checked before every use,
    // including exports and Explorer selection, even when an ID is still valid.
    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WrittenLow,WrittenHigh;
        public uint Volume,LengthHigh,LengthLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Info info);

    // Official CN getGameConfigs -> launch_configs[].game_screenshot_dir.
    // Only these fixed relative names are joined with a verified installation.
    internal static string? RelativeFolder(string game)=>game switch
    {
        "hk4e" or "nap" or "bh3"=>"ScreenShot",
        "hkrpg"=>@"StarRail_Data\ScreenShots",
        "hyg"=>"PhotoAlbum",
        _=>null
    };

    private static bool LocalSyntax(string path)
    {
        if(path is not {Length:>=3 and <=900}||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!='\\'||
            path.AsSpan(2).Contains(':')||path.Contains('/')||path!=Path.GetFullPath(path))return false;
        if(path.Length>3&&path[3..].Split('\\').Any(s=>s.Length==0||s.EndsWith(' ')||s.EndsWith('.')||
            s.Any(char.IsControl)||s.IndexOfAny(Path.GetInvalidFileNameChars())>=0))return false;
        return true;
    }
    private static bool ValidFolder(string path)=>LocalSyntax(path)&&RegisteredInstallations.OrdinaryFolder(path);

    private static bool Within(string path,string root)=>root.Length>3&&
        (path.Equals(root,StringComparison.OrdinalIgnoreCase)||path.StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase));

    // Only the host's native folder picker (or the previously approved value)
    // may supply this path. Never treat a WebView message as a folder name.
    private bool DedicatedFolder(string path)
    {
        if(!LocalSyntax(path)||path.Length<=3)return false;
        static string Known(Environment.SpecialFolder key)=>
            Environment.GetFolderPath(key,Environment.SpecialFolderOption.DoNotVerify);
        foreach(var blocked in new[]{
            Environment.SpecialFolder.Windows,Environment.SpecialFolder.System,Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.CommonApplicationData,Environment.SpecialFolder.CommonPrograms,
            Environment.SpecialFolder.CommonStartup,Environment.SpecialFolder.Startup})
            if(Within(path,Known(blocked)))return false;
        foreach(var broad in new[]{
            Environment.SpecialFolder.UserProfile,Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.Personal,
            Environment.SpecialFolder.MyPictures,Environment.SpecialFolder.MyMusic,Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.CommonDesktopDirectory,Environment.SpecialFolder.CommonDocuments,
            Environment.SpecialFolder.CommonPictures,Environment.SpecialFolder.CommonMusic,Environment.SpecialFolder.CommonVideos})
            if(path.Equals(Known(broad),StringComparison.OrdinalIgnoreCase))return false;
        var parts=path[3..].Split('\\');
        if(parts[0].Equals("Users",StringComparison.OrdinalIgnoreCase)&&parts.Length<=2)return false;
        if(parts.Any(part=>part.StartsWith('.')||part.StartsWith('$')||
            part.Equals("AppData",StringComparison.OrdinalIgnoreCase)||
            part.Equals("System Volume Information",StringComparison.OrdinalIgnoreCase)))return false;
        if(parts[0].ToUpperInvariant() is "WINDOWS" or "PROGRAM FILES" or "PROGRAM FILES (X86)" or "PROGRAMDATA" or "RECOVERY")return false;
        if(parts[^1].ToUpperInvariant() is "DOWNLOADS" or "DESKTOP" or "DOCUMENTS" or "PICTURES" or "MUSIC" or "VIDEOS")return false;
        if(!RegisteredInstallations.OrdinaryFolder(path))return false;
        return (File.GetAttributes(path)&(FileAttributes.Hidden|FileAttributes.System|FileAttributes.Offline))==0;
    }
    internal bool CanSelectFolder(string path)
    {
        try{return !string.IsNullOrEmpty(path)&&!path.Contains('/')&&DedicatedFolder(Path.TrimEndingDirectorySeparator(path));}
        catch(Exception ex)when(Unavailable(ex)){return false;}
    }

    private static bool SafeName(string name)=>name.Length is >0 and <=240 &&
        name==Path.GetFileName(name)&&name.IndexOfAny(Path.GetInvalidFileNameChars())<0&&
        !name.Any(c=>char.IsControl(c)||c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069');

    // Ask only for metadata. Do not read image pixels or follow a replaced
    // directory entry while indexing a large folder.
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,
        uint disposition,uint attributes,IntPtr template);

    private static Entry Metadata(SafeFileHandle handle,string name,string id)
    {
        if(handle.IsInvalid||!GetFileInformationByHandle(handle,out var info)||info.Links!=1||
            ((FileAttributes)info.Attributes & (FileAttributes.Directory|FileAttributes.ReparsePoint|
               FileAttributes.Hidden|FileAttributes.System|FileAttributes.Offline))!=0)throw new InvalidDataException();
        long bytes=((long)info.LengthHigh<<32)|info.LengthLow;
        if(bytes is <57 or >MaxBytes)throw new InvalidDataException();
        long written=((long)info.WrittenHigh<<32)|info.WrittenLow;
        _=DateTime.FromFileTimeUtc(written);
        string mime=name.EndsWith(".png",StringComparison.OrdinalIgnoreCase)?"image/png":"image/jpeg";
        return new(id,name,mime,bytes,written,info.Volume,((ulong)info.IndexHigh<<32)|info.IndexLow);
    }

    private static (int Width,int Height) CheckImage(FileStream stream,Entry item)
    {
        if(Metadata(stream.SafeFileHandle,item.Name,item.Id)!=item)throw new InvalidDataException();
        int width,height;
        Span<byte> header=stackalloc byte[24];
        stream.ReadExactly(header);
        stream.Position=0;
        if(item.Mime=="image/png"&&header[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})&&
            header[8..16].SequenceEqual("\0\0\0\rIHDR"u8))
        {
            stream.Seek(-12,SeekOrigin.End);
            Span<byte> end=stackalloc byte[12];
            stream.ReadExactly(end);
            if(!end.SequenceEqual(new byte[]{0,0,0,0,73,69,78,68,174,66,96,130}))throw new InvalidDataException();
            width=BinaryPrimitives.ReadInt32BigEndian(header[16..]);
            height=BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        }
        else if(item.Mime=="image/jpeg"&&header[0]==255&&header[1]==216&&header[2]==255)
        {
            stream.Seek(-2,SeekOrigin.End);
            if(stream.ReadByte()!=255||stream.ReadByte()!=217)throw new InvalidDataException();
            stream.Position=0;
            var jpeg=new JpegBitmapDecoder(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
            var frame=jpeg.Frames[0];
            width=frame.PixelWidth;height=frame.PixelHeight;
        }
        else throw new InvalidDataException();
        if(width<=0||height<=0||width>24000||height>24000||(long)width*height>90000000L)throw new InvalidDataException();
        stream.Position=0;
        return (width,height);
    }

    private static bool Unavailable(Exception ex)=>InstallPolicy.SafeFailure(ex)||ex is FormatException or
        OverflowException or COMException;

    private void Clear()
    {
        generation++;
        key="";folder="";ids=new(StringComparer.Ordinal);
    }
    private PreviousScan? Snapshot(string? game)=>key==game&&ids.Count>0?new(key,folder,ids):null;
    internal void Reset(string? refreshing=null)
    {
        lock(sync)
        {
            previous=Snapshot(refreshing);
            Clear();
        }
    }
    internal bool Contains(string game,string id)
    {
        lock(sync)return key==game&&id is {Length:32}&&ids.ContainsKey(id);
    }

    internal bool ContainsAll(string game,string[] requested)
    {
        Dictionary<string,Entry> snapshot;
        lock(sync){if(key!=game)return false;snapshot=ids;}
        return requested.All(snapshot.ContainsKey);
    }

    internal object Scan(string game,string verifiedExe,CancellationToken ct=default)
        =>ScanCore(game,verifiedExe,null,ct);
    internal object ScanFolder(string game,string userApprovedFolder,CancellationToken ct=default)
        =>ScanCore(game,"",userApprovedFolder??"",ct);

    private static readonly IComparer<Entry> OldestFirst=Comparer<Entry>.Create((a,b)=>
    {
        int time=a.Written.CompareTo(b.Written);
        return time!=0?time:StringComparer.Ordinal.Compare(b.Name,a.Name);
    });

    private object ScanCore(string game,string verifiedExe,string? approved,CancellationToken ct)
    {
        long request;
        PreviousScan? prior;
        lock(sync)
        {
            ct.ThrowIfCancellationRequested();
            prior=previous??Snapshot(game);
            previous=null;
            Clear();
            request=generation;
        }
        ct.ThrowIfCancellationRequested();
        string found="",result="missing";
        var list=new PriorityQueue<Entry,Entry>(OldestFirst);
        bool truncated=false;
        try
        {
            if(Product.Find(game) is {} product&&(approved!=null||RelativeFolder(game)!=null))
            {
                string root;
                if(approved!=null)
                {
                    if(approved.Contains('/'))throw new UnauthorizedAccessException();
                    root=Path.TrimEndingDirectorySeparator(approved);
                    if(!DedicatedFolder(root))throw new UnauthorizedAccessException();
                }
                else
                {
                    if(verifiedExe.Length==0)throw new FileNotFoundException();
                    if(!string.Equals(Path.GetFileName(verifiedExe),product.Exe,StringComparison.OrdinalIgnoreCase)||
                       Path.GetDirectoryName(verifiedExe) is not string dir||InstallPolicy.GameFolder(dir,product) is not string path||
                       verifiedExe!=Path.GetFullPath(verifiedExe)||!ValidFolder(path)||!File.Exists(verifiedExe)||
                       (File.GetAttributes(verifiedExe)&FileAttributes.ReparsePoint)!=0)throw new UnauthorizedAccessException();
                    root=Path.Combine(path,RelativeFolder(game)!);
                }
                if(!ValidFolder(root))throw new UnauthorizedAccessException();
                found=root;
                foreach(var path in Directory.EnumerateFiles(root,"*",SearchOption.TopDirectoryOnly))
                {
                    ct.ThrowIfCancellationRequested();
                    if(Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg"))continue;
                    var name=Path.GetFileName(path);
                    if(!SafeName(name))continue;
                    try
                    {
                        const uint readAttributesOnly=0,shareAll=7,openExisting=3,openReparsePoint=0x00200000;
                        using var handle=CreateFileW(path,readAttributesOnly,shareAll,IntPtr.Zero,openExisting,openReparsePoint,IntPtr.Zero);
                        var entry=Metadata(handle,name,Guid.NewGuid().ToString("N"));
                        if(list.Count<MaxItems)list.Enqueue(entry,entry);
                        else{truncated=true;list.EnqueueDequeue(entry,entry);}
                    }
                    catch(Exception ex)when(Unavailable(ex)){} // busy or out-of-scope entry
                }
                result=list.Count==0?"empty":"ok";
            }
        }
        catch(Exception ex)when(Unavailable(ex))
        {
            found="";list.Clear();
            result=ex switch
            {
                FileNotFoundException when approved==null&&verifiedExe.Length==0=>"uninstalled",
                DirectoryNotFoundException or FileNotFoundException=>"missing",
                _=>"denied"
            };
        }
        ct.ThrowIfCancellationRequested();
        var sorted=list.UnorderedItems.Select(e=>e.Element).OrderDescending(OldestFirst).ToArray();
        var byId=sorted.ToDictionary(e=>e.Id,StringComparer.Ordinal);
        // A refresh revokes old IDs. Only unchanged files can carry a selection to their new ID.
        var previousNames=prior!=null&&prior.Game==game&&prior.Folder==found?
            prior.Entries.Values.ToDictionary(e=>e.Name,StringComparer.Ordinal):null;
        string? PreviousId(Entry item)=>previousNames!=null&&previousNames.TryGetValue(item.Name,out var old)
            &&old==(item with { Id=old.Id })?old.Id:null;
        var items=sorted.Select(e=>new{
            id=e.Id,previous=PreviousId(e),name=e.Name,bytes=e.Bytes,time=new DateTimeOffset(DateTime.FromFileTimeUtc(e.Written)).ToUnixTimeMilliseconds()
        }).ToArray();
        ct.ThrowIfCancellationRequested();
        lock(sync)
        {
            if(request!=generation)throw new OperationCanceledException();
            key=game;folder=found;ids=byId;
        }
        return new{type="gallery",game,page=1,pageSize=items.Length,total=items.Length,pages=1,items,state=result,truncated};
    }

    private (Entry Item,string Path) Resolve(string id)
    {
        string root;
        Entry entry;
        lock(sync)
        {
            if(id is not {Length:32}||!ids.TryGetValue(id,out var value))throw new UnauthorizedAccessException();
            root=folder;entry=value;
        }
        if(!ValidFolder(root))throw new UnauthorizedAccessException();
        return (entry,Path.Combine(root,entry.Name));
    }

    private static FileStream Checked(Entry item,string path,out (int Width,int Height) dimensions)
    {
        var stream=RegisteredInstallations.OpenFile(path,MaxBytes);
        try
        {
            dimensions=CheckImage(stream,item);
            return stream;
        }
        catch {stream.Dispose();throw;}
    }

    // Metadata alone is not permission to copy or reveal a file. Decode in
    // bounded strips before opening any destination or launching Explorer.
    private static FileStream ForTransfer(Entry item,string path)
    {
        FileStream? stream=null;
        try
        {
            stream=Checked(item,path,out var dimensions);
            var frame=BitmapFrame.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
            if(frame.PixelWidth!=dimensions.Width||frame.PixelHeight!=dimensions.Height)throw new InvalidDataException();
            int stride=checked((frame.PixelWidth*frame.Format.BitsPerPixel+7)/8);
            if(stride<=0)throw new InvalidDataException();
            int rows=Math.Min(frame.PixelHeight,Math.Max(1,1048576/stride));
            var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(stride*rows);
            try
            {
                for(int y=0;y<frame.PixelHeight;y+=rows)
                    frame.CopyPixels(new System.Windows.Int32Rect(0,y,frame.PixelWidth,Math.Min(rows,frame.PixelHeight-y)),buffer,stride,0);
            }
            finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
            stream.Position=0;
            var result=stream;
            stream=null;
            return result;
        }
        catch(Exception ex)when(Unavailable(ex)){throw new InvalidDataException();}
        finally{stream?.Dispose();}
    }

    private static MemoryStream Thumbnail(FileStream input,(int Width,int Height) entry)
    {
        var source=new BitmapImage();
        source.BeginInit();
        source.CacheOption=BitmapCacheOption.OnLoad;
        source.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
        source.StreamSource=input;
        int width=entry.Width,height=entry.Height;
        if(width>=height&&width>ThumbEdge)source.DecodePixelWidth=ThumbEdge;
        if(height>width&&height>ThumbEdge)source.DecodePixelHeight=ThumbEdge;
        source.EndInit();
        source.Freeze();
        var result=new MemoryStream();
        var encoder=new JpegBitmapEncoder{QualityLevel=86};
        encoder.Frames.Add(BitmapFrame.Create(source));
        encoder.Save(result);
        result.Position=0;
        return result;
    }

    internal Stream? Open(string id,bool thumbnail,out string mime)
    {
        mime="";
        try
        {
            if(!thumbnail)
            {
                var (item,path)=Resolve(id);
                var original=Checked(item,path,out _);
                mime=item.Mime;
                return original;
            }
            Decoders.Wait();
            try
            {
                var (item,path)=Resolve(id);
                using var stream=Checked(item,path,out var dimensions);
                var result=Thumbnail(stream,dimensions);
                mime="image/jpeg";
                return result;
            }
            finally{Decoders.Release();}
        }
        catch(Exception ex)when(Unavailable(ex)){return null;}
    }

    internal void Export(string id,string userChosenDirectory)
    {
        var (item,path)=Resolve(id);
        using var input=ForTransfer(item,path);
        CopyExport(input,item.Name,item.Bytes,Path.TrimEndingDirectorySeparator(userChosenDirectory));
    }

    private static void CopyExport(Stream input,string imageName,long bytes,string target)
    {
        if(!ValidFolder(target))throw new UnauthorizedAccessException();
        string temporary=Path.Join(target,".lacr-"+Guid.NewGuid().ToString("N")+".tmp");
        var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        try
        {
            using(output)
            {
                if(!WindowsTrust.SamePath(output))throw new UnauthorizedAccessException();
                input.CopyTo(output);
                if(output.Length!=bytes)throw new InvalidDataException();
                output.Flush(true);
                if(!WindowsTrust.SamePath(output))throw new UnauthorizedAccessException();
            }
            if(!ValidFolder(target))throw new UnauthorizedAccessException();
            for(int n=0;n<10000;n++)
            {
                var name=n==0?imageName:$"{Path.GetFileNameWithoutExtension(imageName)} ({n}){Path.GetExtension(imageName)}";
                try{File.Move(temporary,Path.Combine(target,name),overwrite:false);return;}
                catch(IOException ex)when((ex.HResult&0xffff) is 80 or 183){}
            }
            throw new IOException();
        }
        catch
        {
            if(ValidFolder(target))File.Delete(temporary);
            throw;
        }
    }

    private static void Explorer(string path,bool select)
    {
        string executable=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
        using var child=Process.Start(new ProcessStartInfo(executable){UseShellExecute=false,
            Arguments=(select?"/select,":"")+"\""+path+"\""})??throw new IOException();
    }
    internal void Reveal(string id)
    {
        var (item,path)=Resolve(id);
        using var input=ForTransfer(item,path);
        Explorer(path,true);
    }
    internal void OpenFolder(string game)
    {
        string root;
        lock(sync)
        {
            if(key!=game)throw new UnauthorizedAccessException();
            root=folder;
        }
        if(!ValidFolder(root))throw new UnauthorizedAccessException();
        Explorer(root,false);
    }


}

internal sealed record ScreenshotRequest(int Request,string Action,string Game,string[] Ids)
{
    internal static ScreenshotRequest? Parse(string raw)
    {
        if(raw is not {Length:>0 and <=1200000}||raw[0]!='{')return null;
        try
        {
            using var message=JsonDocument.Parse(raw,new JsonDocumentOptions{MaxDepth=3});
            var json=message.RootElement;
            if(json.ValueKind!=JsonValueKind.Object||json.EnumerateObject().Count()!=7||
                !json.TryGetProperty("type",out var kind)||kind.GetString()!="gallery"||
                !json.TryGetProperty("request",out var seq)||!seq.TryGetInt32(out int request)||request<=0||
                !json.TryGetProperty("action",out var verb)||verb.GetString() is not {} action||
                !json.TryGetProperty("game",out var key)||key.GetString() is not {} game||Product.Find(game)==null||
                !json.TryGetProperty("page",out var number)||!number.TryGetInt32(out int page)||page!=1||
                !json.TryGetProperty("confirmed",out var yes)||yes.ValueKind!=JsonValueKind.False||
                !json.TryGetProperty("ids",out var list)||list.ValueKind!=JsonValueKind.Array)return null;
            int count=list.GetArrayLength();
            bool valid=action switch
            {
                "scan" or "close" or "choose" or "reset" or "folder"=>count==0,
                "reveal"=>count==1,
                "export"=>count is >=1 and <=GameScreenshots.MaxItems,
                _=>false
            };
            if(!valid)return null;
            var ids=new string[count];
            var unique=new HashSet<string>(count,StringComparer.Ordinal);
            int index=0;
            foreach(var id in list.EnumerateArray())
            {
                if(id.GetString() is not {Length:32} value||!value.All(char.IsAsciiHexDigitLower)||!unique.Add(value))
                    return null;
                ids[index++]=value;
            }
            return new(request,action,game,ids);
        }
        catch(Exception ex)when(ex is JsonException or InvalidOperationException or ArgumentException){return null;}
    }
}

// Only a native picker can change this per-game preference. All contents are
// treated as untrusted and are revalidated by ScanFolder on every use.
internal static class ScreenshotPreferences
{
    private static readonly UTF8Encoding Utf8=new(false,true);
    private static string Filename(string root,string game)
    {
        if(Product.Find(game)==null||!Path.IsPathFullyQualified(root)||root.Length<=3)
            throw new UnauthorizedAccessException();
        return Path.Join(root,"ScreenshotFolder-"+game+".txt");
    }
    internal static string? Read(string root,string game)
    {
        string filename=Filename(root,game);
        if(!Directory.Exists(root))return null;
        if(!RegisteredInstallations.OrdinaryFolder(root))throw new UnauthorizedAccessException();
        if(!File.Exists(filename))return null;
        using var stream=RegisteredInstallations.OpenFile(filename,4096);
        using var reader=new StreamReader(stream,Utf8,false);
        string path=reader.ReadToEnd();
        return path=="\n"?null:path;
    }
    internal static void Write(string root,string game,string? selected)
    {
        string filename=Filename(root,game);
        if(!Directory.Exists(root))
        {
            if(Path.GetDirectoryName(root) is not {} parent||!RegisteredInstallations.OrdinaryFolder(parent))
                throw new UnauthorizedAccessException();
            Directory.CreateDirectory(root);
        }
        if(!RegisteredInstallations.OrdinaryFolder(root))throw new UnauthorizedAccessException();
        if(File.Exists(filename)&&(File.GetAttributes(filename)&FileAttributes.ReparsePoint)!=0)throw new UnauthorizedAccessException();
        string temp=filename+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            if(!WindowsTrust.SamePath(stream))throw new UnauthorizedAccessException();
            stream.Write(Utf8.GetBytes(selected??"\n"));
        }
        File.Move(temp,filename,true);
    }
}
