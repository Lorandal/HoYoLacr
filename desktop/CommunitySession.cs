using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lacr;

internal sealed class CommunitySession(Window owner, Grid stage, string root,Action<object> notify,
    DailyConnection? pc=null) : ICommunityTransport, IUnifiedSession, IDisposable
{
    public string? AccountId=>pc?.AccountId;
    public bool RememberFailed=>pc?.RememberFailed==true;
    public bool HasWebGrant=>pc?.HasWebGrant==true;
    public async Task<JsonElement?> RoleList(CancellationToken ct)=>
        pc?.AccountId==null?null:await pc.Roles(ct);
    internal Action? SmsSwitch { get; private set; }
    public bool LoginRequestedQr { get; private set; }
    public async Task<string> LoginPc(string? expected,CancellationToken ct)
    {
        if(pc==null)return "dailyUnavailable";
        bool change=false;
        // Only a new login can change methods. Renewing an existing grant
        // must keep its account binding and cannot silently switch accounts.
        SmsSwitch=expected==null?()=>change=true:null;
        try
        {
            notify(new{type="accountDialog",visible=true});
            var result=await pc.LoginPc(expected,ct);
            ct.ThrowIfCancellationRequested();
            return change&&result!="dailyConnected"?"switchToSms":result;
        }
        finally{SmsSwitch=null;notify(new{type="accountDialog",visible=false});}
    }
    public void ForgetPc()=>pc?.Forget();
    private CoreWebView2Environment? environment;
    private CoreWebView2Environment? forumEnvironment;
    private WebView2? client,forumClient;
    private bool mainWebCleared;
    private Window? login;
    private PassportQr? qr;
    internal void QrCommand(string command)=>qr?.Command(command);
    private bool disposed;
    private string? current;
    private static readonly Uri Passport=new("https://user.mihoyo.com/");
    private async Task<CoreWebView2Environment> EnvironmentAsync()
    {
        environment??=await CoreWebView2Environment.CreateAsync(null,Path.Combine(root,"MiHoYo","WebView2"));
        ObjectDisposedException.ThrowIf(disposed,this);
        return environment;
    }

    internal static void Secure(WebView2 view)
    {
        view.AllowExternalDrop=false;
        var c=view.CoreWebView2;
        c.Settings.AreDevToolsEnabled=false;
        c.Settings.AreHostObjectsAllowed=false;
        c.Settings.IsWebMessageEnabled=false;
        c.Settings.AreDefaultContextMenusEnabled=false;
        c.Settings.AreBrowserAcceleratorKeysEnabled=false;
        c.Settings.IsStatusBarEnabled=false;
        c.Settings.IsZoomControlEnabled=false;
        c.Profile.IsPasswordAutosaveEnabled=false;
        c.Profile.IsGeneralAutofillEnabled=false;
        c.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        c.DownloadStarting+=(_,e)=>e.Cancel=true;
        c.NewWindowRequested+=(_,e)=>e.Handled=true;
        c.LaunchingExternalUriScheme+=(_,e)=>e.Cancel=true;
    }
    private string ForumFolder=>Path.Combine(root,"MiHoYo","ForumWebView2");
    private async Task<CoreWebView2Environment> ForumEnvironmentAsync()
    {
        forumEnvironment??=await CoreWebView2Environment.CreateAsync(null,ForumFolder);
        ObjectDisposedException.ThrowIf(disposed,this);
        return forumEnvironment;
    }

    private async Task<WebView2> ApiAsync(bool forum=false)
    {
        if((forum?forumClient:client) is {} active)return active;
        var env=forum?await ForumEnvironmentAsync():await EnvironmentAsync();
        var view=new WebView2 { Width=1,Height=1,Visibility=Visibility.Hidden,Focusable=false,IsHitTestVisible=false };
        stage.Children.Insert(0,view);
        try
        {
            await view.EnsureCoreWebView2Async(env);
            ObjectDisposedException.ThrowIf(disposed,this);
            Secure(view);
            view.CoreWebView2.Settings.IsScriptEnabled=false;
            view.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled=false;
            view.CoreWebView2.NavigationStarting+=(_,e)=>e.Cancel=current==null||e.Uri!=current||e.IsRedirected;
            view.CoreWebView2.IsMuted=true;
            if(forum)forumClient=view;else client=view;
            return view;
        }
        catch {stage.Children.Remove(view);view.Dispose();throw;}
    }

    public async Task<bool> Login(CancellationToken ct)
    {
        mainWebCleared=false;
        string decision;
        qr=new PassportQr(owner,stage,EnvironmentAsync,value=>notify(new {type="qr",state=value}));
        try{decision=await qr.Run(ct);}
        finally{qr=null;}
        ct.ThrowIfCancellationRequested();
        if(decision!="web")
        {
            if(decision=="confirm")notify(new {type="qr",state="reading"});
            return decision=="confirm";
        }
        notify(new {type="qr",state="web"});
        return await Portal(false,ct);
    }

    public Task<bool> ConnectForum(CancellationToken ct)=>Portal(true,ct);
    public async Task<bool> LoginSms(CancellationToken ct)
    {
        LoginRequestedQr=false;
        try
        {
            notify(new{type="accountDialog",visible=true});
            return await Portal(false,ct,true);
        }
        finally{notify(new{type="accountDialog",visible=false});}
    }

    // The official form handles the phone, challenge, code and consent. Only
    // observe top-level navigation landmarks, never inspect the login form.
    internal const string PortalState="""
        (()=>{
          if(location.origin!=='https://user.mihoyo.com')return 'pending';
          const shown=node=>node&&node.getClientRects().length>0;
          const user=shown(document.querySelector('.mhy-passport-pc-navbar-user__button'));
          if(user&&(/^#\/(?:home\/account-overview|account|personal)(?:[/?]|$)/.test(location.hash)
            ||shown(document.querySelector('.home-account-overview-personal-information'))))return 'account';
          if(!user&&[...document.querySelectorAll('iframe')].some(node=>{
            if(!shown(node))return false;
            try{const page=new URL(node.src,location.href);
              return page.origin===location.origin&&page.pathname==='/login-platform/index.html';
            }catch{return false;}
          })){
            const notice=document.querySelector('.mhy-passport-message__content');
            return shown(notice)&&notice.textContent?.trim()==='登录状态失效，请重新登录'?'formNotice':'form';
          }
          return 'pending';
        })()
        """;

    private async Task<bool> Portal(bool forum,CancellationToken ct,bool sms=false)
    {
        var decision=new PassportChoice(sms&&(mainWebCleared||
            environment==null&&!Directory.Exists(Path.Combine(root,"MiHoYo","WebView2"))));
        if(!forum)mainWebCleared=false;
        var env=forum?await ForumEnvironmentAsync():await EnvironmentAsync();
        ct.ThrowIfCancellationRequested();
        using var portal=new WebView2();
        const string instructions="user.mihoyo.com";
        var surface=sms?new LoginSurface(owner,true):null;
        var frame=new DockPanel{Background=Brushes.White};
        var top=surface?.Source??new TextBlock{TextWrapping=TextWrapping.Wrap,
            FontSize=14,Margin=new Thickness(22,15,22,14)};
        top.Text=sms?instructions:forum?"正在打开米游社…":"正在打开米哈游通行证…";
        var actions=surface?.Actions??new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(12)};
        var cancel=surface?.Cancel??new SurfaceButton{Content="取消",IsCancel=true,Margin=new Thickness(0,0,10,0)};
        var done=sms?LoginSurface.ActionButton("使用当前网页账号",true):new SurfaceButton{Content=forum?"检查版块":"读取角色",IsEnabled=false,
            Background=new SolidColorBrush(Color.FromRgb(76,103,249)),Foreground=Brushes.White,BorderThickness=new Thickness(0)};
        var change=surface?.Switch;
        var message=new TextBlock{
            Text="正在连接米哈游通行证…",TextAlignment=TextAlignment.Left,HorizontalAlignment=HorizontalAlignment.Center,TextWrapping=TextWrapping.Wrap,
            Margin=new Thickness(16),VerticalAlignment=VerticalAlignment.Center,
            Foreground=new SolidColorBrush(Color.FromRgb(81,94,121))
        };
        if(surface!=null)
        {
            done.IsEnabled=false;done.Visibility=Visibility.Collapsed;
            System.Windows.Input.KeyboardNavigation.SetTabIndex(portal,1);
            surface.Body.Children.Add(message);
            surface.Body.Children.Add(portal);
            portal.Visibility=Visibility.Hidden;
        }
        else
        {
            actions.Children.Add(cancel);
            DockPanel.SetDock(top,Dock.Top);DockPanel.SetDock(actions,Dock.Bottom);
            frame.Children.Add(top);frame.Children.Add(actions);frame.Children.Add(portal);
        }
        actions.Children.Add(done);
        var popup=login=surface?.Dialog??new Window{Owner=owner,Content=frame,
            Title=forum?"米游社  ·  连接社区账号":"米哈游通行证  ·  官方网页登录",
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,
            Width=Math.Min(990,SystemParameters.WorkArea.Width*.92),Height=Math.Min(740,SystemParameters.WorkArea.Height*.94)};
        bool failed=false,submitted=false,loaded=false,probing=false,confirmQueued=false;
        // Only size the outer view. The complete official component owns
        // all input, account switching, consent and security challenges.
        bool initialized=false,showingForm=false;
        void RoundPassport()
        {
            if(surface==null||!initialized||!popup.IsVisible||portal.Handle==0)return;
            var dpi=VisualTreeHelper.GetDpi(portal);
            int X(double v)=>(int)Math.Round(v*dpi.DpiScaleX);
            int Y(double v)=>(int)Math.Round(v*dpi.DpiScaleY);
            // The sign-in panel has its own curved corners. Only trim its
            // surrounding backdrop. The complete official controls stay live.
            double zoom=portal.ZoomFactor;
            double ix=showingForm?Math.Max(0,(portal.ActualWidth-448*zoom)/2+.4):0;
            double iy=showingForm?Math.Max(0,(portal.ActualHeight-490*zoom)/2+.4):0;
            LoginSurface.RoundNative(portal.Handle,X(portal.ActualWidth)+1,Y(portal.ActualHeight)+1,
                X(28*zoom),Y(28*zoom),X(ix),Y(iy));
        }
        void FitPassport()
        {
            if(surface==null||!initialized||!popup.IsVisible)return;
            double w=surface.Body.ActualWidth,h=surface.Body.ActualHeight;
            if(w<1||h<1)return;
            double zoom=Math.Min(1,Math.Min(w/450d,h/493d));
            portal.Width=Math.Min(w,Math.Ceiling(450*zoom));
            portal.Height=Math.Min(h,Math.Ceiling(493*zoom));
            if(Math.Abs(portal.ZoomFactor-zoom)>.0005)portal.ZoomFactor=zoom;
        }
        if(surface!=null)
        {
            surface.Body.Background=Brushes.Transparent;
            portal.VerticalAlignment=VerticalAlignment.Center;
            portal.HorizontalAlignment=HorizontalAlignment.Center;
            surface.Body.SizeChanged+=(_,_)=>FitPassport();
            portal.SizeChanged+=(_,_)=>popup.Dispatcher.InvokeAsync(RoundPassport);
            portal.IsVisibleChanged+=(_,_)=>popup.Dispatcher.InvokeAsync(RoundPassport);
            popup.DpiChanged+=(_,_)=>popup.Dispatcher.InvokeAsync(RoundPassport);
        }
        const string accountTitle="请核对通行证账号  ·  user.mihoyo.com";
        long pendingSince=Environment.TickCount64;
        long generation=0;
        long firstFormAt=0;
        bool initialPage=true;
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(400)};
        void Error()
        {
            if(!popup.IsVisible)return;
            failed=true;loaded=false;timer.Stop();
            if(sms)
            {
                portal.Visibility=Visibility.Hidden;
                top.Text=instructions;
                message.Text="无法打开官方登录页，请检查网络后重试。";
            }
            else top.Text="无法打开官方登录页，请检查网络后重试。";
            if(sms){done.Content="重试";done.IsEnabled=true;done.Visibility=Visibility.Visible;}
        }
        void Retry(bool initial=false)
        {
            try
            {
                if(portal.CoreWebView2==null){popup.DialogResult=false;return;}
                if(!initial)decision.Reload();
                if(sms){portal.Visibility=Visibility.Hidden;message.Text="正在连接米哈游通行证…";}
                failed=false;loaded=false;confirmQueued=false;done.IsEnabled=false;
                if(sms)done.Visibility=Visibility.Collapsed;
                // The official entry initializes its own sign-in frame. A direct
                // visit to its internal hash route does not create that frame.
                portal.CoreWebView2.Navigate(forum?"https://www.miyoushe.com/ys/":Passport.AbsoluteUri);
            }
            catch(InvalidOperationException){Error();}
        }
        async Task Observe(bool confirm)
        {
            if(!sms||!popup.IsVisible||failed||ct.IsCancellationRequested||submitted)return;
            if(!loaded)
            {
                if(Environment.TickCount64-pendingSince>=18000)Error();
                return;
            }
            if(probing){if(confirm)confirmQueued=true;return;}
            var ticket=generation;
            probing=true;
            try
            {
                var mode=await portal.CoreWebView2.ExecuteScriptAsync(PortalState);
                if(ticket!=generation||!popup.IsVisible||!loaded||ct.IsCancellationRequested)return;
                bool account=mode=="\"account\"";
                bool form=mode is "\"form\"" or "\"formNotice\"";
                if(account||form)pendingSince=Environment.TickCount64;
                if(decision.Accept(account?"account":form?"form":"pending",confirm))
                {submitted=true;popup.DialogResult=true;return;}
                // The portal first checks for an existing session. Let that
                // bootstrap finish before presenting the fresh SMS form. After
                // the user can interact, show every status without delay.
                if(mode=="\"formNotice\""&&initialPage)
                {
                    if(firstFormAt==0)firstFormAt=Environment.TickCount64;
                    if(Environment.TickCount64-firstFormAt<4500)return;
                }
                if(!account&&!form&&Environment.TickCount64-pendingSince<4000)return;
                initialPage=false;
                if(form!=showingForm){showingForm=form;RoundPassport();}
                portal.Visibility=Visibility.Visible;
                done.Visibility=Visibility.Visible;
                done.IsEnabled=true;
                bool isAccount=done.Content is "使用当前网页账号";
                if(isAccount!=account||done.Content is "重试")
                {
                    done.Background=account?(SystemParameters.HighContrast?SystemColors.HighlightBrush:new SolidColorBrush(Color.FromRgb(76,103,249))):cancel.Background;
                    done.Foreground=account?(SystemParameters.HighContrast?SystemColors.HighlightTextBrush:Brushes.White):cancel.Foreground;
                    done.FocusVisualStyle=LoginSurface.FocusRing(account);
                    done.Content=account?"使用当前网页账号":"重新加载";
                }
                if(account)
                {
                    top.Text=accountTitle;
                }
                else if(form)top.Text=instructions;
                else if(Environment.TickCount64-pendingSince>=15000)
                {
                    top.Text="若页面空白，请点击「重新加载」。";
                }
            }
            catch(Exception ex)when(Community.IsFailure(ex)||ex is InvalidOperationException)
            {if(ticket==generation&&popup.IsVisible)Error();}
            finally
            {
                probing=false;
                if(confirmQueued&&ticket==generation&&popup.IsVisible)
                {
                    confirmQueued=false;
                    _=popup.Dispatcher.InvokeAsync(()=>Observe(true));
                }
            }
        }
        timer.Tick+=async (_,_)=>await Observe(false);
        if(change!=null)change.Click+=(_,_)=>{LoginRequestedQr=true;popup.DialogResult=false;};
        cancel.Click+=(_,_)=>popup.DialogResult=false;
        done.Click+=async (_,_)=>{
            if(sms&&(failed||done.Content is "重新加载")){Retry();return;}
            if(sms)await Observe(true);else popup.DialogResult=true;
        };
        using var stop=ct.Register(()=>popup.Dispatcher.InvokeAsync(()=>{if(popup.IsVisible)popup.Close();}));
        popup.Loaded+=async (_,_)=>{
            try
            {
                await portal.EnsureCoreWebView2Async(env);
                if(!popup.IsVisible)return;
                Secure(portal);
                initialized=true;
                FitPassport();
                var c=portal.CoreWebView2;
                c.NavigationStarting+=(_,e)=>{
                    generation++;loaded=false;done.IsEnabled=false;pendingSince=Environment.TickCount64;
                    confirmQueued=false;
                    if(sms)timer.Start();
                    if(sms){done.Visibility=Visibility.Collapsed;portal.Visibility=Visibility.Hidden;}
                    if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri)||uri.Scheme!="https"||!uri.IsDefaultPort
                        ||uri.UserInfo.Length!=0||!(forum&&uri.Host=="www.miyoushe.com")&&uri.Host is not
                            ("user.mihoyo.com" or "passport.mihoyo.com" or "account.mihoyo.com"
                            or "webstatic.mihoyo.com" or "account.miyoushe.com" or "passport.miyoushe.com"))
                    {e.Cancel=true;top.Text="已阻止离开官方登录页。";return;}
                    top.Text=sms&&uri.Host=="user.mihoyo.com"?instructions:"https://"+uri.Host+(forum?"　·　请用同一米哈游账号登录，再点「检查版块」。":
                        sms?"　·　请在此页面获取并输入验证码。":"　·　登录后点「读取角色」。");
                };
                c.NavigationCompleted+=(_,e)=>{
                    if(!popup.IsVisible)return;
                    if(!e.IsSuccess){Error();return;}
                    loaded=true;failed=false;
                    if(sms)timer.Start();else done.IsEnabled=true;
                };
                Retry(initial:true);
            }
            catch{Error();}
        };
        try
        {
            ct.ThrowIfCancellationRequested();
            bool ok=popup.ShowDialog()==true;
            ct.ThrowIfCancellationRequested();
            if(sms&&failed&&!LoginRequestedQr)throw new IOException();
            return ok;
        }
        finally {initialized=false;timer.Stop();generation++;login=null;}
    }

    private const string AccountOverview="https://user.mihoyo.com/#/home/account-overview";
    private const string ReadAccountId="""
        (()=>{
          if(location.origin!=='https://user.mihoyo.com'||location.hash.split('?')[0]!=='#/home/account-overview'
             ||!document.querySelector('.home-account-overview-personal-information')
             ||!document.querySelector('.mhy-passport-pc-navbar-user__button'))return '';
          const label=document.querySelector('.mhy-passport-pc-navbar-user__card .mhy-passport-pc-navbar-user__aid');
          return label?.innerText?.trim().match(/ID[：:\s]+([1-9][0-9]{0,11})(?!\d)/)?.[1]||'';
        })()
        """;

    private async Task<string?> WebAccountId(CancellationToken ct)
    {
        var env=await EnvironmentAsync();
        ct.ThrowIfCancellationRequested();
        using var view=new WebView2 {Width=1024,Height=720,Visibility=Visibility.Hidden,Focusable=false,IsHitTestVisible=false};
        stage.Children.Insert(0,view);
        try
        {
            await view.EnsureCoreWebView2Async(env).WaitAsync(ct);
            Secure(view);
            var c=view.CoreWebView2;
            c.IsMuted=true;
            c.Settings.AreDefaultScriptDialogsEnabled=false;
            var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            c.NavigationStarting+=(_,e)=>{
                if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var u)||u.Scheme!="https"||u.Host!=Passport.Host||
                    !u.IsDefaultPort||u.UserInfo.Length!=0)e.Cancel=true;
            };
            c.NavigationCompleted+=(_,e)=>ready.TrySetResult(e.IsSuccess);
            c.Navigate(AccountOverview);
            if(!await ready.Task.WaitAsync(ct))return null;
            for(int i=0;i<24;i++)
            {
                ct.ThrowIfCancellationRequested();
                var value=await c.ExecuteScriptAsync(ReadAccountId).WaitAsync(ct);
                string? id=JsonSerializer.Deserialize<string>(value);
                if(MysProfile.IsAccountId(id))return id;
                await Task.Delay(125,ct);
            }
            return null;
        }
        finally{stage.Children.Remove(view);}
    }

    public async Task<JsonElement> PassportProfile(CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        string? id=AccountId??await WebAccountId(limit.Token);
        if(id==null)return default;
        // A public avatar lookup may be unavailable even when the authenticated
        // account overview has already confirmed the account number.
        try
        {
            using var avatar=CancellationTokenSource.CreateLinkedTokenSource(ct);
            avatar.CancelAfter(TimeSpan.FromSeconds(2.5));
            var profile=await MysProfile.Lookup(id,avatar.Token);
            if(profile.Str("uid")==id)return profile;
        }
        catch(Exception ex)when(!ct.IsCancellationRequested&&
            (Community.IsFailure(ex)||ex is OperationCanceledException or JsonException or InvalidDataException)){}
        ct.ThrowIfCancellationRequested();
        return JsonSerializer.SerializeToElement(new{uid=id});
    }

    private string PhotoPath=>Path.Combine(root,"mys-photo.dat");
    public async Task<string?> Avatar(string url,CancellationToken ct)
    {
        if(MysProfile.ImageUrl(url)!=url)return null;
        var key=SHA256.HashData(Encoding.UTF8.GetBytes(url));
        string? cached=null;
        try
        {
            var f=new FileInfo(PhotoPath);
            if(f.Exists&&f.Length<=(MysProfile.MaxImage+8192)&&(f.Attributes&FileAttributes.ReparsePoint)==0)
            {
                byte[] saved=await File.ReadAllBytesAsync(f.FullName,ct);
                cached=MysProfile.Data(ProtectedData.Unprotect(saved,key,DataProtectionScope.CurrentUser));
                if(cached!=null&&f.LastWriteTimeUtc>DateTime.UtcNow.AddHours(-4))return cached;
            }
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or CryptographicException){}
        try
        {
            byte[]? bytes=await MysProfile.Download(url,ct);
            if(bytes==null||MysProfile.Data(bytes) is not string data)return cached;
            try
            {
                string path=PhotoPath;
                var encrypted=ProtectedData.Protect(bytes,key,DataProtectionScope.CurrentUser);
                await File.WriteAllBytesAsync(path+".new",encrypted,ct);
                File.Move(path+".new",path,true);
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or CryptographicException){}
            return data;
        }
        catch(Exception ex)when(ex is IOException or System.Net.Http.HttpRequestException or TaskCanceledException){return cached;}
    }

    public async Task Logout(CancellationToken ct)
    {
        bool failed=false;
        foreach(bool forum in new[]{true,false})
        {
            try
            {
                if(forum?forumClient==null&&!Directory.Exists(ForumFolder):
                    client==null&&!Directory.Exists(Path.Combine(root,"MiHoYo","WebView2")))continue;
                var view=await ApiAsync(forum);
                await view.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
                if(!forum)mainWebCleared=true;
            }
            catch(Exception ex)when(Community.IsFailure(ex)||ex is InvalidOperationException or OperationCanceledException)
            {failed=true;}
        }
        foreach(string path in new[]{PhotoPath,PhotoPath+".new"})
            try{File.Delete(path);}catch(Exception ex)when(ex is UnauthorizedAccessException or IOException){failed=true;}
        if(failed)throw new IOException();
    }

    public async Task<JsonElement> Request(CommunityRequest r,CancellationToken ct)
    {
        if(!r.Allowed()||current!=null)throw new InvalidOperationException();
        bool forum=r.Uri.StartsWith(ForumBoard.Web+"/",StringComparison.Ordinal);
        // A separate forum web login is explicitly requested and verified by
        // ForumCheckin. Never blend a former web account into a desktop login.
        if(!forum&&pc?.AccountId!=null)return await pc.Request(r,ct);
        var view=await ApiAsync(forum).WaitAsync(TimeSpan.FromSeconds(6),ct);
        ct.ThrowIfCancellationRequested();
        var c=view.CoreWebView2;
        var response=new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        var token=deadline.Token;
        ulong? navigation=null;
        bool received=false;
        void Starting(object? sender,CoreWebView2NavigationStartingEventArgs e)
        {
            if(!e.IsRedirected&&e.Uri==r.Uri)navigation=e.NavigationId;
            else if(e.IsRedirected&&navigation==e.NavigationId)
            {
                e.Cancel=true;
                response.TrySetException(new CommunityResponseException(CommunityFailure.Redirect));
            }
        }
        void Completed(object? sender,CoreWebView2NavigationCompletedEventArgs e)
        {
            // A previous navigation may complete after Stop(). Its failure
            // cannot be used as the result of the next role's request.
            if(navigation!=e.NavigationId||received||e.IsSuccess||response.Task.IsCompleted)return;
            Exception error=e.HttpStatusCode is >=300 and <=599?CommunityResponse.StatusError(e.HttpStatusCode):
                e.WebErrorStatus switch{
                    CoreWebView2WebErrorStatus.Timeout=>new TimeoutException(),
                    CoreWebView2WebErrorStatus.HostNameNotResolved=>new CommunityResponseException(CommunityFailure.NameResolution),
                    CoreWebView2WebErrorStatus.RedirectFailed=>new CommunityResponseException(CommunityFailure.Redirect),
                    _=>new CommunityResponseException(CommunityFailure.Navigation)
                };
            response.TrySetException(error);
        }
        async void Handle(object? sender,CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            try
            {
                if(received||response.Task.IsCompleted||e.Request.Uri!=r.Uri||e.Request.Method!=r.Method)return;
                received=true;
                var reply=e.Response;
                var status=reply.StatusCode;
                string? mime=status==200&&reply.Headers.Contains("Content-Type")?reply.Headers.GetHeader("Content-Type"):null;
                response.TrySetResult(await CommunityResponse.ReadWebReply(status,mime,
                    async ()=>await reply.GetContentAsync(),token));
            }
            catch(OperationCanceledException)when(token.IsCancellationRequested){response.TrySetCanceled(token);}
            catch(Exception ex)when(ex is CommunityHttpException or CommunityResponseException or TimeoutException)
            {response.TrySetException(ex);}
            catch {response.TrySetException(new CommunityResponseException(CommunityFailure.ReadFailed));}
        }
        using var data=r.Body==null?null:new MemoryStream(Encoding.UTF8.GetBytes(r.Body));
        var request=(forum?forumEnvironment:environment)!.CreateWebResourceRequest(r.Uri,r.Method,data,r.Headers);
        current=r.Uri;
        c.NavigationStarting+=Starting;
        c.NavigationCompleted+=Completed;
        c.WebResourceResponseReceived+=Handle;
        try
        {
            c.NavigateWithWebResourceRequest(request);
            return await response.Task.WaitAsync(token);
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new TimeoutException();}
        finally
        {
            current=null;
            if(!disposed)
            {
                c.WebResourceResponseReceived-=Handle;
                c.NavigationStarting-=Starting;
                c.NavigationCompleted-=Completed;
                c.Stop();
            }
        }
    }

    public void Dispose()
    {
        disposed=true;qr?.Command("cancel");login?.Close();client?.Dispose();forumClient?.Dispose();
    }
}
