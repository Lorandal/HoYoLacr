using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Lacr;

// The official SMS form is an HWND child. Keep both login methods on the same
// opaque, natively rounded window, with the controls outside the form's bounds.
internal sealed class LoginSurface
{
    internal Window Dialog {get;}
    internal Grid Body {get;}=new(){MaxWidth=430,MaxHeight=425,ClipToBounds=true};
    internal SurfaceButton Cancel {get;}=ActionButton("取消");
    internal SurfaceButton Switch {get;}
    internal StackPanel Actions {get;}=new(){Orientation=Orientation.Horizontal};
    internal TextBlock Source {get;}=new(){
        FontSize=13,TextAlignment=TextAlignment.Left,HorizontalAlignment=HorizontalAlignment.Center,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(0,0,0,8),Visibility=Visibility.Collapsed
    };

    private static Brush Ink(byte r,byte g,byte b)=>new SolidColorBrush(Color.FromRgb(r,g,b));

    // Use WPF's keyboard-only adorner so mouse clicks and the opening focus
    // never leave the cancel button outlined as a primary action.
    internal static Style FocusRing(bool onAccent=false)
    {
        var ring=new FrameworkElementFactory(typeof(Border));
        ring.SetValue(Border.CornerRadiusProperty,new CornerRadius(12));
        ring.SetValue(Border.BorderThicknessProperty,new Thickness(2));
        ring.SetValue(Border.BorderBrushProperty,SystemParameters.HighContrast
            ?(onAccent?SystemColors.HighlightTextBrush:SystemColors.HighlightBrush)
            :(onAccent?Brushes.White:Ink(62,91,233)));
        ring.SetValue(FrameworkElement.MarginProperty,new Thickness(onAccent?3:1));
        ring.SetValue(UIElement.IsHitTestVisibleProperty,false);
        var style=new Style(typeof(Control));
        style.Setters.Add(new Setter(Control.TemplateProperty,new ControlTemplate(typeof(Control)){VisualTree=ring}));
        return style;
    }

    internal static SurfaceButton ActionButton(string text,bool primary=false)
    {
        bool contrast=SystemParameters.HighContrast;
        return new SurfaceButton{
            Content=text,TabIndex=3,UseFocusAdorner=true,FocusVisualStyle=FocusRing(primary),
            FontWeight=FontWeights.Medium,
            Background=primary?(contrast?SystemColors.HighlightBrush:Ink(76,103,249))
                :(contrast?SystemColors.ControlBrush:Ink(230,234,243)),
            Foreground=primary?(contrast?SystemColors.HighlightTextBrush:Brushes.White)
                :(contrast?SystemColors.ControlTextBrush:Ink(25,33,57))
        };
    }

