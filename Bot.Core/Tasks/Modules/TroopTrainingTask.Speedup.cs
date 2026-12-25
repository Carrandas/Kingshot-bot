using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Utils;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Training with speedups (Alliance Mobilization's troop training missions, calibrated on Asli 2026-12-24):
    /// the side panel row of the queue with the least time left > its building's Speedups > "Soldier Training Speedup"
    /// popup > Quick Use > "Consume the following speedup items:" (only training speedups, e.g. 4x 1 min, 2x 5 min,
    /// 9x 1 h for 09:13:19) > Use. The finished troops are collected by the game (the row turns Idle, power went up
    /// 165K), then the normal training round trains every idle queue.
    ///
    /// SAFETY: the building popup's Finish and the speedup popup's Finish cost gems (7,382 / 7,380): never tapped.
    /// Only the template-matched Speedups, Quick Use and the confirmation's Use (checked by its header) are tapped.
    /// </summary>
    public partial class TroopTrainingTask
    {
        // Each scores 1.00 on its screen and <= 0.56 on every other screen (city, side panel, events, popups)
        private const string SpeedupsButtonTemplate = "speedups-button.png";   // "Speedups" under the building popup's hexagon
        private const string SpeedupTitleTemplate = "speedup-title.png";       // "Soldier Training Speedup" (0.96 on the confirmation)
        private const string QuickUseTemplate = "quick-use.png";
        private const string ConsumeHeaderTemplate = "consume-header.png";     // the confirmation's "Consume the following speedup items:"
        private const string UseButtonTemplate = "use-button.png";             // also 0.97 on the speedup popup's Use (y 865): the area keeps it out
        private const double SpeedupThreshold = 0.8;

        private static readonly Rectangle SpeedupsButtonArea = new(150, 600, 450, 350);   // label at (362,800) on the Stable; the Train area
        private static readonly Rectangle SpeedupTitleArea = new(20, 220, 680, 100);
        private static readonly Rectangle QuickUseArea = new(150, 900, 420, 140);         // (270,948)
        private static readonly Rectangle ConsumeHeaderArea = new(60, 420, 600, 90);      // (128,450)
        private static readonly Rectangle UseButtonArea = new(150, 940, 420, 110);        // (300,968)
        private static readonly Point SpeedupCloseX = new(665, 265);

        /// <summary>
        /// Finishes the queue with the least time left with speedups, then trains the idle queues. Returns a summary for
        /// the caller's result.
        /// </summary>
        internal async Task<string> SpeedUpAndTrainAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken)
        {
            var locator = new LocatorService(logger, account);
            await locator.EnsureViewAsync(ViewType.BaseView, account.InstanceNumber, cancellationToken);

            var statuses = await GetCurrentTroopStatuses(account, logger, cancellationToken);
            if (statuses == null) return "troop training: statuses unreadable";

            var shortest = ShortestTraining(statuses);
            string sped = "no queue training";
            if (shortest != null)
            {
                logger.LogInfo($"[{account.AccountName}] ⏩ Speeding up {shortest.TroopType} ({shortest.RemainingTime} left, the shortest)");
                sped = await SpeedUpAsync(account, logger, shortest, cancellationToken)
                    ? $"{shortest.TroopType} finished with speedups"
                    : $"{shortest.TroopType} speedup failed";
                await locator.EnsureViewAsync(ViewType.BaseView, account.InstanceNumber, cancellationToken);
            }

            var trained = await ExecuteTaskLogicAsync(account, logger, cancellationToken);
            return $"troop training: {sped}, {trained.Message}";
        }

        /// <summary>The queue still training with the least time left; null when none is training</summary>
        internal static TroopStatusInfo? ShortestTraining(IEnumerable<TroopStatusInfo> statuses) =>
            statuses.Where(s => !s.IsReady && s.RemainingTime > TimeSpan.Zero).MinBy(s => s.RemainingTime);

        /// <summary>Row arrow > Speedups > Quick Use > Use. True once the confirmation's Use was tapped.</summary>
        private async Task<bool> SpeedUpAsync(AccountSettings account, LogService logger, TroopStatusInfo troop, CancellationToken cancellationToken)
        {
            int instance = account.InstanceNumber;
            if (!await OpenTownTabAsync(account, logger, cancellationToken)) return false;
            await ClickAsync(instance, logger, new Point(TroopRowArrowX, troop.RowCenterY));
            await Task.Delay(GameCoordinates.Delays.AfterMenuClick, cancellationToken);
            await Task.Delay(1000, cancellationToken);

            if (!await TapSpeedupStepAsync(account, logger, SpeedupsButtonTemplate, SpeedupsButtonArea, cancellationToken)) return false;
            if (!await WaitForAsync(instance, logger, SpeedupTitleTemplate, SpeedupTitleArea, cancellationToken))
            {
                logger.LogWarning($"[{account.AccountName}] Soldier Training Speedup popup did not open");
                return false;
            }

            if (!await TapSpeedupStepAsync(account, logger, QuickUseTemplate, QuickUseArea, cancellationToken)) return await CloseSpeedupAsync(instance, logger, cancellationToken);
            if (!await WaitForAsync(instance, logger, ConsumeHeaderTemplate, ConsumeHeaderArea, cancellationToken))
            {
                logger.LogWarning($"[{account.AccountName}] Quick Use showed no speedup items (none left?)");
                return await CloseSpeedupAsync(instance, logger, cancellationToken);
            }

            if (!await TapSpeedupStepAsync(account, logger, UseButtonTemplate, UseButtonArea, cancellationToken)) return await CloseSpeedupAsync(instance, logger, cancellationToken);
            await Task.Delay(3000, cancellationToken);

            // Not enough speedups: the popup stays open on the time still left
            if ((await MatchAsync(SpeedupTitleTemplate, SpeedupTitleArea, SpeedupThreshold, instance, logger)).found)
            {
                logger.LogInfo($"[{account.AccountName}] {troop.TroopType}: speedups used, time still left");
                await CloseSpeedupAsync(instance, logger, cancellationToken);
            }
            logger.LogInfo($"[{account.AccountName}] ✅ {troop.TroopType}: training speedups used");
            return true;
        }

        private async Task<bool> TapSpeedupStepAsync(AccountSettings account, LogService logger, string template, Rectangle area, CancellationToken cancellationToken)
        {
            var match = await MatchAsync(template, area, SpeedupThreshold, account.InstanceNumber, logger);
            if (!match.found)
            {
                logger.LogWarning($"[{account.AccountName}] Troop speedup: '{template}' not found ({match.confidence:F2})");
                return false;
            }
            await ClickCenterInRectAsync(account.InstanceNumber, logger, match.rect);
            await Task.Delay(1500, cancellationToken);
            return true;
        }

        /// <summary>Polls for a template for up to ~4 s</summary>
        private async Task<bool> WaitForAsync(int instance, LogService logger, string template, Rectangle area, CancellationToken cancellationToken)
        {
            for (int look = 0; look < 6; look++)
            {
                if ((await MatchAsync(template, area, SpeedupThreshold, instance, logger)).found) return true;
                await Task.Delay(700, cancellationToken);
            }
            return false;
        }

        /// <summary>The speedup popup's X; returns false for the caller's result</summary>
        private async Task<bool> CloseSpeedupAsync(int instance, LogService logger, CancellationToken cancellationToken)
        {
            await ClickAsync(instance, logger, SpeedupCloseX);
            await Task.Delay(1500, cancellationToken);
            return false;
        }
    }
}
