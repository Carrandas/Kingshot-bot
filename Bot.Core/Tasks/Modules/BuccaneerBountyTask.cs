using Bot.Core.Exceptions;
using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Utils;
using OpenCvSharp;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Buccaneer Bounty (a 7-day event, the pirate chest icon in the city's right column), once a day late in the day
    /// (<see cref="BuccaneerBountySettings.RunAfterUtc"/>, like Arena) when the day's missions are done. Calibrated on llsa
    /// 2026-12-16. Three tabs: the chests, Emporium of Enigma (a pearl shop, never opened) and Harbor Drill.
    /// First Harbor Drill (its Daily Drill missions and milestones give Corsair Keys): the green Claims of the Daily Drill
    /// sub-tab, then those of the Harbor Drill sub-tab. Then the chests (BuccaneerBountyTask.Chests.cs).
    /// Never taps Unlock (paid pass), Continue / Obtain Points (they leave for other screens), Open All, a paid Refresh or
    /// anything on the "Get More" key pack popup but its X.
    /// </summary>
    public partial class BuccaneerBountyTask : BaseTaskWithCommonPatterns, IScheduledTask
    {
        public override TaskType TaskType => TaskType.BuccaneerBounty;
        public override string Name => "Buccaneer Bounty";

        // Templates 0.95-1.00 present, <= 0.60 elsewhere (scored on the 2026-12-16 walk on llsa)
        internal const string EventIconTemplate = "event-icon.png";          // the skull chest; its label scrolls, so not in the crop
        internal const string HeaderTemplate = "header.png";                 // "Buccaneer Bounty" next to the back arrow, every tab
        internal const string ChestsTitleTemplate = "title-chests.png";      // the chests tab's big title
        internal const string HarborTitleTemplate = "title-harbor-drill.png";
        internal const string ClaimTemplate = "claim.png";                   // green Claim, Daily Drill (1.00) and Harbor Drill (0.95)
        internal const double Threshold = 0.85;
        internal const double EventIconThreshold = 0.75;                     // 1.00 on the city, <= 0.31 elsewhere; a red dot sits at its corner

        internal static readonly Rectangle EventIconArea = new(430, 90, 290, 600);   // the city's right column (llsa: 636,315)
        internal static readonly Rectangle HeaderArea = new(60, 0, 360, 80);
        internal static readonly Rectangle TitleArea = new(20, 195, 420, 90);
        internal static readonly Rectangle ClaimArea = new(480, 600, 200, 660);     // the Claim column of both sub-tabs
        // The Harbor Drill sub-tab's red dot (milestones to claim), at its top-right corner in both sub-tabs
        internal static readonly Rect HarborDotArea = new(335, 478, 32, 32);
        private const int MinDotPixels = 60;

        private static readonly Point BackPoint = new(48, 40);
        private static readonly Point ChestsTabPoint = new(135, 150);
        private static readonly Point HarborTabPoint = new(538, 150);
        private static readonly Point HarborSubTabPoint = new(213, 518);
        private static readonly Point DailySubTabPoint = new(505, 518);
        private static readonly Point ListDragFrom = new(360, 1100);   // a slow, short drag: milestones past the visible five
        private static readonly Point ListDragTo = new(360, 900);
        private const int MaxClaims = 15;
        private const int MaxListDrags = 8;

        public DateTime? GetNextRunUtc(string accountKey, AccountSettings account)
        {
            var doneUntil = DailyGate.NextRunUtc(TaskType, accountKey);
            var runAfter = account.BuccaneerBountySettings?.RunAfterTime();
            if (runAfter == null) return doneUntil;
            var start = (doneUntil ?? DateTime.UtcNow).Date + runAfter.Value;
            return doneUntil == null && DateTime.UtcNow >= start ? null : start;
        }

        public void ClearSchedule(string accountKey) => DailyGate.Clear(TaskType, accountKey);

        protected override async Task<TaskExecutionDetails> ExecuteTaskLogicAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken, bool isReRun = false, IUserNotificationService? userNotifications = null)
        {
            int instance = account.InstanceNumber;
            string character = CharacterRoster.GetActiveName(instance) ?? account.AccountName;
            try
            {
                string accountKey = Schedule.AccountKey(AccountDetectionTask.GetCachedAccountId(instance), account);
                string? skip = SkipReason(account, accountKey);
                if (skip != null)
                {
                    if (skip == NotOnCalendar) DailyGate.MarkDone(TaskType, accountKey);
                    return TaskExecutionDetails.SkippedBecause(skip);
                }

                var locator = new LocatorService(logger, account, TaskType);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                var (result, done) = await RunAsync(character, account.BuccaneerBountySettings ?? new BuccaneerBountySettings(), instance, logger, cancellationToken);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                if (done) DailyGate.MarkDone(TaskType, accountKey);
                logger.LogInfo($"[{character}] Buccaneer Bounty: {result}");
                return TaskExecutionDetails.Succeeded(result);
            }
            catch (OperationCanceledException)
            {
                return TaskExecutionDetails.Failed("Task was cancelled");
            }
            catch (Exception ex) when (ex is not BotLostException)
            {
                logger.LogError($"[{character}] Buccaneer Bounty: {ex.Message}");
                return TaskExecutionDetails.Failed(ex.Message);
            }
        }

        private const string NotOnCalendar = "Not on the event calendar today";

        private string? SkipReason(AccountSettings account, string accountKey)
        {
            if (DailyGate.DoneToday(TaskType, accountKey)) return "Already done today";
            if (RunByHand.Value) return null;
            var runAfter = account.BuccaneerBountySettings?.RunAfterTime();
            if (runAfter != null && DateTime.UtcNow.TimeOfDay < runAfter.Value) return $"Runs after {runAfter.Value:hh\\:mm} UTC";
            return EventCalendar.MayRun(TaskType, DateTime.UtcNow) ? null : NotOnCalendar;
        }

        /// <summary>Harbor Drill claims, then the chests. Done = the day's work is finished: close the gate.</summary>
        private async Task<(string Result, bool Done)> RunAsync(string character, BuccaneerBountySettings settings, int instance, LogService logger, CancellationToken ct)
        {
            if (!await OpenEventAsync(instance, logger, ct))
            {
                // gate left open: the next cycle looks again (a screenshot while no event runs)
                await SaveStepAsync("no-event", instance, logger);
                return ("Buccaneer Bounty not found, looking again next cycle", false);
            }

            int claimed = await ClaimHarborDrillAsync(character, instance, logger, ct);
            var chests = await OpenChestsAsync(character, settings.OpenBlueChests, instance, logger, ct);
            await ClickAsync(instance, logger, BackPoint);
            await Task.Delay(1500, ct);
            return ($"{claimed} Harbor Drill claim(s); {chests.Opened} chest(s) opened, {chests.Refreshes} free refresh(es), {chests.Stop}", chests.Done);
        }

        /// <summary>From the city: the event icon (looked for twice) > the event page</summary>
        private async Task<bool> OpenEventAsync(int instance, LogService logger, CancellationToken ct)
        {
            var icon = await MatchAsync(EventIconTemplate, EventIconArea, EventIconThreshold, instance, logger);
            if (!icon.found)
            {
                await Task.Delay(1500, ct);
                icon = await MatchAsync(EventIconTemplate, EventIconArea, EventIconThreshold, instance, logger);
            }
            if (!icon.found) return false;
            await ClickCenterInRectAsync(instance, logger, icon.rect);
            return await WaitForAsync(async () => (await MatchAsync(HeaderTemplate, HeaderArea, Threshold, instance, logger)).found,
                TimeSpan.FromSeconds(6), TimeSpan.FromMilliseconds(700), ct);
        }

        /// <summary>Harbor Drill tab: the Daily Drill sub-tab's Claims first (they add drill points), then the milestones</summary>
        private async Task<int> ClaimHarborDrillAsync(string character, int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, HarborTabPoint);
            if (!await WaitForAsync(async () => (await MatchAsync(HarborTitleTemplate, TitleArea, Threshold, instance, logger)).found,
                    TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(700), ct))
            {
                await StepFailedAsync(character, "Harbor Drill tab did not open", "no-harbor-drill", instance, logger);
                return 0;
            }

            await ClickAsync(instance, logger, DailySubTabPoint);
            await Task.Delay(1500, ct);
            int claimed = await ClaimVisibleAsync(instance, logger, ct);

            await ClickAsync(instance, logger, HarborSubTabPoint);
            await Task.Delay(1500, ct);
            claimed += await ClaimMilestonesAsync(instance, logger, ct);
            logger.LogInfo($"[{character}] Buccaneer Bounty: {claimed} Harbor Drill claim(s)");
            return claimed;
        }

        /// <summary>Green Claims on screen, one at a time (a claimed Daily Drill row moves down, the next one comes up)</summary>
        private async Task<int> ClaimVisibleAsync(int instance, LogService logger, CancellationToken ct)
        {
            int claimed = 0;
            while (claimed < MaxClaims)
            {
                var claim = await MatchAsync(ClaimTemplate, ClaimArea, Threshold, instance, logger);
                if (!claim.found) break;
                await ClickCenterInRectAsync(instance, logger, claim.rect);
                await Task.Delay(1500, ct);
                claimed++;
            }
            return claimed;
        }

        /// <summary>
        /// The milestones stay in order (claimed ones keep their row), so later in the week the next Claim sits below the
        /// visible five: while the sub-tab's red dot says something is left, the list is dragged up slowly
        /// </summary>
        private async Task<int> ClaimMilestonesAsync(int instance, LogService logger, CancellationToken ct)
        {
            int claimed = await ClaimVisibleAsync(instance, logger, ct);
            for (int drag = 0; drag < MaxListDrags; drag++)
            {
                var shot = await TakeScreenshotAsync(instance, logger);
                if (shot == null || !HasHarborDot(shot)) break;
                await SwipeAsync(instance, logger, ListDragFrom, ListDragTo, 1500);
                await Task.Delay(1000, ct);
                claimed += await ClaimVisibleAsync(instance, logger, ct);
            }
            return claimed;
        }

        private async Task StepFailedAsync(string character, string reason, string step, int instance, LogService logger)
        {
            await SaveStepAsync(step, instance, logger);
            logger.LogWarning($"[{character}] Buccaneer Bounty: {reason} (screenshot saved)");
        }

        private Task SaveStepAsync(string step, int instance, LogService logger) =>
            SaveDebugScreenshotAsync(instance, logger, $"{step}-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "buccaneerbounty"));

        #region Screen reading (screenshot tested)

        internal bool HasEventIcon(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, EventIconTemplate, EventIconArea, EventIconThreshold, instance, logger).found;

        internal bool IsChestsTab(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, ChestsTitleTemplate, TitleArea, Threshold, instance, logger).found;

        internal bool IsHarborDrillTab(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, HarborTitleTemplate, TitleArea, Threshold, instance, logger).found;

        internal bool HasClaim(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, ClaimTemplate, ClaimArea, Threshold, instance, logger).found;

        /// <summary>The Harbor Drill sub-tab's red dot: milestones to claim</summary>
        internal static bool HasHarborDot(byte[] shot)
        {
            using var image = Cv2.ImDecode(shot, ImreadModes.Color);
            return CountRed(image, HarborDotArea) >= MinDotPixels;
        }

        private static int CountRed(Mat image, Rect area)
        {
            using var region = new Mat(image, area);
            using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
            using var low = hsv.InRange(new Scalar(0, 150, 150), new Scalar(6, 255, 255));
            using var high = hsv.InRange(new Scalar(172, 150, 150), new Scalar(180, 255, 255));
            return Cv2.CountNonZero(low) + Cv2.CountNonZero(high);
        }

        #endregion
    }
}
