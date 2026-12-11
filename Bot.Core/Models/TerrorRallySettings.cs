using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Bot.Core.Models
{
    /// <summary>
    /// Terror Rally: the deploy flag for the own Terror rallies (default 8: its hero lowers the stamina a rally costs, 20 instead
    /// of 25; its troops are cleared down to one infantry) and whether stamina items are used when the stamina runs short.
    /// </summary>
    public class TerrorRallySettings : INotifyPropertyChanged
    {
        private int _rallyFlag = 8;
        private bool _useStaminaItems;

        /// <summary>Team flag 1-12 tapped on the deploy screen (for its heroes); 0 keeps the game's pick</summary>
        [JsonPropertyName("rallyFlag")]
        public int RallyFlag
        {
            get => _rallyFlag;
            set => Set(ref _rallyFlag, value);
        }

        /// <summary>Short of stamina: use Governor Stamina items (+10 each) from the Get More popup after the free claim</summary>
        [JsonPropertyName("useStaminaItems")]
        public bool UseStaminaItems
        {
            get => _useStaminaItems;
            set => Set(ref _useStaminaItems, value);
        }

        private int _modeQueues = 2;
        private int _modeHours = 8;

        /// <summary>Rally mode: own Terror rallies out at once (1-6); the other queues stay for gatherers and joins</summary>
        [JsonPropertyName("modeQueues")]
        public int ModeQueues
        {
            get => _modeQueues;
            set => Set(ref _modeQueues, Math.Clamp(value, 1, 6));
        }

        /// <summary>Rally mode: ends by itself after this many hours (1-24), then Run on schedule starts again</summary>
        [JsonPropertyName("modeHours")]
        public int ModeHours
        {
            get => _modeHours;
            set => Set(ref _modeHours, Math.Clamp(value, 1, 24));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
