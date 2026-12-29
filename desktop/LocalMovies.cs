using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Lacr;

internal sealed class LocalMovies(string root)
{
    private readonly Dictionary<string,Movie> active = [];
    private readonly record struct Movie(string File,long Bytes,long Modified,string Url);

    private string Setting(Product game) => Path.Combine(root,"Backgrounds",game.Key+".json");
    internal bool Pick(Window window,Product game)
    {
        var picker = new OpenFileDialog { Title = "选择"+game.Title+"的本地背景视频", Multiselect=false,
            CheckFileExists=true, Filter="本地视频|*.webm;*.mp4",AddToRecent=false };
        if(picker.ShowDialog(window)!=true)return false;
        var m=Open(picker.FileName,game);
        if(m==null)throw new InvalidDataException();
        string path=Setting(game);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(m.Value.File));
        File.Move(path+".tmp",path,true);
        active[game.Key]=m.Value;
        return true;
    }

    internal void Clear(Product game)
    {
        var path=Setting(game);
        if(File.Exists(path))File.Delete(path);
        active.Remove(game.Key);
    }

    internal string? Url(Product game)
    {
        try
        {
            var file=Setting(game);
            if(File.Exists(file))
            {
                using var input=RegisteredInstallations.OpenFile(file,8192);
                var value=JsonSerializer.Deserialize<string>(input);
                if(Open(value,game) is {} movie)
                {
                    if(active.TryGetValue(game.Key,out var previous) && previous.File==movie.File &&
                        previous.Bytes==movie.Bytes && previous.Modified==movie.Modified)return previous.Url;
                    active[game.Key]=movie;
                    return movie.Url;
                }
            }
        }
        catch(Exception ex) when(InstallPolicy.SafeFailure(ex)) { }
        // A moved file or unreadable preference must not block the official wallpaper.
        // Keep the user's selection on disk so reconnecting the drive can restore it.
        active.Remove(game.Key);
        return null;
    }

    private static Movie? Open(string? p,Product game)
    {
        if(p==null||!Path.IsPathFullyQualified(p)||p.Length>512||!char.IsAsciiLetter(p[0])||p[1]!=':'||
            p[2]!='\\'||p.AsSpan(2).Contains(':')||!WindowsTrust.IsNativeDrive(p[..3])||
            !string.Equals(Path.GetFullPath(p),p,StringComparison.OrdinalIgnoreCase)||
            Regex.IsMatch(p,@"beta|内测|测试服|[\\/]cbt|保密|先行服|体验服",RegexOptions.IgnoreCase))return null;
        string ext=Path.GetExtension(p).ToLowerInvariant();
        if(ext is not (".mp4" or ".webm"))return null;
        var f=new FileInfo(p);
        if(!f.Exists||f.Length is <32 or >1073741824||f.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
        using var stream=File.OpenRead(p);
        if(!WindowsTrust.SamePath(stream))return null;
        Span<byte> header=stackalloc byte[12];stream.ReadExactly(header);
        if(ext==".mp4"?!header[4..8].SequenceEqual("ftyp"u8):!header[..4].SequenceEqual([(byte)26,(byte)69,(byte)223,(byte)163]))return null;
        return new Movie(p,f.Length,f.LastWriteTimeUtc.Ticks,$"https://lacr.invalid/wall/{game.Key}-{Guid.NewGuid():N}{ext}");
    }

    internal bool Serve(CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if(e.ResourceContext!=CoreWebView2WebResourceContext.Media)return false;
        var m=active.Values.FirstOrDefault(v=>v.Url==e.Request.Uri);
        if(m.File==null)return false;
        try
        {
            var f=new FileInfo(m.File);
            if(!f.Exists||f.LastWriteTimeUtc.Ticks!=m.Modified||f.Length!=m.Bytes)return false;
            string type=m.Url.EndsWith(".webm")?"video/webm":"video/mp4";
            var stream=File.OpenRead(m.File);
            if(!WindowsTrust.SamePath(stream)){stream.Dispose();return false;}
            string headers=$"Content-Type: {type}\r\nContent-Length: {m.Bytes}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff";
            e.Response=env.CreateWebResourceResponse(stream,200,"OK",headers);
            return true;
        }
        catch(Exception ex) when(InstallPolicy.SafeFailure(ex)){return false;}
    }
}
