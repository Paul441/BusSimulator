using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BruTile.MbTiles;
using Mapsui;
using Mapsui.Extensions;
using Mapsui.Layers;
using Mapsui.Projections;
using Mapsui.Styles;
using Mapsui.Tiling.Layers;
using SQLite;
using Wyklad_projekt.Models;
//using Mapsui;


namespace Wyklad_projekt
{
    public partial class MapWindow : Window
    {
        private MPoint _homeCenter = new MPoint(0, 0);
        private MRect? _mapExtent = null;
        private MemoryLayer? _stopsLayer;
        private MemoryLayer? _busesLayer;
        private List<Mapsui.IFeature> _busFeatures = new();

        // --- NOWE POLA DO OBSŁUGI WIELU TRAS ---
        private class DesignedRoute
        {
            public string Name { get; set; }
            public List<MPoint> Points { get; set; } = new List<MPoint>();
            public Mapsui.Styles.Color Color { get; set; }

            // NOWE POLA: Konfiguracja symulacji
            public int SpeedKmh { get; set; }
            public double StartDelaySeconds { get; set; }
        }

        // Lista wszystkich zatwierdzonych tras
        private List<DesignedRoute> _allDesignedRoutes = new List<DesignedRoute>();

        // Punkty aktualnie rysowanej (jeszcze niezatwierdzonej) trasy
        private List<MPoint> _currentTempPoints = new List<MPoint>();
        private MemoryLayer? _tempLayer; // Warstwa do rysowania "na żywo"

        // Kolory dla kolejnych autobusów (żeby się różniły)
        private readonly Mapsui.Styles.Color[] _busColors = new[]
        {
            Mapsui.Styles.Color.Blue,
            Mapsui.Styles.Color.Green,
            Mapsui.Styles.Color.Orange,
            Mapsui.Styles.Color.Violet,
            Mapsui.Styles.Color.Cyan,
            Mapsui.Styles.Color.Black // Ostateczność
        };


        //private readonly IReadOnlyList<SimulationRequest> _requests;
        //private Dictionary<string, (double lat, double lon)> _stopCoords = new();

