using Bot.Core.Exceptions;
using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Utils;
using OpenCvSharp;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Cesares Fury, a 3-day event on the Events screen ("Cesares Fury" tab). On a character's first visit the page asks for a
    /// difficulty: "Champion's Initiation" or "Legend's Initiation", then Easy … Insane > Challenge > Confirm (one difficulty per
    /// event). Then the page shows the next level ("Lv. 1 Cesares Footpad") with Scout (15 stamina): it spawns that Cesares next to
    /// the city (1 h) and opens its card with the map centred on it; the card's Attack (10, 8 with flag 8) > flag > Deploy. A win
    /// raises the page to the next level. While a Cesares is up, the map's event shortcut (the Cesares helmet, right column) goes
    /// to its card instead of the page. Level after level until one survives an attack (its card is still there): then the run
    /// stops and the character is done for the event. Short of stamina, the Get More popup's free claim or stamina items.
    /// Calibrated on Asli 2026-12-05 (Legend's Initiation, Insane: Lv. 1-3 by hand, ~10 s per level).
    /// </summary>
    public class CesaresFuryTask : RallyTaskBase, IScheduledTask, ILongRunningTask
    {
        public override TaskType TaskType => TaskType.CesaresFury;
        public override string Name => "Cesares Fury";

        // Templates 0.91-1.00 present, <= 0.54 elsewhere (scored on the 2026-12-05 screenshots)
        internal const string TabTemplate = "tab.png";                // "Cesares Fury" label of the unselected tab
        internal const string TitleTemplate = "title.png";            // "Cesares Fury" title (difficulty screen higher up than the level page)
        internal const string ScoutTemplate = "scout.png";            // "Scout" on the level page's orange button
        internal const string AttackTemplate = "attack.png";          // "Attack" on the Cesares' card
        internal const string ShortcutTemplate = "shortcut.png";      // the event shortcut on the map (0.91-1.00, <= 0.54 elsewhere)
        internal const string ChallengeTemplate = "challenge.png";    // the difficulty bubble's Challenge
        internal const string AcceptTitleTemplate = "accept-title.png"; // "Accept Challenge" popup
        internal const string ConfirmTemplate = "confirm.png";
        // "completed" of "Challenge at Difficulty Legend's Initiation·Insane completed" after the last level (Lv. 25 on Insane):
        // 1.00 there, <= 0.54 in its area on the other screens
        internal const string CompletedTemplate = "completed.png";
        internal const double ShortcutThreshold = 0.8;
        // Champion's Way's "Deploy" over the stamina cost: 0.99-1.00 on this deploy screen, <= 0.48 elsewhere (castlebattle's 0.31)
        private static readonly string DeployTemplate = Path.Combine("championsway", ChampionsWayTask.DeployTemplate);

        internal static readonly Rectangle DifficultyTitleArea = new(20, 195, 420, 80);   // title at y 212-258 on the difficulty screen
        internal static readonly Rectangle PageTitleArea = new(20, 280, 420, 80);         // title at y 298-338 on the level page
        internal static readonly Rectangle ScoutArea = new(340, 1030, 330, 110);
        internal static readonly Rectangle AttackArea = new(100, 200, 520, 1000);
        internal static readonly Rectangle ShortcutArea = new(440, 560, 200, 520);
        internal static readonly Rectangle ChallengeArea = new(0, 300, 720, 900);
        internal static readonly Rectangle AcceptTitleArea = new(150, 380, 420, 130);
        internal static readonly Rectangle ConfirmArea = new(360, 720, 320, 140);
        internal static readonly Rectangle CompletedArea = new(330, 1040, 360, 100);
        internal static readonly Rectangle LevelArea = new(335, 870, 110, 46);            // "Lv. 4", white on teal

        private static readonly Point ChampionTabPoint = new(203, 626);
        private static readonly Point LegendTabPoint = new(517, 626);
        // Easy, Normal, Hard (top row), Nightmare, Insane (bottom row)
        private static readonly Point[] DifficultyPoints = { new(145, 800), new(360, 800), new(575, 800), new(252, 1080), new(467, 1080) };

        private const int MaxAttacksPerRun = 40;
        private const int MaxStaminaRefills = 4;
        private const int MaxMarchWaits = 3;
        private static readonly TimeSpan FightWait = TimeSpan.FromSeconds(10);    // the march takes ~3 s, the fight a few more
        private static readonly TimeSpan SurvivedRecheck = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan FreeQueueWait = TimeSpan.FromMinutes(3);

        public TimeSpan RunTimeout => TimeSpan.FromMinutes(50);

        internal enum Screen { Unknown, Difficulty, Page, Card, Completed }

        private enum Step { Next, Stop, EventDone }   // Stop leaves the event gate open: the next cycle goes on; EventDone closes it

        public DateTime? GetNextRunUtc(string accountKey, AccountSettings account) => EventRunGate.NextRunUtc(TaskType, accountKey, DateTime.UtcNow);

        public void ClearSchedule(string accountKey) => EventRunGate.Clear(TaskType, accountKey);

        protected override async Task<TaskExecutionDetails> ExecuteTaskLogicAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken, bool isReRun = false, IUserNotificationService? userNotifications = null)
        {
            int instance = account.InstanceNumber;
            string character = CharacterRoster.GetActiveName(instance) ?? account.AccountName;
            try
            {
                string accountKey = Schedule.AccountKey(AccountDetectionTask.GetCachedAccountId(instance), account);
                if (EventRunGate.Done(TaskType, accountKey, DateTime.UtcNow)) return TaskExecutionDetails.SkippedBecause("Done for this Cesares Fury");
                if (!EventCalendar.MayRun(TaskType, DateTime.UtcNow)) return TaskExecutionDetails.SkippedBecause("Not on the event calendar today");

                var locator = new LocatorService(logger, account, TaskType);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                var run = new RunState { Character = character, AccountKey = accountKey, Settings = account.CesaresFurySettings, Locator = locator };
                string result = await RunAsync(run, instance, logger, cancellationToken);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                logger.LogInfo($"[{character}] Cesares Fury: {result}");
                return TaskExecutionDetails.Succeeded(result);
            }
            catch (OperationCanceledException)
            {
                return TaskExecutionDetails.Failed("Task was cancelled");
            }
            catch (Exception ex) when (ex is not BotLostException)
            {
                logger.LogError($"[{character}] Cesares Fury: {ex.Message}");
                return TaskExecutionDetails.Failed(ex.Message);
            }
        }

        /// <summary>What the run did so far</summary>
        private sealed class RunState
        {
            public string Character = "";
            public string AccountKey = "";
            public CesaresFurySettings Settings = new();
            public LocatorService Locator = null!;
            public int Attacks;
            public int? Level;                 // the last level the page showed
            public bool AttackedSinceScout;    // a card after our attack = the Cesares survived
            public string? Stop;
        }

        private async Task<string> RunAsync(RunState run, int instance, LogService logger, CancellationToken ct)
        {
            while (run.Stop == null)
            {
                if (run.Attacks >= MaxAttacksPerRun)
                {
                    run.Stop = $"{MaxAttacksPerRun} attacks this run, going on next cycle";
                    break;
                }
                var step = await StepAsync(run, instance, logger, ct);
                if (step == Step.EventDone)
                {
                    EventRunGate.MarkDone(TaskType, run.AccountKey, EventLastDay());
                    break;
                }
                if (step != Step.Next) break;
            }
            string level = run.Level is int l ? $", page at Lv. {l}" : "";
            return $"{run.Attacks} attack(s){level} ({run.Stop ?? "stopped"})";
        }

        /// <summary>One look at the event (shortcut or Events tab) and the matching action: pick the difficulty, Scout or Attack</summary>
        private async Task<Step> StepAsync(RunState run, int instance, LogService logger, CancellationToken ct)
        {
            await run.Locator.EnsureViewAsync(ViewType.MapView, instance, ct);
            if (!await WaitForFreeQueueAsync(run.Character, instance, logger, ct)) return StopWith(run, Step.Stop, "no free march queue, trying again next cycle");
            var (screen, shot) = await OpenEventAsync(instance, logger, ct);
            switch (screen)
            {
                case Screen.Difficulty:
                    return await PickDifficultyAsync(run, instance, logger, ct) ? Step.Next : StopWith(run, Step.Stop, "difficulty not picked, trying again next cycle");
                case Screen.Page:
                    return await ScoutAsync(run, shot, instance, logger, ct);
                case Screen.Card:
                    return await OnCardAsync(run, instance, logger, ct);
                case Screen.Completed:
                    run.Level = ReadLevel(shot) ?? run.Level;
                    return StopWith(run, Step.EventDone, "every level of the difficulty is done, done for this event");
                default:
                    await SaveStepScreenshotAsync("no-event", instance, logger);
                    return StopWith(run, Step.Stop, OnCalendarToday() ? "event page not found although the calendar shows it, trying again next cycle" : "event not running");
            }
        }

        private static Step StopWith(RunState run, Step step, string reason)
        {
            run.Stop = reason;
            return step;
        }

        /// <summary>The map's event shortcut, else Events > the Cesares Fury tab; then what shows</summary>
        private async Task<(Screen Screen, byte[] Shot)> OpenEventAsync(int instance, LogService logger, CancellationToken ct)
        {
            var shortcut = await MatchAsync(ShortcutTemplate, ShortcutArea, ShortcutThreshold, instance, logger);
            if (shortcut.found)
            {
                await ClickCenterInRectAsync(instance, logger, shortcut.rect);
            }
            else if (!await OpenEventsScreenAsync(instance, logger, ct)
                     || !await OpenEventsTabAsync(TabTemplate, Threshold, async () => await ReadScreenAsync(instance, logger) is Screen.Difficulty or Screen.Page or Screen.Completed, instance, logger, ct))
            {
                return (Screen.Unknown, Array.Empty<byte>());
            }
            // the card opens after the map moved to the Cesares, the page after the Events screen slid in
            for (int look = 0; look < 6; look++)
            {
                await Task.Delay(look == 0 ? 2500 : 1000, ct);
                var shot = await TakeScreenshotAsync(instance, logger);
                if (shot == null) continue;
                var screen = ReadScreen(shot, instance, logger);
                if (screen != Screen.Unknown) return (screen, shot);
            }
            return (Screen.Unknown, Array.Empty<byte>());
        }

        private async Task<Screen> ReadScreenAsync(int instance, LogService logger)
        {
            var shot = await TakeScreenshotAsync(instance, logger);
            return shot == null ? Screen.Unknown : ReadScreen(shot, instance, logger);
        }

        /// <summary>Level page: Scout (15 stamina) spawns the level's Cesares and opens its card</summary>
        private async Task<Step> ScoutAsync(RunState run, byte[] shot, int instance, LogService logger, CancellationToken ct)
        {
            int? level = ReadLevel(shot);
            if (NoLevelGained(run, level))
                return StopWith(run, Step.EventDone, $"the page still shows Lv. {level} after the attack, done for this event");
            run.Level = level ?? run.Level;
            logger.LogInfo($"[{run.Character}] Cesares Fury: page at Lv. {level?.ToString() ?? "?"}, scouting");
            var scout = MatchScreenshot(shot, ScoutTemplate, ScoutArea, Threshold, instance, logger);
            return await TapScoutAsync(run, scout.rect, instance, logger, ct);
        }

        private static bool NoLevelGained(RunState run, int? level) =>
            run.AttackedSinceScout && level != null && run.Level != null && level <= run.Level;

        /// <summary>Scout, with a stamina refill on Get More; the card it opens is attacked at once</summary>
        private async Task<Step> TapScoutAsync(RunState run, Rectangle scout, int instance, LogService logger, CancellationToken ct)
        {
            for (int attempt = 0; attempt <= MaxStaminaRefills; attempt++)
            {
                await ClickCenterInRectAsync(instance, logger, scout);
                await Task.Delay(3500, ct);
                var after = await TakeScreenshotAsync(instance, logger);
                if (after == null) continue;
                if (IsStaminaPopup(after, instance, logger))
                {
                    if (attempt == MaxStaminaRefills || !await RefillStaminaAsync(run.Character, run.Settings.UseStaminaItems, after, instance, logger, ct))
                        return await OutOfStaminaAsync(run, instance, logger, ct);
                    continue;
                }
                run.AttackedSinceScout = false;
                return ReadScreen(after, instance, logger) == Screen.Card ? await AttackAsync(run, instance, logger, ct) : Step.Next;
            }
            return Step.Next;
        }

        /// <summary>A card from the shortcut: attack it, unless we attacked it already (it survived: done)</summary>
        private async Task<Step> OnCardAsync(RunState run, int instance, LogService logger, CancellationToken ct)
        {
            if (!run.AttackedSinceScout) return await AttackAsync(run, instance, logger, ct);
            // the march may still be on its way or fighting: one more look before calling it a loss
            await run.Locator.EnsureViewAsync(ViewType.MapView, instance, ct);
            await Task.Delay(SurvivedRecheck, ct);
            var (screen, shot) = await OpenEventAsync(instance, logger, ct);
            if (screen == Screen.Page) return await ScoutAsync(run, shot, instance, logger, ct);
            if (screen != Screen.Card) return Step.Next;
            await SaveStepScreenshotAsync("survived", instance, logger);
            return StopWith(run, Step.EventDone, $"the Cesares (Lv. {run.Level?.ToString() ?? "?"}) survived the attack, done for this event");
        }

        /// <summary>On the card: Attack > flag > Deploy (stamina refill on Get More), then the fight's few seconds</summary>
        private async Task<Step> AttackAsync(RunState run, int instance, LogService logger, CancellationToken ct)
        {
            var attack = await MatchAsync(AttackTemplate, AttackArea, Threshold, instance, logger);
            if (!attack.found)
            {
                await SaveStepScreenshotAsync("no-attack", instance, logger);
                return StopWith(run, Step.Stop, "no Attack on the Cesares' card, trying again next cycle");
            }
            await ClickCenterInRectAsync(instance, logger, attack.rect);
            if (!await PollAsync(async () => (await MatchAsync(DeployTemplate, DeployButtonArea, Threshold, instance, logger)).found, 6, ct))
            {
                await SaveStepScreenshotAsync("no-deploy", instance, logger);
                return StopWith(run, Step.Stop, "no deploy screen after Attack, trying again next cycle");
            }
            if (run.Settings.AttackFlag > 0) await SelectFlagAsync(run.Settings.AttackFlag, instance, logger, ct);

            var sent = await DeployAsync(run, instance, logger, ct);
            if (sent != Step.Next) return sent;
            run.Attacks++;
            run.AttackedSinceScout = true;
            logger.LogInfo($"[{run.Character}] Cesares Fury: attack {run.Attacks} sent on Lv. {run.Level?.ToString() ?? "?"}");
            await Task.Delay(FightWait, ct);
            return Step.Next;
        }

        /// <summary>Deploy; on Get More the free claim or stamina items and Deploy again. Next = sent (the deploy screen closed).</summary>
        private async Task<Step> DeployAsync(RunState run, int instance, LogService logger, CancellationToken ct)
        {
            bool refilled = false;
            for (int attempt = 0; attempt <= MaxStaminaRefills; attempt++)
            {
                await ClickAsync(instance, logger, DeployPoint);
                await Task.Delay(2500, ct);
                var shot = await TakeScreenshotAsync(instance, logger);
                if (shot == null) continue;
                bool stamina = IsStaminaPopup(shot, instance, logger);
                if (!stamina && !IsDeployScreen(shot, instance, logger)) return Step.Next;
                // still on the deploy screen right after a refill: the Deploy tap can land while the popup closes, tap again
                if (!stamina && !refilled) break;
                refilled = stamina;
                if (!stamina) continue;
                if (attempt == MaxStaminaRefills || !await RefillStaminaAsync(run.Character, run.Settings.UseStaminaItems, shot, instance, logger, ct))
                    return await OutOfStaminaAsync(run, instance, logger, ct);
            }
            await SaveStepScreenshotAsync("deploy-stayed", instance, logger);
            await ClickAsync(instance, logger, BackPoint);
            await Task.Delay(1500, ct);
            return StopWith(run, Step.Stop, "Deploy did not send the attack (no free march?), trying again next cycle");
        }

        private async Task<Step> OutOfStaminaAsync(RunState run, int instance, LogService logger, CancellationToken ct)
        {
            await CloseStaminaPopupAsync(instance, logger, ct);
            logger.LogWarning($"[{run.Character}] Cesares Fury: out of stamina");
            return StopWith(run, Step.Stop, "out of stamina, trying again next cycle");
        }

        /// <summary>Difficulty screen: the tier tab > the difficulty > Challenge > Accept Challenge's Confirm (the game keeps it for the event)</summary>
        private async Task<bool> PickDifficultyAsync(RunState run, int instance, LogService logger, CancellationToken ct)
        {
            int difficulty = Math.Clamp(run.Settings.Difficulty, 1, DifficultyPoints.Length);
            string tier = run.Settings.LegendTier ? "Legend's Initiation" : "Champion's Initiation";
            logger.LogInfo($"[{run.Character}] Cesares Fury: picking {tier}, difficulty {difficulty}");
            await ClickAsync(instance, logger, run.Settings.LegendTier ? LegendTabPoint : ChampionTabPoint);
            await Task.Delay(1500, ct);
            await ClickAsync(instance, logger, DifficultyPoints[difficulty - 1]);
            await Task.Delay(1500, ct);

            var challenge = await MatchAsync(ChallengeTemplate, ChallengeArea, Threshold, instance, logger);
            if (!challenge.found) return await PickFailedAsync("no-challenge", instance, logger);
            await ClickCenterInRectAsync(instance, logger, challenge.rect);
            await Task.Delay(2000, ct);
            if (!(await MatchAsync(AcceptTitleTemplate, AcceptTitleArea, Threshold, instance, logger)).found) return await PickFailedAsync("no-accept", instance, logger);
            var confirm = await MatchAsync(ConfirmTemplate, ConfirmArea, Threshold, instance, logger);
            if (!confirm.found) return await PickFailedAsync("no-confirm", instance, logger);
            await ClickCenterInRectAsync(instance, logger, confirm.rect);
            await Task.Delay(3000, ct);
            return await ReadScreenAsync(instance, logger) == Screen.Page || await PickFailedAsync("no-page", instance, logger);
        }

        private async Task<bool> PickFailedAsync(string step, int instance, LogService logger)
        {
            await SaveStepScreenshotAsync(step, instance, logger);
            return false;
        }

        private Task SaveStepScreenshotAsync(string step, int instance, LogService logger) =>
            SaveDebugScreenshotAsync(instance, logger, $"{step}-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "cesaresfury"));

        /// <summary>All march queues busy (auto-joined rallies): wait a little; false when none frees up</summary>
        private async Task<bool> WaitForFreeQueueAsync(string character, int instance, LogService logger, CancellationToken ct)
        {
            for (int wait = 0; wait < MaxMarchWaits; wait++)
            {
                if ((await ReadMarchTrackerAsync(instance, logger)).HasFreeQueue) return true;
                logger.LogInfo($"[{character}] Cesares Fury: every march queue is busy, waiting");
                await Task.Delay(FreeQueueWait / MaxMarchWaits, ct);
            }
            return (await ReadMarchTrackerAsync(instance, logger)).HasFreeQueue;
        }

        /// <summary>The calendar bar's last day for the event running today; else today + 2 (a 3-day event)</summary>
        private static DateTime EventLastDay() => TodaysBar()?.LastDay ?? DateTime.UtcNow.Date.AddDays(2);

        private static bool OnCalendarToday() => TodaysBar() != null;

        private static CalendarEvent? TodaysBar()
        {
            var today = DateTime.UtcNow.Date;
            return EventCalendar.For(TaskType.CesaresFury).FirstOrDefault(e => today >= e.FirstDay && today <= e.LastDay);
        }

        #region Screen reading (screenshot tested)

        /// <summary>Which Cesares Fury screen this is: the difficulty choice, the level page (Scout) or a Cesares' card (Attack)</summary>
        internal Screen ReadScreen(byte[] shot, int instance, LogService logger)
        {
            if (MatchScreenshot(shot, ScoutTemplate, ScoutArea, Threshold, instance, logger).found
                && MatchScreenshot(shot, TitleTemplate, PageTitleArea, Threshold, instance, logger).found) return Screen.Page;
            if (MatchScreenshot(shot, CompletedTemplate, CompletedArea, Threshold, instance, logger).found
                && MatchScreenshot(shot, TitleTemplate, PageTitleArea, Threshold, instance, logger).found) return Screen.Completed;
            if (MatchScreenshot(shot, TitleTemplate, DifficultyTitleArea, Threshold, instance, logger).found) return Screen.Difficulty;
            return MatchScreenshot(shot, AttackTemplate, AttackArea, Threshold, instance, logger).found ? Screen.Card : Screen.Unknown;
        }

        internal bool HasShortcut(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, ShortcutTemplate, ShortcutArea, ShortcutThreshold, instance, logger).found;

        internal bool HasTab(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, TabTemplate, EventsTabStripArea, Threshold, instance, logger).found;

        internal bool IsDeployScreen(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, DeployTemplate, DeployButtonArea, Threshold, instance, logger).found;

        /// <summary>The level on the page ("Lv. 4", white on a teal pill); null when unreadable</summary>
        internal static int? ReadLevel(byte[] screenshot)
        {
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            foreach (var mode in new[] { Tesseract.PageSegMode.SingleLine, Tesseract.PageSegMode.SingleWord })
            {
                string text = MaskedTextOcr.Read(image, LevelArea, new Scalar(0, 0, 200), new Scalar(180, 60, 255), "Lv.0123456789", mode);
                if (ParseLevel(text) is int level) return level;
            }
            return null;
        }

        internal static int? ParseLevel(string text)
        {
            var m = Regex.Match(text ?? "", @"\d+", RegexOptions.None, RegexTimeouts.Default);
            return m.Success && int.TryParse(m.Value, out int level) && level is > 0 and <= 999 ? level : null;
        }

        #endregion
    }
}
