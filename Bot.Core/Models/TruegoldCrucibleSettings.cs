using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Bot.Core.Models
{
    /// <summary>
    /// Truegold Crucible: how many Super Refine x1 taps a day. The weekly Super Refines reset on Monday 00:00 UTC, so
    /// Monday gets its own count (default 20) and the other days another (default 1). The daily -50% Super Refine counts as
    /// one of them, and is used even when the count is 0.
    /// </summary>
    public class TruegoldCrucibleSettings : INotifyPropertyChanged
    {
        private int _mondaySuperRefines = 20;
        private int _dailySuperRefines = 1;

        /// <summary>Super Refines on Monday (UTC), the day the weekly count resets</summary>
        [JsonPropertyName("mondaySuperRefines")]
        public int MondaySuperRefines
        {
            get => _mondaySuperRefines;
            set => Set(ref _mondaySuperRefines, value);
        }

        /// <summary>Super Refines on each other day (UTC)</summary>
        [JsonPropertyName("dailySuperRefines")]
        public int DailySuperRefines
        {
            get => _dailySuperRefines;
            set => Set(ref _dailySuperRefines, value);
        }

        /// <summary>Super Refines to do on a UTC day: the Monday count on Monday, the daily count otherwise (never below 0)</summary>
        public int SuperRefinesFor(DayOfWeek utcDay) =>
            Math.Max(0, utcDay == DayOfWeek.Monday ? MondaySuperRefines : DailySuperRefines);

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
