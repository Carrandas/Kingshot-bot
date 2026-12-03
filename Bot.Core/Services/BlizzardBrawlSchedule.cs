using System;
using System.Collections.Generic;
using System.Linq;

namespace Bot.Core.Services
{
    /// <summary>
    /// Blizzard Brawl matchmaking windows (pure, unit-tested): four 2-hour slots a day, 02:00, 09:00, 14:00 and 19:00 UTC,
    /// read off the event page on 2026-12-03 ("Matchmaking will be open daily during the 4 time slots listed above").
    /// </summary>
    public static class BlizzardBrawlSchedule
    {
        public static readonly TimeSpan[] SlotStarts = { TimeSpan.FromHours(2), TimeSpan.FromHours(9), TimeSpan.FromHours(14), TimeSpan.FromHours(19) };
        public static readonly TimeSpan SlotLength = TimeSpan.FromHours(2);

        /// <summary>A match is 10 min (30 s prep + 9:30) after the room fills: no new queue with less than this left</summary>
        public static readonly TimeSpan MinLeftToQueue = TimeSpan.FromMinutes(15);

        /// <summary>The end of the window open at <paramref name="nowUtc"/>; null between windows</summary>
        public static DateTime? OpenUntil(DateTime nowUtc)
        {
            foreach (var start in StartsAround(nowUtc))
            {
                if (nowUtc >= start && nowUtc < start + SlotLength) return start + SlotLength;
            }
            return null;
        }

        /// <summary>True while a window is open with room for a whole match</summary>
        public static bool CanQueue(DateTime nowUtc) => OpenUntil(nowUtc) is DateTime end && end - nowUtc >= MinLeftToQueue;

        /// <summary>The next time a match can be queued: now when <see cref="CanQueue"/>, else the next window's start</summary>
        public static DateTime NextQueueUtc(DateTime nowUtc)
        {
            if (CanQueue(nowUtc)) return nowUtc;
            return StartsAround(nowUtc).Where(s => s > nowUtc).Min();
        }

        /// <summary>The next time a match can be queued in one of the <paramref name="picked"/> windows (now while one is open)</summary>
        public static DateTime NextPickedQueueUtc(IReadOnlyList<TimeSpan> picked, DateTime nowUtc)
        {
            var today = DateTime.SpecifyKind(nowUtc.Date, DateTimeKind.Utc);
            return Enumerable.Range(0, 3)
                .SelectMany(d => picked.Select(s => today.AddDays(d) + s))
                .Where(start => nowUtc < start + SlotLength - MinLeftToQueue)
                .Select(start => start > nowUtc ? start : nowUtc)
                .Min();
        }

        /// <summary>The start of the window open at <paramref name="nowUtc"/>; null between windows</summary>
        public static DateTime? WindowStart(DateTime nowUtc) => OpenUntil(nowUtc) is DateTime end ? end - SlotLength : null;

        /// <summary>The slot starts of yesterday, today and tomorrow (UTC)</summary>
        private static DateTime[] StartsAround(DateTime nowUtc)
        {
            var today = DateTime.SpecifyKind(nowUtc.Date, DateTimeKind.Utc);
            return new[] { -1, 0, 1 }.SelectMany(d => SlotStarts.Select(s => today.AddDays(d) + s)).ToArray();
        }
    }
}
