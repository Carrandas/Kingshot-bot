using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Bot.Core.Models
{
    /// <summary>
    /// Cesares Fury: the difficulty picked on a character's first run of an event (once picked, the game keeps it for the
    /// whole event), the deploy flag for the attacks (default 8, 8 stamina an attack instead of 10) and whether stamina items
    /// are used when the stamina runs short.
    /// </summary>
    public class CesaresFurySettings : INotifyPropertyChanged
    {
        private bool _legendTier = true;
        private int _difficulty = 5;
        private int _attackFlag = 8;
        private bool _useStaminaItems = true;

        /// <summary>True: the "Legend's Initiation" tab; false: "Champion's Initiation"</summary>
        [JsonPropertyName("legendTier")]
        public bool LegendTier
        {
            get => _legendTier;
            set => Set(ref _legendTier, value);
        }

        /// <summary>1 Easy, 2 Normal, 3 Hard, 4 Nightmare, 5 Insane</summary>
        [JsonPropertyName("difficulty")]
        public int Difficulty
        {
            get => _difficulty;
            set => Set(ref _difficulty, value);
        }

        /// <summary>Team flag 1-12 tapped on the deploy screen; 0 keeps the troops the game fills in</summary>
        [JsonPropertyName("attackFlag")]
        public int AttackFlag
        {
            get => _attackFlag;
            set => Set(ref _attackFlag, value);
        }

        /// <summary>Short of stamina: use Governor Stamina items (+10 each) from the Get More popup after the free claim</summary>
        [JsonPropertyName("useStaminaItems")]
        public bool UseStaminaItems
        {
            get => _useStaminaItems;
            set => Set(ref _useStaminaItems, value);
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