    private const double Radius=30;
    internal LoginSurface(Window owner,bool sms,bool allowSwitch=true,bool rememberAvailable=true,string? wishName=null)
    {
        bool contrast=SystemParameters.HighContrast;
        string heading=wishName!=null?"扫码读取"+wishName:"登录米哈游账号";

        Brush paper=contrast?SystemColors.WindowBrush:Ink(247,248,251);
        Brush text=contrast?SystemColors.WindowTextBrush:Ink(25,33,57);
        Brush accent=contrast?SystemColors.HighlightBrush:Ink(76,103,249);
        Brush soft=contrast?SystemColors.ControlBrush:Ink(230,234,243);
        var screen=SystemParameters.WorkArea;
        double height=(sms?638:568)-(allowSwitch?0:60);
        Dialog=new Window{
            Owner=owner,Title="HOYO LACR+  ·  "+heading,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,AllowsTransparency=false,
            Width=Math.Min(478,screen.Width*.96),Height=Math.Min(height,screen.Height*.96),
            Focusable=true,UseLayoutRounding=true,SnapsToDevicePixels=true,Foreground=text,Background=paper,
            FontFamily=Fonts.InterfaceFont,FontSize=14
        };
        TextOptions.SetTextFormattingMode(Dialog,TextFormattingMode.Display);
        var layout=new DockPanel();
        KeyboardNavigation.SetTabNavigation(layout,KeyboardNavigationMode.Cycle);
        var surface=new Border{Child=layout,Background=paper,CornerRadius=new CornerRadius(Radius)};
        Dialog.Content=surface;
        var header=new StackPanel();
        DockPanel.SetDock(header,Dock.Top);
        layout.Children.Add(header);
        var title=new TextBlock{
            Text=heading,FontSize=22,LineHeight=32,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,
            FontWeight=FontWeights.SemiBold,TextAlignment=TextAlignment.Center
        };
        var caption=new Grid();
        caption.Children.Add(title);
        if(!sms)AddInfo(caption,rememberAvailable,wishName);
        header.Children.Add(caption);
        Source.Foreground=contrast?text:Ink(81,94,121);
        header.Children.Add(Source);
        Switch=new SurfaceButton{
            Content=sms?"扫码登录":"手机验证码登录",TabIndex=0,UseFocusAdorner=true,FocusVisualStyle=FocusRing(),
            Foreground=contrast?SystemColors.ControlTextBrush:Ink(65,78,106),Background=Brushes.Transparent,
            Visibility=allowSwitch?Visibility.Visible:Visibility.Collapsed
        };
        if(allowSwitch)
        {
            var tabs=new UniformGrid{Rows=1,Columns=2};
            var track=new Border{Background=soft,Padding=new Thickness(4),CornerRadius=new CornerRadius(16),Child=tabs};
            var label=new TextBlock{
                Text=sms?"手机验证码登录":"扫码登录",FontWeight=FontWeights.SemiBold,
                Foreground=contrast?SystemColors.HighlightTextBrush:Brushes.White,
                VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Center
            };
            var active=new Border{Background=accent,CornerRadius=new CornerRadius(12),Child=label};
            AutomationProperties.SetName(label,label.Text+"，已选中");
            tabs.Children.Add(sms?Switch:active);
            tabs.Children.Add(sms?active:Switch);
            header.Children.Add(track);
        }
        Cancel.IsCancel=true;
        Cancel.TabIndex=2;
        Actions.Children.Add(Cancel);
        DockPanel.SetDock(Actions,Dock.Bottom);
        layout.Children.Add(Actions);
        if(sms)Body.Background=Brushes.White;
        layout.Children.Add(Body);

        void Fit()
        {
            bool compact=Dialog.ActualHeight is >0 and <540;
            double x=Dialog.ActualWidth is >0 and <420?16:24;
            surface.Padding=new Thickness(x,compact?10:22,x,compact?12:23);
            caption.Margin=new Thickness(0,0,0,compact?6:14);
            header.Margin=new Thickness(0,0,0,allowSwitch?(compact?6:14):0);
            Actions.Margin=new Thickness(0,compact?6:14,0,0);
            Actions.Height=compact?42:48;
            Actions.Width=Math.Max(0,(Dialog.ActualWidth>0?Dialog.ActualWidth:Dialog.Width)-2*x);
            RoundWindow();
        }
        Dialog.SourceInitialized+=(_,_)=>{
            if(!string.IsNullOrWhiteSpace(Source.Text))
            {
                Source.Visibility=Visibility.Visible;
                Dialog.Height=Math.Min(height+28,screen.Height*.96);
            }
            Fit();
        };
        Dialog.SizeChanged+=(_,_)=>Fit();
        Dialog.DpiChanged+=(_,_)=>Dialog.Dispatcher.InvokeAsync(RoundWindow);
        Actions.LayoutUpdated+=(_,_)=>FitActions();
        Fit();
    }

