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

           // FocusManager.SetFocusedElement(this, this);
            //Keyboard.ClearFocus();

            // 1) najpierw uruchamiamy logikę VM (walidacja + budowa LastRequests)
            if (Vm.PlayCommand.CanExecute(null))
                Vm.PlayCommand.Execute(null);

            // 2) jeśli nie ma danych, nie otwieramy okna
            if (Vm.LastRequests == null || Vm.LastRequests.Count == 0)
            {
                MessageBox.Show("Brak poprawnej konfiguracji do uruchomienia. Dodaj autobus i ustaw parametry.", "PLAY");
                return;
            }

            // 3) otwieramy MapWindow i pokazujemy odebrane dane
            var w = new MapWindow(Vm.LastRequests);
            MessageBox.Show("Brak poprawnej konfiguracji do uruchomienia. Dodaj autobus i ustaw parametry.", "PLAY");
            w.Show();
        }


        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
