#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using SQLite;
using BruTile.MbTiles;
using Wyklad_projekt.Geo;
using Wyklad_projekt.Models;

namespace Wyklad_projekt.Gtfs
{
    public static class ZtmGtfsLoader
    {
        // 3 = bus w GTFS
        public static List<RouteOption> LoadRoutesWithStops(
            string zipPath,
            bool busesOnly,
            string? warsawBoundaryGeoJsonPath = null,
            bool requireAllStopsInBoundary = false)
        {
            if (!File.Exists(zipPath))
                throw new FileNotFoundException($"Nie znaleziono pliku GTFS: {zipPath}");

            WarsawBoundary? boundary = null;
            if (requireAllStopsInBoundary && !string.IsNullOrWhiteSpace(warsawBoundaryGeoJsonPath))
            {
                var full = Path.IsPathRooted(warsawBoundaryGeoJsonPath)
                    ? warsawBoundaryGeoJsonPath
                    : Path.Combine(AppContext.BaseDirectory, warsawBoundaryGeoJsonPath);

                if (File.Exists(full))
                    boundary = new WarsawBoundary(full);
                else
                    throw new FileNotFoundException($"Brak pliku granicy Warszawy: {full}");
            }

            using var zip = ZipFile.OpenRead(zipPath);

            // ---------- STOPS ----------
            var stopRows = ReadCsv<StopRow>(zip, "stops.txt");

            var stopIdToName = stopRows
                .Where(s => !string.IsNullOrWhiteSpace(s.stop_id))
                .GroupBy(s => s.stop_id)
                .ToDictionary(
                    g => g.Key,
                    g =>
                    {
                        var first = g.First();
                        return string.IsNullOrWhiteSpace(first.stop_name) ? g.Key : first.stop_name;
                    });

            var stopIdToCoord = stopRows
                .Where(s => !string.IsNullOrWhiteSpace(s.stop_id))
                .GroupBy(s => s.stop_id)
                .ToDictionary(
                    g => g.Key,
                    g =>
                    {
                        var first = g.First();
                        return (lat: first.stop_lat, lon: first.stop_lon);
                    });

            // ---------- ROUTES ----------
            var routeRows = ReadCsv<RouteRow>(zip, "routes.txt")
                .Where(r => !string.IsNullOrWhiteSpace(r.route_id))
                .ToList();

            if (busesOnly)
                routeRows = routeRows.Where(r => r.route_type == 3).ToList();

            var routeIdToLine = routeRows.ToDictionary(
                r => r.route_id,
                r => string.IsNullOrWhiteSpace(r.route_short_name) ? r.route_id : r.route_short_name);

            // ---------- TRIPS (zbieramy wszystkie tripy dla bus routes) ----------
            // (routeId, dir, headsign) -> licznik
            var headsignCounts = new Dictionary<(string routeId, int dir, string headsign), int>();
            // (routeId, dir, headsign) -> lista tripId
            var tripIdsByHeadsign = new Dictionary<(string routeId, int dir, string headsign), List<string>>();
            // Wszystkie tripy, które nas interesują
            var relevantTripIds = new HashSet<string>();

            foreach (var t in StreamCsv<TripRow>(zip, "trips.txt"))
            {
                if (string.IsNullOrWhiteSpace(t.route_id) || string.IsNullOrWhiteSpace(t.trip_id))
                    continue;

                if (!routeIdToLine.ContainsKey(t.route_id))
                    continue;

                var dir = t.direction_id;
                var headsign = string.IsNullOrWhiteSpace(t.trip_headsign) ? $"Kierunek {dir}" : t.trip_headsign.Trim();

                var key = (t.route_id, dir, headsign);

                headsignCounts[key] = headsignCounts.TryGetValue(key, out var c) ? c + 1 : 1;

                if (!tripIdsByHeadsign.TryGetValue(key, out var list))
                {
                    list = new List<string>();
                    tripIdsByHeadsign[key] = list;
                }
                list.Add(t.trip_id);

                relevantTripIds.Add(t.trip_id);
            }

            // ---------- STOP_TIMES (dla wszystkich relevantTripIds) ----------
            var tripStops = new Dictionary<string, List<(int seq, string stopId)>>();

            foreach (var st in StreamCsv<StopTimeRow>(zip, "stop_times.txt"))
            {
                if (string.IsNullOrWhiteSpace(st.trip_id) || string.IsNullOrWhiteSpace(st.stop_id))
                    continue;

                if (!relevantTripIds.Contains(st.trip_id))
                    continue;

                if (!tripStops.TryGetValue(st.trip_id, out var list))
                {
                    list = new List<(int seq, string stopId)>();
                    tripStops[st.trip_id] = list;
                }

                list.Add((st.stop_sequence, st.stop_id));
            }

            // ---------- Jeśli mamy granicę -> wyliczamy tripOk ----------
            Dictionary<string, bool>? tripOk = null;
            if (boundary != null)
            {
                tripOk = new Dictionary<string, bool>(capacity: tripStops.Count);

                foreach (var kv in tripStops)
                {
                    var tripId = kv.Key;
                    var stops = kv.Value;

                    bool ok = true;
                    foreach (var (_, stopId) in stops)
                    {
                        if (!stopIdToCoord.TryGetValue(stopId, out var c))
                        {
                            ok = false;
                            break;
                        }

                        // boundary.Covers wymaga (lon, lat)
                        if (!boundary.Covers(c.lon, c.lat))
                        {
                            ok = false;
                            break;
                        }
                    }

                    tripOk[tripId] = ok;
                }
            }

            // ---------- Wybór najlepszego (routeId,dir) wśród tripów OK ----------
            // (routeId, dir) -> (headsign, tripId)
            var chosenDir = new Dictionary<(string routeId, int dir), (string headsign, string tripId)>();

            foreach (var group in headsignCounts.GroupBy(x => (x.Key.routeId, x.Key.dir)))
            {
                var routeId = group.Key.routeId;
                var dir = group.Key.dir;

                // sortujemy headsigny po popularności, ale wybieramy pierwszy, który ma jakiś trip OK
                foreach (var candidate in group.OrderByDescending(x => x.Value))
                {
                    var headsignKey = candidate.Key; // (routeId, dir, headsign)
                    if (!tripIdsByHeadsign.TryGetValue(headsignKey, out var candidatesTrips))
                        continue;

                    string? repTrip = null;

                    foreach (var tripId in candidatesTrips)
                    {
                        // jeśli nie filtrujemy granicą -> pierwszy lepszy
                        if (tripOk == null)
                        {
                            repTrip = tripId;
                            break;
                        }

                        if (tripOk.TryGetValue(tripId, out var ok) && ok)
                        {
                            repTrip = tripId;
                            break;
                        }
                    }

                    if (repTrip != null)
                    {
                        chosenDir[(routeId, dir)] = (headsignKey.headsign, repTrip);
                        break;
                    }
                }
            }

            // ---------- Składamy RouteOption ----------
            var result = new List<RouteOption>();

            foreach (var kvp in routeIdToLine)
            {
                var routeId = kvp.Key;
                var line = kvp.Value;

                chosenDir.TryGetValue((routeId, 0), out var d0);
                chosenDir.TryGetValue((routeId, 1), out var d1);

                var dirAName = string.IsNullOrWhiteSpace(d0.headsign) ? "Kierunek 0" : d0.headsign;
                var dirBName = string.IsNullOrWhiteSpace(d1.headsign) ? "" : d1.headsign;

                var stopsA = ResolveStops(tripStops, d0.tripId, stopIdToName);
                var stopsB = ResolveStops(tripStops, d1.tripId, stopIdToName);

                // jeśli wymagamy 100% w Warszawie, ale nie ma żadnego kierunku -> wylatuje
                if (requireAllStopsInBoundary && boundary != null)
                {
                    // tu zostawiamy route jeśli ma przynajmniej 1 kierunek, który przeszedł filtr
                    // (bo chosenDir już wybiera tylko tripy OK)
                    if ((stopsA.Count == 0) && (stopsB.Count == 0))
                        continue;
                }

                result.Add(new RouteOption
                {
                    RouteId = routeId,
                    Line = line,
                    DirectionA = dirAName,
                    DirectionB = dirBName,
                    StopsA = stopsA,
                    StopsB = stopsB
                });
            }

            return result
                .OrderBy(r => ParseLineSortKey(r.Line).num ?? int.MaxValue)
                .ThenBy(r => r.Line)
                .ToList();
        }

