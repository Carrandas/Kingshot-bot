using Bot.Core.Exceptions;
using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Utils;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// The Defense Point rewards (claimed by hand 2026-12-15, the evening after the event): Events > Viking Vengeance tab,
    /// "Even more rewards" (bottom) carries a red dot > Defense Point tab: Wilson's Bounty (one per 100,000 points) and
    /// Lv. 1, 2, ... milestones with cyan Claims, and a green "Claim All" at the bottom that takes them all > a "Rewards"
    /// card ("Tap anywhere to exit"). The Personal and Alliance tabs only list the ranking rewards ("sent out via mail").
    /// </summary>
    public partial class VikingVengeanceTask
    {
        // templates 1.00 on their screen; "Viking Vengeance" tab label (unselected) <= 0.41 elsewhere, the page title,
        // "Even more rewards" and "Wilson's Bounty" <= 0.41 on the other Viking screens
        internal const string EventsTabTemplate = "events-tab.png";
        internal const string EventTitleTemplate = "event-title.png";
        internal const string MoreRewardsTemplate = "more-rewards.png";
        internal const string BountyTitleTemplate = "bounty-title.png";
        // green "Claim All": 1.00 there, 0.19 once claimed; Alchemy's Claim All matches it too (0.98), so it is only looked
        // for on the Defense Point screen
        internal const string ClaimAllTemplate = "claim-all.png";
        private const double RewardsThreshold = 0.85;

        internal static readonly Rectangle EventTitleArea = new(20, 270, 420, 80);
        internal static readonly Rectangle MoreRewardsArea = new(200, 1140, 320, 100);
        internal static readonly Rectangle BountyTitleArea = new(200, 170, 320, 80);
        internal static readonly Rectangle ClaimAllArea = new(180, 1150, 360, 120);
        // the dot at "Even more rewards"' top right (489-503, 1145-1159): 184 red pixels with it, 0 without
        private static readonly OpenCvSharp.Rect MoreRewardsDotArea = new(482, 1138, 30, 30);
        private const int MinDotPixels = 60;
        private static readonly Point TapToExitPoint = new(360, 1180);
        private static readonly Point BackArrowPoint = new(45, 40);

        /// <summary>The Viking Vengeance page (Event details) is in front</summary>
        internal bool IsOnEventTab(byte[]? screenshot, int instance, LogService logger) =>
            screenshot != null && MatchScreenshot(screenshot, EventTitleTemplate, EventTitleArea, RewardsThreshold, instance, logger).found;

        /// <summary>"Even more rewards" carries its red dot: Defense Point rewards wait</summary>
        internal static bool HasRewardsDot(byte[] screenshot) =>
            EternitysReachTask.CountRedDotPixels(screenshot, MoreRewardsDotArea) >= MinDotPixels;

        internal bool IsOnDefensePoint(byte[]? screenshot, int instance, LogService logger) =>
            screenshot != null && MatchScreenshot(screenshot, BountyTitleTemplate, BountyTitleArea, RewardsThreshold, instance, logger).found;

        /// <summary>On the Defense Point screen: its Claim All, null when nothing is left to claim</summary>
        internal Rectangle? FindClaimAll(byte[] screenshot, int instance, LogService logger)
        {
            var all = MatchScreenshot(screenshot, ClaimAllTemplate, ClaimAllArea, RewardsThreshold, instance, logger);
            return all.found ? all.rect : null;
        }

        /// <summary>From the city: Events > Viking Vengeance > the rewards when the dot shows, then back to the city</summary>
        private async Task<string> ClaimRewardsFromBaseAsync(AccountSettings account, string character, LogService logger, CancellationToken ct)
        {
            int instance = account.InstanceNumber;
            try
            {
                var locator = new LocatorService(logger, account, TaskType);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, ct);
                string result = await ClaimRewardsAsync(instance, logger, ct);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, ct);
                logger.LogInfo($"[{character}] Viking Vengeance: {result}");
                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not BotLostException)
            {
                logger.LogError($"[{character}] Viking Vengeance rewards: {ex.Message}");
                return $"rewards: {ex.Message}";
            }
        }

        private async Task<string> ClaimRewardsAsync(int instance, LogService logger, CancellationToken ct)
        {
            if (!await OpenEventsScreenAsync(instance, logger, ct)) return "rewards: no Events icon";
            if (!await OpenEventsTabAsync(EventsTabTemplate, RewardsThreshold,
                    async () => IsOnEventTab(await TakeScreenshotAsync(instance, logger), instance, logger), instance, logger, ct))
                return "rewards: no Viking Vengeance tab";

            var shot = await TakeScreenshotAsync(instance, logger);
            if (shot == null || !HasRewardsDot(shot)) return "no rewards waiting";
            var more = MatchScreenshot(shot, MoreRewardsTemplate, MoreRewardsArea, RewardsThreshold, instance, logger);
            if (!more.found) return "rewards: no Even more rewards button";

            await ClickCenterInRectAsync(instance, logger, more.rect);
            if (!await WaitForAsync(async () => IsOnDefensePoint(await TakeScreenshotAsync(instance, logger), instance, logger),
                    TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(500), ct))
            {
                await SaveDebugScreenshotAsync(instance, logger, $"no-defense-point-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "viking"));
                return "rewards: the Defense Point screen did not open";
            }

            var screen = await TakeScreenshotAsync(instance, logger);
            var claimAll = screen == null ? null : FindClaimAll(screen, instance, logger);
            string result = "rewards: nothing to claim on Defense Point";
            if (claimAll != null)
            {
                await ClickCenterInRectAsync(instance, logger, claimAll.Value);
                await Task.Delay(2500, ct);
                // the "Rewards" card blurs the screen (the title no longer matches) until a tap
                if (!IsOnDefensePoint(await TakeScreenshotAsync(instance, logger), instance, logger))
                {
                    await ClickAsync(instance, logger, TapToExitPoint);
                    await Task.Delay(1500, ct);
                }
                result = "Defense Point rewards claimed";
            }
            else
            {
                await SaveDebugScreenshotAsync(instance, logger, $"no-claim-all-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "viking"));
            }

            await ClickAsync(instance, logger, BackArrowPoint);   // Defense Point > the event tab
            await Task.Delay(1500, ct);
            return result;
        }
    }
}
