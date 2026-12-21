using Bot.Core.Logging;
using Bot.Core.Models;
using OpenCvSharp;
using System.Collections.Generic;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;
using System.Threading;
using System.Threading.Tasks;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// The store's Weekly Deal tab: the milestone track at the top (points 1/3/6/9/12; the Free Weekly Deal Pack gives the
    /// first point). A reached milestone's box is lavender until claimed (then grey with a green check), one not reached
    /// yet orange. A tap on a reached box claims it ("Claimed", tap anywhere to exit). Calibrated on Asli 2026-12-21.
    /// </summary>
    public partial class CollectRewardsTask
    {
        private const string WeeklyDealTitleTemplate = "weekly-deal-title.png";   // "Weekly Deal" title of the tab
        private static readonly Rectangle WeeklyDealTitleArea = new(0, 180, 360, 110);
        private const double WeeklyDealTitleThreshold = 0.80;   // 1.00 on the tab, <= 0.42 on other screens
        private static readonly int[] MilestoneX = { 157, 269, 393, 523, 651 };
        private const int MilestoneY = 423;
        private const int MilestoneHalf = 28;
        // Lavender share of a box: 0.44 reached, <= 0.02 on the orange and grey boxes (other store pages up to 0.20)
        private const double MilestoneMinShare = 0.30;

        /// <summary>Claims the reached Weekly Deal milestones when this tab is open; the number claimed</summary>
        private async Task<int> ClaimWeeklyMilestonesAsync(AccountSettings account, LogService logger, int instance, int claimsSoFar, CancellationToken cancellationToken)
        {
            if (!(await MatchAsync(WeeklyDealTitleTemplate, WeeklyDealTitleArea, WeeklyDealTitleThreshold, instance, logger)).found) return 0;
            int claims = 0;
            int lastTapped = -1;
            for (int i = 0; i < MilestoneX.Length; i++)
            {
                var shot = await TakeScreenshotAsync(instance, logger);
                if (shot == null) break;
                var reached = ReachedMilestones(shot);
                if (reached.Count == 0) break;
                if (reached[0] == lastTapped)
                {
                    logger.LogWarning($"[{account.AccountName}] Weekly Deal milestone {reached[0] + 1} still unclaimed after a tap");
                    break;
                }
                lastTapped = reached[0];
                logger.LogInfo($"[{account.AccountName}] Weekly Deal milestone {lastTapped + 1} reached, claiming...");
                await ClickAsync(instance, logger, new Point(MilestoneX[lastTapped], MilestoneY));
                claims++;
                await FinishClaimAsync(instance, logger, claimsSoFar + claims, cancellationToken);
                await Task.Delay(800, cancellationToken);   // past the 500 ms screenshot cache: the next look sees the box after the claim
            }
            return claims;
        }

        /// <summary>The reached, unclaimed milestones of the Weekly Deal track (0 = the first box), left to right</summary>
        internal static List<int> ReachedMilestones(byte[] shot)
        {
            using var image = Cv2.ImDecode(shot, ImreadModes.Color);
            using var hsv = image.CvtColor(ColorConversionCodes.BGR2HSV);
            var reached = new List<int>();
            for (int i = 0; i < MilestoneX.Length; i++)
            {
                using var box = new Mat(hsv, new Rect(MilestoneX[i] - MilestoneHalf, MilestoneY - MilestoneHalf, 2 * MilestoneHalf, 2 * MilestoneHalf));
                using var mask = box.InRange(new Scalar(115, 70, 180), new Scalar(135, 180, 255));
                if (Cv2.CountNonZero(mask) >= MilestoneMinShare * box.Rows * box.Cols) reached.Add(i);
            }
            return reached;
        }
    }
}