        private Dictionary<string, (double lat, double lon)> _stopCoords = new(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyList<SimulationRequest> _requests = Array.Empty<SimulationRequest>();



        private readonly DispatcherTimer _simulationTimer = new DispatcherTimer();

        private readonly DispatcherTimer _tickTimer = new DispatcherTimer();
        private readonly System.Diagnostics.Stopwatch _sw = new System.Diagnostics.Stopwatch();
        private TimeSpan _lastTick = TimeSpan.Zero;

        private const double DwellSeconds = 15.0; // postój na przystanku (na razie stały)

        private sealed class BusSim
        {
            public SimulationRequest Req = null!;
            public int NextStopIndex;            // index docelowego stopu
            public double X, Y;                  // pozycja w EPSG:3857
            public double SpeedMps;              // m/s
            public double StartDelaySec;         // sekundy
            public double WaitSec;               // ile jeszcze stoi (dwell)
            public bool Started;
            public bool Finished;

             public PointFeature Marker = null!;
            public int FeatureIndex;
            // public Mapsui.IFeature Marker = null!;

        }

        private readonly List<BusSim> _buses = new();

        private int _elapsedSeconds = 0;

        private bool _limitsApplied = false;

        public MapWindow(IReadOnlyList<SimulationRequest> requests)
        {
            InitializeComponent();
            _requests = requests;
            InitializeLogic(requests);
        }

        public MapWindow() : this(new List<SimulationRequest>())
        {
        }

        private void InitializeLogic(IReadOnlyList<SimulationRequest> requests)
        {

            var zipPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Gtfs", "ztm_gtfs.zip");
            _stopCoords = Wyklad_projekt.Gtfs.ZtmGtfsLoader.LoadStopNameToCoords(zipPath);
            FillStopPoints(_requests);



            // Timer
            _simulationTimer.Interval = TimeSpan.FromSeconds(1);
            _simulationTimer.Tick += Timer_Tick;
            //_simulationTimer.Start();

            // Środek Warszawy
            var coords = SphericalMercator.FromLonLat(21.0122, 52.2297);
            _homeCenter = new MPoint(coords.x, coords.y);

            // Tekst w panelu
            var sb = new StringBuilder();
            sb.AppendLine($"Liczba autobusów: {requests.Count}");
            sb.AppendLine("---------------------------------");
            foreach (var r in requests)
                sb.AppendLine($"Linia {r.Line} ({r.Variant})");

            RawText.Text = sb.ToString();

            _tickTimer.Interval = TimeSpan.FromMilliseconds(33); // ~30 FPS
            _tickTimer.Tick += TickTimer_Tick;

            Loaded += (_, __) => InitOfflineMap();
            Unloaded += (_, __) => _simulationTimer.Stop();
        }

        private void FillStopPoints(IReadOnlyList<SimulationRequest> requests)
        {
            foreach (var r in requests)
            {
                r.StopPoints.Clear();

                foreach (var name in r.Stops)
                {
                    if (_stopCoords.TryGetValue(name, out var c))
                    {
                        r.StopPoints.Add(new StopPoint
                        {
                            Name = name,
                            Lat = c.lat,
                            Lon = c.lon
                        });
                    }
                }
            }
        }

        private void Timer_Tick(object? sender, EventArgs e)
        {
            _elapsedSeconds++;
            var time = TimeSpan.FromSeconds(_elapsedSeconds);
            TimerText.Text = $"Czas: {time:hh\\:mm\\:ss}";
        }

        private string ResolveMbtilesPath()
        {
            // 1) jeśli wrzucisz Warsaw.mbtiles do folderu output (bin/Debug...), zadziała bez zmiany ścieżki
            var local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Warsaw.mbtiles");
            if (File.Exists(local)) return local;

            // 2) fallback: Twoja ścieżka
            return @"D:\Warsaw.mbtiles";
        }

        private void InitOfflineMap()
        {
            var mbtilesPath = ResolveMbtilesPath();

            if (!File.Exists(mbtilesPath))
            {
                MessageBox.Show($"Brak pliku: {mbtilesPath}");
                return;
            }

            try
            {
                var map = new Map();
                map.Widgets.Clear();

                var tileSource = new MbTilesTileSource(new SQLiteConnectionString(mbtilesPath, false));
                var tileLayer = new TileLayer(tileSource) { Name = "Warsaw" };
                map.Layers.Add(tileLayer);

                _mapExtent = tileLayer.Extent;
                _limitsApplied = false;

                // WPIĘCIE MAPY
                MyMapControl.Map = map;
                DrawStopsAndInitialBuses();
                AddStopsAndBusesLayers(_requests);
                MyMapControl.Refresh();

                // Obsługa rysowania za pomocą zdarzenia myszki WPF
                MyMapControl.MouseRightButtonDown += (s, e) =>
                {
                        var screenPosition = e.GetPosition(MyMapControl);
                        var worldPosition = MyMapControl.Map.Navigator.Viewport.ScreenToWorld(screenPosition.X, screenPosition.Y);

                        if (worldPosition != null)
                        {
                            // Dodajemy punkt do TYMCZASOWEJ listy
                            _currentTempPoints.Add(worldPosition);

                            // Odświeżamy wizualizację kropkami
                            RefreshTempLayer();
                        }
                };


                // Eliminacja "odskakiwania": wyłącz fling/inercję (jeśli dostępne w Twojej wersji)
                TrySetProperty(MyMapControl, "UseFling", false);

                // Ustaw HOME + limity po tym, jak kontrolka ma rozmiar (ważne!)
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // Ustaw widok na kafelki
                    if (_mapExtent != null)
                    {
                        MyMapControl.Map.Navigator.ZoomToBox(_mapExtent);
                        ConfigureNavigationLimits(MyMapControl.Map, _mapExtent);
                        ApplyZoomOutLimitToCurrentView(); // blokuje zoom-out na "pełny extent"
                    }
                    else
                    {
                        MyMapControl.Map.Navigator.CenterOn(_homeCenter);
                        MyMapControl.Map.Navigator.ZoomTo(5);
                    }

                    // Fokus pomaga na stabilniejsze dragowanie w WPF
                    MyMapControl.Focus();

                }), DispatcherPriority.Loaded);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Błąd mapy: " + ex.Message);
            }
        }

        // 1. Rozpoczęcie nowej trasy (czyści tymczasowe punkty)
        private void StartNewRoute_Click(object sender, RoutedEventArgs e)
        {
            _currentTempPoints.Clear();
            RefreshTempLayer();
            MessageBox.Show("Rysowanie nowej trasy: Klikaj PRAWYM przyciskiem myszy na mapie, aby stawiać przystanki.");
        }

        // 2. Rysowanie kropek "w trakcie" (na bieżąco)
        private void RefreshTempLayer()
        {
            if (MyMapControl.Map == null) return;
            if (_tempLayer != null) MyMapControl.Map.Layers.Remove(_tempLayer);

            var features = _currentTempPoints.Select(p => new PointFeature(p)).ToList();

            _tempLayer = new MemoryLayer
            {
                Name = "TempRoute",
                Features = features,
                // ZMIANA: SymbolScale na 0.5 (mniejsze) i kolor Black (czarny) - lepiej widać na jasnej mapie
                Style = new SymbolStyle { Fill = new Brush(Color.Black), SymbolScale = 0.5 }
            };

            MyMapControl.Map.Layers.Add(_tempLayer);
            MyMapControl.Refresh();
        }

        // 3. Zatwierdzenie trasy (przenosi z Temp do AllRoutes)
        private void FinishCurrentRoute_Click(object sender, RoutedEventArgs e)
        {
            if (_currentTempPoints.Count < 2)
            {
                MessageBox.Show("Trasa musi mieć minimum 2 punkty!");
                return;
            }

            // 1. TWORZENIE OKIENKA KONFIGURACJI (Dynamicznie w kodzie)
            var dialog = new Window
            {
                Title = "Konfiguracja Autobusu",
                Width = 300,
                Height = 250,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 30, 30)) // Ciemne tło
            };

            var stack = new StackPanel { Margin = new Thickness(20) };

            // Pole prędkości
            var lblSpeed = new TextBlock { Text = "Prędkość (km/h):", Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(0, 0, 0, 5) };
            var txtSpeed = new TextBox { Text = "60", Padding = new Thickness(5) };

            // Pole opóźnienia
            var lblDelay = new TextBlock { Text = "Opóźnienie startu (sekundy):", Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(0, 15, 0, 5) };
            var txtDelay = new TextBox { Text = "0", Padding = new Thickness(5) };

            // Przycisk OK
            var btnOk = new Button
            {
                Content = "ZATWIERDŹ",
                Height = 40,
                Margin = new Thickness(0, 20, 0, 0),
                Background = System.Windows.Media.Brushes.Orange,
                FontWeight = FontWeights.Bold
            };
            btnOk.Click += (s, args) => { dialog.DialogResult = true; };

            stack.Children.Add(lblSpeed);
            stack.Children.Add(txtSpeed);
            stack.Children.Add(lblDelay);
            stack.Children.Add(txtDelay);
            stack.Children.Add(btnOk);
            dialog.Content = stack;

            // 2. WYŚWIETLENIE OKNA I POBRANIE DANYCH
            bool? result = dialog.ShowDialog();

            if (result == true)
            {
                // Parsowanie danych (zabezpieczone)
                if (!int.TryParse(txtSpeed.Text, out int speed)) speed = 60;
                if (!double.TryParse(txtDelay.Text, out double delay)) delay = 0;

                // Wybieramy kolor
                var color = _busColors[_allDesignedRoutes.Count % _busColors.Length];

                // 3. ZAPIS TRASY Z PARAMETRAMI
                var newRoute = new DesignedRoute
                {
                    Name = $"Autobus {_allDesignedRoutes.Count + 1}",
                    Points = new List<MPoint>(_currentTempPoints),
                    Color = color,
                    SpeedKmh = speed,        // Zapisujemy wybraną prędkość
                    StartDelaySeconds = delay // Zapisujemy wybrane opóźnienie
                };

                _allDesignedRoutes.Add(newRoute);
                AddPermanentLayer(newRoute);

                _currentTempPoints.Clear();
                RefreshTempLayer();

                UpdateInfoPanel();

                MessageBox.Show($"Zatwierdzono!\nPrędkość: {speed} km/h\nStart po: {delay} sek.");
            }
        }

        // Pomocnicza: rysuje zatwierdzoną trasę w jej kolorze
        private void AddPermanentLayer(DesignedRoute route)
        {
            var features = route.Points.Select(p => new PointFeature(p)).ToList();

            // ZMIANA STYLU: Dopasowanie do stylu z ZIP-a (skala 0.35, biała obwódka)
            var style = new SymbolStyle
            {
                Fill = new Brush(route.Color),
                SymbolScale = 0.35, // Taki sam rozmiar jak przystanki ZTM
                Outline = new Pen(Color.White, 1) // Biała obwódka
            };

            var layer = new MemoryLayer
            {
                Name = $"Fixed_{route.Name}",
                Features = features,
                Style = style
            };
            MyMapControl.Map.Layers.Add(layer);
            MyMapControl.Refresh();
        }

        // 4. URUCHOMIENIE SYMULACJI (Dla wszystkich tras naraz)
        private void RunAllRoutes_Click(object sender, RoutedEventArgs e)
        {
            // 1. Sprawdzamy czy są jakiekolwiek własne trasy do dodania
            bool hasCustomRoutes = _allDesignedRoutes.Count > 0;

            // 2. Sprawdzamy czy są już jakieś autobusy (np. z ZIP-a)
            bool hasExistingBuses = _buses.Count > 0;

            // JEŚLI NIE MA NIC (ani z ZIP, ani własnych) -> Błąd
            if (!hasCustomRoutes && !hasExistingBuses)
            {
                MessageBox.Show("Brak autobusów do uruchomienia.\nWczytaj trasy z menu lub narysuj własną linię.");
                return;
            }

            // JEŚLI SĄ WŁASNE TRASY -> Dodajemy je do mapy
            if (hasCustomRoutes)
            {
                if (_busesLayer == null)
                {
                    _busesLayer = new MemoryLayer
                    {
                        Name = "Buses",
                        Style = new SymbolStyle { SymbolScale = 0.7, Fill = new Brush(Color.Red), Outline = new Pen(Color.White, 2) }
                    };
                    MyMapControl.Map.Layers.Add(_busesLayer);
                }

                foreach (var route in _allDesignedRoutes)
                {
                    var customStops = route.Points.Select((p, idx) => {
                        var latLon = SphericalMercator.ToLonLat(p.X, p.Y);
                        return new StopPoint { Name = $"{route.Name}_P{idx}", Lat = latLon.lat, Lon = latLon.lon };
                    }).ToList();

                    var req = new SimulationRequest
                    {
                        Line = route.Name,
                        SpeedKmh = route.SpeedKmh,
                        Stops = customStops.Select(s => s.Name).ToList(),
                        StopPoints = customStops,
                        StartDelay = TimeSpan.FromSeconds(route.StartDelaySeconds)
                    };

                    var startP = route.Points[0];
                    var busFeature = new PointFeature(startP);
                    busFeature.Styles.Add(new SymbolStyle
                    {
                        Fill = new Brush(Color.Red),
                        Outline = new Pen(Color.White, 2),
                        SymbolScale = 0.8
                    });

                    _busFeatures.Add(busFeature);

                    _buses.Add(new BusSim
                    {
                        Req = req,
                        Marker = busFeature,
                        FeatureIndex = _busFeatures.Count - 1,
                        X = startP.X,
                        Y = startP.Y,
                        NextStopIndex = 1,
                        SpeedMps = req.SpeedKmh / 3.6,
                        StartDelaySec = route.StartDelaySeconds,
                        Started = false
                    });
                }

                // Czyścimy kolejkę zaprojektowanych tras (bo już je dodaliśmy)
                _allDesignedRoutes.Clear();

                _busesLayer.Features = _busFeatures;
                _busesLayer.DataHasChanged();

                // Przenosimy warstwę autobusów na wierzch
                MyMapControl.Map.Layers.Remove(_busesLayer);
                MyMapControl.Map.Layers.Add(_busesLayer);
                MyMapControl.Refresh();


            }

            // 3. STARTUJEMY ZEGARY (Niezależnie czy to trasy z ZIP czy własne)
            if (!_sw.IsRunning) _sw.Start();
            _lastTick = _sw.Elapsed;
            if (!_tickTimer.IsEnabled) _tickTimer.Start();
            if (!_simulationTimer.IsEnabled) _simulationTimer.Start();
        }


        private void DrawStopsAndInitialBuses()
        {
            if (MyMapControl?.Map == null) return;
            if (_requests == null || _requests.Count == 0) return;

            // Usuń stare warstwy jeśli były
            if (_stopsLayer != null) MyMapControl.Map.Layers.Remove(_stopsLayer);
            if (_busesLayer != null) MyMapControl.Map.Layers.Remove(_busesLayer);

            _buses.Clear();


            var stopFeatures = new List<Mapsui.IFeature>();
            //var busFeatures = new List<Mapsui.IFeature>();
            _busFeatures = new List<Mapsui.IFeature>();


            int totalStopsPoints = 0;

            foreach (var r in _requests)
            {
                if (r.StopPoints == null || r.StopPoints.Count == 0)
                    continue;

                totalStopsPoints += r.StopPoints.Count;

                // przystanki
                foreach (var sp in r.StopPoints)
                {
                    var m = SphericalMercator.FromLonLat(sp.Lon, sp.Lat);
                    var pf = new PointFeature(new MPoint(m.x, m.y));
                    stopFeatures.Add(pf);
                }

                // autobus na pierwszym przystanku
                var first = r.StopPoints[0];
                var m0 = SphericalMercator.FromLonLat(first.Lon, first.Lat);

                var busPF = new PointFeature(new MPoint(m0.x, m0.y));
                // busFeatures.Add(busPF);
                // zapamiętujemy indeks feature w warstwie busów
                //var featureIndex = busFeatures.Count - 1;

                _busFeatures.Add(busPF);
                var featureIndex = _busFeatures.Count - 1;

                var sim = new BusSim
                {
                    Req = r,
                    Marker = busPF,
                    FeatureIndex = featureIndex,

                    X = m0.x,
                    Y = m0.y,
                    NextStopIndex = 1, // jedziemy do drugiego przystanku
                    SpeedMps = Math.Max(0.1, r.SpeedKmh / 3.6),
                    StartDelaySec = r.StartDelay.TotalSeconds,
                    WaitSec = 0,
                    Started = false,
                    Finished = false
                };
                _buses.Add(sim);


            }

            var stopStyle = new SymbolStyle
            {
                SymbolType = SymbolType.Ellipse,
                SymbolScale = 0.35,
                Fill = new Brush(Color.Cyan),
                Outline = new Pen(Color.White, 1)
            };

            var busStyle = new SymbolStyle
            {
                SymbolType = SymbolType.Ellipse,
                SymbolScale = 0.7,
                Fill = new Brush(Color.Red),
                Outline = new Pen(Color.White, 2)
            };

            _stopsLayer = new MemoryLayer
            {
                Name = "Stops",
                Features = stopFeatures,
                Style = stopStyle
            };

            /*   _busesLayer = new MemoryLayer
               {
                   Name = "Buses",
                   // Features = busFeatures,
                   Features = _busFeatures,

                   Style = busStyle
               };*/
            _busesLayer = new MemoryLayer
            {
                Name = "Buses",
                Features = _busFeatures,
                Style = busStyle
            };


            MyMapControl.Map.Layers.Add(_stopsLayer);
            MyMapControl.Map.Layers.Add(_busesLayer);

            RawText.Text += $"\n\n[DEBUG] StopPoints narysowane: {totalStopsPoints}\n" +
                            $"[DEBUG] Markery autobusów: {_busFeatures.Count}";

            try { MyMapControl.Refresh(); }
            catch { MyMapControl.InvalidateVisual(); }
        }

        public void TickTimer_Tick(object? sender, EventArgs e)
        {

            RawText.Text = $"[TICK] t={_sw.Elapsed:hh\\:mm\\:ss\\.fff} buses={_buses.Count} dt={(_sw.Elapsed - _lastTick).TotalSeconds:0.000}";

            if (MyMapControl?.Map == null) return;
            if (_buses.Count == 0) return;

            var now = _sw.Elapsed;
            var dt = (now - _lastTick).TotalSeconds;
            if (dt <= 0) return;
            _lastTick = now;

            bool anyMoved = false;

            foreach (var b in _buses)
            {
                if (b.Finished) continue;

                // opóźnienie startu
                if (!b.Started)
                {
                    b.StartDelaySec -= dt;
                    if (b.StartDelaySec > 0) continue;
                    b.Started = true;
                }

                // postój na przystanku
                if (b.WaitSec > 0)
                {
                    b.WaitSec -= dt;
                    if (b.WaitSec > 0) continue;
                    b.WaitSec = 0;
                }

                var stops = b.Req.StopPoints;
                if (stops == null || stops.Count == 0)
                {
                    b.Finished = true;
                    continue;
                }

                // jeśli dojechaliśmy do końca – możesz tu zrobić pętlę (wracanie) później
                if (b.NextStopIndex >= stops.Count)
                {
                    b.Finished = true;
                    continue;
                }

                // cel w EPSG:3857
                var target = stops[b.NextStopIndex];
                var mt = SphericalMercator.FromLonLat(target.Lon, target.Lat);
                var tx = mt.x;
                var ty = mt.y;

                var dx = tx - b.X;
                var dy = ty - b.Y;
                var dist = Math.Sqrt(dx * dx + dy * dy);

                var move = b.SpeedMps * dt; // metry w EPSG:3857 ~ metry

                if (dist <= move || dist < 0.5)
                {
                    // dojechaliśmy do przystanku
                    b.X = tx;
                    b.Y = ty;
                    var newF = new PointFeature(new MPoint(b.X, b.Y));
                    b.Marker = newF;
                    _busFeatures[b.FeatureIndex] = newF;


                    anyMoved = true;

                    b.NextStopIndex++;
                    b.WaitSec = DwellSeconds; // postój
                }
                else
                {
                    // przesuwamy się po odcinku
                    var ux = dx / dist;
                    var uy = dy / dist;

                    b.X += ux * move;
                    b.Y += uy * move;
                    var newF = new PointFeature(new MPoint(b.X, b.Y));
                    b.Marker = newF;

                    // podmień w warstwie na właściwym indeksie
                    if (b.FeatureIndex >= 0 && b.FeatureIndex < _busFeatures.Count)
                    {
                        _busFeatures[b.FeatureIndex] = newF;
                    }

                    anyMoved = true;
                }
            }

            if (anyMoved)
            {
                // poinformuj Mapsui, że features się zmieniły
                _busesLayer?.FeaturesWereModified();
                try { MyMapControl.Refresh(); }
                catch { MyMapControl.InvalidateVisual(); }
            }
        }


        private void AddStopsAndBusesLayers(IReadOnlyList<SimulationRequest> requests)
        {
            if (MyMapControl?.Map == null) return;
            if (requests == null || requests.Count == 0) return;

            // Na start bierzemy pierwszy autobus i jego przystanki
            var r = requests[0];

            // UWAGA: tu kompilator Ci powie, czy Stops ma Lat/Lon czy tylko stringi.
            // Jeśli to List<string> – zatrzymamy się i zrobimy mini-refaktor modeli/loadera.
            var stops = r.Stops;

            // TODO: dalej – w kolejnym kroku dodamy MemoryLayer i style
        }

        /// <summary>
        /// Najważniejsze: brak białych pól.
        /// - Limiter: KeepWithinExtent (lub fallback przez PanMode/ZoomMode jeśli ktoś ma starszą wersję)
        /// - PanBounds: extent kafelków
        /// - RotationLock: true (rotacja potrafi generować “trójkąty” poza mapą)
        /// </summary>
        private void ConfigureNavigationLimits(Map map, MRect panBounds)
        {
            var nav = map.Navigator;

            // Nowe wersje: Navigator.Limiter + OverridePanBounds
            var limiter = TryCreateLimiter();
            if (limiter != null)
                TrySetProperty(nav, "Limiter", limiter);

            TrySetProperty(nav, "OverridePanBounds", panBounds);
            TrySetProperty(nav, "RotationLock", true);

            // Starsze wersje (fallback): Map.PanMode / Map.ZoomMode (ustawiane po nazwie)
            TrySetEnumPropertyByName(map, "PanMode", "KeepViewportWithinExtents");
            TrySetEnumPropertyByName(map, "ZoomMode", "KeepWithinResolutionsAndAlwaysFillViewport");
        }

        /// <summary>
        /// Blokuje zoom-out tak, żeby nie dało się oddalić bardziej niż widok “fit to extent”.
        /// Dzięki temu NIE da się uzyskać białych pól nawet przy wheel zoom-out.
        /// </summary>
        private void ApplyZoomOutLimitToCurrentView()
        {
            if (_limitsApplied) return;
            if (MyMapControl?.Map?.Navigator == null) return;

            var nav = MyMapControl.Map.Navigator;

            // odczyt aktualnej rezolucji (po ZoomToBox) oraz minimalnej (zoom-in) z listy rozdzielczości
            var currentResolution = TryGetNestedDouble(nav, "Viewport", "Resolution");
            var minResolution = TryGetMinResolution(nav);

            if (currentResolution <= 0 || minResolution <= 0) return;

            // MMinMax jest w Mapsui: min = zoom-in, max = zoom-out
            var zoomBoundsType = Type.GetType("Mapsui.MMinMax, Mapsui");
            if (zoomBoundsType != null)
            {
                var zoomBounds = Activator.CreateInstance(zoomBoundsType, minResolution, currentResolution);
                TrySetProperty(nav, "OverrideZoomBounds", zoomBounds);
            }

            _limitsApplied = true;
        }

        private double TryGetMinResolution(object navigator)
        {
            try
            {
                var resolutionsObj = navigator.GetType().GetProperty("Resolutions")?.GetValue(navigator);
                if (resolutionsObj is IEnumerable<double> res && res.Any())
                    return res.Min();
            }
            catch { }
            return 0;
        }

        private static double TryGetNestedDouble(object obj, string prop1, string prop2)
        {
            try
            {
                var p1 = obj.GetType().GetProperty(prop1)?.GetValue(obj);
                if (p1 == null) return 0;

                var v = p1.GetType().GetProperty(prop2)?.GetValue(p1);
                if (v is double d) return d;
            }
            catch { }
            return 0;
        }

        private static object? TryCreateLimiter()
        {
            // Próbujemy znane implementacje w różnych wersjach
            var candidates = new[]
            {
                "Mapsui.Limiting.ViewportLimiterKeepWithinExtent, Mapsui",
                "Mapsui.Limiting.ViewportLimiterKeepWithin, Mapsui",
                "Mapsui.Limiting.ViewportLimiter, Mapsui"
            };

            foreach (var name in candidates)
            {
                var t = Type.GetType(name);
                if (t == null) continue;

                try { return Activator.CreateInstance(t); }
                catch { }
            }

            return null;
        }

        private static void TrySetProperty(object target, string propName, object value)
        {
            try
            {
                var p = target.GetType().GetProperty(propName);
                if (p != null && p.CanWrite)
                    p.SetValue(target, value);
            }
            catch { }
        }

        private static void TrySetEnumPropertyByName(object target, string propName, string enumValueName)
        {
            try
            {
                var p = target.GetType().GetProperty(propName);
                if (p == null || !p.CanWrite) return;

                var enumType = p.PropertyType;
                if (!enumType.IsEnum) return;

                var value = Enum.Parse(enumType, enumValueName);
                p.SetValue(target, value);
            }
            catch { }
        }

        private void SetNavigationLocked(bool locked)
        {
            if (MyMapControl?.Map?.Navigator == null) return;

            var nav = MyMapControl.Map.Navigator;
            TrySetProperty(nav, "PanLock", locked);
            TrySetProperty(nav, "ZoomLock", locked);
            TrySetProperty(nav, "RotationLock", true);
        }

        private void Pause_Click(object sender, RoutedEventArgs e)
        {
            _simulationTimer.Stop();
            SetNavigationLocked(true);

            _tickTimer.Stop();
            _sw.Stop();

        }

        private void Run_Click(object sender, RoutedEventArgs e)
        {
            _simulationTimer.Start();
            SetNavigationLocked(false);

            if (!_sw.IsRunning)
            {
                _sw.Start();
                _lastTick = _sw.Elapsed;
            }
            if (!_tickTimer.IsEnabled) _tickTimer.Start();

        }

        private void Restart_Click(object sender, RoutedEventArgs e)
        {
            // 1. Zatrzymujemy wszystko
            _simulationTimer.Stop();
            _tickTimer.Stop();
            _sw.Stop();
            _sw.Reset(); // Zerujemy stoper

            // 2. Resetujemy czas na ekranie
            _elapsedSeconds = 0;
            TimerText.Text = "Czas: 00:00:00";
            _lastTick = TimeSpan.Zero;

            // 3. Cofamy autobusy na start
            foreach (var b in _buses)
            {
                var stops = b.Req.StopPoints;
                if (stops == null || stops.Count == 0) continue;

                var first = stops[0];
                // Przeliczamy na mapę
                var m0 = SphericalMercator.FromLonLat(first.Lon, first.Lat);

                b.X = m0.x;
                b.Y = m0.y;

                // Aktualizujemy pozycję markera
                b.Marker.Point.X = b.X;
                b.Marker.Point.Y = b.Y;

                // Resetujemy parametry jazdy
                b.NextStopIndex = 1;
                b.WaitSec = 0;
                b.Started = false; // Musi znowu czekać na swoje opóźnienie
                b.Finished = false;
                b.StartDelaySec = b.Req.StartDelay.TotalSeconds; // Przywracamy opóźnienie początkowe
            }

            // 4. Odświeżamy mapę (autobusy przeskoczą na start)
            _busesLayer?.DataHasChanged();
            MyMapControl.Refresh();

            // WAŻNE: NIE STARTUJEMY TIMERÓW! Czekamy na kliknięcie "START SYMULACJI" lub "START"
            SetNavigationLocked(false);
        }

        // Metoda pomocnicza do aktualizacji listy autobusów na ekranie
        private void UpdateInfoPanel()
        {
            // 1. Obliczenia liczby autobusów
            int totalBuses = _buses.Count + _allDesignedRoutes.Count;

            // 2. Obliczenia liczby przystanków (StopPoints) za pomocą LINQ
            // - Zliczamy przystanki aktywnych autobusów (z ZIP)
            int stopsFromActive = _buses.Sum(b => b.Req.StopPoints?.Count ?? 0);
            // - Zliczamy punkty narysowanych tras (z Custom)
            int stopsFromCustom = _allDesignedRoutes.Sum(r => r.Points.Count);

            int totalStops = stopsFromActive + stopsFromCustom;

            // 3. Budowanie tekstu
            var sb = new StringBuilder();
            sb.AppendLine($"Liczba autobusów: {totalBuses}");
            sb.AppendLine("---------------------------------");

            // Wypisanie autobusów z ZIP (max 10)
            foreach (var b in _buses.Take(10))
            {
                sb.AppendLine($"Linia {b.Req.Line} ({b.Req.Variant})");
            }
            if (_buses.Count > 10)
            {
                sb.AppendLine($"... [i {(_buses.Count - 10)} innych z ZIP]");
            }

            // Wypisanie własnych tras
            foreach (var r in _allDesignedRoutes)
            {
                sb.AppendLine($"Linia {r.Name} (Własna, {r.SpeedKmh} km/h)");
            }

            // 4. Dodanie sekcji DEBUG (której brakowało)
            sb.AppendLine();
            sb.AppendLine($"[DEBUG] StopPoints narysowane: {totalStops}");
            sb.AppendLine($"[DEBUG] Markery autobusów: {totalBuses}");

            RawText.Text = sb.ToString();
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
