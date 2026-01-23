using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System;
using System.Globalization;

namespace Wyklad_projekt.Models
{
    public sealed class SelectedBusConfig : INotifyPropertyChanged
    {
        public LineOption Route { get; }

        private string _selectedDirection;
        public string SelectedDirection
        {
            get => _selectedDirection;
            set
            {
                if (_selectedDirection == value) return;
                _selectedDirection = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StopsForSelectedDirection));
            }
        }

        private string _speedKmh = "50";
        public string SpeedKmh
        {
            get => _speedKmh;
            set { if (_speedKmh == value) return; _speedKmh = value; OnPropertyChanged(); }
        }

        private string _delayMinutes = "0";
        public string DelayMinutes
        {
            get => _delayMinutes;
            set { if (_delayMinutes == value) return; _delayMinutes = value; OnPropertyChanged(); }
        }

        private string _delaySeconds = "0";
        public string DelaySeconds
        {
            get => _delaySeconds;
            set { if (_delaySeconds == value) return; _delaySeconds = value; OnPropertyChanged(); }
        }

        public bool IsValid(out string error, out double speedKmhValue, out TimeSpan startDelay)
        {
            error = "";
            speedKmhValue = 0;
            startDelay = TimeSpan.Zero;

            // 1) wariant/kierunek musi być wybrany
            if (string.IsNullOrWhiteSpace(SelectedDirection))
            {
                error = "Nie wybrano wariantu/kierunku.";
                return false;
            }

            // 2) prędkość
            if (!double.TryParse(SpeedKmh, NumberStyles.Float, CultureInfo.InvariantCulture, out speedKmhValue) &&
                !double.TryParse(SpeedKmh, NumberStyles.Float, CultureInfo.GetCultureInfo("pl-PL"), out speedKmhValue))
            {
                error = "Niepoprawna prędkość (km/h).";
                return false;
            }

            if (speedKmhValue <= 0 || speedKmhValue > 140)
            {
                error = "Prędkość musi być w zakresie 1..140 km/h.";
                return false;
            }

            // 3) delay mm:ss
            if (!int.TryParse(DelayMinutes, out var mm)) mm = 0;
            if (!int.TryParse(DelaySeconds, out var ss)) ss = 0;

            if (mm < 0)
            {
                error = "Minuty opóźnienia nie mogą być ujemne.";
                return false;
            }

            if (ss < 0 || ss > 59)
            {
                error = "Sekundy opóźnienia muszą być w zakresie 0..59.";
                return false;
            }

            startDelay = TimeSpan.FromMinutes(mm) + TimeSpan.FromSeconds(ss);

            // 4) przystanki muszą istnieć dla wybranego wariantu
            var stops = Route.GetStops(SelectedDirection);
            if (stops == null || stops.Count < 2)
            {
                error = "Brak przystanków dla wybranego wariantu.";
                return false;
            }

            return true;
        }

        public SimulationRequest? ToSimulationRequest(out string error)
        {
            if (!IsValid(out error, out var spd, out var delay))
                return null;

            return new SimulationRequest
            {
                //TripId = SelectedVariantTripId,
                Line = Route.Line,
                Variant = SelectedDirection,
                Stops = Route.GetStops(SelectedDirection),
                SpeedKmh = spd,
                StartDelay = delay
            };
        }


        public IEnumerable<string> StopsForSelectedDirection =>
            Route.GetStops(SelectedDirection);

        public SelectedBusConfig(LineOption route)
        {
            Route = route;
            _selectedDirection = route.Directions.Count > 0 ? route.Directions[0] : "";
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
