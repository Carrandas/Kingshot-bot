using System;
using System.Collections.Concurrent;

namespace Bot.Core.Services
{
    /// <summary>
    /// Timing of the Flamedragon Tyrant battlefield's Dragonborn Escort hunt. The Lv. 1 Escorts refresh every 30 minutes on the
    /// UTC clock ("Next Refresh: 00:29:54" at 12:00:06, 2026-12-20) and are all taken within ~1.5 min ("No suitable targets
    /// found near your City!" at 12:01:47), so each character hunts right at each refresh, before rallies and heals
    /// (user 2026-12-20: hunt first, then rallies/garrison, then heal). In memory only.
    /// </summary>
    public static class FlamedragonHunt
    {
        public static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(30);
        /// <summary>After a refresh: a hunt still makes sense this long (escorts gone after ~1.5 min; the game lags with the crowd)</summary>
        public static readonly TimeSpan HuntWindow = TimeSpan.FromMinutes(4);
        /// <summary>Before a refresh: no new heal batches or War list visits, the pass waits on the map for it</summary>
        public static readonly TimeSpan Lead = TimeSpan.FromSeconds(45);

        private static readonly ConcurrentDictionary<string, DateTime> _hunted = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The last refresh at or before <paramref name="nowUtc"/> (:00 and :30 UTC)</summary>
        public static DateTime LastRefresh(DateTime nowUtc) =>
            new DateTime(nowUtc.Ticks - nowUtc.Ticks % RefreshInterval.Ticks, DateTimeKind.Utc);

        public static DateTime NextRefresh(DateTime nowUtc) => LastRefresh(nowUtc) + RefreshInterval;

        /// <summary>A refresh is less than <see cref="Lead"/> away: stop starting other work</summary>
        public static bool RefreshSoon(DateTime nowUtc) => NextRefresh(nowUtc) - nowUtc <= Lead;

        /// <summary>Inside the window after a refresh and <paramref name="character"/> hasn't hunted this refresh yet</summary>
        public static bool IsDue(string character, DateTime nowUtc)
        {
            var last = LastRefresh(nowUtc);
            if (nowUtc - last >= HuntWindow) return false;
            return !_hunted.TryGetValue(character, out var hunted) || hunted != last;
        }

        public static void MarkHunted(string character, DateTime nowUtc) => _hunted[character] = LastRefresh(nowUtc);

        public static void Reset() => _hunted.Clear();
    }
}
