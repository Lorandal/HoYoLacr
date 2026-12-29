using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Lacr;

internal sealed class PassportQr(Window owner,Grid stage,Func<Task<CoreWebView2Environment>> environment,Action<string> report)
{
    private const string Origin="https://user.mihoyo.com/";
    internal const string Inspect="""
      (()=>{
        if(location.origin!=='https://user.mihoyo.com')return {mode:'blocked'};
        const account=/^#\/(?:home\/account-overview|account|personal)(?:[/?]|$)/.test(location.hash)||/^\/account(?:\/|$)/.test(location.pathname);
        const signedIn=document.querySelector('.mhy-passport-pc-navbar-user__button');
        if(signedIn&&(account||document.querySelector('.home-account-overview-personal-information')))return {mode:'account'};
        if(Math.abs(innerWidth-540)>2||Math.abs(innerHeight-516)>2)return {mode:'waiting'};
        const frame=[...document.querySelectorAll('iframe')].find(f=>{
          try { const u=new URL(f.src,location.href);
            return u.origin===location.origin&&u.pathname==='/login-platform/index.html'&&f.contentDocument;
          } catch {return false}
        });
        if(!frame){
          return {mode:account&&document.querySelector('.home-account-overview-personal-information')?'account':'waiting'};
        }
        const d=frame.contentDocument,outer=frame.getBoundingClientRect();
        const rect=(el,mode)=>{
           const r=el.getBoundingClientRect();
           return {mode,x:r.x+outer.x+r.width/2,y:r.y+outer.y+r.height/2,w:r.width,h:r.height};
        };
        const panel=d.querySelector('.qr-login-page');
        if(panel){
          const note=panel.innerText;
          if(/已过期|已失效|已超时|重新获取|刷新二维码/.test(note))return {mode:'expired'};
          if(/扫码成功|已扫码|请在.*确认/.test(note))return {mode:'scanned'};
          const code=panel.querySelector('.qr-wrap img.qr-loaded');
          if(!code?.complete||!code.naturalWidth)return {mode:'waiting'};
          const r=rect(code,'ready'),hit=d.elementFromPoint(r.x-outer.x,r.y-outer.y);
          if(!hit?.closest('.qr-wrap'))return {mode:'waiting'};
          return r;
        }
        const switcher=d.querySelector('.qr-login-btn');
        if(!switcher)return {mode:'waiting'};
        const r=rect(switcher,'tab'),hit=d.elementFromPoint(r.x-outer.x,r.y-outer.y);
        return document.elementFromPoint(r.x,r.y)===frame&&hit?.closest('.qr-login-btn,.qr-login-btn--wrapper')?r:{mode:'waiting'};
      })()
      """;
    private TaskCompletionSource<string> next=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WebView2? browser;
    private string state="";
    private void State(string value)
    {
        if(state==value)return;
        state=value;
        if(value is "failed" or "expired"&&browser!=null)browser.Visibility=Visibility.Hidden;
        report(value);
    }

    internal void Command(string command)
    {
        if(command is "cancel" or "web" or "refresh"||command=="confirm"&&state is "ready" or "scanned" or "waiting")
        {
            if(browser!=null)browser.Visibility=Visibility.Hidden;
            next.TrySetResult(command);
        }
    }

