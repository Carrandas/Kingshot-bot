using System;
using System.Collections.Generic;
using System.Linq;
using Bot.Core.Models;

namespace Bot.Core.Services
{
    /// <summary>Live state of the Eternity's Reach mode: the character playing, its battle's start and end, and its last state</summary>
    public static class EternitysReachStatus
    {
        /// <summary>Raised on every change, from the bot's thread</summary>
        public static event Action? Changed;

        public static string? Character { get; private set; }
        public static DateTime? StartUtc { get; private set; }
        public static DateTime? EndsUtc { get; private set; }
        public static string State { get; private set; } = string.Empty;
        public static bool IsRunning => EndsUtc != null;

        // battles the mode already ran for (also stopped by hand): never started again by the timer
        private static readonly HashSet<string> _handled = new(StringComparer.OrdinalIgnoreCase);

        public static bool WasHandled(string character, DateTime startUtc)
        {
            lock (_handled) return _handled.Contains(HandledKey(character, startUtc));
        }

        public static void MarkHandled(string character, DateTime startUtc)
        {
            lock (_handled) _handled.Add(HandledKey(character, startUtc));
        }

        internal static void ClearHandled()
        {
            lock (_handled) _handled.Clear();
        }

        private static string HandledKey(string character, DateTime startUtc) => $"{character}@{startUtc:yyyyMMddHHmm}";

        public static void Start(string? character, DateTime startUtc, DateTime endsUtc)
        {
            Character = character;
            StartUtc = startUtc;
            EndsUtc = endsUtc;
            State = "starting";
            Changed?.Invoke();
        }

        public static void Stop()
        {
            Character = null;
            StartUtc = null;
            EndsUtc = null;
            State = string.Empty;
            Changed?.Invoke();
        }

        public static void SetState(string state)
        {
            State = state;
            Changed?.Invoke();
        }
    }

    /// <summary>The Eternity's Reach battle due now: the instance's account, the character and its start</summary>
    public sealed record EternitysReachDue(AccountSettings? Account, string? Character, DateTime? StartUtc);

    /// <summary>When the Eternity's Reach mode starts (pure, unit-tested); the runner is MainViewModel.RunEternitysReachAsync</summary>
    public static class EternitysReachMode
    {
        /// <summary>No point starting when this little of the battle is left</summary>
        private static readonly TimeSpan MinLeft = TimeSpan.FromMinutes(5);

        /// <summary>The first character (of an account with Eternity's Reach on) whose battle's prep time or battle has come</summary>
        public static EternitysReachDue FindDue(IEnumerable<AccountSettings> accounts, DateTime nowUtc)
        {
            foreach (var account in accounts)
            {
                var settings = account.EternitysReachSettings;
                if (!settings.Enabled) continue;
                var entry = settings.Entries
                    .Where(e => e.NextStartUtc is DateTime start && IsDue(settings, start, nowUtc) && !EternitysReachStatus.WasHandled(e.Character, start))
                    .OrderBy(e => e.NextStartUtc)
                    .FirstOrDefault();
                if (entry != null) return new EternitysReachDue(account, entry.Character, entry.NextStartUtc);
            }
            return new EternitysReachDue(null, null, null);
        }

        /// <summary>From the prep time until shortly before the end</summary>
        public static bool IsDue(EternitysReachSettings settings, DateTime startUtc, DateTime nowUtc) =>
            nowUtc >= startUtc - settings.Prep && nowUtc < startUtc + settings.EventLength - MinLeft;

        /// <summary>When the bot starts the next known battle (its prep time); null when none is known</summary>
        public static DateTime? NextModeStartUtc(IEnumerable<AccountSettings> accounts, DateTime nowUtc) =>
            accounts.Select(a => a.EternitysReachSettings)
                .Where(s => s.Enabled)
                .SelectMany(s => s.Entries.Where(e => e.NextStartUtc != null).Select(e => e.NextStartUtc!.Value - s.Prep))
                .Where(t => t > nowUtc)
                .Select(t => (DateTime?)t)
                .Min();

        /// <summary>
        /// The battle to play for <paramref name="character"/>: the one asked for, else its saved start while due, else
        /// its slot today (started by hand), else now
        /// </summary>
        public static DateTime ResolveStart(EternitysReachSettings settings, string? character, DateTime? requestedUtc, DateTime nowUtc)
        {
            if (requestedUtc != null) return requestedUtc.Value;
            var entry = character == null ? null : settings.EntryFor(character);
            if (entry?.NextStartUtc is DateTime saved && IsDue(settings, saved, nowUtc)) return saved;
            if (character != null && settings.SlotFor(character) is TimeSpan slot)
            {
                var today = nowUtc.Date + slot;
                if (nowUtc < today + settings.EventLength) return DateTime.SpecifyKind(today, DateTimeKind.Utc);
            }
            return nowUtc;
        }

        /// <summary>
        /// The start an "Opens In" countdown means: now + countdown, rounded to the whole minute (the slots start on the
        /// hour; the read takes a moment)
        /// </summary>
        public static DateTime StartFromCountdown(DateTime nowUtc, TimeSpan countdown)
        {
            var start = nowUtc + countdown;
            var rounded = new DateTime(start.Year, start.Month, start.Day, start.Hour, start.Minute, 0, DateTimeKind.Utc);
            return start.Second >= 30 ? rounded.AddMinutes(1) : rounded;
        }

        public static void Begin(AccountSettings account, string? character, DateTime startUtc)
        {
            if (character != null) EternitysReachStatus.MarkHandled(character, startUtc);
            EternitysReachStatus.Start(character, startUtc, startUtc + account.EternitysReachSettings.EventLength);
        }

        /// <summary>Clears the status and forgets the character's start once the battle is over</summary>
        public static void End(EternitysReachSettings settings, string? character, DateTime nowUtc)
        {
            EternitysReachStatus.Stop();
            if (character == null) return;
            if (settings.EntryFor(character)?.NextStartUtc is DateTime start && nowUtc >= start + settings.EventLength - MinLeft)
                settings.SetStart(character, null);
        }
    }
}
