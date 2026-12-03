using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Bot.Core.Models
{
    /// <summary>One character's Blizzard Brawl: the attempts the event page last showed</summary>
    public class BlizzardBrawlEntry
    {
        [JsonPropertyName("character")]
        public string Character { get; set; } = string.Empty;

        /// <summary>"Event attempts: N" on the page; null = not read yet</summary>
        [JsonPropertyName("attemptsLeft")]
        public int? AttemptsLeft { get; set; }

        /// <summary>When <see cref="AttemptsLeft"/> was read (UTC): a read from an earlier event doesn't count</summary>
        [JsonPropertyName("readUtc")]
        public DateTime? ReadUtc { get; set; }
    }

    /// <summary>
    /// Blizzard Brawl (Events > Blizzard Brawl, a 2-day solo event): 10-player, 10-minute battlefields during four daily
    /// matchmaking windows (02:00, 09:00, 14:00, 19:00 UTC, 2 h each), 6 attempts per character. The rewards only ask for
    /// taking part: 6 matches with points, 15 airdrop items used, 25,000 points in all. The mode starts at the windows
    /// picked in <see cref="WindowsText"/> and plays up to <see cref="MatchesPerWindow"/> matches on each ticked character.
    /// </summary>
    public class BlizzardBrawlSettings : INotifyPropertyChanged
    {
        private bool _enabled = true;
        private string _windowsText = "02:00, 09:00, 14:00, 19:00";
        private int _matchesPerWindow = 3;
        private List<BlizzardBrawlEntry> _entries = new();

        /// <summary>Start the mode by itself at the picked windows while the event runs</summary>
        [JsonPropertyName("enabled")]
        public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }

        /// <summary>The matchmaking windows to play, their UTC start times ("14:00, 19:00"); empty = all four</summary>
        [JsonPropertyName("windows")]
        public string WindowsText
        {
            get => _windowsText;
            set => Set(ref _windowsText, string.Join(", ", ParseWindows(value).Select(w => w.ToString(@"hh\:mm", CultureInfo.InvariantCulture))));
        }

        /// <summary>Matches per character in one window (6 attempts per event; a match is ~12 min with the queue)</summary>
        [JsonPropertyName("matchesPerWindow")]
        public int MatchesPerWindow { get => _matchesPerWindow; set => Set(ref _matchesPerWindow, Math.Clamp(value, 1, 6)); }

        [JsonPropertyName("entries")]
        public List<BlizzardBrawlEntry> Entries
        {
            get => _entries;
            set { _entries = value ?? new List<BlizzardBrawlEntry>(); OnPropertyChanged(); }
        }

        /// <summary>The picked windows that are real matchmaking windows; all four when none is</summary>
        [JsonIgnore]
        public IReadOnlyList<TimeSpan> Windows
        {
            get
            {
                var picked = ParseWindows(WindowsText);
                return picked.Count > 0 ? picked : Services.BlizzardBrawlSchedule.SlotStarts;
            }
        }

        public BlizzardBrawlEntry? EntryFor(string character) =>
            Entries.FirstOrDefault(e => Services.CharacterRoster.SameName(e.Character, character));

        /// <summary>The attempts left for <paramref name="character"/> when read since <paramref name="sinceUtc"/>; null when unknown</summary>
        public int? AttemptsLeft(string character, DateTime sinceUtc) =>
            EntryFor(character) is { AttemptsLeft: int left, ReadUtc: DateTime read } && read >= sinceUtc ? left : null;

        public void SetAttempts(string character, int attemptsLeft, DateTime nowUtc)
        {
            var entry = EntryFor(character);
            if (entry == null)
            {
                entry = new BlizzardBrawlEntry { Character = character };
                _entries.Add(entry);
            }
            entry.AttemptsLeft = attemptsLeft;
            entry.ReadUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
            OnPropertyChanged(nameof(Entries));
        }

        /// <summary>"14:00, 19" → the matchmaking window starts among them (others are dropped)</summary>
        internal static List<TimeSpan> ParseWindows(string? text)
        {
            var result = new List<TimeSpan>();
            foreach (var part in (text ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var hm = part.Split(':');
                if (!int.TryParse(hm[0], NumberStyles.None, CultureInfo.InvariantCulture, out int h)) continue;
                int m = 0;
                if (hm.Length > 1 && !int.TryParse(hm[1], NumberStyles.None, CultureInfo.InvariantCulture, out m)) continue;
                var time = new TimeSpan(h, m, 0);
                if (Services.BlizzardBrawlSchedule.SlotStarts.Contains(time) && !result.Contains(time)) result.Add(time);
            }
            result.Sort();
            return result;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            OnPropertyChanged(name);
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
