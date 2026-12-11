using Bot.Core.Logging;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// The "Get More" (Governor Stamina) popup that a Deploy or Scout opens when stamina runs short, shared by Champion's Way and
    /// Cesares Fury: the free Comforting Embrace "Claim" (+50, the pet skill), else the stamina item's green "Use" (+10 a tap, one
    /// item). A Use tap pops up an "x18" bulk button with a gems "x18 5,400" bubble under it, next to "Buy &amp; Use": none of those
    /// are tapped. Templates 0.99-1.00 present, &lt;= 0.46 elsewhere (calibrated on Champion's Way, 2026-11-25).
    /// </summary>
    public abstract partial class RallyTaskBase
    {
        private static readonly string GetMoreTemplate = Path.Combine("championsway", "getmore-title.png");
        private static readonly string StaminaClaimTemplate = Path.Combine("championsway", "stamina-claim.png");
        private static readonly string StaminaUseTemplate = Path.Combine("championsway", "stamina-use.png");
        private static readonly Rectangle GetMoreArea = new(200, 100, 320, 90);
        private static readonly Rectangle StaminaClaimArea = new(480, 350, 200, 820);
        private static readonly Point GetMoreClosePoint = new(668, 145);
        private static readonly Point StaminaRewardsExitPoint = new(360, 1240);   // under the Get More popup: no button there
        /// <summary>Stamina items (+10 each) used per Get More; two cover a 20-stamina attack (Champion's Way, Cesares Fury)</summary>
        private protected virtual int StaminaItemsPerRefill => 2;

        /// <summary>
        /// On Get More: the free Comforting Embrace (+50), else <see cref="StaminaItemsPerRefill"/> stamina items when <paramref name="useItems"/>; then the
        /// popup is closed when it is still open (back on the screen under it). False when neither was possible (the popup stays open).
        /// </summary>
        private protected async Task<bool> RefillStaminaAsync(string character, bool useItems, byte[] shot, int instance, LogService logger, CancellationToken ct)
        {
            var claim = MatchScreenshot(shot, StaminaClaimTemplate, StaminaClaimArea, Threshold, instance, logger);
            if (claim.found)
            {
                await ClickCenterInRectAsync(instance, logger, claim.rect);
                await Task.Delay(2500, ct);
                await ClickAsync(instance, logger, StaminaRewardsExitPoint);   // "Tap anywhere to exit"
                await Task.Delay(1500, ct);
                logger.LogInfo($"[{character}] {Name}: claimed the free Comforting Embrace stamina");
            }
            else if (!useItems || !await UseStaminaItemsAsync(character, shot, instance, logger, ct))
            {
                return false;
            }
            // the X only while Get More still shows: on the deploy screen under it (668,145) is next to the flag strip's save button
            var shotAfter = await TakeScreenshotAsync(instance, logger);
            if (shotAfter == null || IsStaminaPopup(shotAfter, instance, logger)) await CloseStaminaPopupAsync(instance, logger, ct);
            return true;
        }

        private protected async Task CloseStaminaPopupAsync(int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, GetMoreClosePoint);
            await Task.Delay(1500, ct);
        }

        /// <summary>Taps the stamina item's green Use (one item, +10 each tap; it stays put while the x18 bubble shows beside it)</summary>
        private async Task<bool> UseStaminaItemsAsync(string character, byte[] shot, int instance, LogService logger, CancellationToken ct)
        {
            var use = MatchScreenshot(shot, StaminaUseTemplate, StaminaClaimArea, Threshold, instance, logger);
            if (!use.found) return false;
            var point = new Point(use.rect.X + use.rect.Width / 2, use.rect.Y + use.rect.Height / 2);
            for (int i = 0; i < StaminaItemsPerRefill; i++)
            {
                await ClickAsync(instance, logger, point);
                await Task.Delay(1500, ct);
            }
            logger.LogInfo($"[{character}] {Name}: used {StaminaItemsPerRefill} stamina items (+{StaminaItemsPerRefill * 10})");
            return true;
        }

        internal bool IsStaminaPopup(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, GetMoreTemplate, GetMoreArea, Threshold, instance, logger).found;

        internal bool HasFreeStamina(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, StaminaClaimTemplate, StaminaClaimArea, Threshold, instance, logger).found;

        internal bool HasStaminaUse(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, StaminaUseTemplate, StaminaClaimArea, Threshold, instance, logger).found;
    }
}
