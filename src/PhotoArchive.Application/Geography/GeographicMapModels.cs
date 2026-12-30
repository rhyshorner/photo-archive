namespace PhotoArchive.Application.Geography;

public enum MapEvidence { Observed, ConfirmedPlace, Contextual, Conflicting, Stale, Insufficient }
public sealed record MapBrowseFilter(DateOnly? From = null, DateOnly? Through = null, string Name = "", Guid? Place = null, string? Pack = null);
public sealed record MapCluster(long Count, double Latitude, double Longitude, GeographicBox Box, Guid Representative);
public sealed record MapListItem(long Row, Guid Occurrence, Guid Source, string Name, string Path, string Evidence)
{
    public override string ToString() => $"{Name} · {Evidence}";
}
public sealed record MapListPage(IReadOnlyList<MapListItem> Items, long? Next);
public sealed record MapCoordinate(double Latitude, double Longitude);
public sealed record MapBasemap(IReadOnlyList<IReadOnlyList<MapCoordinate>> Rings, string Attribution);
public interface IOfflineBasemap { MapBasemap ReadBasemap(CancellationToken cancellation = default); }

// A linear plate-carree view includes the poles. It is a browsing projection, never a distance ruler.
public sealed record MapView(double Latitude = 0, double Longitude = 0, double Zoom = 1)
{
    public MapView Normalised() { var z = Math.Clamp(Zoom, 1, 4096); return new(Math.Clamp(Latitude,-90+90/z,90-90/z),Wrap(Longitude),z); }
    public static double Wrap(double longitude) => ((longitude + 180) % 360 + 360) % 360 - 180;
    public GeographicBox Box => Zoom <= 1 ? new(-90,-180,90,180) : new(Math.Max(-90,Latitude-90/Zoom),Wrap(Longitude-180/Zoom),Math.Min(90,Latitude+90/Zoom),Wrap(Longitude+180/Zoom));
    public MapCoordinate At(double x, double y) => new(Math.Clamp(Latitude+(0.5-y)*180/Zoom,-90,90),Wrap(Longitude+(x-0.5)*360/Zoom));
    public (double X,double Y) Project(double latitude,double longitude) => (0.5+Wrap(longitude-Longitude)*Zoom/360,0.5-(latitude-Latitude)*Zoom/180);
    public MapView Pan(double dx,double dy) => new MapView(Latitude+dy*180/Zoom,Longitude-dx*360/Zoom,Zoom).Normalised();
    public MapView Scale(double factor,double x=.5,double y=.5)
    {
        var anchor=At(x,y);var next=(this with { Zoom=Math.Clamp(Zoom*factor,1,4096) }).Normalised();var moved=next.At(x,y);
        return new MapView(next.Latitude+anchor.Latitude-moved.Latitude,next.Longitude+Wrap(anchor.Longitude-moved.Longitude),next.Zoom).Normalised();
    }
    public static MapView Fit(GeographicBox box)
    {
        GeographicMath.ValidateBox(box);var span=box.West<=box.East?box.East-box.West:360-box.West+box.East;
        return new MapView((box.South+box.North)/2,Wrap(box.West+span/2),Math.Min(360/Math.Max(span*1.15,.01),180/Math.Max((box.North-box.South)*1.15,.005))).Normalised();
    }
    public static MapView FitPoints(IEnumerable<MapCoordinate> coordinates)
    {
        var points=coordinates.ToArray();if(points.Length==0)return new();var longitude=points.Select(p=>Wrap(p.Longitude)+180).Order().ToArray();
        var gap=-1d;var start=0d;for(var n=0;n<longitude.Length;n++){var next=n+1<longitude.Length?longitude[n+1]:longitude[0]+360;var space=next-longitude[n];if(space>gap){gap=space;start=next%360;}}
        return Fit(new(points.Min(p=>p.Latitude),Wrap(start-180),points.Max(p=>p.Latitude),Wrap(start+360-gap-180)));
    }
    public static IReadOnlyList<MapCoordinate> Circle(double latitude,double longitude,double metres)
    {
        const double r=Math.PI/180;var a=metres/GeographicMath.EarthRadiusMetres;var lat=latitude*r;var lon=longitude*r;
        return Enumerable.Range(0,97).Select(i=>{
            var bearing=i*Math.PI/48;var y=Math.Asin(Math.Sin(lat)*Math.Cos(a)+Math.Cos(lat)*Math.Sin(a)*Math.Cos(bearing));
            var x=lon+Math.Atan2(Math.Sin(bearing)*Math.Sin(a)*Math.Cos(lat),Math.Cos(a)-Math.Sin(lat)*Math.Sin(y));return new MapCoordinate(y/r,Wrap(x/r));}).ToArray();
    }
}