    private void AddInfo(Grid caption,bool rememberAvailable,string? wishName)
    {
        bool hc=SystemParameters.HighContrast;
        Brush muted=hc?SystemColors.WindowTextBrush:Ink(82,94,118);
        var panel=new Border{
            Background=hc?SystemColors.WindowBrush:Brushes.White,
            BorderBrush=hc?muted:Ink(203,211,228),BorderThickness=new Thickness(1),
            Padding=new Thickness(16,12,16,12),CornerRadius=new CornerRadius(16),
            Child=new TextBlock{
                FontFamily=Dialog.FontFamily,FontSize=14,Foreground=Dialog.Foreground,
                LineHeight=23,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Left,
                Text="HOYO LACR+ 是第三方应用，手机上可能显示「米哈游启动器」。权限可能超出只读范围，请核对后再授权。\n"+
                    (wishName!=null?$"仅读取角色和{wishName}记录，不保存登录状态，不切换当前账号。":
                    "可读取角色、便笺和社区进度。签到需手动点击。"+
                    (rememberAvailable?"\n勾选后仅当前 Windows 用户可用，最长 30 天。退出账号后清除。共用设备请勿勾选。":""))
            }
        };
        var info=new ToggleButton{
            Width=32,Height=32,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,
            Cursor=Cursors.Hand,FocusVisualStyle=FocusRing(),TabIndex=4,Background=Brushes.Transparent
        };
        AutomationProperties.SetName(info,wishName!=null?$"扫码读取{wishName}说明":"登录说明");
        var hit=new FrameworkElementFactory(typeof(Border),"Hit");
        hit.SetValue(Border.BackgroundProperty,Brushes.Transparent);
        hit.SetValue(Border.CornerRadiusProperty,new CornerRadius(11));
        var icon=new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));
        icon.SetValue(System.Windows.Shapes.Path.DataProperty,Geometry.Parse("M10,1 A9,9 0 1 1 9.99,1 M10,9 V14 M10,5.7 V6"));
        icon.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty,1.7d);
        icon.SetValue(System.Windows.Shapes.Shape.StrokeProperty,muted);
        icon.SetValue(System.Windows.Shapes.Shape.StrokeStartLineCapProperty,PenLineCap.Round);
        icon.SetValue(System.Windows.Shapes.Shape.StrokeEndLineCapProperty,PenLineCap.Round);
        icon.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        icon.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        hit.AppendChild(icon);
        var template=new ControlTemplate(typeof(ToggleButton)){VisualTree=hit};
        foreach(var property in new[]{UIElement.IsMouseOverProperty,ToggleButton.IsCheckedProperty})
        {
            var on=new Trigger{Property=property,Value=true};
            on.Setters.Add(new Setter(Border.BackgroundProperty,hc?SystemColors.WindowBrush:Ink(228,234,248),"Hit"));
            template.Triggers.Add(on);
        }
        info.Template=template;
        caption.Children.Add(info);
        var details=new Popup{
            PlacementTarget=caption,Placement=PlacementMode.Bottom,AllowsTransparency=true,
            StaysOpen=true,Child=panel,VerticalOffset=4
        };
        info.Tag=details;
        info.Checked+=(_,_)=>{
            panel.Width=Math.Min(360,caption.ActualWidth);
            details.HorizontalOffset=caption.ActualWidth-panel.Width;
            details.IsOpen=true;
        };
        info.Unchecked+=(_,_)=>details.IsOpen=false;
        info.LostKeyboardFocus+=(_,_)=>info.IsChecked=false;
        Dialog.PreviewMouseDown+=(_,_)=>{if(!info.IsMouseOver)info.IsChecked=false;};
        Dialog.PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.Escape||!details.IsOpen)return;
            e.Handled=true;
            info.IsChecked=false;
        };
        Dialog.Deactivated+=(_,_)=>info.IsChecked=false;
        Dialog.Closed+=(_,_)=>info.IsChecked=false;
    }

    private void FitActions()
    {
        if(!Actions.IsVisible||Actions.Width<1)return;
        var visible=Actions.Children.OfType<FrameworkElement>().Where(c=>c.Visibility!=Visibility.Collapsed).ToArray();
        if(visible.Length==0)return;
        const double gap=12;
        double width=Math.Max(0,Math.Floor((Actions.Width-gap*(visible.Length-1))/visible.Length));
        for(int i=0;i<visible.Length;i++)
        {
            var margin=new Thickness(i==0?0:gap,0,0,0);
            if(visible[i].Margin!=margin)visible[i].Margin=margin;
            if(visible[i].Width!=width)visible[i].Width=width;
        }
    }

    private void RoundWindow()
    {
        var hwnd=new WindowInteropHelper(Dialog).Handle;
        if(hwnd==0||Dialog.ActualWidth<1||Dialog.ActualHeight<1)return;
        var dpi=VisualTreeHelper.GetDpi(Dialog);
        int X(double v)=>(int)Math.Round(v*dpi.DpiScaleX);
        int Y(double v)=>(int)Math.Round(v*dpi.DpiScaleY);
        RoundNative(hwnd,X(Dialog.ActualWidth)+1,Y(Dialog.ActualHeight)+1,X(2*Radius),Y(2*Radius));
    }

    internal static void RoundNative(nint hwnd,int width,int height,int diameterX,int diameterY,int insetX=0,int insetY=0)
    {
        if(hwnd==0||width<=2*insetX||height<=2*insetY)return;
        var region=CreateRoundRectRgn(insetX,insetY,width-insetX,height-insetY,diameterX,diameterY);
        // Windows owns the region only if SetWindowRgn succeeds.
        if(region!=0&&SetWindowRgn(hwnd,region,true)==0)DeleteObject(region);
    }

    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int x1,int y1,int x2,int y2,int width,int height);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint hwnd,nint region,bool redraw);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint region);
}

