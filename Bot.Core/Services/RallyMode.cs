using System;
using System.Collections.Generic;
using System.Linq;

namespace Bot.Core.Services
{
    /// <summary>
    /// Live state of the Rally mode (Terror rallies over and over on one character): when it ends, the character, the rallies
    /// sent (for the queue cap) and a stamina wait. Terror Rally passes read it to cap the rallies they send.
    /// </summary>
    public static class RallyModeStatus
    {
        /// <summary>Raised on every change, from the bot's thread</summary>
        public static event Action? Changed;

        private static readonly List<DateTime> _sends = new();
        private static readonly object _lock = new();

        public static DateTime? EndsUtc { get; private set; }
        public static string? Character { get; private set; }
        public static int Limit { get; private set; }
        public static string State { get; private set; } = string.Empty;
        public static int TotalSent { get; private set; }

        /// <summary>Out of stamina: no pass before this</summary>
        public static DateTime? NoStaminaUntil { get; private set; }

        /// <summary>Another mode is due (bear, Viking, ...): the loop ends after the current pass</summary>
        public static string? EndRequestedFor { get; private set; }

        public static bool IsRunning => EndsUtc != null;

        public static void Start(string? character, int limit, DateTime endsUtc)
        {
            lock (_lock) _sends.Clear();
            Character = character;
            Limit = limit;
            EndsUtc = endsUtc;
            TotalSent = 0;
            NoStaminaUntil = null;
            EndRequestedFor = null;
            State = "starting";
            Changed?.Invoke();
        }

        public static void Stop()
        {
            EndsUtc = null;
            State = string.Empty;
            EndRequestedFor = null;
            Changed?.Invoke();
        }

        public static void SetState(string state)
        {
            State = state;
            Changed?.Invoke();
        }

        public static void RecordSent(DateTime nowUtc)
        {
            lock (_lock) _sends.Add(nowUtc);
            TotalSent++;
            Changed?.Invoke();
        }

        /// <summary>
        /// The Marching tracker read <paramref name="busy"/> marches out: rallies in the send log beyond that are back already
        /// (the oldest go first). Sends younger than <see cref="RallyModePlanner.TrackerGrace"/> stay, in case the tracker lags.
        /// </summary>
        public static void RecordMarching(int busy, DateTime nowUtc)
        {
            lock (_lock) RallyModePlanner.DropReturned(_sends, busy, nowUtc);
        }

        public static void RecordNoStamina(DateTime nowUtc)
        {
            NoStaminaUntil = nowUtc + RallyModePlanner.StaminaWait;
            Changed?.Invoke();
        }

        public static void RequestEnd(string otherMode)
        {
            EndRequestedFor = otherMode;
            Changed?.Invoke();
        }

        /// <summary>A Rally mode pass keeps going: the mode runs, no other mode asked for the game, and neither the pass nor the mode is over</summary>
        public static bool PassGoesOn(DateTime nowUtc, DateTime passEndsUtc) =>
            EndsUtc is DateTime ends && nowUtc < ends && nowUtc < passEndsUtc && EndRequestedFor == null;

        public static IReadOnlyList<DateTime> Sends()
        {
            lock (_lock) return _sends.ToList();
        }

        /// <summary>How many rallies the next Terror Rally pass may send; null while the mode isn't running (the cycle task: no cap)</summary>
        public static int? FreeSlots(DateTime nowUtc) =>
            IsRunning ? RallyModePlanner.FreeSlots(Sends(), Limit, nowUtc) : null;
    }

    /// <summary>The Rally mode's timing (pure, unit-tested); MainViewModel.RunRallyModeAsync runs the loop</summary>
    public static class RallyModePlanner
    {
        /// <summary>
        /// The longest one own rally keeps its march queue (3 min hold + the march and back + the fight), used when the Marching
        /// tracker can't be read (0/0). Most come back sooner (llsa 2026-12-11: 2-3 min, when others kill the Terror first): the
        /// tracker, read before each send, drops those (<see cref="DropReturned"/>).
        /// </summary>
        public static readonly TimeSpan RallyLifetime = TimeSpan.FromMinutes(7);

        /// <summary>A send this young is kept even when the tracker doesn't count it yet</summary>
        public static readonly TimeSpan TrackerGrace = TimeSpan.FromMinutes(1);

        /// <summary>One Rally mode pass stays on the map this long (under the 15 min task limit), then the mode starts the next</summary>
        public static readonly TimeSpan PassLength = TimeSpan.FromMinutes(10);

        /// <summary>On the map between sends: a look at the Marching panel this often</summary>
        public static readonly TimeSpan MapLookInterval = TimeSpan.FromSeconds(15);

        /// <summary>While every slot is taken: look again this often (a rally can come back long before RallyLifetime)</summary>
        public static readonly TimeSpan RecheckWhileFull = TimeSpan.FromMinutes(1);

        /// <summary>Out of stamina (no items): wait this long before the next try</summary>
        public static readonly TimeSpan StaminaWait = TimeSpan.FromMinutes(20);

        /// <summary>Between passes while nothing is due, e.g. a pass that found every queue busy</summary>
        public static readonly TimeSpan IdleWait = TimeSpan.FromMinutes(1);

        /// <summary>Rallies still holding a queue: sent less than <see cref="RallyLifetime"/> ago</summary>
        public static int Out(IEnumerable<DateTime> sendsUtc, DateTime nowUtc) =>
            sendsUtc.Count(s => nowUtc - s < RallyLifetime);

        /// <summary>Rallies a pass may send now: the limit minus the rallies still out (never below 0)</summary>
        public static int FreeSlots(IEnumerable<DateTime> sendsUtc, int limit, DateTime nowUtc) =>
            Math.Max(0, limit - Out(sendsUtc, nowUtc));

        /// <summary>
        /// Drops the oldest sends still counted as out until no more than <paramref name="busy"/> (the tracker's count, which
        /// includes gatherers, so it never drops a rally still out) remain; sends younger than <see cref="TrackerGrace"/> stay.
        /// </summary>
        public static void DropReturned(List<DateTime> sendsUtc, int busy, DateTime nowUtc)
        {
            var returned = sendsUtc.Where(s => nowUtc - s < RallyLifetime).OrderBy(s => s).ToList();
            int extra = returned.Count - Math.Max(0, busy);
            foreach (var send in returned.Where(s => nowUtc - s >= TrackerGrace).Take(Math.Max(0, extra)))
                sendsUtc.Remove(send);
        }

        /// <summary>When the next pass is worth running: now with a free slot, else when the oldest rally out comes back or after <see cref="RecheckWhileFull"/>, whichever is first (a stamina wait first)</summary>
        public static DateTime NextPassUtc(IEnumerable<DateTime> sendsUtc, int limit, DateTime? noStaminaUntil, DateTime nowUtc)
        {
            var sends = sendsUtc.ToList();
            var next = FreeSlots(sends, limit, nowUtc) > 0
                ? nowUtc
                : sends.Where(s => nowUtc - s < RallyLifetime).OrderByDescending(s => s).Skip(limit - 1).Select(s => s + RallyLifetime).DefaultIfEmpty(nowUtc).First();
            if (next > nowUtc + RecheckWhileFull) next = nowUtc + RecheckWhileFull;
            return noStaminaUntil is DateTime wait && wait > next ? wait : next;
        }
    }
}
