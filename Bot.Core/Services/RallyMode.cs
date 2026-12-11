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
        /// How long one own rally keeps its march queue: 3 min hold + the march to the Terror and back + the fight. An estimate
        /// (not measured yet): the Marching tracker check in the task (busy == total: no rally) covers a rally still out, as
        /// long as the other queues are busy too.
        /// </summary>
        public static readonly TimeSpan RallyLifetime = TimeSpan.FromMinutes(7);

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

        /// <summary>When the next pass is worth running: now with a free slot, else when the oldest rally out comes back (a stamina wait first)</summary>
        public static DateTime NextPassUtc(IEnumerable<DateTime> sendsUtc, int limit, DateTime? noStaminaUntil, DateTime nowUtc)
        {
            var sends = sendsUtc.ToList();
            var next = FreeSlots(sends, limit, nowUtc) > 0
                ? nowUtc
                : sends.Where(s => nowUtc - s < RallyLifetime).OrderByDescending(s => s).Skip(limit - 1).Select(s => s + RallyLifetime).DefaultIfEmpty(nowUtc).First();
            return noStaminaUntil is DateTime wait && wait > next ? wait : next;
        }
    }
}
