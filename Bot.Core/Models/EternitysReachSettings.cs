using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Bot.Core.Models
{
    /// <summary>One character's Eternity's Reach: the UTC slot it signs up for and the start the Events tab last showed</summary>
    public class EternitysReachEntry
    {
        /// <summary>Character name as in the roster</summary>
        [JsonPropertyName("character")]
        public string Character { get; set; } = string.Empty;

        /// <summary>The battle slot to sign up for, "HH:mm" UTC (the game offers 03:00, 05:00, 11:00, 14:00, 16:00, 18:00)</summary>
        [JsonPropertyName("slot")]
        public string Slot { get; set; } = string.Empty;

        /// <summary>The start the tab's "Opens In" countdown gave (UTC); null = not signed up or not read yet</summary>
        [JsonPropertyName("nextStartUtc")]
        public DateTime? NextStartUtc { get; set; }
    }

    /// <summary>
    /// Eternity's Reach (Events > Eternity's Reach, every other Tuesday): a 30-minute battlefield where unlimited soldiers
    /// hunt Cesares Soldiers (Frontier XP for the Frontier Skills) and occupy Copper veins. Each character signs up for one
    /// of the day's UTC slots. The cycle task signs the characters up for their <see cref="EternitysReachEntry.Slot"/> and
    /// reads the countdown; the mode starts <see cref="PrepMinutes"/> before a character's start, calls its marches home,
    /// joins and plays the battle, then the schedule continues.
    /// </summary>
    public class EternitysReachSettings : INotifyPropertyChanged
    {
        private bool _enabled = true;
        private int _prepMinutes = 10;
        private int _eventMinutes = 30;
        private List<EternitysReachEntry> _entries = new();
        private DateTime? _nextEventDayUtc;

        /// <summary>Start the mode by itself before a character's battle, and sign the characters up in the cycle</summary>
        [JsonPropertyName("enabled")]
        public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

        /// <summary>Minutes before the start to stop the cycle and call the marches home (registration closes 10 min before)</summary>
        [JsonPropertyName("prepMinutes")]
        public int PrepMinutes { get => _prepMinutes; set => Set(ref _prepMinutes, value); }

        /// <summary>The battle's length</summary>
        [JsonPropertyName("eventMinutes")]
        public int EventMinutes { get => _eventMinutes; set => Set(ref _eventMinutes, value); }

        /// <summary>The event day (00:00 UTC) the map's Task List last showed ("Read events"); null = not seen there</summary>
        [JsonPropertyName("nextEventDayUtc")]
        public DateTime? NextEventDayUtc
        {
            get => _nextEventDayUtc;
            set => Set(ref _nextEventDayUtc, value.HasValue ? DateTime.SpecifyKind(value.Value.Date, DateTimeKind.Utc) : null);
        }

        [JsonPropertyName("entries")]
        public List<EternitysReachEntry> Entries
        {
            get => _entries;
            set { _entries = value ?? new List<EternitysReachEntry>(); OnPropertyChanged(); OnPropertyChanged(nameof(SlotsText)); }
        }

        [JsonIgnore] public TimeSpan Prep => TimeSpan.FromMinutes(Math.Max(0, PrepMinutes));
        [JsonIgnore] public TimeSpan EventLength => TimeSpan.FromMinutes(Math.Max(1, EventMinutes));

        /// <summary>The entry of <paramref name="character"/> (roster name match), or null</summary>
        public EternitysReachEntry? EntryFor(string character) =>
            Entries.FirstOrDefault(e => Services.CharacterRoster.SameName(e.Character, character));

        /// <summary>The slot set for <paramref name="character"/> as a time of day (UTC); null when none is set</summary>
        public TimeSpan? SlotFor(string character) => ParseSlot(EntryFor(character)?.Slot);

        /// <summary>Saves the start the tab showed for <paramref name="character"/> (null: not signed up)</summary>
        public void SetStart(string character, DateTime? startUtc)
        {
            var entry = EntryFor(character);
            if (entry == null)
            {
                if (startUtc == null) return;
                entry = new EternitysReachEntry { Character = character };
                _entries.Add(entry);
            }
            var utc = startUtc.HasValue ? DateTime.SpecifyKind(startUtc.Value, DateTimeKind.Utc) : (DateTime?)null;
            if (entry.NextStartUtc == utc) return;
            entry.NextStartUtc = utc;
            OnPropertyChanged(nameof(Entries));
        }

        /// <summary>
        /// The GUI's text box: "llsa=14:00, Asli=18:00". Typing it keeps the saved starts of characters still listed.
        /// </summary>
        [JsonIgnore]
        public string SlotsText
        {
            get => string.Join(", ", Entries.Where(e => e.Slot.Length > 0).Select(e => $"{e.Character}={e.Slot}"));
            set
            {
                var parsed = ParseSlots(value);
                foreach (var entry in Entries) entry.Slot = string.Empty;
                foreach (var (character, slot) in parsed)
                {
                    var entry = EntryFor(character);
                    if (entry == null) Entries.Add(new EternitysReachEntry { Character = character, Slot = slot });
                    else entry.Slot = slot;
                }
                Entries.RemoveAll(e => e.Slot.Length == 0 && e.NextStartUtc == null);
                OnPropertyChanged(nameof(Entries));
                OnPropertyChanged();
            }
        }

        /// <summary>"llsa=14:00, Asli = 18" → (llsa, 14:00), (Asli, 18:00); entries without a valid time are dropped</summary>
        public static List<(string Character, string Slot)> ParseSlots(string? text)
        {
            var result = new List<(string, string)>();
            if (string.IsNullOrWhiteSpace(text)) return result;
            foreach (var part in text.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = part.Split('=', 2);
                if (pair.Length != 2) continue;
                string name = pair[0].Trim();
                var slot = ParseSlot(pair[1]);
                if (name.Length > 0 && slot != null) result.Add((name, $"{slot.Value.Hours:00}:{slot.Value.Minutes:00}"));
            }
            return result;
        }

        /// <summary>"14:00" or "14" → 14:00; null when not a time of day</summary>
        public static TimeSpan? ParseSlot(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string t = text.Trim();
            if (int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out int hour)) return hour is >= 0 and < 24 ? TimeSpan.FromHours(hour) : null;
            return TimeSpan.TryParseExact(t, @"h\:mm", CultureInfo.InvariantCulture, out var time) && time < TimeSpan.FromDays(1) ? time : null;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (Equals(field, value)) return;
            field = value;
            OnPropertyChanged(name);
        }

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