        // Twoja metoda grupowania linii (LineOption) zostaje – tylko dodaliśmy parametry filtra
        public static List<LineOption> LoadLinesWithStops(
            string zipPath,
            bool busesOnly,
            string? warsawBoundaryGeoJsonPath = null,
            bool requireAllStopsInBoundary = false)
        {
            var variants = LoadRoutesWithStops(zipPath, busesOnly, warsawBoundaryGeoJsonPath, requireAllStopsInBoundary);

            var grouped = variants
                .GroupBy(v => v.Line)
                .OrderBy(g => ParseLineSortKey(g.Key).num ?? int.MaxValue)
                .ThenBy(g => g.Key);

            var result = new List<LineOption>();

            foreach (var g in grouped)
            {
                var main = g.OrderByDescending(v => (v.StopsA?.Count ?? 0) + (v.StopsB?.Count ?? 0)).First();

                var line = new LineOption
                {
                    Line = g.Key,
                    DirectionA = main.DirectionA,
                    DirectionB = main.DirectionB
                };

                var allChoices = new List<(string baseName, List<string> stops)>();

                foreach (var v in g)
                {
                    if (v.StopsA != null && v.StopsA.Count > 0 && !string.IsNullOrWhiteSpace(v.DirectionA))
                        allChoices.Add((v.DirectionA, v.StopsA));

                    if (v.StopsB != null && v.StopsB.Count > 0 && !string.IsNullOrWhiteSpace(v.DirectionB))
                        allChoices.Add((v.DirectionB, v.StopsB));
                }

                foreach (var cg in allChoices.GroupBy(x => x.baseName))
                {
                    int idx = 1;
                    foreach (var item in cg)
                    {
                        var name = $"{cg.Key}_v{idx}";
                        line.AddChoice(name, item.stops);
                        idx++;
                    }
                }

                // Jeśli po filtrze nie ma żadnych wariantów -> nie pokazujemy linii
                if (line.Directions.Count > 0)
                    result.Add(line);
            }

            return result;
        }

