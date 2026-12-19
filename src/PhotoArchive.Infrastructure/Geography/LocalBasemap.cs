using Microsoft.Data.Sqlite;
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
using NetTopologySuite.Simplify;
using PhotoArchive.Application.Geography;

namespace PhotoArchive.Infrastructure.Geography;

public sealed partial class LocalReverseGeocoder
{
    private MapBasemap? basemap;
    private string? basemapIdentity;
    public MapBasemap ReadBasemap(CancellationToken cancellation=default)
    {
        lock(gate)
        {
            Refresh();if(!info.Available || australian)return new([],"Offline coordinate grid; worldwide Natural Earth pack unavailable.");
            if(basemap is not null && basemapIdentity==info.Identity)return basemap;
            using var q=connection!.CreateCommand();q.CommandText="SELECT p.wkb FROM parts p JOIN features f ON f.id=p.feature WHERE f.level=0 AND p.wkb IS NOT NULL ORDER BY p.id LIMIT 8193";
            using var registration=cancellation.Register(q.Cancel);using var r=q.ExecuteReader();var rings=new List<IReadOnlyList<MapCoordinate>>();long bytes=0;var points=0;var count=0;
            while(r.Read())
            {
                cancellation.ThrowIfCancellationRequested();var blob=(byte[])r[0];bytes+=blob.Length;
                if(++count>8192 || bytes>32_000_000 || blob.Length>2_000_000)return new([],"Offline coordinate grid; basemap geometry exceeded display limits.");
                var polygon=new WKBReader().Read(blob);
                void Add(Geometry geometry)
                {
                    if(geometry is Polygon p) {var coords=DouglasPeuckerSimplifier.Simplify(p.ExteriorRing,.15).Coordinates;points+=coords.Length;if(points<=100_000)rings.Add(coords.Select(x=>new MapCoordinate(x.Y,x.X)).ToArray());}
                    else for(var n=0;n<geometry.NumGeometries;n++)if(geometry.GetGeometryN(n) is Polygon p2)Add(p2);
                }
                Add(polygon);if(points>100_000)return new([],"Offline coordinate grid; basemap point limit exceeded.");
            }
            basemapIdentity=info.Identity;return basemap=new(rings,"Natural Earth 5.1.1 · public domain · generalised de facto boundaries, not authoritative borders.");
        }
    }
}
