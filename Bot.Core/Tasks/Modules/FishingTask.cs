using Bot.Core.Exceptions;
using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Utils;
using OpenCvSharp;
using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Fishing Tournament (beta), once a day while the event runs: the bait is spent on idle Normal Casts, then the free rewards
    /// are picked up (FishingTask.Rewards.cs). City icon "Fishing Tournament" > the Fishing Tournament tab > Regular Fishing
    /// (1 bait) > Normal Cast > the round plays at the city's shipwreck: the hook dives (2 free hits, the third starts the reel)
    /// and catches every fish crossing it on the way up (20 with the maxed hook) > a "new Guide" card per new species (tap) >
    /// Haul > Retreat (never Fishing Voucher). An idle round filled the hook both times (190-195 m, 260-290 points) on llsa
    /// 2026-12-08; steering the hook past fish on the dive (deeper, rarer fish) needs a video feed and isn't built.
    /// Never taps Power Cast, Ocean Prospector, Fishing Pro Set (packs), Sunken Treasure Hunt or the locked Guild columns.
    /// </summary>
    public partial class FishingTask : BaseTaskWithCommonPatterns, IScheduledTask, ILongRunningTask
    {
        public override TaskType TaskType => TaskType.Fishing;
        public override string Name => "Fishing";

        // Templates 1.00 present, <= 0.74 elsewhere (scored on the 2026-12-08 walk on llsa)
        // The city's "Fishing Tournament" icon is animated: one frame's crop scored 1.00 on its own frame and 0.46 on another.
        // Three frames, the best score counts: 0.74-1.00 with the icon (city and map), <= 0.55 without it
        internal static readonly string[] EventIconTemplates = { "event-icon.png", "event-icon-2.png", "event-icon-3.png" };
        internal const string HeaderTemplate = "header.png";              // "Fishing Tournament" at the top of every tab
        internal const string SkipTemplate = "skip.png";                  // "Skip" over Marlin's greeting
        internal const string TabTournamentTemplate = "tab-tournament.png";
        internal const string TitleTournamentTemplate = "title-tournament.png";
        internal const string RegularFishingTemplate = "regular-fishing.png";
        internal const string NormalCastTemplate = "normal-cast.png";     // the Power Cast popup's Normal Cast (1 bait)
        internal const string RetreatTemplate = "retreat.png";            // the Haul screen's Retreat (keeps the haul)
        internal const string ContinueTemplate = "tap-continue.png";      // "Tap anywhere to continue" under a new-species card (0.74 on "Tap anywhere to exit")
        internal const double Threshold = 0.85;
        internal const double EventIconThreshold = 0.65;   // a wrong icon is caught by the page header after the tap
        private const int EventIconLooks = 4;              // the animation moves on between looks

        internal static readonly Rectangle EventIconArea = new(430, 90, 290, 520);   // the city's right column
        internal static readonly Rectangle HeaderArea = new(80, 10, 320, 60);
        internal static readonly Rectangle SkipArea = new(540, 60, 180, 70);
        internal static readonly Rectangle TabStripArea = new(0, 95, 720, 95);
        internal static readonly Rectangle TitleArea = new(20, 200, 440, 70);
        internal static readonly Rectangle RegularFishingArea = new(370, 1140, 310, 80);
        internal static readonly Rectangle NormalCastArea = new(60, 790, 300, 90);
        internal static readonly Rectangle RetreatArea = new(60, 1070, 320, 100);
        internal static readonly Rectangle ContinueArea = new(150, 980, 420, 90);
        // "8/10" right of the bait icon, white on dark, read at scale 3: at scale 2 "1/10" read as "10" (x 475-600) and "9/10" as
        // "5/10" (x 490-585); at scale 3 both areas read 1, 8 and 9 right
        internal static readonly Rect[] BaitAreas = { new(490, 1100, 95, 38), new(475, 1100, 125, 38) };
        private const float BaitScale = 3;
        private static readonly Point ContinuePoint = new(360, 1180);
        private static readonly Point StripFrom = new(150, 150);   // drag the tab strip to its start (Fishing Tournament, Fishing Guild, ...)
        private static readonly Point StripTo = new(650, 150);

        private const int MaxRounds = 12;           // 10 bait a day, with room
        private static readonly TimeSpan RoundTimeout = TimeSpan.FromMinutes(3);   // ~45 s seen; a slow reel or many new species

        public TimeSpan RunTimeout => TimeSpan.FromMinutes(40);

        public DateTime? GetNextRunUtc(string accountKey, AccountSettings account) => DailyGate.NextRunUtc(TaskType, accountKey);

        public void ClearSchedule(string accountKey) => DailyGate.Clear(TaskType, accountKey);

        protected override async Task<TaskExecutionDetails> ExecuteTaskLogicAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken, bool isReRun = false, IUserNotificationService? userNotifications = null)
        {
            int instance = account.InstanceNumber;
            string character = CharacterRoster.GetActiveName(instance) ?? account.AccountName;
            try
            {
                string accountKey = Schedule.AccountKey(AccountDetectionTask.GetCachedAccountId(instance), account);
                if (DailyGate.DoneToday(TaskType, accountKey)) return TaskExecutionDetails.SkippedBecause("Already done today");
                if (!EventCalendar.MayRun(TaskType, DateTime.UtcNow))   // a 3-day event: the "Fishing" bar on the calendar
                {
                    DailyGate.MarkDone(TaskType, accountKey);
                    return TaskExecutionDetails.SkippedBecause("Not on the event calendar today");
                }

                var locator = new LocatorService(logger, account, TaskType);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                var (result, done) = await RunAsync(character, locator, instance, logger, cancellationToken);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                if (done) DailyGate.MarkDone(TaskType, accountKey);
                logger.LogInfo($"[{character}] Fishing: {result}");
                return TaskExecutionDetails.Succeeded(result);
            }
            catch (OperationCanceledException)
            {
                return TaskExecutionDetails.Failed("Task was cancelled");
            }
            catch (Exception ex) when (ex is not BotLostException)
            {
                logger.LogError($"[{character}] Fishing: {ex.Message}");
                return TaskExecutionDetails.Failed(ex.Message);
            }
        }

        /// <summary>Casts until the bait is gone, then the rewards. Done = the day's work is finished (or no event): close the gate.</summary>
        private async Task<(string Result, bool Done)> RunAsync(string character, LocatorService locator, int instance, LogService logger, CancellationToken ct)
        {
            if (!await OpenTournamentAsync(instance, logger, ct))
            {
                // gate left open: the animated icon can be missed, the next cycle looks again (one screenshot while no event runs)
                await SaveStepAsync("no-event", instance, logger);
                return ("Fishing Tournament not found, looking again next cycle", false);
            }
            var cast = await CastAllAsync(character, locator, instance, logger, ct);
            await locator.EnsureViewAsync(ViewType.BaseView, instance, ct);
            string rewards = await CollectRewardsAsync(character, instance, logger, ct);
            string castText = $"{cast.Rounds} round(s), {cast.Stop}";
            return ($"{castText}; {rewards}", cast.BaitGone);
        }

        private sealed record CastResult(int Rounds, bool BaitGone, string Stop);

        /// <summary>Round after round from the Fishing Tournament tab while bait is left</summary>
        private async Task<CastResult> CastAllAsync(string character, LocatorService locator, int instance, LogService logger, CancellationToken ct)
        {
            for (int round = 0; round < MaxRounds; round++)
            {
                if (round > 0)
                {
                    await locator.EnsureViewAsync(ViewType.BaseView, instance, ct);
                    if (!await OpenTournamentAsync(instance, logger, ct)) return new CastResult(round, false, "the event page did not open again");
                }
                var shot = await TakeScreenshotAsync(instance, logger);
                int? bait = shot == null ? null : ReadBait(shot);
                if (bait == 0) return new CastResult(round, true, "no bait left");
                if (bait == null) return new CastResult(round, false, await StepFailedAsync(character, "bait count unreadable", "no-bait-count", instance, logger));
                logger.LogInfo($"[{character}] Fishing: {bait} bait left, casting");
                string? failed = await PlayRoundAsync(character, instance, logger, ct);
                if (failed != null) return new CastResult(round, false, failed);
            }
            return new CastResult(MaxRounds, false, $"{MaxRounds} rounds, the most per run");
        }

        /// <summary>Regular Fishing > Normal Cast > the round > cards > Retreat. Returns why it failed, or null.</summary>
        private async Task<string?> PlayRoundAsync(string character, int instance, LogService logger, CancellationToken ct)
        {
            var regular = await MatchAsync(RegularFishingTemplate, RegularFishingArea, Threshold, instance, logger);
            if (!regular.found) return await StepFailedAsync(character, "no Regular Fishing button", "no-regular", instance, logger);
            await ClickCenterInRectAsync(instance, logger, regular.rect);

            if (!await WaitForAsync(async () => (await MatchNormalCastAsync(instance, logger)).found, TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(700), ct))
                return await StepFailedAsync(character, "no Normal Cast after Regular Fishing", "no-normal-cast", instance, logger);
            var normal = await MatchNormalCastAsync(instance, logger);   // the screenshot cache: no new capture
            if (!normal.found) return await StepFailedAsync(character, "Normal Cast went away", "no-normal-cast", instance, logger);
            await ClickCenterInRectAsync(instance, logger, normal.rect);

            return await FinishRoundAsync(instance, logger, ct)
                ? null
                : await StepFailedAsync(character, $"no Haul screen within {RoundTimeout.TotalMinutes:0} min", "no-haul", instance, logger);
        }

        private Task<(bool found, Rectangle rect, double confidence)> MatchNormalCastAsync(int instance, LogService logger) =>
            MatchAsync(NormalCastTemplate, NormalCastArea, Threshold, instance, logger);

        /// <summary>Waits out the round: new-species cards are tapped away, the Haul's Retreat ends it. False at the timeout.</summary>
        private async Task<bool> FinishRoundAsync(int instance, LogService logger, CancellationToken ct)
        {
            var until = DateTime.UtcNow + RoundTimeout;
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(2000, ct);
                var shot = await TakeScreenshotAsync(instance, logger);
                if (shot == null) continue;
                var retreat = MatchScreenshot(shot, RetreatTemplate, RetreatArea, Threshold, instance, logger);
                if (retreat.found)
                {
                    await ClickCenterInRectAsync(instance, logger, retreat.rect);
                    await Task.Delay(3000, ct);   // back to the city's shipwreck
                    return true;
                }
                if (MatchScreenshot(shot, ContinueTemplate, ContinueArea, Threshold, instance, logger).found)
                    await ClickAsync(instance, logger, ContinuePoint);
            }
            return false;
        }

        /// <summary>From the city: the event icon > (Marlin's greeting skipped) > the Fishing Tournament tab</summary>
        private async Task<bool> OpenTournamentAsync(int instance, LogService logger, CancellationToken ct)
        {
            if (!await OpenEventAsync(instance, logger, ct)) return false;
            return await OpenTabAsync(TabTournamentTemplate, TitleTournamentTemplate, TitleArea, instance, logger, ct);
        }

        private async Task<bool> OpenEventAsync(int instance, LogService logger, CancellationToken ct)
        {
            Rectangle? icon = null;
            for (int look = 0; look < EventIconLooks && icon == null; look++)
            {
                if (look > 0) await Task.Delay(700, ct);   // past the 500 ms screenshot cache
                var shot = await TakeScreenshotAsync(instance, logger);
                icon = shot == null ? null : FindEventIcon(shot, instance, logger);
            }
            if (icon == null) return false;
            await ClickCenterInRectAsync(instance, logger, icon.Value);
            if (!await WaitForAsync(async () => (await MatchAsync(HeaderTemplate, HeaderArea, Threshold, instance, logger)).found,
                    TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(700), ct))
                return false;
            await Task.Delay(800, ct);
            var skip = await MatchAsync(SkipTemplate, SkipArea, Threshold, instance, logger);
            if (skip.found)
            {
                await ClickCenterInRectAsync(instance, logger, skip.rect);
                await Task.Delay(2000, ct);
            }
            return true;
        }

        /// <summary>
        /// A tab of the event, found by its label (a selected tab shows only its icon, so the page title confirms it). The strip
        /// pages between [Fishing Tournament, Fishing Guild, Master Fisher Leaderboard, ...] and [Sunken Treasure Hunt, Fishing
        /// Pro Set, Guide]: one slow drag each way. Title null: no title to check (the tab is trusted after the tap).
        /// </summary>
        private async Task<bool> OpenTabAsync(string tab, string? title, Rectangle titleArea, int instance, LogService logger, CancellationToken ct)
        {
            if (title != null && (await MatchAsync(title, titleArea, Threshold, instance, logger)).found) return true;
            foreach (var (from, to) in new[] { (Point.Empty, Point.Empty), (StripFrom, StripTo), (StripTo, StripFrom) })
            {
                if (from != Point.Empty)
                {
                    await SwipeAsync(instance, logger, from, to, 1500);   // slow: no fling
                    await Task.Delay(1000, ct);
                }
                var label = await MatchAsync(tab, TabStripArea, Threshold, instance, logger);
                if (!label.found) continue;
                await ClickCenterInRectAsync(instance, logger, label.rect);
                await Task.Delay(2500, ct);
                return title == null || (await MatchAsync(title, titleArea, Threshold, instance, logger)).found;
            }
            return false;
        }

        private async Task<string> StepFailedAsync(string character, string reason, string step, int instance, LogService logger)
        {
            await SaveStepAsync(step, instance, logger);
            logger.LogWarning($"[{character}] Fishing: {reason} (screenshot saved)");
            return reason;
        }

        private Task SaveStepAsync(string step, int instance, LogService logger) =>
            SaveDebugScreenshotAsync(instance, logger, $"{step}-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "fishing"));

        #region Screen reading (screenshot tested)

        /// <summary>The bait left ("8/10" on the Fishing Tournament tab); null when unreadable</summary>
        internal static int? ReadBait(byte[] screenshot)
        {
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            foreach (var area in BaitAreas)
            {
                using var region = new Mat(image, area);
                using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
                using var mask = hsv.InRange(new Scalar(0, 0, 200), new Scalar(180, 60, 255));
                string text = MaskedTextOcr.Recognize(MaskedTextOcr.Engine(BaitScale, Tesseract.PageSegMode.SingleLine, "0123456789/"), mask);
                if (ParseBait(text) is int bait) return bait;
            }
            return null;
        }

        internal static int? ParseBait(string text)
        {
            var m = Regex.Match(text ?? "", @"(\d+)\s*/\s*(\d+)", RegexOptions.None, RegexTimeouts.Default);
            return m.Success && int.TryParse(m.Groups[1].Value, out int bait) && int.TryParse(m.Groups[2].Value, out int max) && bait <= max
                ? bait
                : null;
        }

        internal bool IsTournamentTab(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, TitleTournamentTemplate, TitleArea, Threshold, instance, logger).found
            && MatchScreenshot(shot, RegularFishingTemplate, RegularFishingArea, Threshold, instance, logger).found;

        internal bool IsEventPage(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, HeaderTemplate, HeaderArea, Threshold, instance, logger).found;

        internal bool HasNormalCast(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, NormalCastTemplate, NormalCastArea, Threshold, instance, logger).found;

        internal bool HasRetreat(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, RetreatTemplate, RetreatArea, Threshold, instance, logger).found;

        internal bool HasContinue(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, ContinueTemplate, ContinueArea, Threshold, instance, logger).found;

        internal bool HasEventIcon(byte[] shot, int instance, LogService logger) => FindEventIcon(shot, instance, logger) != null;

        /// <summary>The event icon's spot: the best of the three animation frames, when it reaches the threshold</summary>
        internal Rectangle? FindEventIcon(byte[] shot, int instance, LogService logger)
        {
            (bool found, Rectangle rect, double confidence) best = default;
            foreach (var template in EventIconTemplates)
            {
                var match = MatchScreenshot(shot, template, EventIconArea, EventIconThreshold, instance, logger);
                if (match.found && match.confidence > best.confidence) best = match;
            }
            return best.found ? best.rect : null;
        }

        #endregion
    }
}
