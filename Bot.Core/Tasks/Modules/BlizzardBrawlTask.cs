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
    /// Blizzard Brawl (Events > Blizzard Brawl, a 2-day solo event): 10-player, 10-minute battlefields during four daily
    /// matchmaking windows, 6 attempts per character. In the cycle (once a day): read the attempts and claim the reached
    /// rewards. In the Blizzard Brawl mode (<see cref="BlizzardBrawlStatus.IsRunning"/>) or by hand (▶): play matches,
    /// see BlizzardBrawlTask.Battle.cs. Page calibrated on llsa 2026-12-03.
    /// </summary>
    public partial class BlizzardBrawlTask : RallyTaskBase, IScheduledTask, ILongRunningTask
    {
        public override TaskType TaskType => TaskType.BlizzardBrawl;
        public override string Name => "Blizzard Brawl";

        // like the other modes: no Alliance Help / Auto Heal side trips (they'd leave the battlefield)
        protected override bool SkipAutoTasks => BlizzardBrawlStatus.IsRunning || RunByHand.Value;

        /// <summary>Up to 6 matches of ~12 min (queue + 10 min) in one pass</summary>
        public TimeSpan RunTimeout => TimeSpan.FromMinutes(80);

        internal const string TabTemplate = "tab.png";     // unselected tab label: 1.00, <= 0.43 elsewhere
        internal const string TitleTemplate = "title.png"; // "Blizzard Brawl" page title: 1.00, <= 0.32 elsewhere
        private const double TabThreshold = 0.85;

        internal static readonly Rectangle TitleArea = new(20, 190, 400, 90);
        // "Event attempts: 6", light blue (S ~75) on navy (S ~188): y 1232 outside a window, y 1197 while matchmaking is open
        internal static readonly Rectangle[] AttemptsAreas = { new(250, 1214, 230, 38), new(250, 1178, 230, 38) };

        protected override async Task<TaskExecutionDetails> ExecuteTaskLogicAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken, bool isReRun = false, IUserNotificationService? userNotifications = null)
        {
            int instance = account.InstanceNumber;
            string character = account.Characters.Count == 0 ? account.AccountName : CharacterRoster.GetActiveName(instance) ?? account.AccountName;
            try
            {
                if (BlizzardBrawlStatus.IsRunning || RunByHand.Value) return await RunMatchesAsync(account, character, logger, cancellationToken);

                string accountKey = Schedule.AccountKey(AccountDetectionTask.GetCachedAccountId(instance), account);
                if (DailyGate.DoneToday(TaskType, accountKey)) return TaskExecutionDetails.SkippedBecause("Already done today");
                if (!EventCalendar.MayRun(TaskType, DateTime.UtcNow)) return TaskExecutionDetails.SkippedBecause("Not on the event calendar today");

                var locator = new LocatorService(logger, account, TaskType);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                string result = await ReadAndClaimAsync(account.BlizzardBrawlSettings, character, instance, logger, cancellationToken);
                DailyGate.MarkDone(TaskType, accountKey);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                logger.LogInfo($"[{character}] Blizzard Brawl: {result}");
                return TaskExecutionDetails.Succeeded(result);
            }
            catch (OperationCanceledException)
            {
                return TaskExecutionDetails.Failed("Task was cancelled");
            }
            catch (Exception ex) when (ex is not BotLostException)
            {
                logger.LogError($"[{character}] Blizzard Brawl: {ex.Message}");
                return TaskExecutionDetails.Failed(ex.Message);
            }
        }

        public DateTime? GetNextRunUtc(string accountKey, AccountSettings account) =>
            DailyGate.DoneToday(TaskType, accountKey) ? DateTime.UtcNow.Date.AddDays(1) : null;

        public void ClearSchedule(string accountKey) => DailyGate.Clear(TaskType, accountKey);

        /// <summary>The cycle's visit: the attempts left, then the reached rewards</summary>
        private async Task<string> ReadAndClaimAsync(BlizzardBrawlSettings settings, string character, int instance, LogService logger, CancellationToken ct)
        {
            if (!await OpenTabAsync(instance, logger, ct)) return "no Blizzard Brawl tab";
            var attempts = await ReadAttemptsAsync(settings, character, instance, logger);
            int claimed = await ClaimRewardsAsync(instance, logger, ct);
            return $"{AttemptsText(attempts)}{(claimed > 0 ? $", {claimed} reward(s) claimed" : "")}";
        }

        private static string AttemptsText(int? attempts) => attempts is int a ? $"{a} attempt(s) left" : "attempts unreadable";

        /// <summary>Events screen, then the Blizzard Brawl tab (found by its label while paging the strip)</summary>
        private async Task<bool> OpenTabAsync(int instance, LogService logger, CancellationToken ct)
        {
            if (!await OpenEventsScreenAsync(instance, logger, ct)) return false;
            return await OpenEventsTabAsync(TabTemplate, TabThreshold, () => IsOnTabAsync(instance, logger), instance, logger, ct);
        }

        private async Task<bool> IsOnTabAsync(int instance, LogService logger) =>
            (await MatchAsync(TitleTemplate, TitleArea, Threshold, instance, logger)).found;

        /// <summary>"Event attempts: N" off the page, saved for the character; null when unreadable</summary>
        private async Task<int?> ReadAttemptsAsync(BlizzardBrawlSettings settings, string character, int instance, LogService logger)
        {
            var screenshot = await TakeScreenshotAsync(instance, logger);
            int? attempts = screenshot == null ? null : ReadAttempts(screenshot);
            if (attempts is int a) settings.SetAttempts(character, a, DateTime.UtcNow);
            return attempts;
        }

        internal static int? ReadAttempts(byte[] screenshot)
        {
            foreach (var area in AttemptsAreas)
            {
                string text = MaskedTextOcr.Read(screenshot, area, new Scalar(0, 0, 170), new Scalar(180, 110, 255), "Eventaptms:0123456789 ");
                var m = Regex.Match(text, @"pts\s*:?\s*(\d)\b", RegexOptions.None, RegexTimeouts.Default);
                if (m.Success) return int.Parse(m.Groups[1].Value);
                // no attempts left: the 0 is red (the mask drops it), only "Event attempts:" reads
                if (text.Contains("attempts", StringComparison.OrdinalIgnoreCase) && RedPixels(screenshot, area) >= MinRedZeroPixels) return 0;
            }
            return null;
        }

        private const int MinRedZeroPixels = 40;   // the red 0: 135 px, 0 on pages with 3-6 attempts

        private static int RedPixels(byte[] screenshot, Rectangle area)
        {
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            using var crop = new Mat(image, new Rect(area.X, area.Y, area.Width, area.Height));
            using var hsv = crop.CvtColor(ColorConversionCodes.BGR2HSV);
            using var low = new Mat();
            using var high = new Mat();
            Cv2.InRange(hsv, new Scalar(0, 120, 150), new Scalar(10, 255, 255), low);
            Cv2.InRange(hsv, new Scalar(170, 120, 150), new Scalar(180, 255, 255), high);
            return Cv2.CountNonZero(low) + Cv2.CountNonZero(high);
        }

        private Task SaveShotAsync(int instance, LogService logger, string name) =>
            SaveDebugScreenshotAsync(instance, logger, $"{name}-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "blizzardbrawl"));
    }
}
