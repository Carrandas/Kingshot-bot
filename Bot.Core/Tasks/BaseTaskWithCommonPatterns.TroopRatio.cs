using Bot.Core.Logging;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Bot.Core.Tasks
{
    /// <summary>
    /// The deploy screen's Balance popup (troop ratio typed into three boxes), shared by Mystic Trial and the Alliance
    /// Championship. The templates sit in the mystictrial folder.
    /// </summary>
    public abstract partial class BaseTaskWithCommonPatterns
    {
        private static readonly string BalanceButtonTemplate = Path.Combine("mystictrial", "balance-button.png");
        private static readonly string BalanceTitleTemplate = Path.Combine("mystictrial", "balance-title.png");
        private static readonly string BalanceFullTemplate = Path.Combine("mystictrial", "balance-full.png");   // "100%/100%"; a dropped digit shows e.g. 82%
        private static readonly Rectangle BalanceButtonArea = new(270, 1130, 120, 145);
        private static readonly Rectangle BalanceTitleArea = new(270, 285, 180, 70);
        private static readonly Rectangle BalanceFullArea = new(240, 370, 230, 70);
        private static readonly Point InfantryBox = new(594, 530);
        private static readonly Point CavalryBox = new(594, 677);
        private static readonly Point ArcherBox = new(594, 823);
        private static readonly Point ConfirmBalancePoint = new(360, 980);
        private static readonly Point NumberOkPoint = new(640, 1217);   // OK of the number input bar
        // Balance popup and deploy screen: 1.00 on their own screen, <= 0.57 on the others (Mystic Trial, Alliance Championship)
        private const double BalanceThreshold = 0.90;
        private const int RatioAttempts = 3;

        /// <summary>
        /// On a deploy screen: Balance > the three percentages typed into their boxes (lowest first, so the total never
        /// goes over 100% on the way) > Confirm. The popup opens at the last ratio typed anywhere, so all three are typed.
        /// Never ticks "All future deployments ... use the current ratio".
        /// </summary>
        protected async Task<bool> SetTroopRatioAsync(int infantry, int cavalry, int archer, int instance, LogService logger, CancellationToken ct)
        {
            var balance = await MatchAsync(BalanceButtonTemplate, BalanceButtonArea, BalanceThreshold, instance, logger);
            if (!balance.found)
            {
                logger.LogWarning($"{Name}: Balance button not found");
                return false;
            }
            await ClickCenterInRectAsync(instance, logger, balance.rect);
            await Task.Delay(1500, ct);
            if (!(await MatchAsync(BalanceTitleTemplate, BalanceTitleArea, BalanceThreshold, instance, logger)).found)
            {
                logger.LogWarning($"{Name}: Balance popup did not open");
                return false;
            }

            var boxes = new[] { ("Infantry", InfantryBox, infantry), ("Cavalry", CavalryBox, cavalry), ("Archer", ArcherBox, archer) }
                .OrderBy(b => b.Item3).ToArray();
            bool full = false;
            for (int attempt = 0; attempt < RatioAttempts && !full; attempt++)
            {
                foreach (var (name, box, percent) in boxes)
                {
                    await TypeRatioAsync(box, percent, instance, logger, ct);
                    logger.LogInfo($"{Name}: {name} {percent}%");
                }
                full = (await MatchAsync(BalanceFullTemplate, BalanceFullArea, BalanceThreshold, instance, logger)).found;
                if (!full) logger.LogWarning($"{Name}: ratio total is not 100%, typing it again");
            }
            if (!full) return false;
            await ClickAsync(instance, logger, ConfirmBalancePoint);
            await Task.Delay(2000, ct);
            return true;
        }

        private async Task TypeRatioAsync(Point box, int percent, int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, box);
            await Task.Delay(1500, ct);
            await TypeIntoFocusedFieldAsync(instance, logger, percent.ToString());
            await Task.Delay(1000, ct);
            await ClickAsync(instance, logger, NumberOkPoint);
            await Task.Delay(1500, ct);
        }
    }
}
