using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Bot.Core.Models
{
    /// <summary>Buccaneer Bounty (the pirate chest event): which chests to open, and from what time of day.</summary>
    public class BuccaneerBountySettings : INotifyPropertyChanged
    {
        private bool _openBlueChests;
        private bool _runAfterEnabled = true;
        private string _runAfterUtc = "21:00";

        /// <summary>Off (default): only the red chests. On: the blue ones too. Brown chests are never opened.</summary>
        [JsonPropertyName("openBlueChests")]
        public bool OpenBlueChests
        {
            get => _openBlueChests;
            set
            {
                if (_openBlueChests != value)
                {
                    _openBlueChests = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// On (default): runs once a day in a cycle from <see cref="RunAfterUtc"/> on, when the day's missions (keys from the
        /// Daily Drill) are done. Off: in the first cycle of the day.
        /// </summary>
        [JsonPropertyName("runAfterEnabled")]
        public bool RunAfterEnabled
        {
            get => _runAfterEnabled;
            set
            {
                if (_runAfterEnabled != value)
                {
                    _runAfterEnabled = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>UTC time of day ("HH:mm"), default 21:00: three hours before the reset.</summary>
        [JsonPropertyName("runAfterUtc")]
        public string RunAfterUtc
        {
            get => _runAfterUtc;
            set
            {
                if (_runAfterUtc != value)
                {
                    _runAfterUtc = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>The configured time of day, or null when the setting is off or the time doesn't parse.</summary>
        public TimeSpan? RunAfterTime()
        {
            if (!RunAfterEnabled) return null;
            return TimeSpan.TryParseExact(RunAfterUtc?.Trim(), @"h\:mm", CultureInfo.InvariantCulture, out var time) && time < TimeSpan.FromDays(1)
                ? time
                : null;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
