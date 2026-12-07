using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Bot.Core.Services;

namespace Bot.Core.Models
{
    /// <summary>
    /// Bear Hunt (Bot tab > Bear Hunt; the task's cycle switch turns the scheduled bear mode on): when the next bear is, and the team flags for our own rally on the trap and
    /// for joining the alliance's rallies. Each flag keeps its own troops and ratio in the game (own rally: 5/10/85).
    /// </summary>
    public class BearHuntSettings : INotifyPropertyChanged
    {
        public const int DefaultPrepMinutes = 10;
        public const int DefaultEventMinutes = 30;

        private int _trap = 1;
        private int _ownTeam = 3;
        private int _joinTeam = 4;
        private int _joinTeam2, _joinTeam3, _joinTeam4, _joinTeam5, _joinTeam6;
        private int _maxJoins = 6;
        private string _firstCharacter = string.Empty;
        private DateTime? _nextBearUtc;
        private int _repeatDays = 2;
        private int _prepMinutes = DefaultPrepMinutes;
        private int _lastSendSeconds = 24 * 60 + 30;
        private int _eventMinutes = DefaultEventMinutes;
        private int _rallyRoundSeconds = 5 * 60 + 30;
        private int _switchLeadSeconds = 60;

        /// <summary>Our alliance's trap: 1 or 2 (the event calendar lists "Bear Hunt - Trap 1/2")</summary>
        [JsonPropertyName("trap")]
        public int Trap
        {
            get => _trap;
            set
            {
                if (_trap == value) return;
                Set(ref _trap, value);
                UseScannedBear();
            }
        }

        private DateTime? _scannedTrap1Utc;
        private DateTime? _scannedTrap2Utc;

        /// <summary>Next Trap 1 bear as the last Task List scan read it (UTC); the scan reads both traps so the choice can change without a rescan</summary>
        [JsonPropertyName("scannedTrap1Utc")]
        public DateTime? ScannedTrap1Utc { get => _scannedTrap1Utc; set => _scannedTrap1Utc = AsUtc(value); }

        /// <summary>Next Trap 2 bear as the last Task List scan read it (UTC)</summary>
        [JsonPropertyName("scannedTrap2Utc")]
        public DateTime? ScannedTrap2Utc { get => _scannedTrap2Utc; set => _scannedTrap2Utc = AsUtc(value); }

        private static DateTime? AsUtc(DateTime? value) => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;

        /// <summary>Stores what a scan read for both traps and makes the chosen trap's bear the next one</summary>
        public void SetScanned(DateTime? trap1, DateTime? trap2)
        {
            ScannedTrap1Utc = trap1;
            ScannedTrap2Utc = trap2;
            NextBearUtc = Trap == 2 ? trap2 : trap1;
        }

        /// <summary>After the trap choice changed: take that trap's scanned bear when it is not over yet (otherwise the typed time stays)</summary>
        private void UseScannedBear()
        {
            var scanned = RolledForward(Trap == 2 ? ScannedTrap2Utc : ScannedTrap1Utc, DateTime.UtcNow);
            if (scanned.HasValue) NextBearUtc = scanned;
        }

        /// <summary>
        /// A scanned bear whose event is over, moved on by the repeat days to the next one (the scan is from an earlier day);
        /// null when it is over and the bear does not repeat
        /// </summary>
        private DateTime? RolledForward(DateTime? scanned, DateTime nowUtc)
        {
            if (!scanned.HasValue) return null;
            var start = scanned.Value;
            if (RepeatDays <= 0) return start + EventLength > nowUtc ? start : null;
            while (start + EventLength <= nowUtc) start = start.AddDays(RepeatDays);
            return start;
        }

        private ObservableCollection<HeroGearSwap> _gearSwaps = new();

        public BearHuntSettings() => Watch(_gearSwaps);

        /// <summary>Optional per character: the gear goes to the bear hero in the prep and back to the normal hero after the bear</summary>
        [JsonPropertyName("gearSwaps")]
        public ObservableCollection<HeroGearSwap> GearSwaps
        {
            get => _gearSwaps;
            set
            {
                Unwatch(_gearSwaps);
                _gearSwaps = value ?? new ObservableCollection<HeroGearSwap>();
                Watch(_gearSwaps);
                OnPropertyChanged(nameof(GearSwaps));
            }
        }

