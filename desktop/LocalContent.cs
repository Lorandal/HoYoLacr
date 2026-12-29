using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace Lacr;

internal sealed class LocalContent
{
    internal const string Home = "https://lacr.invalid/index.html";
    private static readonly Assembly Assembly = typeof(LocalContent).Assembly;
    private readonly Dictionary<string, string> resources = Assembly.GetManifestResourceNames()
        .Where(s => s.StartsWith("ui/", StringComparison.Ordinal))
        .ToDictionary(s => "/" + s[3..], StringComparer.Ordinal);
    private readonly CoreWebView2Environment environment;
    private readonly byte[] startPage;

    internal int ResourceCount => resources.Count;
    internal IEnumerable<string> ImagePaths => resources.Keys.Where(p => p.StartsWith("/assets/", StringComparison.Ordinal)
        && !p.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) && !p.EndsWith(".otf", StringComparison.OrdinalIgnoreCase) && !p.EndsWith(".webm", StringComparison.OrdinalIgnoreCase));
    internal int Served { get; private set; }
    internal int Denied { get; private set; }
    internal List<string> Missing { get; } = [];

    internal static Stream Open(string name)
    {
        if(name is "Fonts/InterLatin.ttf")
            return System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/"+name)).Stream;
        return Assembly.GetManifestResourceStream(name) ?? throw new InvalidDataException($"缺少内置资源 {name}");
    }

    internal ResourcePack? Pack {get; set;}
    internal GameScreenshots? Screenshots { get; init; }
    internal PublicContent Feeds {get;} = new();
    internal LocalMovies Movies {get;}
    internal WallpaperCache Scenes { get; }

    internal LocalContent(CoreWebView2Environment environment, string folder)
    {
        this.environment = environment;
        // WebView2 and native dialogs read the same WPF resources. Only supplementary text needs the L3 face.
        resources.Add("/assets/InterLatin.ttf","Fonts/InterLatin.ttf");
        resources.Add("/assets/MiSansVF.ttf","Fonts/MiSansVF.ttf");
        resources.Add("/assets/MiSansL3.otf","Fonts/MiSansL3.otf");
        Movies=new(folder);
        Scenes=new(folder);
        using var reader = new StreamReader(Open("ui/index.html"), Encoding.UTF8);
        const string entry = "<script src=\"launcher.js\">";
        string html = reader.ReadToEnd().Replace("</head>",BuildInfo.Meta+"</head>").Replace(" file:", "").Replace("img-src 'self' data:;",
            $"img-src 'self' data: {PublicContent.Cdn} {PublicContent.EventCdn} https://act-upload.mihoyo.com https://act-webstatic.mihoyo.com https://upload-bbs.miyoushe.com https://upload-bbs.mihoyo.com https://fastcdn.mihoyo.com; media-src 'self';");
        if (!html.Contains(entry)) throw new InvalidDataException("启动器入口文件不完整。");
        startPage = Encoding.UTF8.GetBytes(html.Replace(entry, "<script src=\"bridge.js\"></script><script src=\"production.js\"></script><script src=\"public.js\"></script><script src=\"community.js\"></script><script src=\"ledger.js\"></script><script src=\"gift.js\"></script><script src=\"update.js\"></script>" + entry));
    }

    internal void Attach(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += Request;
    }

    // No local path is ever addressable by the page. The current album owns
    // random image ids. Release the UI thread while decoding large thumbnails.
    private readonly SemaphoreSlim imageQueue = new(3, 3);
    private async void ServeScreenshot(CoreWebView2WebResourceRequestedEventArgs e, string id, bool thumb)
    {
        var pending = e.GetDeferral();
        Stream? stream = null;
        try
        {
            await imageQueue.WaitAsync();
            string mime = "";
            try
            {
                stream = await Task.Run(() => Screenshots?.Open(id, thumb, out mime));
            }
            finally { imageQueue.Release(); }
            const string headers = "Cache-Control: private, no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff";
            if (stream == null) e.Response=environment.CreateWebResourceResponse(null,404,"Not Found",headers);
            else
            {
                e.Response=environment.CreateWebResourceResponse(stream,200,"OK",
                    $"{headers}\r\nContent-Type: {mime}\r\nContent-Length: {stream.Length}");
                stream=null; // WebView consumes the stream after this callback.
                Served++;
            }
        }
        catch (Exception)
        {
            // Closing the host while an image is being decoded invalidates the request.
            try { e.Response=environment.CreateWebResourceResponse(null,404,"Not Found","Cache-Control: no-store"); }
            catch (Exception) { }
        }
        finally
        {
            stream?.Dispose();
            try { pending.Complete(); } catch (Exception) { }
        }
    }

    private void Request(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (e.Request.Method=="GET")
        {
            if(e.ResourceContext is CoreWebView2WebResourceContext.Image or CoreWebView2WebResourceContext.Media
                && Feeds.Available(e.Request.Uri))return;
            if(Movies.Serve(environment,e))return;
            if (e.Request.Uri.StartsWith(WallpaperCache.Origin, StringComparison.Ordinal)
                && e.ResourceContext is CoreWebView2WebResourceContext.Media or CoreWebView2WebResourceContext.Image
                && Scenes.Open(e.Request.Uri) is { } stream)
            {
                string mime=Path.GetExtension(e.Request.Uri) switch
                {
                    ".webm"=>"video/webm", ".webp"=>"image/webp", ".png"=>"image/png", _=>"image/jpeg"
                };
                var sceneHeaders=$"Content-Type: {mime}\r\nContent-Length: {stream.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff";
                e.Response=environment.CreateWebResourceResponse(stream,200,"OK",sceneHeaders);
                return;
            }
        }
        if (e.Request.Method != "GET" || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)
            || uri.Scheme != "https" || uri.Host != "lacr.invalid" || !uri.IsDefaultPort
            || uri.UserInfo.Length != 0)
        {
            Denied++;
            e.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            return;
        }

        if (uri.AbsolutePath.StartsWith("/gallery/", StringComparison.Ordinal))
        {
            if (e.ResourceContext==CoreWebView2WebResourceContext.Image && uri.Query.Length==0 &&
                uri.Fragment.Length==0 && uri.AbsolutePath.Split('/') is ["", "gallery", "thumb" or "image", var id] &&
                id.Length==32 && id.All(char.IsAsciiHexDigitLower))
                ServeScreenshot(e,id,uri.AbsolutePath.StartsWith("/gallery/thumb/",StringComparison.Ordinal));
            else
            {
                Denied++;
                e.Response=environment.CreateWebResourceResponse(null,403,"Forbidden","Cache-Control: no-store");
            }
            return;
        }

        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        var art=path.StartsWith(Artwork.Prefix,StringComparison.Ordinal)
            ? Artwork.Shared.Read(path[Artwork.Prefix.Length..]):null;
        if (!resources.TryGetValue(path, out string? name)&&art==null)
        {
            if (path == "/favicon.ico")
            {
                e.Response = environment.CreateWebResourceResponse(null, 204, "No Content", "");
                return;
            }
            if (Missing.Count < 15) Missing.Add(path);
            e.Response = environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }

        string type = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            ".jpg" => "image/jpeg",
            ".webp" => "image/webp",
            ".webm" => "video/webm",
            ".ttf" => "font/ttf",
            ".otf" => "font/otf",
            _ => "application/octet-stream"
        };

        // WebView2 consumes the stream asynchronously after this handler returns.
        Stream body;
        if(art!=null)body=art;
        else if(path=="/index.html")body=new MemoryStream(startPage,false);
        else if(path=="/layout.css")
        {
            using var reader=new StreamReader(Open(name!),Encoding.UTF8);
            body=new MemoryStream(Encoding.UTF8.GetBytes(Fonts.StyleSheet(reader.ReadToEnd())),false);
        }
        else if(name is "Fonts/MiSansVF.ttf" or "Fonts/MiSansL3.otf")
        {
            var file=name=="Fonts/MiSansVF.ttf"?Pack?.VfPath:Pack?.L3Path;
            try
            {
                if(file==null)throw new FileNotFoundException();
                body=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {
                e.Response=environment.CreateWebResourceResponse(null,404,"Not Found","Cache-Control: no-store");
                return;
            }
        }
        else body=Open(name!);
        string policy=art==null?"no-store":"private, max-age=31536000, immutable";
        string headers = $"Content-Type: {type}\r\nCache-Control: {policy}\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer";
        if (type == "video/webm") headers += $"\r\nContent-Length: {body.Length}";
        e.Response = environment.CreateWebResourceResponse(body, 200, "OK", headers);
        Served++;
    }
}
