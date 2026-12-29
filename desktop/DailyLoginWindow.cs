using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Lacr;

internal static class DailyLoginWindow
{
    private const int MaxAttempts = 2;

    internal static async Task<bool> Show(Window owner,
        Func<Action<string,string?>,CancellationToken,Task<bool>> run,CancellationToken ct,
        Action<bool>? onRemember=null,Action? onSms=null,bool wish=false,string wishGame="hk4e")
    {
        if(ct.IsCancellationRequested || owner.Dispatcher.HasShutdownStarted)return false;
        // A one-use history sign-in must never update the launcher's login preferences.
        string? wishName=null;
        if(wish)
        {
            wishName=wishGame switch{
                "hk4e"=>"原神祈愿","beyond"=>"千星奇域颂愿","nap"=>"绝区零调频",_=>null
            };
            if(wishName==null)return false;
            onRemember=null;
            onSms=null;
        }
        try
        {
            return await owner.Dispatcher.InvokeAsync(() =>
                !ct.IsCancellationRequested && owner.IsVisible && Open(owner,run,ct,onRemember,onSms,wishName));
        }
        catch(OperationCanceledException){return false;}
    }

    private static bool Open(Window owner,Func<Action<string,string?>,CancellationToken,Task<bool>> run,
        CancellationToken ct,Action<bool>? onRemember,Action? onSms,string? wishName)
    {
        bool wish=wishName!=null;
        var surface=new LoginSurface(owner,sms:false,allowSwitch:onSms!=null,rememberAvailable:onRemember!=null,wishName:wishName);
        var dialog=surface.Dialog;
        var cancel=surface.Cancel;
        bool contrast=SystemParameters.HighContrast;
        Brush Ink(byte r,byte g,byte b)=>contrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(r,g,b));
        Brush muted=Ink(82,94,118);
        var generate=LoginSurface.ActionButton("重新生成二维码",true);
        generate.Visibility=Visibility.Collapsed;
        surface.Actions.Children.Add(generate);
        TextBlock Label(string text,double size=14)=>new(){
            Text=text,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Left,HorizontalAlignment=HorizontalAlignment.Center,
            Foreground=muted,FontSize=size,LineHeight=Math.Ceiling(size*1.55)
        };
        var body=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var scroll=new ScrollViewer{
            Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false
        };
        LoginScrollTrack.Attach(scroll);
        surface.Body.Children.Add(scroll);
        var feedback=new Border{
            Width=60,Height=60,CornerRadius=new CornerRadius(30),Margin=new Thickness(0,0,0,16),
            Background=contrast?SystemColors.WindowBrush:Ink(232,237,255),
            Child=new System.Windows.Shapes.Path{
                Data=Geometry.Parse("M14,1 A13,13 0 1 1 13.99,1 M14,12 V20 M14,7.7 V8"),
                Stroke=Ink(72,99,221),StrokeThickness=2.2,StrokeStartLineCap=PenLineCap.Round,
                StrokeEndLineCap=PenLineCap.Round,HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center
            }
        };
        body.Children.Add(feedback);
        var status=Label("");
        status.Foreground=dialog.Foreground;
        status.Margin=new Thickness(0,0,0,10);
        AutomationProperties.SetLiveSetting(status,AutomationLiveSetting.Polite);
        body.Children.Add(status);
        var image=new Image{Width=230,Height=230,Stretch=Stretch.Uniform,IsHitTestVisible=false};
        RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.NearestNeighbor);
        AutomationProperties.SetName(image,wish?$"使用米游社 App 扫码临时登录，读取{wishName}记录":"使用米游社 App 扫描的登录二维码");
        var frame=new Border{
            Child=image,Padding=new Thickness(8),Background=Brushes.White,
            BorderBrush=Ink(223,228,238),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(22),
            HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,0,0,10),Visibility=Visibility.Collapsed
        };
        body.Children.Add(frame);
        var remember=new RememberLoginCheckBox();
        if(onRemember!=null)body.Children.Add(remember);

        void FitCode()
        {
            if(scroll.ViewportHeight<=0)return;
            bool compact=scroll.ViewportHeight<310;
            frame.Padding=new Thickness(compact?4:8);
            frame.CornerRadius=new CornerRadius(compact?12:22);
            frame.Margin=new Thickness(0,0,0,compact?2:10);
            double reserve=onRemember==null?0:Math.Max(remember.MinHeight,remember.ActualHeight);
            var room=scroll.ViewportHeight-status.ActualHeight-status.Margin.Bottom
                -2*(frame.Padding.Top+frame.BorderThickness.Top)-frame.Margin.Bottom-reserve;
            image.Width=image.Height=Math.Clamp(Math.Floor(room)-1,144,230);
        }
        scroll.ScrollChanged+=(_,e)=>{if(e.ViewportHeightChange!=0)FitCode();};
        status.SizeChanged+=(_,_)=>FitCode();
        remember.SizeChanged+=(_,_)=>FitCode();

        int attempts=0;
        bool closed=false,smsChosen=false;
        CancellationTokenSource? active=null;
        void Clear()
        {
            image.Source=null;
            frame.Visibility=Visibility.Collapsed;
        }
        void Update(string text)
        {
            feedback.Visibility=image.Source==null?Visibility.Visible:Visibility.Collapsed;
            status.Text=text;
            UIElementAutomationPeer.FromElement(status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        dialog.Closed+=(_,_)=>{
            closed=true;
            Clear();
            if(active!=null)_=active.CancelAsync();
        };
        if(onSms!=null)
        {
            surface.Switch.Click+=(_,_)=>{
                if(closed||smsChosen||ct.IsCancellationRequested)return;
                smsChosen=true;
                remember.IsChecked=false;
                dialog.DialogResult=false;
            };
        }
        using var stop=ct.Register(()=>dialog.Dispatcher.InvokeAsync(()=>{if(!closed)dialog.Close();}));
        async void Generate(object? sender,RoutedEventArgs args)
        {
            if(closed||active!=null||ct.IsCancellationRequested||attempts>=MaxAttempts||
                attempts>0&&generate.Visibility!=Visibility.Visible)return;
            attempts++;
            using var attempt=CancellationTokenSource.CreateLinkedTokenSource(ct);
            active=attempt;
            var token=attempt.Token;
            if(attempts==1||generate.IsKeyboardFocused)dialog.Focus();
            generate.Visibility=Visibility.Collapsed;
            scroll.ScrollToHome();
            Clear();
            Update("正在准备二维码…");
            string? failure=null;
            bool scanned=false;
            void Apply(string phase,BitmapSource? bitmap)
            {
                if(closed||active!=attempt||failure!=null||token.IsCancellationRequested)return;
                if(phase=="code"&&scanned)return;
                Clear();
                switch(phase)
                {
                    case "code" when bitmap!=null:
                        image.Source=bitmap;
                        frame.Visibility=Visibility.Visible;
                        Update(wish?"使用米游社 App 扫码临时登录":"使用米游社 App 扫码");
                        return;
                    case "scanned":
                        scanned=true;
                        Update("已扫码，请在手机上确认登录。");
                        return;
                    case "checking":
                        scanned=true;
                        Update("正在核对扫码账号…");
                        return;
                    case "expired": failure=phase;Update("二维码已过期。");break;
                    case "mismatch": failure=phase;Update(wish?"扫码账号不匹配，已停止读取。":"扫码账号与主账号不一致，已停止登录。");break;
                    case "limited": failure=phase;Update("请求次数过多，请稍后再试。");break;
                    case "challenge": failure=phase;Update("登录已停止。请按米游社 App 提示完成额外验证。");break;
                    default: failure="error";Update("登录未完成，请检查网络或稍后重试。");break;
                }
            }
            // Only a frozen bitmap crosses the dispatcher. Never queue the login text.
            void Progress(string phase,string? content)
            {
                if(token.IsCancellationRequested)return;
                BitmapSource? bitmap=null;
                if(phase=="code")
                {
                    try
                    {
                        if(string.IsNullOrWhiteSpace(content))throw new InvalidOperationException();
                        bitmap=DailyQrImage.Render(content);
                        if(!bitmap.IsFrozen)bitmap.Freeze();
                    }
                    // Abort the attempt before it can poll for an invisible code.
                    catch{throw new System.IO.InvalidDataException();}
                }
                _=dialog.Dispatcher.InvokeAsync(()=>Apply(phase,bitmap));
            }
            bool ok=false;
            try{ok=await Task.Run(()=>run(Progress,token),token);}
            catch(Exception){ /* No exception details from the login provider enter the UI or logs. */ }
            if(closed)return;
            // Ordered after any final failure notification from a synchronous provider.
            await dialog.Dispatcher.InvokeAsync(()=>{});
            if(closed)return;
            Clear();
            if(ct.IsCancellationRequested){dialog.Close();return;}
            if(ok&&failure==null){active=null;dialog.DialogResult=true;return;}
            if(failure==null)Apply("error",null);
            active=null;
            if(failure is "expired" or "error" && attempts<MaxAttempts)
                generate.Visibility=Visibility.Visible;
            else cancel.Content="关闭";
        }
        generate.Click+=Generate;
        dialog.Loaded+=Generate;
        bool accepted=dialog.ShowDialog()==true;
        if(ct.IsCancellationRequested)return false;
        // Run the host action only after Closed has erased the code and cancelled the attempt.
        if(smsChosen){onSms?.Invoke();return false;}
        if(accepted)onRemember?.Invoke(remember.IsChecked==true);
        return accepted;
    }
}