        private void Watch(ObservableCollection<HeroGearSwap> swaps)
        {
            swaps.CollectionChanged += OnGearSwapsChanged;
            foreach (var swap in swaps) swap.PropertyChanged += OnGearSwapChanged;
        }

        private void Unwatch(ObservableCollection<HeroGearSwap> swaps)
        {
            swaps.CollectionChanged -= OnGearSwapsChanged;
            foreach (var swap in swaps) swap.PropertyChanged -= OnGearSwapChanged;
        }

        private void OnGearSwapsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null) foreach (HeroGearSwap swap in e.OldItems) swap.PropertyChanged -= OnGearSwapChanged;
            if (e.NewItems != null) foreach (HeroGearSwap swap in e.NewItems) swap.PropertyChanged += OnGearSwapChanged;
            OnPropertyChanged(nameof(GearSwaps));
        }

        private void OnGearSwapChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(nameof(GearSwaps));

        /// <summary>The swaps to do for <paramref name="character"/>: ticked, with both heroes named</summary>
        public System.Collections.Generic.List<HeroGearSwap> GearSwapsFor(string character) =>
            GearSwaps.Where(s => s.Enabled && s.IsComplete && CharacterRoster.SameName(s.Character, character)).ToList();

        /// <summary>Team flag for our own rally on the bear (set to 5% infantry, 10% cavalry, 85% archers in the game)</summary>
        [JsonPropertyName("ownTeam")]
        public int OwnTeam { get => _ownTeam; set => Set(ref _ownTeam, value); }

        /// <summary>Join flag slot 1 (0 = not set): the first join of a character's marches uses it</summary>
        [JsonPropertyName("joinTeam")]
        public int JoinTeam { get => _joinTeam; set => Set(ref _joinTeam, value); }

        /// <summary>Join flag slots 2-6 (0 = not set); see <see cref="JoinFlag"/></summary>
        [JsonPropertyName("joinTeam2")] public int JoinTeam2 { get => _joinTeam2; set => Set(ref _joinTeam2, value); }
        [JsonPropertyName("joinTeam3")] public int JoinTeam3 { get => _joinTeam3; set => Set(ref _joinTeam3, value); }
        [JsonPropertyName("joinTeam4")] public int JoinTeam4 { get => _joinTeam4; set => Set(ref _joinTeam4, value); }
        [JsonPropertyName("joinTeam5")] public int JoinTeam5 { get => _joinTeam5; set => Set(ref _joinTeam5, value); }
        [JsonPropertyName("joinTeam6")] public int JoinTeam6 { get => _joinTeam6; set => Set(ref _joinTeam6, value); }

        /// <summary>The set join flags in slot order</summary>
        [JsonIgnore]
        public System.Collections.Generic.List<int> JoinFlags => TeamFlags.Set(new[] { JoinTeam, JoinTeam2, JoinTeam3, JoinTeam4, JoinTeam5, JoinTeam6 });

        /// <summary>Flag for the character's march <paramref name="index"/> (0-based): the set flags in turn, repeating from the first</summary>
        public int JoinFlag(int index) => TeamFlags.ForMarch(JoinFlags, index, 4);

        /// <summary>Rallies joined at once per character (the top ones of the War list)</summary>
        [JsonPropertyName("maxJoins")]
        public int MaxJoins { get => _maxJoins; set => Set(ref _maxJoins, value); }

        private bool _joinAllianceChampionship = true;

        /// <summary>
        /// After a Monday or Tuesday bear (UTC; the championship's registration week): every character registers for or
        /// updates its Alliance Championship troops while the pet buffs of the bear prep are still on
        /// </summary>
        [JsonPropertyName("joinAllianceChampionship")]
        public bool JoinAllianceChampionship { get => _joinAllianceChampionship; set => Set(ref _joinAllianceChampionship, value); }

        /// <summary>Whether the Alliance Championship runs after the bear of <paramref name="bearStartUtc"/></summary>
        public bool JoinsChampionshipAfter(DateTime bearStartUtc) =>
            JoinAllianceChampionship && bearStartUtc.DayOfWeek is DayOfWeek.Monday or DayOfWeek.Tuesday;

        /// <summary>The character that sends its rally first (empty: the roster's order)</summary>
        [JsonPropertyName("firstCharacter")]
        public string FirstCharacter
        {
            get => _firstCharacter;
            set
            {
                if (_firstCharacter == (value ?? string.Empty)) return;
                _firstCharacter = value ?? string.Empty;
                OnPropertyChanged(nameof(FirstCharacter));
            }
        }

        /// <summary>Start of the next bear (UTC); null = not known</summary>
        [JsonPropertyName("nextBearUtc")]
        public DateTime? NextBearUtc
        {
            get => _nextBearUtc;
            set
            {
                var utc = value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : (DateTime?)null;
                if (_nextBearUtc == utc) return;
                _nextBearUtc = utc;
                OnPropertyChanged(nameof(NextBearUtc));
                OnPropertyChanged(nameof(NextBearUtcText));
            }
        }

        /// <summary>The GUI's text box for <see cref="NextBearUtc"/>: "yyyy-MM-dd HH:mm" in UTC, empty = not known</summary>
        [JsonIgnore]
        public string NextBearUtcText
        {
            get => NextBearUtc?.ToString(TimeFormat, CultureInfo.InvariantCulture) ?? string.Empty;
            set
            {
                if (string.IsNullOrWhiteSpace(value)) NextBearUtc = null;
                else if (DateTime.TryParseExact(value.Trim(), TimeFormat, CultureInfo.InvariantCulture,
                             DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)) NextBearUtc = parsed;
            }
        }

        public const string TimeFormat = "yyyy-MM-dd HH:mm";

        /// <summary>After a bear, the next one is this many days later (0: enter it by hand)</summary>
        [JsonPropertyName("repeatDays")]
        public int RepeatDays { get => _repeatDays; set => Set(ref _repeatDays, value); }

        /// <summary>Minutes before the bear to stop the cycle, switch auto-join off and call the troops home</summary>
        [JsonPropertyName("prepMinutes")]
        public int PrepMinutes { get => _prepMinutes; set => Set(ref _prepMinutes, value); }

        /// <summary>No own rally after the bear's start + this (5 min rally + the walk must end inside the 30 min)</summary>
        [JsonPropertyName("lastSendSeconds")]
        public int LastSendSeconds { get => _lastSendSeconds; set => Set(ref _lastSendSeconds, value); }

        [JsonPropertyName("eventMinutes")]
        public int EventMinutes { get => _eventMinutes; set => Set(ref _eventMinutes, value); }

        /// <summary>Own rally away: 5 min rally timer + walk to the bear and back (~5:30 to 6:00)</summary>
        [JsonPropertyName("rallyRoundSeconds")]
        public int RallyRoundSeconds { get => _rallyRoundSeconds; set => Set(ref _rallyRoundSeconds, value); }

        /// <summary>Switch to a character this long before its own rally is due (a character switch takes ~30-60 s)</summary>
        [JsonPropertyName("switchLeadSeconds")]
        public int SwitchLeadSeconds { get => _switchLeadSeconds; set => Set(ref _switchLeadSeconds, value); }

        [JsonIgnore]
        public bool IsValid => TeamFlags.IsFlag(OwnTeam) && JoinFlags.Count > 0 && Trap is 1 or 2 && MaxJoins >= 0;

        [JsonIgnore] public TimeSpan Prep => TimeSpan.FromMinutes(Math.Max(0, PrepMinutes));
        [JsonIgnore] public TimeSpan LastSend => TimeSpan.FromSeconds(Math.Max(0, LastSendSeconds));
        [JsonIgnore] public TimeSpan EventLength => TimeSpan.FromMinutes(Math.Max(1, EventMinutes));
        [JsonIgnore] public TimeSpan RallyRound => TimeSpan.FromSeconds(Math.Max(60, RallyRoundSeconds));
        [JsonIgnore] public TimeSpan SwitchLead => TimeSpan.FromSeconds(Math.Max(0, SwitchLeadSeconds));

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (Equals(field, value)) return;
            field = value;
            OnPropertyChanged(name);
            OnPropertyChanged(nameof(IsValid));
        }

        protected virtual void OnPropertyChanged(string? propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
