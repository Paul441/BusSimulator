using System.Collections.Generic;

namespace Wyklad_projekt.Models
{
    public sealed class RouteOption
    {
        public string RouteId { get; init; } = "";
        public string Line { get; init; } = "";

        public string DirectionA { get; init; } = "";
        public string DirectionB { get; init; } = "";

        public List<string> StopsA { get; init; } = new();
        public List<string> StopsB { get; init; } = new();

        public IReadOnlyList<string> Directions => new[] { DirectionA, DirectionB };

        public string DirectionsText => string.IsNullOrWhiteSpace(DirectionB) ? DirectionA : $"{DirectionA}  <->  {DirectionB}";
    }
}