    internal async Task<string> Run(CancellationToken ct)
    {
        while(true)
        {
            State("loading");
            try
            {
                await Show(ct);
            }
            catch(Exception ex) when(!ct.IsCancellationRequested && ex is InvalidOperationException or COMException
                or IOException or UnauthorizedAccessException or JsonException or TimeoutException or ArgumentException or InvalidDataException)
            {
                State("failed");
            }
            finally
            {
                if(browser!=null)
                {
                    browser.Visibility=Visibility.Hidden;
                    stage.Children.Remove(browser);
                    browser.Dispose();
                    browser=null;
                }
            }
            var decision=await next.Task.WaitAsync(ct);
            if(decision!="refresh")return decision;
            next=new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private sealed record Surface(string mode,double x=0,double y=0,double w=0,double h=0);

    private async Task Show(CancellationToken ct)
    {
        var env=await environment().WaitAsync(TimeSpan.FromSeconds(12),ct);
        if(next.Task.IsCompleted)return;
        var view=browser=new WebView2
        {
            Width=1, Height=1, HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
            Focusable=false, IsHitTestVisible=false, Visibility=Visibility.Hidden,AllowExternalDrop=false
        };
        stage.Children.Add(view);
        stage.UpdateLayout();
        await view.EnsureCoreWebView2Async(env).WaitAsync(TimeSpan.FromSeconds(12),ct);
        if(next.Task.IsCompleted)return;
        CommunitySession.Secure(view);
        var c=view.CoreWebView2;
        c.IsMuted=true;
        c.Settings.IsPinchZoomEnabled=false;
        c.Settings.AreDefaultScriptDialogsEnabled=false;
        bool selected=false,issued=false,failed=false,loaded=false;
        Stopwatch? missing=null;
        (Surface bounds,DpiScale dpi,Thickness inset)? position=null;
        void ConcealCode()
        {
            if(position==null)return;
            Crop(view,0,0,1,1);
            position=null;
        }
        c.NavigationStarting+=(_,e)=>{
            loaded=false;
            ConcealCode();
            if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var u)||u.Scheme!="https"||u.Host!="user.mihoyo.com"
                ||u.UserInfo!=""||!u.IsDefaultPort)e.Cancel=true;
        };
        c.NavigationCompleted+=(_,e)=>{loaded=e.IsSuccess;failed=!e.IsSuccess;};
        view.ZoomFactor=1;
        Crop(view,0,0,1,1);
        view.Visibility=Visibility.Visible;
        view.Width=540;
        view.Height=516;
        stage.UpdateLayout();
        c.Navigate(Origin);
        var timer=Stopwatch.StartNew();
        var active=Stopwatch.StartNew();
        Surface? previous=null;
        while(!next.Task.IsCompleted)
        {
            await Task.WhenAny(next.Task,Task.Delay(issued?450:135,ct));
            ct.ThrowIfCancellationRequested();
            if(next.Task.IsCompleted)break;
            if(failed||!issued&&timer.Elapsed.TotalSeconds>18){State("failed");return;}
            if(issued&&active.Elapsed.TotalSeconds>=115){State("expired");return;}
            if(issued&&missing?.Elapsed.TotalSeconds>=4)
            {
                next.TrySetResult("confirm");
                return;
            }
            if(!loaded)
            {
                if(issued){missing??=Stopwatch.StartNew();State("waiting");}
                continue;
            }
            var json=await c.ExecuteScriptAsync(Inspect).WaitAsync(TimeSpan.FromSeconds(3),ct);
            if(next.Task.IsCompleted)break;
            var item=JsonSerializer.Deserialize<Surface>(json);
            item??=new Surface("waiting");
            switch(item.mode)
            {
                case "blocked": State("failed");return;
                case "expired": State("expired");return;
                case "account": next.TrySetResult("confirm");return;
                case "tab" when !selected:
                    if(item.w is <16 or >56||item.h is <16 or >56||item.x is <=0 or >=540||item.y is <=0 or >=516)break;
                    if(previous!=item){previous=item;break;}
                    selected=true;
                    await ChooseQr(c,item).WaitAsync(TimeSpan.FromSeconds(3),ct);
                    break;
                case "ready":
                    missing=null;
                    if(!issued){issued=true;active.Restart();}
                    var placement=(item,VisualTreeHelper.GetDpi(view),WindowBounds.ContentInset(owner));
                    if(!position.HasValue||!position.Value.Equals(placement)||view.Visibility!=Visibility.Visible)
                    {
                        Reveal(view,item);
                        position=placement;
                        State("ready");
                    }
                    break;
                case "scanned":
                    missing=null;
                    ConcealCode();
                    State("scanned");
                    break;
                default:
                    if(issued)
                    {
                        ConcealCode();
                        missing??=Stopwatch.StartNew();
                        if(missing.Elapsed.TotalMilliseconds>=500)State("waiting");
                    }
                    break;
            }
        }
    }

    private static async Task ChooseQr(CoreWebView2 c,Surface r)
    {
        foreach(string type in new[]{"mouseMoved","mousePressed","mouseReleased"})
        {
            var args=JsonSerializer.Serialize(new {type,r.x,r.y,button=type=="mouseMoved"?"none":"left",
                buttons=type=="mousePressed"?1:0,clickCount=type=="mouseMoved"?0:1});
            await c.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",args);
        }
    }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd,IntPtr region,bool redraw);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent,IntPtr child);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr order,int x,int y,int width,int height,uint flags);

    private void Crop(WebView2 view,int left,int top,int right,int bottom)
    {
        var hwnd=view.Handle;
        if(hwnd==IntPtr.Zero||!IsChild(new WindowInteropHelper(owner).Handle,hwnd))throw new InvalidOperationException();
        var region=CreateRectRgn(left,top,right,bottom);
        if(region==IntPtr.Zero)throw new InvalidOperationException();
        if(SetWindowRgn(hwnd,region,true)==0){DeleteObject(region);throw new InvalidOperationException();}
    }

    private void Reveal(WebView2 view,Surface qr)
    {
        if(qr.w is <96 or >165||Math.Abs(qr.w-qr.h)>1||Math.Abs(qr.x-270)>44||Math.Abs(qr.y-258)>70)
            throw new InvalidDataException();
        var dpi=VisualTreeHelper.GetDpi(view);
        var inset=WindowBounds.ContentInset(owner);
        view.Margin=new Thickness(inset.Left+2*(270-qr.x),inset.Top+2*(258-qr.y),inset.Right,inset.Bottom);
        var half=qr.w/2+10;
        Crop(view,(int)Math.Floor((qr.x-half)*dpi.DpiScaleX),(int)Math.Floor((qr.y-half)*dpi.DpiScaleY),
            (int)Math.Ceiling((qr.x+half)*dpi.DpiScaleX),(int)Math.Ceiling((qr.y+half)*dpi.DpiScaleY));
        view.Visibility=Visibility.Visible;
        if(!SetWindowPos(view.Handle,IntPtr.Zero,0,0,0,0,0x13))throw new InvalidOperationException();
    }
}