        private static List<string> ResolveStops(
            Dictionary<string, List<(int seq, string stopId)>> tripStops,
            string tripId,
            Dictionary<string, string> stopIdToName)
        {
            if (string.IsNullOrWhiteSpace(tripId)) return new List<string>();
            if (!tripStops.TryGetValue(tripId, out var list)) return new List<string>();

            return list
                .OrderBy(x => x.seq)
                .Select(x => stopIdToName.TryGetValue(x.stopId, out var name) ? name : x.stopId)
                .ToList();
        }

        private static (int? num, string raw) ParseLineSortKey(string line)
        {
            if (int.TryParse(line, out var n)) return (n, line);
            return (null, line);
        }

        private static List<T> ReadCsv<T>(ZipArchive zip, string entryName) where T : class, new()
        {
            using var stream = OpenZipEntry(zip, entryName);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using var csv = new CsvReader(reader, CreateCsvConfig());
            return csv.GetRecords<T>().ToList();
        }

        private static IEnumerable<T> StreamCsv<T>(ZipArchive zip, string entryName) where T : class, new()
        {
            using var stream = OpenZipEntry(zip, entryName);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using var csv = new CsvReader(reader, CreateCsvConfig());

            while (csv.Read())
            {
                T record;
                try { record = csv.GetRecord<T>(); }
                catch { continue; }
                yield return record;
            }
        }

        private static Stream OpenZipEntry(ZipArchive zip, string entryName)
        {
            var entry = zip.GetEntry(entryName);
            if (entry == null)
                throw new FileNotFoundException($"Brak pliku {entryName} w GTFS ZIP");
            return entry.Open();
        }

        private static CsvConfiguration CreateCsvConfig()
        {
            return new CsvConfiguration(CultureInfo.InvariantCulture)
            {
                HasHeaderRecord = true,
                MissingFieldFound = null,
                BadDataFound = null,
                HeaderValidated = null,
                DetectColumnCountChanges = false,
                PrepareHeaderForMatch = args =>
                {
                    var h = (args.Header ?? string.Empty).Trim();
                    return h.TrimStart('\uFEFF');
                }
            };
        }

        public static Dictionary<string, (double lat, double lon)> LoadStopNameToCoords(string zipPath)
        {
            if (!File.Exists(zipPath))
                throw new FileNotFoundException($"Nie znaleziono pliku GTFS: {zipPath}");

            using var zip = ZipFile.OpenRead(zipPath);

            // wczytujemy stops.txt
            var stops = ReadCsv<StopRow>(zip, "stops.txt");

            // mapujemy stop_name -> (lat, lon)
            // UWAGA: jeśli nazwy się powtarzają, bierzemy pierwszą (TryAdd)
            var dict = new Dictionary<string, (double lat, double lon)>(StringComparer.OrdinalIgnoreCase);

            foreach (var s in stops)
            {
                if (string.IsNullOrWhiteSpace(s.stop_name)) continue;
                dict.TryAdd(s.stop_name.Trim(), (s.stop_lat, s.stop_lon));
            }

            return dict;
        }




        // --- Minimalne modele CSV ---
        private sealed class RouteRow
        {
            public string route_id { get; set; } = "";
            public string route_short_name { get; set; } = "";
            public int route_type { get; set; }
        }

        private sealed class TripRow
        {
            public string route_id { get; set; } = "";
            public string trip_id { get; set; } = "";
            public int direction_id { get; set; } = 0;
            public string trip_headsign { get; set; } = "";
        }

        private sealed class StopTimeRow
        {
            public string trip_id { get; set; } = "";
            public string stop_id { get; set; } = "";
            public int stop_sequence { get; set; } = 0;
        }

        private sealed class StopRow
        {
            public string stop_id { get; set; } = "";
            public string stop_name { get; set; } = "";
            public double stop_lat { get; set; }
            public double stop_lon { get; set; }
        }
    }
}
