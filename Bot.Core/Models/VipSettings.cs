using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Bot.Core.Models
{
    /// <summary>Collect VIP: whether the run also buys the 30-day VIP (10,000 gems) when the character's VIP is not active</summary>
    public class VipSettings : INotifyPropertyChanged
    {
        private bool _buy30DayVip;

        /// <summary>Off by default: it spends gems</summary>
        [JsonPropertyName("buy30DayVip")]
        public bool Buy30DayVip
        {
            get => _buy30DayVip;
            set
            {
                if (_buy30DayVip == value) return;
                _buy30DayVip = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
