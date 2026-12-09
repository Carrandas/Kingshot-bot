using Bot.Core.Logging;
using OpenCvSharp;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// The Fishing Tournament's free rewards, after the casts (calibrated on llsa 2026-12-08):
    /// - the gold chest at the tab's top left (a treasure map; gone once claimed), found by its yellow pixels;
    /// - Missions (list icon, right): Daily Drill and Season Missions, one green Claim takes every finished row (they sink to
    ///   the bottom), "Tap anywhere to exit" after it;
    /// - Fishing Guild: the free (left) column's reached levels glow white; a tap claims one (grey with a tick, no popup) and the
    ///   list scrolls the next one into view. The two right columns are paid passes (locks): never tapped;
    /// - Guide: the collection meter's milestone chest glows cyan when reached (1,000 gems at 180), and each new species card
    ///   carries a red dot: opening it gives 10 gems once. Only the 12 cards in view per category tab.
    /// </summary>
    public partial class FishingTask
    {
        internal const string MissionsIconTemplate = "missions-icon.png";
        internal const string MissionsTitleTemplate = "missions-title.png";
        internal const string ClaimTemplate = "claim-green.png";          // also 0.88-0.91 on a grey Claim: the green pixels decide
        internal const string TabGuildTemplate = "tab-guild.png";
        internal const string TitleGuildTemplate = "title-guild.png";
        internal const string TabGuideTemplate = "tab-guide.png";
        internal const string GuideAllTemplate = "guide-all.png";         // the Guide's "All" filter

        internal static readonly Rectangle MissionsIconArea = new(600, 330, 110, 110);
        internal static readonly Rectangle MissionsTitleArea = new(250, 140, 220, 70);
        internal static readonly Rectangle ClaimArea = new(480, 400, 200, 700);
        internal static readonly Rectangle GuideAllArea = new(470, 415, 230, 70);
        private static readonly Point MissionsDailyTab = new(515, 255);
        private static readonly Point MissionsSeasonTab = new(203, 255);
        private static readonly Point MissionsClosePoint = new(657, 170);
        private static readonly Point ExitPoint = new(360, 1180);         // "Tap anywhere to exit" under a Rewards popup

        // Gold chest at the tab's top left: 2,400-3,250 yellow pixels while it is there, 0 once claimed
        internal static readonly Rect ChestBox = new(50, 360, 80, 75);
        private static readonly Point ChestPoint = new(90, 397);
        internal const int ChestPixels = 1000;
        // Claim button: 6,756 green pixels, 0 on a grey one
        internal const int ClaimGreenPixels = 2000;

        // Guild free column (x 140-262): a reached, unclaimed level glows white (520-920 bright pixels a cell, <= 47 otherwise)
        internal static readonly Rect GuildColumn = new(140, 660, 122, 600);
        internal const int GlowPixels = 300;
        private const int GlowWindow = 110;
        internal static readonly Rect GuildClaimAllBox = new(200, 1150, 320, 100);
        private static readonly Point GuildClaimAllPoint = new(360, 1200);
        internal const int GuildClaimAllPixels = 8000;
        private const int MaxGuildClaims = 30;

        // Guide meter: milestone chests along y 205-295; a reached one glows cyan (4,390 in a 100 px window, <= 588 otherwise)
        internal const int MilestoneTop = 205, MilestoneHeight = 90, MilestoneY = 248;
        internal const int MilestoneGlowPixels = 2000;
        private const int MaxMilestones = 6;
        // Species cards: 4 x 3 in view, red dot at the top-right corner (~180 red pixels, 0 once seen)
        private static readonly int[] CardDotX = { 183, 346, 509, 672 };
        private static readonly int[] CardDotY = { 495, 688, 881 };
        internal const int RedDotPixels = 80;
        private static readonly int[] CategoryX = { 103, 231, 359, 487, 615 };
        private const int CategoryY = 383;
        private static readonly Point CardExitPoint = new(360, 1000);

        /// <summary>Every free reward source in turn; the result says what was picked up</summary>
        private async Task<string> CollectRewardsAsync(string character, int instance, LogService logger, CancellationToken ct)
        {
            if (!await OpenTournamentAsync(instance, logger, ct)) return "rewards: the event page did not open";
            int chest = await ClaimChestAsync(instance, logger, ct);
            int missions = await ClaimMissionsAsync(instance, logger, ct);
            int guild = await OpenTabAsync(TabGuildTemplate, TitleGuildTemplate, TitleArea, instance, logger, ct)
                ? await ClaimGuildAsync(instance, logger, ct)
                : -1;
            var guide = await OpenTabAsync(TabGuideTemplate, null, TitleArea, instance, logger, ct) && await IsGuideAsync(instance, logger, ct)
                ? await ClaimGuideAsync(instance, logger, ct)
                : (-1, -1);
            string text = $"rewards: chest {chest}, missions {missions}, guild {Count(guild)}, guide milestones {Count(guide.Item1)}, new cards {Count(guide.Item2)}";
            logger.LogInfo($"[{character}] Fishing: {text}");
            return text;
        }

        private static string Count(int n) => n < 0 ? "tab not found" : n.ToString();

        private async Task<int> ClaimChestAsync(int instance, LogService logger, CancellationToken ct)
        {
            var shot = await TakeScreenshotAsync(instance, logger);
            if (shot == null || !HasChest(shot)) return 0;
            await ClickAsync(instance, logger, ChestPoint);
            await Task.Delay(2500, ct);
            await ClickAsync(instance, logger, ExitPoint);
            await Task.Delay(1500, ct);
            return 1;
        }

        /// <summary>Missions popup: a green Claim on Daily Drill, then Season Missions; closed after</summary>
        private async Task<int> ClaimMissionsAsync(int instance, LogService logger, CancellationToken ct)
        {
            var icon = await MatchAsync(MissionsIconTemplate, MissionsIconArea, Threshold, instance, logger);
            if (!icon.found) return 0;
            await ClickCenterInRectAsync(instance, logger, icon.rect);
            if (!await WaitForAsync(async () => (await MatchAsync(MissionsTitleTemplate, MissionsTitleArea, Threshold, instance, logger)).found,
                    System.TimeSpan.FromSeconds(4), System.TimeSpan.FromMilliseconds(700), ct))
                return 0;
            int claimed = 0;
            foreach (var tab in new[] { MissionsDailyTab, MissionsSeasonTab })
            {
                await ClickAsync(instance, logger, tab);
                await Task.Delay(1500, ct);
                claimed += await ClaimGreenAsync(instance, logger, ct);
            }
            await ClickAsync(instance, logger, MissionsClosePoint);
            await Task.Delay(1500, ct);
            return claimed;
        }

        /// <summary>Taps the green Claim while one shows (one tap takes every finished row; twice at most per tab)</summary>
        private async Task<int> ClaimGreenAsync(int instance, LogService logger, CancellationToken ct)
        {
            int claimed = 0;
            for (int i = 0; i < 2; i++)
            {
                var shot = await TakeScreenshotAsync(instance, logger);
                var claim = shot == null ? null : GreenClaim(shot, instance, logger);
                if (claim == null) break;
                await ClickCenterInRectAsync(instance, logger, claim.Value);
                await Task.Delay(2500, ct);
                await ClickAsync(instance, logger, ExitPoint);
                await Task.Delay(1500, ct);
                claimed++;
            }
            return claimed;
        }

        /// <summary>The glowing free cells, the topmost first; the list scrolls the next one into view after a claim</summary>
        /// <summary>
        /// With several levels to claim a green Claim All shows at the bottom (Asli 2026-12-08); taps on single cells then
        /// claimed nothing. False when it isn't there
        /// </summary>
        private async Task<bool> ClaimGuildAllAsync(int instance, LogService logger, CancellationToken ct)
        {
            var first = await TakeScreenshotAsync(instance, logger);
            if (first == null || !HasGuildClaimAll(first)) return false;
            await ClickAsync(instance, logger, GuildClaimAllPoint);
            await Task.Delay(2500, ct);
            await ClickAsync(instance, logger, ExitPoint);   // the Rewards popup
            await Task.Delay(1500, ct);
            var after = await TakeScreenshotAsync(instance, logger);
            if (after != null && HasGuildClaimAll(after))
            {
                logger.LogWarning("Fishing: Guild Claim All still there after a tap (screenshot saved)");
                await SaveStepAsync("guild-claim-all", instance, logger);
            }
            return true;
        }

        private async Task<int> ClaimGuildAsync(int instance, LogService logger, CancellationToken ct)
        {
            if (await ClaimGuildAllAsync(instance, logger, ct)) return 1;
            int claimed = 0, sameSpot = 0;
            Point? last = null;
            while (claimed < MaxGuildClaims)
            {
                var shot = await TakeScreenshotAsync(instance, logger);
                var cell = shot == null ? null : GlowingGuildCell(shot);
                if (cell == null) break;
                // a claimed cell turns grey and the list moves on: the same spot glowing three times means the taps miss
                sameSpot = last is Point p && System.Math.Abs(p.Y - cell.Value.Y) <= 15 ? sameSpot + 1 : 0;
                if (sameSpot >= 2)
                {
                    logger.LogWarning($"Fishing: Guild cell at y {cell.Value.Y} still glows after two taps, stopping (screenshot saved)");
                    await SaveStepAsync("guild-stuck", instance, logger);
                    break;
                }
                last = cell;
                await ClickAsync(instance, logger, cell.Value);
                await Task.Delay(2000, ct);
                claimed++;
            }
            return claimed;
        }

        private async Task<bool> IsGuideAsync(int instance, LogService logger, CancellationToken ct)
        {
            await Task.Delay(500, ct);
            return (await MatchAsync(GuideAllTemplate, GuideAllArea, Threshold, instance, logger)).found;
        }

        /// <summary>Glowing milestone chests, then the red-dotted species cards of each category tab</summary>
        private async Task<(int Milestones, int Cards)> ClaimGuideAsync(int instance, LogService logger, CancellationToken ct)
        {
            int milestones = 0;
            while (milestones < MaxMilestones)
            {
                var shot = await TakeScreenshotAsync(instance, logger);
                int? x = shot == null ? null : GlowingMilestoneX(shot);
                if (x == null) break;
                await ClickAsync(instance, logger, new Point(x.Value, MilestoneY));
                await Task.Delay(2500, ct);
                await ClickAsync(instance, logger, ExitPoint);
                await Task.Delay(1500, ct);
                milestones++;
            }
            int cards = 0;
            foreach (int categoryX in CategoryX)
            {
                await ClickAsync(instance, logger, new Point(categoryX, CategoryY));
                await Task.Delay(1500, ct);
                cards += await OpenNewCardsAsync(instance, logger, ct);
            }
            return (milestones, cards);
        }

        private async Task<int> OpenNewCardsAsync(int instance, LogService logger, CancellationToken ct)
        {
            var shot = await TakeScreenshotAsync(instance, logger);
            if (shot == null) return 0;
            var cards = NewCards(shot);
            foreach (var card in cards)
            {
                await ClickAsync(instance, logger, card);
                await Task.Delay(1800, ct);
                await ClickAsync(instance, logger, CardExitPoint);   // "Tap anywhere to exit"
                await Task.Delay(1200, ct);
            }
            return cards.Count;
        }

        #region Screen reading (screenshot tested)

        internal static bool HasChest(byte[] screenshot) =>
            CountHsv(screenshot, ChestBox, new Scalar(15, 120, 180), new Scalar(35, 255, 255)) >= ChestPixels;

        /// <summary>The Claim template where it is green (a grey Claim matches the template too)</summary>
        internal Rectangle? GreenClaim(byte[] screenshot, int instance, LogService logger)
        {
            var match = MatchScreenshot(screenshot, ClaimTemplate, ClaimArea, Threshold, instance, logger);
            if (!match.found) return null;
            var box = new Rect(match.rect.X - 30, match.rect.Y - 10, match.rect.Width + 60, match.rect.Height + 20);
            return CountHsv(screenshot, box, new Scalar(40, 120, 120), new Scalar(80, 255, 255)) >= ClaimGreenPixels ? match.rect : null;
        }

        /// <summary>Centre of the topmost glowing free cell of the Guild list; null when none glows</summary>
        /// <summary>The green Claim All under the Guild list: 20,059 green pixels in the box, 0 without it</summary>
        internal static bool HasGuildClaimAll(byte[] screenshot) =>
            CountHsv(screenshot, GuildClaimAllBox, new Scalar(40, 120, 120), new Scalar(80, 255, 255)) >= GuildClaimAllPixels;

        internal static Point? GlowingGuildCell(byte[] screenshot)
        {
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            using var region = new Mat(image, GuildColumn);
            using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
            using var mask = hsv.InRange(new Scalar(0, 0, 235), new Scalar(180, 70, 255));
            // 110 px windows down the column (a framed cell is ~100 px, rows 140 px apart). The first window over the threshold
            // only catches the frame's top edge (live 2026-12-08: taps at y 760, between levels 6 and 7): slide on while the
            // count rises, the window then sits on the frame
            int Count(int top)
            {
                using var window = new Mat(mask, new Rect(0, top, GuildColumn.Width, GlowWindow));
                return Cv2.CountNonZero(window);
            }
            int last = GuildColumn.Height - GlowWindow;
            int top = 0;
            while (top <= last && Count(top) < GlowPixels) top += 5;
            if (top > last) return null;
            while (top + 5 <= last && Count(top + 5) >= Count(top)) top += 5;
            return new Point(GuildColumn.X + GuildColumn.Width / 2, GuildColumn.Y + top + GlowWindow / 2);
        }

        /// <summary>Centre x of the glowing milestone chest on the Guide's meter; null when none glows</summary>
        internal static int? GlowingMilestoneX(byte[] screenshot)
        {
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            using var region = new Mat(image, new Rect(0, MilestoneTop, 720, MilestoneHeight));
            using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
            using var mask = hsv.InRange(new Scalar(80, 60, 200), new Scalar(100, 255, 255));
            int bestX = 0, best = 0;
            for (int left = 60; left + 100 <= 700; left += 10)
            {
                using var window = new Mat(mask, new Rect(left, 0, 100, MilestoneHeight));
                int n = Cv2.CountNonZero(window);
                if (n > best) (best, bestX) = (n, left + 50);
            }
            return best >= MilestoneGlowPixels ? bestX : null;
        }

        /// <summary>Centres of the species cards in view that carry a red dot (new, not opened yet)</summary>
        internal static List<Point> NewCards(byte[] screenshot)
        {
            return CardDotY
                .SelectMany(y => CardDotX.Select(x => (x, y)))
                .Where(dot => CountHsv(screenshot, new Rect(dot.x - 12, dot.y - 12, 24, 24), new Scalar(0, 150, 150), new Scalar(8, 255, 255)) >= RedDotPixels)
                .Select(dot => new Point(dot.x - 70, dot.y + 80))   // the card's middle, down-left of its dot
                .ToList();
        }

        private static int CountHsv(byte[] screenshot, Rect box, Scalar low, Scalar high)
        {
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            var roi = box.Intersect(new Rect(0, 0, image.Width, image.Height));
            using var region = new Mat(image, roi);
            using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
            using var mask = hsv.InRange(low, high);
            return Cv2.CountNonZero(mask);
        }

        #endregion
    }
}
