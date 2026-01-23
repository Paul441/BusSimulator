using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Wyklad_projekt.Gtfs;
using Wyklad_projekt.Models;
using System.Collections.Generic;

namespace Wyklad_projekt.ViewModels
{
    public sealed class GuiViewModel : INotifyPropertyChanged
    {
        public List<SimulationRequest> LastRequests { get; private set; } = new();
        public ObservableCollection<LineOption> AllRoutes { get; } = new();
        public ObservableCollection<LineOption> FilteredRoutes { get; } = new();
        public ObservableCollection<SelectedBusConfig> SelectedBuses { get; } = new();

        private LineOption? _selectedRoute;
        public LineOption? SelectedRoute
        {
            get => _selectedRoute;
            set
            {
                if (_selectedRoute == value) return;
                _selectedRoute = value;
                OnPropertyChanged();
            }
        }

        private string _routeSearchText = "";
        public string RouteSearchText
        {
            get => _routeSearchText;
            set
            {
                if (_routeSearchText == value) return;
                _routeSearchText = value;
                OnPropertyChanged();
                ApplyFilter();
            }
        }

        public ICommand RemoveBusCommand { get; }
        public ICommand PlayCommand { get; }

        // (opcjonalnie) status do debugowania/GUI
        private string _statusMessage = "";
        public string StatusMessage
        {
            get => _statusMessage;
            private set
            {
                if (_statusMessage == value) return;
                _statusMessage = value;
                OnPropertyChanged();
            }
        }
        private string _previewText = "";
        public string PreviewText
        {
            get => _previewText;
            private set
            {
                if (_previewText == value) return;
                _previewText = value;
                OnPropertyChanged();
            }
        }


        public GuiViewModel()
        {
            // Komendy inicjalizujemy zawsze (nawet jeśli GTFS się nie wczyta)
            RemoveBusCommand = new RelayCommand<SelectedBusConfig>(bus =>
            {
                if (bus != null) SelectedBuses.Remove(bus);
                (PlayCommand as RelayCommand)?.RaiseCanExecuteChanged();


            });

            PlayCommand = new RelayCommand(OnPlay, CanPlay);

            // Wczytanie danych GTFS do AllRoutes
            LoadRoutesFromGtfs();

            // Zastosuj filtr początkowy
            ApplyFilter();
        }

        private bool CanPlay()
        {
            if (SelectedBuses.Count == 0) return false;

            foreach (var b in SelectedBuses)
                if (!b.IsValid(out _, out _, out _))
                    return false;

            return true;
        }

        private void OnPlay()
        {
            var list = new List<SimulationRequest>();

            foreach (var b in SelectedBuses)
            {
                var req = b.ToSimulationRequest(out var err);
                if (req == null)
                {
                    StatusMessage = $"Nie można uruchomić: {err}";
                    LastRequests = new List<SimulationRequest>();
                    return;
                }
                list.Add(req);
            }

            LastRequests = list;
            StatusMessage = $"OK: przygotowano {LastRequests.Count} autobus(ów).";

            var preview = string.Join("\n", LastRequests.Select(r =>
          $"{r.Line} | {r.Variant} | {r.SpeedKmh} km/h | start {r.StartDelay:mm\\:ss} | przystanki: {r.Stops.Count}"
                      ));

            PreviewText = preview;


        }


        public void AddRoute(LineOption route)
        {

            var bus = new SelectedBusConfig(route);
            var play = PlayCommand as RelayCommand;
            bus.PropertyChanged += (_, __) => play?.RaiseCanExecuteChanged();
            SelectedBuses.Add(bus);
            play?.RaiseCanExecuteChanged();

        }

        private void LoadRoutesFromGtfs()
        {
            try
            {
                var zipPath = System.IO.Path.Combine(
                    AppContext.BaseDirectory, "Assets", "Gtfs", "ztm_gtfs.zip");

                if (!System.IO.File.Exists(zipPath))
                {
                    StatusMessage = $"Brak pliku: {zipPath} (sprawdź Copy to Output Directory)";
                    AllRoutes.Clear();
                    return;
                }

                var loaded = ZtmGtfsLoader.LoadLinesWithStops(zipPath, busesOnly: true);


                AllRoutes.Clear();
                foreach (var r in loaded)
                    AllRoutes.Add(r);

                StatusMessage = $"Wczytano tras: {AllRoutes.Count}";
            }
            catch (Exception ex)
            {
                // Nie wywalamy całej aplikacji, tylko czyścimy listę
                AllRoutes.Clear();
                StatusMessage = $"Błąd wczytania GTFS: {ex.Message}";
            }
        }

        private void ApplyFilter()
        {
            FilteredRoutes.Clear();
            var q = (RouteSearchText ?? "").Trim();

            var items = string.IsNullOrWhiteSpace(q)
                ? AllRoutes.AsEnumerable()
                : AllRoutes.Where(r => r.Line != null && r.Line.Contains(q));

            foreach (var r in items)
                FilteredRoutes.Add(r);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
