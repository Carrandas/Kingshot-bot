using Bot.Core.Logging;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// The Copper Ore rewards (llsa 2026-12-15, claimed by hand the evening after the battle): the tab's "Rewards" button
    /// (right column) carries a red dot > "Reward Details", Gathering tab: one row per Copper Ore milestone (10,000 ...
    /// 150,000) with a green Claim, and a green "Claim All" under them > a "Rewards" card ("Tap anywhere to exit").
    /// The Ranking tab only lists the rank rewards (nothing to tap). Not claimed, they are lost when the event ends (00:00 UTC).
    /// </summary>
    public partial class EternitysReachTask
    {
        private static readonly Point RewardsButton = new(634, 372);
        // the dot at the Rewards button's top right (660-675, 337-352): 201 red pixels with it, 0 without
        private static readonly OpenCvSharp.Rect RewardsDotArea = new(650, 330, 30, 28);
        private const int MinRewardsDotPixels = 60;

        // templates 1.00 on the popup; "Reward Details" <= 0.32 elsewhere, Claim All <= 0.35
        internal const string RewardDetailsTemplate = "reward-details.png";
        internal const string ClaimAllTemplate = "claim-all.png";
        // a milestone row's green Claim: 0.99 there, 0.28 on the claimed rows; other screens' Claims match too (0.94), so
        // it is only looked for inside Reward Details
        internal const string ClaimTemplate = "claim.png";
        internal static readonly Rectangle RewardDetailsArea = new(150, 150, 420, 120);
        internal static readonly Rectangle ClaimAllArea = new(180, 1000, 360, 130);
        internal static readonly Rectangle ClaimArea = new(480, 380, 200, 620);
        private static readonly Point TapToExitPoint = new(360, 1180);
        private static readonly Point RewardDetailsClose = new(666, 209);
        private const int MaxClaimTaps = 10;

        /// <summary>True when the tab's Rewards button carries its red dot (a milestone waits)</summary>
        internal static bool HasRewardsDot(byte[] screenshot) => CountRedDotPixels(screenshot, RewardsDotArea) >= MinRewardsDotPixels;

        /// <summary>The Reward Details popup is in front</summary>
        internal bool IsRewardDetails(byte[]? screenshot, int instance, LogService logger) =>
            screenshot != null && MatchScreenshot(screenshot, RewardDetailsTemplate, RewardDetailsArea, Threshold, instance, logger).found;

        /// <summary>In Reward Details: Claim All, else a row's Claim; null when everything is claimed</summary>
        internal Rectangle? FindClaim(byte[] screenshot, int instance, LogService logger)
        {
            var all = MatchScreenshot(screenshot, ClaimAllTemplate, ClaimAllArea, Threshold, instance, logger);
            if (all.found) return all.rect;
            var claim = MatchScreenshot(screenshot, ClaimTemplate, ClaimArea, Threshold, instance, logger);
            return claim.found ? claim.rect : null;
        }

        /// <summary>After the battle's Retreat: back on the tab, claim the Copper Ore milestones</summary>
        private async Task<string> ClaimRewardsAfterBattleAsync(int instance, LogService logger, CancellationToken ct)
        {
            if (!await IsOnTabAsync(instance, logger) && !await OpenTabAsync(instance, logger, ct)) return "rewards: the tab did not open";
            return await ClaimRewardsAsync(instance, logger, ct);
        }

        /// <summary>On the tab: Rewards (only with its red dot) > Claim All, else the rows' Claims one by one; closes the popup</summary>
        internal async Task<string> ClaimRewardsAsync(int instance, LogService logger, CancellationToken ct)
        {
            var screenshot = await TakeScreenshotAsync(instance, logger);
            if (screenshot == null || !HasRewardsDot(screenshot)) return "no rewards waiting";

            await ClickAsync(instance, logger, RewardsButton);
            if (!await WaitForAsync(async () => IsRewardDetails(await TakeScreenshotAsync(instance, logger), instance, logger),
                    TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(500), ct))
            {
                await SaveDebugScreenshotAsync(instance, logger, $"no-reward-details-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "eternitysreach"));
                return "rewards: Reward Details did not open";
            }

            int taps = 0;
            for (; taps < MaxClaimTaps; taps++)
            {
                var shot = await TakeScreenshotAsync(instance, logger);
                var claim = IsRewardDetails(shot, instance, logger) ? FindClaim(shot!, instance, logger) : null;
                if (claim == null) break;
                await ClickCenterInRectAsync(instance, logger, claim.Value);
                await Task.Delay(2500, ct);
                await ClickAsync(instance, logger, TapToExitPoint);   // the "Rewards" card
                await Task.Delay(1500, ct);
            }

            if (IsRewardDetails(await TakeScreenshotAsync(instance, logger), instance, logger))
            {
                await ClickAsync(instance, logger, RewardDetailsClose);
                await Task.Delay(1000, ct);
            }
            return taps == 0 ? "rewards: nothing to claim in Reward Details" : $"rewards claimed ({taps} tap(s))";
        }
    }
}
