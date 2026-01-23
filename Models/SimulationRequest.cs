using System;
using System.Collections.Generic;

namespace Wyklad_projekt.Models
{
    public sealed class SimulationRequest
    {
        public string Line { get; init; } = "";
        public string Variant { get; init; } = "";   // np. "17 -> Winnica_v2" (to co wybierasz w ComboBox)
        public List<string> Stops { get; init; } = new(); // kolejność przejazdu

        public List<StopPoint> StopPoints { get; init; } = new(); // to samo, ale z koordynatami

        public double SpeedKmh { get; init; }         // np. 50
        public TimeSpan StartDelay { get; init; }     // np. 00:05:30

        public string TripId { get; init; } = "";

        // (opcjonalnie przy debugowaniu)
        public override string ToString()
            => $"{Line} | {Variant} | {SpeedKmh} km/h | start po {StartDelay:mm\\:ss} | przystanki: {Stops.Count}";
    }
}
