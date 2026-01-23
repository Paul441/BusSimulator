using System;
using System.Collections.Generic;
using System.Text;

namespace Wyklad_projekt.Models
{
    public sealed class StopPoint
    {
        public string Name { get; init; } = "";
        public double Lat { get; init; }
        public double Lon { get; init; }
    }
}

