using System.Windows;
using System.Windows.Input;
using Wyklad_projekt;
using Wyklad_projekt.Models;
using Wyklad_projekt.ViewModels;

namespace Wyklad_projekt
{
    public partial class GUIWindow : Window
    {
        public GUIWindow()
        {
            InitializeComponent();
        }

        private GuiViewModel Vm => (GuiViewModel)DataContext;

        private void AvailableRoutes_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Vm.SelectedRoute is LineOption route)
                Vm.AddRoute(route);
        }

        private void Play_Click(object sender, RoutedEventArgs e)
        {
            // Pobieramy ViewModel (tam są dane)
            if (DataContext is not ViewModels.GuiViewModel vm) return;

            // 1. Sprawdzamy czy cokolwiek wybrano
            if (vm.SelectedBuses.Count == 0)
            {
                MessageBox.Show("Nie wybrano żadnych autobusów do symulacji!", "Błąd", MessageBoxButton.OK, MessageBoxImage.Warning);
                return; // WAŻNE: Zatrzymujemy działanie!
            }

            // 2. Uruchamiamy logikę przygotowania symulacji (Command w ViewModelu)
            if (vm.PlayCommand.CanExecute(null))
            {
                vm.PlayCommand.Execute(null);
            }

            // 3. Sprawdzamy, czy ViewModel poprawnie przygotował listę 'LastRequests'
            if (vm.LastRequests == null || vm.LastRequests.Count == 0)
            {
                // Jeśli tu weszliśmy, to znaczy, że coś poszło nie tak w obliczeniach
                MessageBox.Show(
                    "Brak poprawnej konfiguracji do uruchomienia. Sprawdź parametry autobusów (prędkość, opóźnienie).",
                    "PLAY",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return; // WAŻNE: Nie otwieramy okna mapy!
            }

            // 4. Skoro wszystko jest OK, otwieramy mapę
            var mapWin = new MapWindow(vm.LastRequests);
            mapWin.Show();
        }

        private void DesignMode_Click(object sender, RoutedEventArgs e)
        {
            // Otwieramy MapWindow przekazując pustą listę. 
            // Konstruktor MapWindow, który mamy, obsłuży to i otworzy "pustą" mapę gotową do rysowania.
            var designWindow = new MapWindow(new List<SimulationRequest>());
            designWindow.Title = "Tryb Projektowania Własnych Tras";
            designWindow.Show();
        }


        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
