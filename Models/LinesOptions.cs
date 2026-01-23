using System.Collections.Generic;

namespace Wyklad_projekt.Models
{
    public sealed class LineOption
    {
        public string Line { get; init; } = "";

        // Do wyświetlenia po lewej (kierunek A <-> B) – bierzemy z “głównego” wariantu
        public string DirectionA { get; init; } = "";
        public string DirectionB { get; init; } = "";

        public string DirectionsText => string.IsNullOrWhiteSpace(DirectionB)
            ? DirectionA
            : $"{DirectionA}  <->  {DirectionB}";

        // To będzie lista do ComboBoxa (kierunek+wariant), np. “17 -> Winnica_v1”
        public List<string> Directions { get; } = new();

        // Mapowanie: nazwa z ComboBox -> lista przystanków
        private readonly Dictionary<string, List<string>> _stopsByChoice = new();

        public void AddChoice(string choiceName, List<string> stops)
        {
            Directions.Add(choiceName);
            _stopsByChoice[choiceName] = stops;
        }

        public List<string> GetStops(string choiceName)
            => _stopsByChoice.TryGetValue(choiceName, out var s) ? s : new List<string>();
    }
}
