using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows.Threading;

namespace Lacr;

internal sealed partial class LaunchWindow
{
    private LauncherUpdates? updates;
    private ResourcePack? activePack;
    private ArtworkCache? newArt;
    private readonly DispatcherTimer artTimer=new(){Interval=TimeSpan.FromMilliseconds(140)};
    private readonly DispatcherTimer updateTimer=new(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(30)};
    private int artSignal;
    private bool listening;

    private void InitializeUpdates()
    {
        var installed=typeof(LaunchWindow).Assembly.GetName().Version!;
        updates=new(preferencesRoot,installed,Reply,ApplyPack,
            ()=>!closed&&!failed&&ready&&notifyExportBusy==null&&!screenshotDialog&&
                !ledger.HasUnfinishedWork&&!nativeBusy&&deferredAction==null&&!community.HasUnfinishedWork,Close,
            artworkReady:ArtworkReady,systemFonts:Fonts.HasCompleteSystemMiSans);
        artTimer.Tick+=(_,_)=>{
            artTimer.Stop();
            Interlocked.Exchange(ref artSignal,0);
            if(!closed)Reply(new{type="artworkReady"});
        };
        updates.Warmup();
        updateTimer.Tick+=(_,_)=>updates?.Poll();
        Activated+=(_,_)=>updates?.Poll(foreground:true);
        _=PrepareArtwork();
        try{NetworkChange.NetworkAvailabilityChanged+=NetworkAvailable;listening=true;}
        catch(Exception){/* Manual retry remains available in Settings. */}
    }

    private async Task PrepareArtwork()
    {
        try
        {
            var artwork=await Task.Run(()=>Artwork.Shared);
            if(closed)return;
            newArt=new ArtworkCache(preferencesRoot,ArtworkReady);
            artwork.Supplement=newArt.Lookup;
            artwork.CachedImage=newArt.Read;
            ArtworkReady();
        }
        catch(Exception){/* A failed cache must not prevent startup or local record management. */}
    }

    private void StartUpdates()
    {
        updates?.Start();
        updateTimer.Start();
        ArtworkReady();
        if(activePack!=null)RefreshResources();
    }
    private void HandleAppUpdate(string message)=>updates?.Handle(message);

    private void ApplyPack(ResourcePack pack)
    {
        activePack=pack;
        Fonts.SetVerified(pack.VfPath,pack.L3Path);
        if(content!=null)content.Pack=pack;
        if(ready)RefreshResources();
    }

    private async void RefreshResources()
    {
        if(closed||failed||!ready)return;
        ArtworkReady();
        try{await view.CoreWebView2.ExecuteScriptAsync(Fonts.RefreshScript);}
        catch(Exception){/* A closing or navigating WebView will pick up the verified stylesheet on the next load. */}
    }

    private void ArtworkReady()
    {
        if(Interlocked.Exchange(ref artSignal,1)!=0||Dispatcher.HasShutdownStarted)return;
        _=Dispatcher.InvokeAsync(()=>{if(!closed)artTimer.Start();},DispatcherPriority.Background);
    }

    private void NetworkAvailable(object? sender,NetworkAvailabilityEventArgs e)
    {
        if(e.IsAvailable&&!Dispatcher.HasShutdownStarted)
            _=Dispatcher.InvokeAsync(()=>{if(!closed){updates?.Reconnect();newArt?.Reconnect();}},DispatcherPriority.Background);
    }

    private void CloseUpdates()
    {
        if(listening)NetworkChange.NetworkAvailabilityChanged-=NetworkAvailable;
        artTimer.Stop();
        updateTimer.Stop();
        newArt?.Dispose();
        updates?.Dispose();
    }

    // Only public item descriptors are accepted. This route cannot read a book,
    // modify the pending import or accept a file name or address from the page.
    private bool HandleArtwork(string raw)
    {
        if(raw.Length>118000||!raw.Contains("\"artworkLookup\"",StringComparison.Ordinal))return false;
        try
        {
            using var doc=JsonDocument.Parse(raw,new JsonDocumentOptions{MaxDepth=4,AllowDuplicateProperties=false});
            var entry=doc.RootElement;
            if(entry.GetProperty("type").GetString()!="artworkLookup")return false;
            if(entry.GetPropertyCount()!=4||!entry.GetProperty("serial").TryGetInt32(out int serial)||serial<1)return true;
            var game=entry.GetProperty("game").GetString();
            if(game is not ("hk4e" or "hkrpg" or "nap" or "hyg" or "bh3" or "beyond"))return true;
            var items=entry.GetProperty("items");
            if(items.GetArrayLength() is <1 or >48)return true;
            var files=new List<string?>();
            foreach(var item in items.EnumerateArray())
            {
                if(item.GetPropertyCount()!=3||item.GetProperty("name").GetString() is not {Length:<=128} name||
                   item.GetProperty("category").GetString() is not {Length:<=128} category||
                   item.GetProperty("item").GetString() is not {Length:<=128} id)return true;
                files.Add(Artwork.Shared.Lookup(game,new Pull("","","","",name,id,category,"")));
            }
            Reply(new{type="artworkLookup",serial,game,files});
        }
        catch(Exception ex) when(ex is JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException){}
        return true;
    }
}
