using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Utils;
using System;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Tesseract;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Buying VIP time (<see cref="VipSettings.Buy30DayVip"/>), calibrated on llsa 2026-12-14: the VIP screen's teal button
    /// at the bottom (it shows the time left) opens "Get More": "VIP Time left / Ends in: 20:09:29", then rows
    /// 24h (1,000 gems), 7d (3,000), 30d (10,000) with orange "Buy &amp; Use", and the Monthly Card's "Go" (never tapped).
    /// The 30d row is bought when less than 24 h are left: the task runs once a day, so VIP never lapses between runs.
    /// </summary>
    public partial class CollectVipTask
    {
        private static readonly Point VipTimeButton = new(360, 1192);       // teal button under the Special Pack
        private static readonly Point GetMoreClose = new(668, 145);         // the popup's X
        private static readonly Rectangle TimeLeftTitleArea = new(150, 190, 220, 80);
        private static readonly Rectangle EndsInArea = new(172, 262, 300, 44);
        // "30d VIP Time" 1.00 on its row, 0.90 on the 24h row, 0.74 on the 7d row: only a near-exact match counts
        private const double ThirtyDayLabelThreshold = 0.97;
        private static readonly Rectangle LabelColumn = new(150, 340, 200, 600);
        // "Buy & Use 10,000" 1.00 on its row, 0.73 / 0.71 on the 1,000 and 3,000 buttons
        private const double ThirtyDayBuyThreshold = 0.92;
        private static readonly Rectangle BuyColumn = new(470, 340, 220, 600);
        private static readonly TimeSpan BuyBelow = TimeSpan.FromHours(24);
        // Buy & Use opens "Purchase: Confirm to spend 10,000 gems to purchase this item?" with an orange "10,000" button
        // (llsa 2026-12-15; unconfirmed, nothing was bought). Text and button 1.00 there, <= 0.42 on the other screenshots.
        private const double PurchaseThreshold = 0.9;
        // Lapsed VIP (llsa 2026-12-15): "VIP Time left / Locked" (grey) instead of "Ends in: ..."; 1.00 there, <= 0.64 elsewhere
        private const double LockedThreshold = 0.9;
        private static readonly Rectangle PurchaseTextArea = new(100, 480, 520, 160);
        private static readonly Rectangle PurchaseConfirmArea = new(180, 720, 360, 140);

        private static readonly Regex DaysPattern = new(@"(\d+)\s*d", RegexOptions.None, RegexTimeouts.Default);
        private static readonly Regex ClockPattern = new(@"(\d{1,2})[:.](\d{2})[:.](\d{2})", RegexOptions.None, RegexTimeouts.Default);

        /// <summary>The VIP time left in the popup's "Ends in: ..." text ("20:09:29", "29d 23:59:10"); null when unreadable</summary>
        internal static TimeSpan? ParseTimeLeft(string text)
        {
            var clock = ClockPattern.Match(text);
            if (!clock.Success) return null;
            var days = DaysPattern.Match(text[..clock.Index]);
            int d = days.Success ? int.Parse(days.Groups[1].Value) : 0;
            return new TimeSpan(d, int.Parse(clock.Groups[1].Value), int.Parse(clock.Groups[2].Value), int.Parse(clock.Groups[3].Value));
        }

        /// <summary>Buy when the time left is known and under a day</summary>
        internal static bool ShouldBuy(TimeSpan? left) => left != null && left.Value < BuyBelow;

        /// <summary>Step 7.5 of the run: only with the setting on (it spends gems); "" when off</summary>
        private async Task<string> BuyVipTimeIfSetAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken)
        {
            if (!account.VipSettings.Buy30DayVip) return "";
            string result = await BuyVipTimeIfDueAsync(account, logger, cancellationToken);
            logger.LogInfo($"[{account.AccountName}] {result}");
            return result;
        }

        /// <summary>From the VIP screen: open Get More, buy the 30d VIP Time when due, close the popup. Returns what happened.</summary>
        private async Task<string> BuyVipTimeIfDueAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken)
        {
            int instance = account.InstanceNumber;
            if (!await IsVipScreenShownAsync(instance, logger)) return "VIP time: not on the VIP screen, nothing bought";

            await ClickAsync(instance, logger, VipTimeButton);
            var shot = await WaitForGetMoreAsync(instance, logger, cancellationToken);
            if (shot == null)
            {
                await SaveDebugScreenshotAsync(instance, logger, "no-get-more.png", "screenshots/collectvip");
                return "VIP time: the Get More popup did not open, nothing bought";
            }

            string result = await BuyFromGetMoreAsync(account, shot, logger, cancellationToken);
            if (IsGetMore(await TakeScreenshotAsync(instance, logger), instance, logger))
            {
                await ClickAsync(instance, logger, GetMoreClose);
                await Task.Delay(1000, cancellationToken);
            }
            return result;
        }

        private async Task<string> BuyFromGetMoreAsync(AccountSettings account, byte[] shot, LogService logger, CancellationToken cancellationToken)
        {
            int instance = account.InstanceNumber;
            string text = ReadEndsIn(shot, logger);
            var left = ParseTimeLeft(text) ?? (IsVipLocked(shot, instance, logger) ? TimeSpan.Zero : null);
            if (left == null)
            {
                await SaveDebugScreenshotAsync(instance, logger, "time-left-unread.png", "screenshots/collectvip");
                return $"VIP time left unreadable ('{text}'), nothing bought";
            }
            if (!ShouldBuy(left)) return $"VIP time left {Format(left.Value)}, nothing bought";

            var buy = FindThirtyDayBuy(shot, instance, logger);
            if (buy == null)
            {
                await SaveDebugScreenshotAsync(instance, logger, "no-30d-row.png", "screenshots/collectvip");
                return $"VIP time left {Format(left.Value)}, but the 30d / 10,000 row was not found: nothing bought";
            }

            logger.LogInfo($"[{account.AccountName}] VIP time left {Format(left.Value)}: buying 30d VIP Time for 10,000 gems");
            await ClickCenterInRectAsync(instance, logger, buy.Value);
            await Task.Delay(2000, cancellationToken);
            await ConfirmPurchaseAsync(account, logger, cancellationToken);

            var after = await TakeScreenshotAsync(instance, logger);
            var leftAfter = after != null && IsGetMore(after, instance, logger) ? ParseTimeLeft(ReadEndsIn(after, logger)) : null;
            if (leftAfter != null && leftAfter.Value > left.Value + TimeSpan.FromDays(29))
                return $"bought 30d VIP Time (10,000 gems): {Format(left.Value)} > {Format(leftAfter.Value)} left";

            await SaveDebugScreenshotAsync(instance, logger, "after-buy.png", "screenshots/collectvip");
            return $"tapped Buy & Use (30d, 10,000 gems) with {Format(left.Value)} left; the new time was not confirmed";
        }

        /// <summary>Taps the Purchase popup's 10,000 gems button when the popup asks for 10,000 gems (never "Don't show this again")</summary>
        private async Task ConfirmPurchaseAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken)
        {
            int instance = account.InstanceNumber;
            var confirm = FindPurchaseConfirm(await TakeScreenshotAsync(instance, logger), instance, logger);
            if (confirm == null) return;
            logger.LogInfo($"[{account.AccountName}] Purchase popup: confirming 10,000 gems");
            await ClickCenterInRectAsync(instance, logger, confirm.Value);
            await Task.Delay(2000, cancellationToken);
        }

        /// <summary>The Purchase popup's 10,000 gems button, when the popup's text asks for 10,000 gems; null otherwise</summary>
        internal Rectangle? FindPurchaseConfirm(byte[]? screenshot, int instance, LogService logger)
        {
            if (screenshot == null) return null;
            var text = Match(screenshot, "vip-purchase-text.png", PurchaseThreshold, PurchaseTextArea, instance, logger);
            var button = Match(screenshot, "vip-purchase-confirm.png", PurchaseThreshold, PurchaseConfirmArea, instance, logger);
            return text.found && button.found ? button.rect : null;
        }

        private static string Format(TimeSpan t) => t.Days > 0 ? $"{t.Days}d {t:hh\\:mm}" : t.ToString(@"hh\:mm\:ss");

        /// <summary>Polls up to ~4 s for the Get More popup; its screenshot, or null</summary>
        private async Task<byte[]?> WaitForGetMoreAsync(int instance, LogService logger, CancellationToken cancellationToken)
        {
            await Task.Delay(700, cancellationToken);   // past the 500 ms screenshot cache
            for (int i = 0; i < 7; i++)
            {
                var shot = await TakeScreenshotAsync(instance, logger);
                if (shot != null && IsGetMore(shot, instance, logger)) return shot;
                await Task.Delay(500, cancellationToken);
            }
            return null;
        }

        /// <summary>The "VIP Time left" title of the Get More popup (1.00 there, &lt;= 0.53 on the VIP and profile screens)</summary>
        internal bool IsGetMore(byte[]? screenshot, int instance, LogService logger) =>
            screenshot != null && Match(screenshot, "vip-time-left.png", 0.9, TimeLeftTitleArea, instance, logger).found;

        /// <summary>The Get More popup of a lapsed VIP: "Locked" where the "Ends in" time is</summary>
        internal bool IsVipLocked(byte[] screenshot, int instance, LogService logger) =>
            Match(screenshot, "vip-locked.png", LockedThreshold, EndsInArea, instance, logger).found;

        /// <summary>The 30d row's Buy &amp; Use button: the label and the 10,000 button matched on the same row; null otherwise</summary>
        internal Rectangle? FindThirtyDayBuy(byte[] screenshot, int instance, LogService logger)
        {
            var label = Match(screenshot, "vip-30d-label.png", ThirtyDayLabelThreshold, LabelColumn, instance, logger);
            var buy = Match(screenshot, "vip-30d-buy.png", ThirtyDayBuyThreshold, BuyColumn, instance, logger);
            logger.LogInfo($"VIP 30d row: label {label.confidence:F3}, button {buy.confidence:F3}");
            if (!label.found || !buy.found) return null;
            int labelY = label.rect.Y + label.rect.Height / 2, buyY = buy.rect.Y + buy.rect.Height / 2;
            return Math.Abs(labelY - buyY) < 50 ? buy.rect : null;
        }

        internal string ReadEndsIn(byte[] screenshot, LogService logger)
        {
            using var ocr = new OcrService(logger, new OcrConfiguration
            {
                ScaleFactor = 2,
                CharacterWhitelist = "EndsI: 0123456789d",
                PageSegMode = PageSegMode.SingleLine,
            });
            return ocr.ExtractTextFromScreenArea(screenshot, EndsInArea).Trim();
        }

        private (bool found, Rectangle rect, double confidence) Match(byte[] screenshot, string template, double threshold, Rectangle area, int instance, LogService logger)
        {
            _templateMatcher ??= new ImageDetection.UnifiedTemplateMatchingService(logger);
            var r = _templateMatcher.MatchTemplate(screenshot, Path.Combine(ImageTemplateFolder, template), instance,
                threshold: threshold, scales: new[] { 1.0 }, verboseLogging: false, searchArea: area);
            return (r.found, r.matchRect, r.confidence);
        }
    }
}