// Keep native CheckBox input and automation across the full hit target.
internal sealed class RememberLoginCheckBox:CheckBox
{
    internal RememberLoginCheckBox()
    {
        bool hc=SystemParameters.HighContrast;
        Brush Ink(byte r,byte g,byte b)=>new SolidColorBrush(Color.FromRgb(r,g,b));
        Brush text=hc?SystemColors.WindowTextBrush:Ink(25,33,57);
        Brush accent=hc?SystemColors.HighlightBrush:Ink(76,103,249);
        Brush paper=hc?SystemColors.WindowBrush:Brushes.White;
        const string hint="本机加密保存，退出账号后清除。共用设备请勿勾选。";
        AutomationProperties.SetName(this,"在此设备记住登录，最长 30 天");
        AutomationProperties.SetHelpText(this,hint);
        IsChecked=false;
        TabIndex=1;
        Cursor=Cursors.Hand;
        FocusVisualStyle=LoginSurface.FocusRing();
        HorizontalAlignment=HorizontalAlignment.Stretch;
        HorizontalContentAlignment=HorizontalAlignment.Stretch;
        MinHeight=44;
        Content=new TextBlock{Text="记住登录",Foreground=text,FontSize=14,VerticalAlignment=VerticalAlignment.Center};

        var row=new FrameworkElementFactory(typeof(Border),"Row");
        row.SetValue(Border.CornerRadiusProperty,new CornerRadius(14));
        row.SetValue(Border.BackgroundProperty,hc?paper:Brushes.Transparent);
        row.SetValue(Border.BorderBrushProperty,Brushes.Transparent);
        row.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        row.SetValue(Border.PaddingProperty,new Thickness(10,8,10,8));
        var layout=new FrameworkElementFactory(typeof(DockPanel));
        layout.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
        row.AppendChild(layout);
        var box=new FrameworkElementFactory(typeof(Border),"Box");
        box.SetValue(WidthProperty,20d);
        box.SetValue(HeightProperty,20d);
        box.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
        box.SetValue(MarginProperty,new Thickness(0,0,8,0));
        box.SetValue(Border.CornerRadiusProperty,new CornerRadius(6));
        box.SetValue(Border.BackgroundProperty,paper);
        box.SetValue(Border.BorderThicknessProperty,new Thickness(1.5));
        box.SetValue(Border.BorderBrushProperty,hc?text:Ink(124,137,163));
        layout.AppendChild(box);
        var tick=new FrameworkElementFactory(typeof(System.Windows.Shapes.Path),"Tick");
        tick.SetValue(System.Windows.Shapes.Path.DataProperty,Geometry.Parse("M 1,4.5 L 4.4,8 L 11,1"));
        tick.SetValue(System.Windows.Shapes.Shape.StrokeProperty,hc?SystemColors.HighlightTextBrush:Brushes.White);
        tick.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty,2d);
        tick.SetValue(System.Windows.Shapes.Shape.StrokeLineJoinProperty,PenLineJoin.Round);
        tick.SetValue(System.Windows.Shapes.Shape.StrokeStartLineCapProperty,PenLineCap.Round);
        tick.SetValue(System.Windows.Shapes.Shape.StrokeEndLineCapProperty,PenLineCap.Round);
        tick.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
        tick.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
        tick.SetValue(VisibilityProperty,Visibility.Hidden);
        box.AppendChild(tick);
        layout.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template=new ControlTemplate(typeof(CheckBox)){VisualTree=row};
        void When(DependencyProperty property,params Setter[] setters)
        {
            var trigger=new Trigger{Property=property,Value=true};
            foreach(var setter in setters)trigger.Setters.Add(setter);
            template.Triggers.Add(trigger);
        }
        When(IsCheckedProperty,new Setter(Border.BackgroundProperty,accent,"Box"),
            new Setter(Border.BorderBrushProperty,accent,"Box"),new Setter(VisibilityProperty,Visibility.Visible,"Tick"));
        When(IsMouseOverProperty,new Setter(Border.BorderBrushProperty,accent,"Box"),
            new Setter(Border.BackgroundProperty,hc?paper:Ink(235,239,249),"Row"));
        When(IsPressedProperty,new Setter(Border.BackgroundProperty,hc?paper:Ink(224,231,251),"Row"));
        var disabled=new Trigger{Property=IsEnabledProperty,Value=false};
        disabled.Setters.Add(new Setter(OpacityProperty,hc?1d:.55d,"Row"));
        disabled.Setters.Add(new Setter(CursorProperty,Cursors.Arrow));
        template.Triggers.Add(disabled);
        Template=template;
    }
}

