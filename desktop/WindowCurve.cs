using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Lacr;

internal static class WindowCurve
{
    private static readonly Point[] Quadrant =
    [
        new(-.15,0),new(.028683761487081752,0),new(.1153858961047797,0),new(.219002112,.015299712),
        new(.654738688,.079639488),new(.920360512,.345261312),new(.984700288,.780997888),
        new(1,.8846141038952203),new(1,.9713162385129182),new(1,1.15)
    ];

    internal static StreamGeometry Surface(double w,double h,double radius)
    {
        var outline=new StreamGeometry();
        double r=Math.Min(radius*1.1,Math.Min(w,h)/2.3);
        using (var sink=outline.Open())
        {
            void Corner(double x,double y,int u,int v)
            {
                Point At(Point p)=>new(x+r*(u*p.X-v*p.Y),y+r*(v*p.X+u*p.Y));
                sink.LineTo(At(Quadrant[0]),true,true);
                for(int i=1;i<Quadrant.Length;i+=3)
                    sink.BezierTo(At(Quadrant[i]),At(Quadrant[i+1]),At(Quadrant[i+2]),true,true);
            }
            sink.BeginFigure(new Point(1.15*r,0),true,true);
            Corner(w-r,0,1,0);
            Corner(w,h-r,0,1);
            Corner(r,h,-1,0);
            Corner(0,r,0,-1);
        }
        outline.Freeze();
        return outline;
    }
}

internal sealed class SurfaceButton:Button
{
    internal bool UseFocusAdorner {get;init;}
    private StreamGeometry? outline;
    private static readonly Brush normal=new SolidColorBrush(Color.FromRgb(236,239,245));
    private static readonly Brush hover=new SolidColorBrush(Color.FromArgb(22,12,27,52));
    private static readonly Brush pressed=new SolidColorBrush(Color.FromArgb(42,12,27,52));
    internal SurfaceButton()
    {
        var content=new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        content.SetValue(FrameworkElement.MarginProperty,new Thickness(18,8,18,8));
        Template=new ControlTemplate(typeof(Button)){VisualTree=content};
        FontSize=14;
        MinHeight=38;
        Background=normal;
        Foreground=new SolidColorBrush(Color.FromRgb(25,33,57));
        Cursor=System.Windows.Input.Cursors.Hand;
        IsEnabledChanged+=(_,_)=>Opacity=IsEnabled?1:.52;
    }
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if(e.Property==IsPressedProperty||e.Property==IsMouseOverProperty||e.Property==IsKeyboardFocusedProperty)
            InvalidateVisual();
    }
    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        outline=null;
        base.OnRenderSizeChanged(info);
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        outline??=WindowCurve.Surface(ActualWidth,ActualHeight,12);
        dc.DrawGeometry(Background,!UseFocusAdorner&&IsKeyboardFocused?new Pen(Brushes.DodgerBlue,2):null,outline);
        if(IsMouseOver||IsPressed)dc.DrawGeometry(IsPressed?pressed:hover,null,outline);
    }
}
