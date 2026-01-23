#nullable enable
using NetTopologySuite.Geometries;
using NetTopologySuite.IO;
//using NetTopologySuite.IO.GeoJSON;
using System.IO;

namespace Wyklad_projekt.Geo
{
    public sealed class WarsawBoundary
    {
        private readonly Geometry _geom;
        private readonly Envelope _bbox;

        public WarsawBoundary(string geoJsonPath)
        {
            var json = File.ReadAllText(geoJsonPath);
            var reader = new GeoJsonReader();
            _geom = reader.Read<Geometry>(json);
            _bbox = _geom.EnvelopeInternal;
        }

        // true = punkt jest wewnątrz LUB na granicy
        public bool Covers(double lon, double lat)
        {
            // szybki reject po bbox
            if (!_bbox.Contains(lon, lat)) return false;

            var p = new Point(lon, lat) { SRID = 4326 };
            return _geom.Covers(p);
        }
    }
}