// The compact dialog has to scroll. Retain the standard ScrollBar commands,
// mouse capture and drag handling, with a wider hit area than the visible thumb.
internal sealed class LoginScrollTrack:Track
{
    public LoginScrollTrack()
    {
        Orientation=Orientation.Vertical;
        IsDirectionReversed=true;
        var clear=new FrameworkElementFactory(typeof(Border));
        clear.SetValue(Border.BackgroundProperty,Brushes.Transparent);
        var hit=new ControlTemplate(typeof(RepeatButton)){VisualTree=clear};
        DecreaseRepeatButton=new RepeatButton{Command=ScrollBar.PageUpCommand,Focusable=false,Template=hit};
        IncreaseRepeatButton=new RepeatButton{Command=ScrollBar.PageDownCommand,Focusable=false,Template=hit};

        var slot=new FrameworkElementFactory(typeof(Border));
        slot.SetValue(Border.BackgroundProperty,Brushes.Transparent);
        var line=new FrameworkElementFactory(typeof(Border),"Indicator");
        line.SetValue(WidthProperty,5d);
        line.SetValue(Border.CornerRadiusProperty,new CornerRadius(3));
        line.SetValue(Border.BackgroundProperty,new SolidColorBrush(Color.FromRgb(181,190,207)));
        slot.AppendChild(line);
        var template=new ControlTemplate(typeof(Thumb)){VisualTree=slot};
        var hover=new Trigger{Property=IsMouseOverProperty,Value=true};
        hover.Setters.Add(new Setter(Border.BackgroundProperty,new SolidColorBrush(Color.FromRgb(132,146,172)),"Indicator"));
        template.Triggers.Add(hover);
        var drag=new Trigger{Property=Thumb.IsDraggingProperty,Value=true};
        drag.Setters.Add(new Setter(Border.BackgroundProperty,new SolidColorBrush(Color.FromRgb(76,103,249)),"Indicator"));
        template.Triggers.Add(drag);
        Thumb=new Thumb{Focusable=false,Template=template};
    }

    internal static void Attach(ScrollViewer host)
    {
        if(SystemParameters.HighContrast)return;
        host.Loaded+=(_,_)=>{
            if(host.Template.FindName("PART_VerticalScrollBar",host) is not ScrollBar bar)return;
            bar.Width=12;
            bar.MinWidth=0;
            bar.Template=new ControlTemplate(typeof(ScrollBar)){
                VisualTree=new FrameworkElementFactory(typeof(LoginScrollTrack),"PART_Track")
            };
        };
    }
}


