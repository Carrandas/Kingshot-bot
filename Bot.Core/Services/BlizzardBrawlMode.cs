using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bot.Core.Logging;
using Bot.Core.Models;

namespace Bot.Core.Services
{
    /// <summary>Live state of the Blizzard Brawl mode: the window being played, the character and its last state</summary>
    public static class BlizzardBrawlStatus
    {
        /// <summary>Raised on every change, from the bot's thread</summary>
        public static event Action? Changed;

        public static DateTime? WindowEndsUtc { get; private set; }
        public static string? Character { get; private set; }
        public static string State { get; private set; } = string.Empty;
        public static bool IsRunning => WindowEndsUtc != null;

        // windows the mode already ran for (also stopped by hand): never started again by the timer
        private static readonly HashSet<DateTime> _handled = new();

        public static bool WasHandled(DateTime windowStartUtc)
        {
            lock (_handled) return _handled.Contains(windowStartUtc);
        }

        public static void MarkHandled(DateTime windowStartUtc)
        {
            lock (_handled) _handled.Add(windowStartUtc);
        }

        internal static void ClearHandled()
        {
            lock (_handled) _handled.Clear();
        }

        public static void Start(DateTime windowEndsUtc)
        {
            WindowEndsUtc = windowEndsUtc;
            Character = null;
            State = "starting";
            Changed?.Invoke();
        }

        public static void Stop()
        {
            WindowEndsUtc = null;
            Character = null;
            State = string.Empty;
            Changed?.Invoke();
        }

        public static void SetState(string? character, string state)
        {
            Character = character;
            State = state;
            Changed?.Invoke();
        }
    }

    /// <summary>The window due now: the instance's account and the window's start</summary>
    public sealed record BlizzardBrawlDue(AccountSettings? Account, DateTime? WindowStartUtc);

    /// <summary>When the Blizzard Brawl mode starts and which characters it plays (pure parts unit-tested); MainViewModel.RunBlizzardBrawlAsync runs it</summary>
    public static class BlizzardBrawlMode
    {
        /// <summary>A read of the attempts older than this belongs to an earlier event (the event lasts 2 days)</summary>
        private static readonly TimeSpan AttemptsReadValid = TimeSpan.FromDays(3);

        /// <summary>
        /// The first account with Blizzard Brawl on whose picked window is open (with room for a match), not run yet, while
        /// the event is on the calendar (or the calendar can't tell) and some character may have attempts left
        /// </summary>
        public static BlizzardBrawlDue FindDue(IEnumerable<AccountSettings> accounts, DateTime nowUtc, Func<DateTime, bool>? eventOn = null)
        {
            eventOn ??= now => EventCalendar.MayRun(TaskType.BlizzardBrawl, now);
            if (!BlizzardBrawlSchedule.CanQueue(nowUtc) || BlizzardBrawlSchedule.WindowStart(nowUtc) is not DateTime start) return new(null, null);
            if (BlizzardBrawlStatus.WasHandled(start) || !eventOn(nowUtc)) return new(null, null);
            foreach (var account in accounts)
            {
                var settings = account.BlizzardBrawlSettings;
                if (!settings.Enabled || !settings.Windows.Contains(start.TimeOfDay)) continue;
                if (Characters(account, null, nowUtc).Count == 0) continue;
                return new(account, start);
            }
            return new(null, null);
        }

        /// <summary>The ticked characters (all when none is ticked or scanned) that may still have attempts left</summary>
        public static List<string> Characters(AccountSettings account, string? onlyCharacter, DateTime nowUtc)
        {
            var settings = account.BlizzardBrawlSettings;
            return BearHuntRunner.Characters(account, onlyCharacter)
                .Where(name => settings.AttemptsLeft(name, nowUtc - AttemptsReadValid) is not 0)
                .ToList();
        }

        public static void Begin(DateTime windowStartUtc)
        {
            BlizzardBrawlStatus.MarkHandled(windowStartUtc);
            BlizzardBrawlStatus.Start(windowStartUtc + BlizzardBrawlSchedule.SlotLength);
        }

        public static void End() => BlizzardBrawlStatus.Stop();

        /// <param name="runPass">Runs one Blizzard Brawl pass (up to MatchesPerWindow matches) on the named character (null: whoever is active)</param>
        public static async Task RunAsync(AccountSettings account, string? onlyCharacter,
            Func<string?, CancellationToken, Task<TaskExecutionDetails>> runPass, LogService logger, CancellationToken token)
        {
            bool scanned = account.Characters.Count > 0;
            var failed = await RunRoundAsync(Characters(account, onlyCharacter, DateTime.UtcNow), scanned, runPass, logger, token);
            // a failed pass (e.g. a march left out, 2026-12-03 19:00) gets one more go while the window is open
            if (failed.Count > 0) await RunRoundAsync(failed, scanned, runPass, logger, token);
        }

        /// <summary>One pass per character while the window takes queues; returns the characters whose pass failed</summary>
        private static async Task<List<string>> RunRoundAsync(IEnumerable<string> characters, bool scanned,
            Func<string?, CancellationToken, Task<TaskExecutionDetails>> runPass, LogService logger, CancellationToken token)
        {
            var failed = new List<string>();
            foreach (var character in characters)
            {
                if (!BlizzardBrawlSchedule.CanQueue(DateTime.UtcNow))
                {
                    logger.LogInfo($"❄ Blizzard Brawl: the window is closing, {character} waits for the next one");
                    break;
                }
                BlizzardBrawlStatus.SetState(character, "playing");
                var result = await runPass(scanned ? character : null, token);
                token.ThrowIfCancellationRequested();
                if (result.Success) continue;
                logger.LogWarning($"❄ Blizzard Brawl pass on {character} failed: {result.Message}");
                failed.Add(character);
            }
            return failed;
        }
    }
}
