using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lacr;

internal sealed partial class LaunchWindow : Window
{
    private readonly string preferencesRoot;
    private readonly GameScreenshots screenshots;
    private readonly GameService games;
    private readonly CommunitySession? session;
    private readonly Community community;
    private readonly Ledger ledger;
    private readonly GiftCodes? gifts;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer runningCheck = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool nativeBusy, checkingProcesses, returnedFromOfficial;
    private (string Command, BetterGiRequest? Link)? deferredAction;
    private Task<string?>? startupLibrary;
    private readonly WebView2 view = new();
    private readonly StackPanel welcome = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock info = new()
    {
        TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 15,
        Foreground = new SolidColorBrush(Color.FromRgb(86, 96, 116)), Margin = new Thickness(0, 24, 0, 0)
    };
    private LocalContent? content;
    private bool ready, closed, failed;
    private WindowState beforeMinimize = WindowState.Normal;

    internal LaunchWindow()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HOYO LACR+");
        preferencesRoot = root;
        gifts=new(root);
        screenshots = new GameScreenshots();
        InitializeBetterGi(root);
        games = new GameService(new RegisteredInstallations(root), new WindowsProgramStarter(),
            graphics: new StarRailSettings(new StarRailRegistry()), frameRoot: root, focusWindow: GameProcesses.TryFocus,
            closeWindow: GameProcesses.TryRequestClose);
        runningCheck.Tick += (_, _) => { if (!nativeBusy) ExecuteGameCommand("poll"); };
        Activated += (_, _) =>
        {
            NotifyFrame(true);
            if (!ready || nativeBusy) return;
            string next = returnedFromOfficial ? "rescan" : "probe";
            returnedFromOfficial = false;
            ExecuteGameCommand(next);
        };
        Deactivated += (_, _) => NotifyFrame(false);
        Title = "HOYO LACR+";
        Background = new SolidColorBrush(Color.FromRgb(243, 244, 246));
        Icon = Bitmap("app.icon", true);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var screen = SystemParameters.WorkArea;
        Width = Math.Floor(Math.Min(1440, screen.Width * .94));
        Height = Math.Floor(Math.Min(850, screen.Height * .94));
        MinWidth = Math.Min(920, Width);
        MinHeight = Math.Min(566, Height);
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0, GlassFrameThickness = BackdropThickness(WindowBounds.CanUseBackdrop),
            ResizeBorderThickness = new Thickness(5), CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });

        var stage = new Grid();
        bool remember=false;
        var dailyConnection=new DailyConnection(
            (run,token)=>DailyLoginWindow.Show(this,run,token,value=>remember=value,session?.SmsSwitch),()=>CommunityFiles.GetClientId(root),
            vault:new AccountVault(root),remember:()=>remember);
        session=new CommunitySession(this,stage,root,Reply,dailyConnection);
        community=new Community(session,root,Reply,new DailyCache(root),dailyConnection);
        var recovery=new WishRecovery(community.WishOwner,
            async (expected,account,history,check,ct)=>{
                if(account)return await dailyConnection.ReadWishes(expected,true,history,check,ct);
                using var temporary=new DailyConnection(async (run,token)=>{
                    try
                    {
                        Reply(new{type="accountDialog",owner="wish",visible=true});
                        return await DailyLoginWindow.Show(this,run,token,wish:true,wishGame:history.RecordKey);
                    }
                    finally{Reply(new{type="accountDialog",owner="wish",visible=false});}
                },()=>CommunityFiles.GetClientId(root));
                return await temporary.ReadWishes(expected,false,history,check,ct);
            },restoring:()=>community.PendingRoleRestore);
        ledger=new Ledger(this,root,games,Reply,recovery);
        welcome.Children.Add(new Image { Source = Bitmap("app.brand"), Width = 326 });
        welcome.Children.Add(info);
        stage.Children.Add(welcome);
        view.Margin = new Thickness(0);
        SourceInitialized += (_, _) =>
        {
            WindowBounds.RespectWorkArea(this);
            WindowBounds.UseNativeTransitions(this);
            BorderResult=WindowBounds.ApplySystemFrame(this);
            UpdateBackdrop();
            SystemParameters.StaticPropertyChanged += BackdropSettingsChanged;
        };
        view.Visibility = Visibility.Hidden;
        stage.Children.Add(view);
        Content = stage;

        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) return;
            beforeMinimize = WindowState;
            view.Margin = WindowBounds.ContentInset(this);
            NotifyWindowState();
        };
        SizeChanged += (_, _) => UpdateMaximizedInset();
        LocationChanged += (_, _) => UpdateMaximizedInset();
        DpiChanged += (_, _) => UpdateMaximizedInset();
        Loaded += Initialize;
        Closing += GuardScreenshotExport;
        Closed += (_, _) =>
        {
            closed = true;
            SystemParameters.StaticPropertyChanged -= BackdropSettingsChanged;
            ready = false;
            runningCheck.Stop();
            deferredAction = null;
            CancelBetterGi();
            lifetime.Cancel();
            CloseScreenshots();
            session?.Dispose();
            dailyConnection?.Dispose();
            gifts?.Dispose();
            CloseUpdates();
            view.Dispose();
        };
    }

    internal bool Backdrop { get; private set; }
    internal void NotifyFrame(bool active)=>Reply(new{type="frame",active,glass=Backdrop});

    private static Thickness BackdropThickness(bool enabled) => enabled ? new Thickness(-1) : new Thickness(0,0,0,1);

    private void SetBackdropThickness(bool enabled)
    {
        var chrome=WindowChrome.GetWindowChrome(this);
        var thickness=BackdropThickness(enabled);
        if(chrome is null || chrome.GlassFrameThickness==thickness)return;
        // WindowChrome is a Freezable. An attached, shared style may be frozen.
        // Change its copy before attaching so WPF only repaints the frame once.
        if(chrome.IsFrozen)
        {
            var copy=(WindowChrome)chrome.CloneCurrentValue();
            copy.GlassFrameThickness=thickness;
            WindowChrome.SetWindowChrome(this,copy);
        }
        else chrome.GlassFrameThickness=thickness;
    }

    private void UpdateBackdrop()
    {
        bool eligible=WindowBounds.CanUseBackdrop;
        SetBackdropThickness(eligible);
        Backdrop=WindowBounds.ApplyBackdrop(this);
        if(eligible!=Backdrop)SetBackdropThickness(Backdrop);
        Background=Backdrop ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(243,244,246));
        view.DefaultBackgroundColor=Backdrop ? System.Drawing.Color.FromArgb(0,0,0,0)
            : System.Drawing.Color.FromArgb(243,244,246);
    }

    private void BackdropSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if(closed || e.PropertyName is not (nameof(SystemParameters.HighContrast) or nameof(SystemParameters.IsRemoteSession)))return;
        // Let WindowChrome finish reacting to the system change before restoring
        // the continuous surface. Focus alone changes the CSS tint, not the HWND.
        Dispatcher.InvokeAsync(()=>{
            if(closed)return;
            UpdateBackdrop();
            NotifyFrame(IsActive);
        },DispatcherPriority.Loaded);
    }

    internal int BorderResult { get; private set; } = -1;

    private void UpdateMaximizedInset()
    {
        if (!closed && WindowState == WindowState.Maximized)
            view.Margin = WindowBounds.ContentInset(this);
    }

    private static BitmapSource Bitmap(string name, bool icon = false)
    {
        using var stream = LocalContent.Open(name);
        var frames = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames;
        var result = icon ? frames.OrderByDescending(frame => frame.PixelWidth).First() : frames[0];
        if (result.CanFreeze) result.Freeze();
        return result;
    }

    internal void BringForward()
    {
        if (closed) return;
        if (WindowState == WindowState.Minimized) WindowState = beforeMinimize;
        Activate();
        if (ready) view.Focus();
    }

    private async void Initialize(object sender, RoutedEventArgs args)
    {
        Loaded -= Initialize;
        try
        {
            InitializeUpdates();
            startupLibrary=Task.Run(()=>games.ExecuteAsync("library",lifetime.Token),lifetime.Token);
            var profile = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HOYO LACR+", "Preview", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(null, profile);
            if (closed) return;
            await view.EnsureCoreWebView2Async(environment);
            if (closed) return;
            view.AllowExternalDrop = false;
            var core = view.CoreWebView2;
            var settings = core.Settings;
            settings.AreHostObjectsAllowed = false;
            settings.AreDevToolsEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsPinchZoomEnabled = false;
            settings.IsNonClientRegionSupportEnabled = true;
            settings.IsWebMessageEnabled = true;
            core.Profile.IsPasswordAutosaveEnabled = false;
            core.Profile.IsGeneralAutofillEnabled = false;
            content = new LocalContent(environment, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HOYO LACR+")) { Screenshots = screenshots };
            content.Pack=activePack;
            content.Attach(core);
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != LocalContent.Home;
            core.NewWindowRequested += OpenLink;
            core.WebMessageReceived += HandleWindowCommand;
            core.NavigationCompleted += PageLoaded;
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    Fail(new InvalidOperationException(e.ProcessFailedKind.ToString()));
            };
            core.Navigate(LocalContent.Home);
        }
        catch (Exception ex) { Fail(ex); }
    }

    private void PageLoaded(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (closed || failed) return;
        if (!e.IsSuccess)
        {
            Fail(new InvalidOperationException(e.WebErrorStatus.ToString()));
            return;
        }
        ready = true;
        welcome.Visibility = Visibility.Collapsed;
        view.Visibility = Visibility.Visible;
        NotifyFrame(IsActive);
        NotifyWindowState();
        ExecuteGameCommand("library");
        ExecuteCommunity("mys:state");
        view.Focus();StartUpdates();
    }

    private void NotifyWindowState()
    {
        if (ready && !closed && !failed)
            view.CoreWebView2.PostWebMessageAsString(WindowState == WindowState.Maximized ? "maximized" : "restored");
    }

    private void HandleWindowCommand(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (closed || !ready || e.Source != LocalContent.Home) return;
        string raw = e.WebMessageAsJson;
        // At most 30,000 opaque ids from the current screenshot selection.
        // Only a validated launch with display settings needs more than 64 characters.
        if (raw.Length <= 1_200_000 && raw.StartsWith('{'))
        {
            Dispatcher.InvokeAsync(() => { if (!closed && !failed && !HandleArtwork(raw)) HandleScreenshots(raw); });
            return;
        }
        if (raw.Length > 96 || !raw.StartsWith('"') ||
            raw.Length > 64 && (!raw.StartsWith("\"play:",StringComparison.Ordinal) || !raw.Contains(":display:",StringComparison.Ordinal))) return;
        string? message = JsonSerializer.Deserialize<string>(raw);
        if (message == null) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (closed) return;
            switch (message)
            {
                case "qr:cancel" or "qr:refresh" or "qr:confirm" or "qr:web":
                    session?.QrCommand(message[3..]);
                    if(message=="qr:cancel")community.CancelLogin();
                    break;
                case "drag":
                    WindowBounds.MoveFromMouse(this);
                    break;
                case "resize": WindowBounds.ResizeFromMouse(this); break;
                case "min": WindowBounds.Minimize(this); break;
                case "max":
                    WindowBounds.ToggleMaximized(this);
                    break;
                case "closeApp":
                    Close();
                    break;
                default:
                    if (message.StartsWith("appUpdate:",StringComparison.Ordinal)){HandleAppUpdate(message);break;}
                    if (Community.Allowed(message)){ExecuteCommunity(message);break;}
                    if (message.StartsWith("ledger:",StringComparison.Ordinal)||message.StartsWith("wishImport:",StringComparison.Ordinal)){ExecuteLedger(message);break;}
                    if (HandlePublic(message)) break;
                    if (message.StartsWith("zzzLink:", StringComparison.Ordinal))
                    { HandleZzzLink(message); break; }
                    if (HandleBetterGi(message)) break;
                    if (GameService.CloseTarget(message) is { } target) { HandleCloseGame(target.Key, message); break; }
                    if (GameService.Allowed(message)) ExecuteGameCommand(message);
                    break;
            }
        });
    }

    private async void HandleCloseGame(string key, string command)
    {
        // Never queue a close behind a probe that might replace the tracked owner.
        if (nativeBusy || closed || failed) { Reply(new { type = "busy" }); return; }
        nativeBusy = true;
        try
        {
            var action = $"navigator.userActivation.isActive && state.g==='{key}' && panel==='options' && " +
                $"!!layer.querySelector('[data-do=\"closeGame:{key}\"]:disabled')";
            if (await view.CoreWebView2.ExecuteScriptAsync(action) != "true" || closed || failed)
            { Reply(new { type = "busy" }); return; }
        }
        catch (Exception) { Reply(new { type = "serviceError" }); return; }
        finally { nativeBusy = false; }
        ExecuteGameCommand(command);
    }

    private async void ExecuteLedger(string command)
    {
        try
        {
            if(command=="ledger:cancel"){ledger.Cancel();return;}
            if(command.StartsWith("wishImport:",StringComparison.Ordinal))
            {
                if(await ledger.ImportChoices(command,lifetime.Token) is {} menu)Reply(menu);
                return;
            }
            var reply=await ledger.Run(command,lifetime.Token);
            if(!closed&&ready&&!failed)view.CoreWebView2.PostWebMessageAsJson(reply);
        }
        catch(Exception)
        {
            if(command.Split(':') is ["wishImport",var key,var counter])
            {
                if(OfficialHistory.Supported(key)&&int.TryParse(counter,out int serial)&&serial>0)
                    Reply(new{type="wishImport",key,serial,qr=false,account=false,id=""});
            }
            else Reply(new{type="ledger",result="invalid"});
        }
    }

    private async void ExecuteCommunity(string command)
    {
        if(command is "mys:login" or "mys:loginSms" or "mys:loginWeb" or "mys:out" or "mys:renewAccount"
            or "mys:connectDaily" or "mys:disconnectDaily"||command.StartsWith("mys:select:",StringComparison.Ordinal)
            ||command.StartsWith("mys:connectDaily:",StringComparison.Ordinal))
            ledger.AccountChanging();
        try {await community.Run(command,lifetime.Token);}
        catch(OperationCanceledException)when(closed){}
        catch(Exception)
        {
            Reply(new{type="mys",result="network",busy=false});
        }
    }

    private CancellationTokenSource? changingScene,loadingGallery;
    private readonly HashSet<string> publicRequests=[];
    private bool HandlePublic(string message)
    {
        if (message=="galleryStop") { loadingGallery?.Cancel(); return true; }
        if (message=="wallStop") { changingScene?.Cancel(); return true; }
        string[] parts=message.Split(':');
        if(GiftCodes.Request(parts,out var serial))
        {
            LoadGifts(parts[1],serial,parts.Length==4);
            return true;
        }
        if(parts.Length is <2 or >3||Product.Find(parts[1]) is not {} game)return false;
        if(parts.Length==3)
        {
            if(parts[0] is not ("wall" or "still")||!PublicContent.ValidChoice(parts[2]))return false;
            LoadScene(parts[0],game,parts[2]);
            return true;
        }
        if(parts[0]=="gallery"){LoadGallery(game);return true;}
        if(parts[0] is not ("news" or "events" or "wall" or "still" or "pickWall" or "clearWall"))return false;
        if (parts[0] is "wall" or "still" or "pickWall" or "clearWall") LoadScene(parts[0], game);
        else if(publicRequests.Add(message))LoadPublic(parts[0],game,message);
        return true;
    }

    private async void LoadGifts(string key,int serial,bool refresh)
    {
        if(gifts==null){Reply(new GiftCodes.Reply(key,serial,"offline",0,[]));return;}
        try
        {
            var result=await Task.Run(()=>gifts.Read(key,serial,refresh,lifetime.Token),lifetime.Token);
            Reply(result);
        }
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(Exception){Reply(new GiftCodes.Reply(key,serial,"error",0,[]));}
    }

    private void ReplyScreenshot(string json)
    {
        if (!closed && ready && !failed) view.CoreWebView2.PostWebMessageAsJson(json);
    }

    private void Reply(object value)
    {
        if(!closed&&ready&&!failed)view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(value));
    }

    private async void LoadGallery(Product game)
    {
        if(content==null)return;
        loadingGallery?.Cancel();
        using var change=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        loadingGallery=change;
        var ct=change.Token;
        var scenes=content.Scenes;
        string key=game.Key;
        try
        {
            var choices=await Task.Run(()=>scenes.Choices(game),ct);
            var options=await Task.Run(()=>scenes.Gallery(game,choices,false,ct),ct);
            if(!ct.IsCancellationRequested&&options.Length>0)Reply(new {type="gallery",key,options,loading=true});
            var current=await content.Feeds.Backgrounds(game,ct);
            if(current.Length==0)throw new InvalidDataException();
            var updated=await Task.Run(()=>scenes.Gallery(game,current,true,ct),ct);
            if(!ct.IsCancellationRequested)Reply(new {type="gallery",key,options=updated});
        }
        catch(Exception ex)when(InstallPolicy.SafeFailure(ex)||ex is System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            if(!ct.IsCancellationRequested)Reply(new{type="gallery",key,offline=true});
        }
        finally {if(loadingGallery==change)loadingGallery=null;}
    }

    private async void LoadScene(string action, Product game,string? choice=null)
    {
        if (content == null) return;
        changingScene?.Cancel();
        using var change=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        changingScene=change;
        var ct=change.Token;
        string key=game.Key;
        string type=action=="still"?"wall":action;
        bool motion=action!="still";
        void ShowScene(Edition scene, bool local=false, bool loading=false, bool offline=false, bool cached=false)
        {
            if (ct.IsCancellationRequested || change!=changingScene) return;
            Reply(new { type, key, url=motion?scene.url:null, scene.image, scene.theme, scene.baked, scene.choice, local, loading, offline, cached,
                selected=choice!=null });
        }
        try
        {
            if (action=="pickWall" && !content.Movies.Pick(this,game))
            {
                Reply(new{type,key,cancelled=true});
                return;
            }
            if (action=="clearWall") content.Movies.Clear(game);
            var scenes=content.Scenes;
            var cached=await Task.Run(()=>scenes.Current(game),ct);
            if (choice==null && content.Movies.Url(game) is { } local)
            {
                ShowScene((cached??new()) with { url=local },true);
                return;
            }
            if(choice==null&&cached!=null)ShowScene(cached,cached:true);
            Edition[] choices;
            bool online=true;
            try
            {
                choices=await content.Feeds.Backgrounds(game,ct);
            }
            catch(Exception ex)when(choice!=null&&!ct.IsCancellationRequested&&(InstallPolicy.SafeFailure(ex)||ex is System.Net.Http.HttpRequestException or OperationCanceledException))
            {
                choices=scenes.Choices(game);
                online=false;
            }
            var selected=choice=="auto"?null:choice??cached?.choice;
            var source=choices.FirstOrDefault(b=>b.choice==selected);
            if(source==null)
            {
                if(choice!=null&&choice!="auto"||choices.Length==0)throw new InvalidDataException();
                source=PublicContent.DefaultBackground(choices);
            }
            bool applied=false;
            bool localSelection=choice!=null;
            void Apply(Edition scene,bool loading)
            {
                if(change!=changingScene||ct.IsCancellationRequested)return;
                if(!applied&&localSelection)
                {
                    try{content.Movies.Clear(game);}
                    catch(Exception ex)when(InstallPolicy.SafeFailure(ex)){ShowScene(new Edition(),offline:true);return;}
                }
                applied=true;
                ShowScene(scene,loading:loading);
            }
            var updated=await Task.Run(()=>scenes.Refresh(game,source,motion,poster=>
                Dispatcher.InvokeAsync(()=>Apply(poster,true)),ct,choices,online),ct);
            Apply(updated,false);
        }
        catch (Exception ex) when (InstallPolicy.SafeFailure(ex)||ex is System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            if (!ct.IsCancellationRequested) ShowScene(new Edition(),offline:true);
        }
        finally { if (changingScene==change) changingScene=null; }
    }

    private async void LoadPublic(string type, Product game, string message)
    {
        var key=game.Key;
        try
        {
            if(content==null)
            {
                Reply(new{type,key,offline=true});
                return;
            }
            var feeds=content.Feeds;
            var ct=lifetime.Token;
            switch(type)
            {
                case "news":
                    Reply(new{type,key,feed=await feeds.News(game,ct)});break;
                case "events":
                    var schedule=await feeds.EventSources(game,ct);
                    var events=PublicContent.WithLineups(key,schedule.events,
                        (g,id,n,c)=>Artwork.Shared.Lookup(g,new Pull("","","","",n,id,c,"")));
                    Reply(new{type,key,events,schedule.gameOffline,schedule.communityOffline,schedule.bannersOffline});break;
            }
        }
        catch(Exception ex) when (InstallPolicy.SafeFailure(ex)||ex is System.Net.Http.HttpRequestException or OperationCanceledException)
        { Reply(new{type,key,offline=true}); }
        finally{publicRequests.Remove(message);}
    }

    private async void ExecuteGameCommand(string command, BetterGiRequest? link = null)
    {
        if (closed || !ready || failed) return;
        var core = view.CoreWebView2;
        if (nativeBusy)
        {
            if (command is "poll" or "probe") return;
            if (checkingProcesses && deferredAction == null) deferredAction = (command, link);
            else core.PostWebMessageAsJson("{\"type\":\"busy\"}");
            return;
        }
        nativeBusy = true;
        checkingProcesses = command is "poll" or "probe";
        try
        {
            string? folder = null;
            if (command.StartsWith("chooseFolder:", StringComparison.Ordinal) &&
                GameService.FolderTarget(command) is { } game)
            {
                var picker = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = $"选择《{game.Title}》安装目录（包含 {game.Exe}）",
                    Multiselect = false, AddToRecent = false, DereferenceLinks = false
                };
                if (games.KnownFolder(game) is { } known) picker.InitialDirectory = known;
                if (picker.ShowDialog(this) == true) folder = picker.FolderName;
            }
            var initial=command=="library"?startupLibrary:null;
            if(initial!=null)startupLibrary=null;
            string? reply = await (initial??games.ExecuteAsync(command,lifetime.Token,folder));
            if (closed || failed) return;
            // An unchanged snapshot can still exhaust the final recovery retry.
            if (reply!=null || command=="poll") runningCheck.IsEnabled = games.Tracking;
            if (reply == null)
            {
                if (command is not ("poll" or "probe")) Reply(new { type = "busy" });
                return;
            }
            if (command == "handoff")
                returnedFromOfficial = reply.Contains("\"openedOfficial\"", StringComparison.Ordinal);
            core.PostWebMessageAsJson(reply);
            BetterGiSnapshot(command,reply,link);
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception)
        {
            if (closed) return;
            core.PostWebMessageAsJson("{\"type\":\"serviceError\"}");
        }
        finally
        {
            checkingProcesses = nativeBusy = false;
            if (deferredAction is { } next)
            {
                deferredAction = null;
                ExecuteGameCommand(next.Command, next.Link);
            }
        }
    }

    private void OpenLink(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!e.IsUserInitiated || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var address)
            || address.Scheme != "https" || !address.IsDefaultPort || address.UserInfo.Length != 0
            || (e.Uri != "https://launcher.mihoyo.com/" && e.Uri != "https://www.lelaer.com/uigf.php" &&
                e.Uri != "https://www.bettergi.com/" && !ZzzLink.ReleasePage(e.Uri) &&
                e.Uri != "https://act.mihoyo.com/zzz/event/gacha-record/index.html?game_biz=nap_cn&mhy_auth_required=1&mhy_presentation_style=fullscreen&utm_source=media&utm_medium=mys&utm_campaign=icon" &&
                address.Host is not ("www.miyoushe.com" or "uigf.org") &&
                !PublicContent.HonkaiLink(e.Uri) && !PublicContent.BannerLink(e.Uri))) return;
        try { Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            if (ready && !closed) view.CoreWebView2.PostWebMessageAsString("linkFailed");
        }
    }

    private void Fail(Exception ex)
    {
        if (closed || failed) return;
        failed = true;
        ready = false;
        view.Visibility = Visibility.Collapsed;
        welcome.Visibility = Visibility.Visible;
        info.Text = ex is WebView2RuntimeNotFoundException
            ? "需要 Microsoft Edge WebView2 运行时。请安装后重新打开。"
            : $"界面启动失败，请重新打开。错误代码 0x{ex.HResult:X8}";
        var close = new SurfaceButton { Content = "关闭", Width = 94, Height = 34, Margin = new Thickness(0, 20, 0, 0) };
        close.Click += (_, _) => Close();
        welcome.Children.Add(close);
        close.Focus();
    }
}
