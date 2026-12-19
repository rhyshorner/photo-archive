using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using PhotoArchive.Application.Geography;
using PhotoArchive.Application.Places;

namespace PhotoArchive.Desktop;

internal sealed class GeographicMapCanvas : Control
{
    public MapView View { get; private set; }=new();
    public IReadOnlyList<MapCluster> Clusters { get; set; }=[];
    public IReadOnlyList<SavedPlace> Places { get; set; }=[];
    public MapCoordinate? Position { get; private set; }
    public event Action? ViewChanged;
    public event Action<MapCluster>? Selected;
    public event Action<MapCoordinate>? PositionChosen;
    private StreamGeometry? land;
    private Point? last; private Point down;private double moved;
    public GeographicMapCanvas() { ClipToBounds=true;Focusable=true;Avalonia.Automation.AutomationProperties.SetName(this,"Offline geographic map"); }
    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer()=>new Avalonia.Automation.Peers.ControlAutomationPeer(this);
    public void ClearPosition(){Position=null;InvalidateVisual();}
    public void SetView(MapView view) {View=view.Normalised();Describe();InvalidateVisual();ViewChanged?.Invoke();}
    private void Describe()=>Avalonia.Automation.AutomationProperties.SetHelpText(this,FormattableString.Invariant($"Zoom {View.Zoom:F0}; centre {View.Latitude:F5}, {View.Longitude:F5}. Drag to pan, scroll to zoom, select blue markers or clusters. Orange circles are saved places."));
    public void SetBasemap(MapBasemap map)
    {
        var geometry=new StreamGeometry();using(var g=geometry.Open())foreach(var ring in map.Rings)
        {
            MapCoordinate? previous=null;var open=false;
            foreach(var p in ring) {
                if(previous is not null && Math.Abs(p.Longitude-previous.Longitude)>180) {if(open)g.EndFigure(false);open=false;}
                var point=new Point((p.Longitude+180)/360,(90-p.Latitude)/180);
                if(!open) {g.BeginFigure(point,false);open=true;}else g.LineTo(point);
                previous=p;
            }
            if(open)g.EndFigure(false);
        }
        land=geometry;InvalidateVisual();
    }
    private Point Project(MapCoordinate p) {var v=View.Project(p.Latitude,p.Longitude);return new(v.X*Bounds.Width,v.Y*Bounds.Height);}
    private static double Distance(Point a,Point b)=>Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));
    public override void Render(DrawingContext context)
    {
        var w=Bounds.Width;var h=Bounds.Height;if(w<=0||h<=0)return;
        context.FillRectangle(new SolidColorBrush(Color.Parse("#e9f2f7")),new Rect(Bounds.Size));
        var grid=new Pen(Brushes.LightGray,1);
        for(var lat=-90;lat<=90;lat+=30){var y=Project(new(lat,View.Longitude)).Y;context.DrawLine(grid,new(0,y),new(w,y));}
        for(var lon=-180;lon<180;lon+=30){var x=Project(new(View.Latitude,lon)).X;context.DrawLine(grid,new(x,0),new(x,h));}
        if(land is not null)for(var copy=-1;copy<=1;copy++)
        {
            var tx=(.5-(View.Longitude+180)*View.Zoom/360+copy*View.Zoom)*w;var ty=(.5-(90-View.Latitude)*View.Zoom/180)*h;
            using(context.PushTransform(new Matrix(View.Zoom*w,0,0,View.Zoom*h,tx,ty)))context.DrawGeometry(null,new Pen(Brushes.DarkSlateGray,1/(View.Zoom*Math.Max(w,h))),land);
        }
        foreach(var place in Places)
        {
            var ring=MapView.Circle(place.Definition.Latitude,place.Definition.Longitude,place.Definition.RadiusMetres);Point? previous=null;
            foreach(var coordinate in ring) {var point=Project(coordinate);if(previous is Point p && Math.Abs(point.X-p.X)<w/2)context.DrawLine(new Pen(Brushes.DarkOrange,2),p,point);previous=point;}
            var centre=Project(new(place.Definition.Latitude,place.Definition.Longitude));
            if(new Rect(Bounds.Size).Contains(centre))context.DrawText(Text(place.Name,11,Brushes.SaddleBrown),centre+new Vector(5,4));
        }
        foreach(var marker in Clusters)
        {
            var point=Project(new(marker.Latitude,marker.Longitude));var size=marker.Count>1?14:6;
            context.DrawEllipse(marker.Count>1?Brushes.DarkSlateBlue:Brushes.RoyalBlue,new Pen(Brushes.White,1),point,size,size);
            if(marker.Count>1){var text=Text(marker.Count.ToString(),11,Brushes.White);context.DrawText(text,point-new Vector(text.Width/2,text.Height/2));}
        }
        if(Position is { } position) {var p=Project(position);context.DrawLine(new Pen(Brushes.Firebrick,2),p-new Vector(8,0),p+new Vector(8,0));context.DrawLine(new Pen(Brushes.Firebrick,2),p-new Vector(0,8),p+new Vector(0,8));}
    }
    private static FormattedText Text(string value,int size,IBrush brush)=>new(value,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,Typeface.Default,size,brush);
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);if(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)return;last=down=e.GetPosition(this);moved=0;e.Pointer.Capture(this);Focus();
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);if(last is not Point previous)return;var point=e.GetPosition(this);var delta=point-previous;moved+=Distance(point,previous);
        if(moved>3){View=View.Pan(delta.X/Math.Max(1,Bounds.Width),delta.Y/Math.Max(1,Bounds.Height));Describe();InvalidateVisual();ViewChanged?.Invoke();}last=point;
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);if(last is null)return;last=null;e.Pointer.Capture(null);if(moved>4)return;
        var hit=Clusters.OrderBy(c=>Distance(Project(new(c.Latitude,c.Longitude)),down)).FirstOrDefault(c=>Distance(Project(new(c.Latitude,c.Longitude)),down)<=18);
        if(hit is not null){Selected?.Invoke(hit);return;}
        Position=View.At(down.X/Math.Max(1,Bounds.Width),down.Y/Math.Max(1,Bounds.Height));InvalidateVisual();PositionChosen?.Invoke(Position);
    }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e) {base.OnPointerWheelChanged(e);var p=e.GetPosition(this);SetView(View.Scale(Math.Pow(1.3,e.Delta.Y),p.X/Math.Max(1,Bounds.Width),p.Y/Math.Max(1,Bounds.Height)));e.Handled=true;}
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);switch(e.Key){case Key.Left:SetView(View.Pan(.15,0));break;case Key.Right:SetView(View.Pan(-.15,0));break;case Key.Up:SetView(View.Pan(0,.15));break;case Key.Down:SetView(View.Pan(0,-.15));break;case Key.Add:SetView(View.Scale(2));break;case Key.Subtract:SetView(View.Scale(.5));break;}
    }
}
