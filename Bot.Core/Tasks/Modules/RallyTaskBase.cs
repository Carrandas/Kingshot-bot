using Bot.Core.Logging;
using Bot.Core.Utils;
using Bot.Core.ImageDetection;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Shared by the rally modes (Castle Battle, Bear Hunt, Viking Vengeance): Alliance > War > Rally list with its green join "+",
    /// the deploy screen's team flags, the Marching tracker at the top left of the map, and template matching with
    /// templates from other task folders ("castlebattle/deploy-button.png").
    /// </summary>
    public abstract partial class RallyTaskBase : BaseTaskWithCommonPatterns
    {
        protected static readonly string DeployButtonTemplate = Path.Combine("castlebattle", "deploy-button.png");   // deploy screen: 1.00 there, <= 0.54 on War/Balance/map
        protected static readonly string AllianceMenuTemplate = Path.Combine("autojoinrally", "alliance-menu.png");
        private static readonly string WarTileTemplate = Path.Combine("autojoinrally", "war-tile.png");
        private static readonly string WarTitleTemplate = Path.Combine("autojoinrally", "war-title.png");

        protected static readonly Rectangle AllianceMenuArea = new Rectangle(480, 1160, 150, 110);
        private static readonly Rectangle WarTileArea = new Rectangle(0, 600, 360, 160);
        private static readonly Rectangle WarTitleArea = new Rectangle(60, 0, 200, 80);
        protected static readonly Rectangle DeployButtonArea = new Rectangle(400, 1160, 310, 100);

        // War > Rally list: the join "+" sits at the right of each row; green = can join (2,500 green pixels), grey = joined/full (0)
        private static readonly Rect JoinColumn = new Rect(560, 150, 160, 1000);
        // Marching tracker, top left of the map: "Marching 1/6", then one row per march ("Rallying" / target "X:650, Y:600" / ...)
        private static readonly Rectangle MarchCountArea = new Rectangle(175, 200, 80, 30);
        private static readonly Rectangle MarchRowArea = new Rectangle(58, 244, 190, 30);
        // the row of buff icons under the avatar pushes the whole panel 23 px down (2026-12-29: the count read 0/0 there)
        private static readonly int[] PanelOffsets = { 0, 23 };

        protected static readonly System.Drawing.Point BackPoint = new System.Drawing.Point(45, 40);
        protected static readonly System.Drawing.Point DeployPoint = new System.Drawing.Point(548, 1215);

        internal const double Threshold = 0.85;      // screen elements 1.00 present, <= 0.66 elsewhere
        // a cap only: the scroll stops at the end of the list (2026-12-04: 3 scrolls of 300 px, under a row's ~400 px each,
        // gave up after two full rallies while joinable ones were further down)
        private const int MaxScrolls = 15;
        // the list area (rows left of the "+" column); between rows the timers and troop counts tick, a moved list differs a lot
        private static readonly Rect ListArea = new Rect(0, 150, 560, 1000);
        // slow, short drags: a fast swipe flings the list past rows unjudged
        private static readonly System.Drawing.Point ListScrollFrom = new System.Drawing.Point(360, 950);
        private static readonly System.Drawing.Point ListScrollTo = new System.Drawing.Point(360, 650);

        #region March tracker

        /// <summary>What the Marching tracker says: busy/total march queues and the first row's text</summary>
        internal sealed record MarchInfo(int Busy, int Total, string FirstRow)
        {
            public bool HasFreeQueue => Total == 0 || Busy < Total;
            /// <summary>How far down the panel sits: 0, or 23 px with buff icons above it</summary>
            public int PanelOffset { get; init; }
            /// <summary>The count shows but didn't parse: marches are out, how many is unknown</summary>
            public bool Unreadable { get; init; }
            /// <summary>No panel at all: nothing is out (or something covers the map)</summary>
            public bool NoneOut => Busy == 0 && !Unreadable;
        }

        private protected async Task<MarchInfo> ReadMarchTrackerAsync(int instance, LogService logger)
        {
            var info = new MarchInfo(0, 0, "");
            // a count that shows but doesn't read (2026-12-05: "0/0" next to a "Rallying" row, 1/6 three seconds later) gets two more looks
            for (int look = 0; look < 3; look++)
            {
                if (look > 0) await Task.Delay(700);    // past the 500 ms screenshot cache
                var screenshot = await TakeScreenshotAsync(instance, logger);
                if (screenshot == null) return info;
                info = ReadMarchTracker(screenshot, out bool unreadable);
                if (!unreadable) return info;
                logger.LogInfo($"{Name}: the Marching count shows but doesn't read, looking again");
            }
            return info;
        }

        /// <summary>OCR of the Marching tracker; 0/0 and "" when it isn't shown (no marches)</summary>
        internal static MarchInfo ReadMarchTracker(byte[] screenshot) => ReadMarchTracker(screenshot, out _);

        /// <param name="unreadable">The count's digits are there but the text didn't parse</param>
        internal static MarchInfo ReadMarchTracker(byte[] screenshot, out bool unreadable)
        {
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            var info = new MarchInfo(0, 0, "");
            foreach (int offset in PanelOffsets)
            {
                var read = ReadMarchTrackerAt(image, offset);
                if (read.Total > 0 || read.Unreadable) info = read;
                if (read.Total > 0) break;
            }
            unreadable = info.Unreadable;
            return info;
        }

        private static MarchInfo ReadMarchTrackerAt(Mat image, int offset)
        {
            using var digits = MarchCountMask(image, offset, out int glyphs);
            if (glyphs == 0) return new MarchInfo(0, 0, "");
            string count = MaskedTextOcr.Recognize(MaskedTextOcr.Engine(2, Tesseract.PageSegMode.SingleLine, "0123456789/"), digits);
            var m = Regex.Match(count, @"(\d)\s*/\s*(\d)", RegexOptions.None, RegexTimeouts.Default);
            if (!m.Success) return new MarchInfo(0, 0, "") { PanelOffset = offset, Unreadable = glyphs >= 3 };
            string row = ReadWhiteText(image, MarchRowArea with { Y = MarchRowArea.Y + offset }, null);
            return new MarchInfo(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), row) { PanelOffset = offset };
        }

        /// <summary>
        /// The count's white glyphs only ("1", "/", "6": tops 6-7 px into the area, 15-18 px tall, 5-13 px wide). The map
        /// behind the tracker (white names, snow, castle walls) leaves other white shapes in the area that garbled the OCR.
        /// </summary>
        private static Mat MarchCountMask(Mat image, int offset, out int glyphs)
        {
            var roi = new Rect(MarchCountArea.X, MarchCountArea.Y + offset, MarchCountArea.Width, MarchCountArea.Height).Intersect(new Rect(0, 0, image.Width, image.Height));
            using var region = new Mat(image, roi);
            using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
            using var mask = hsv.InRange(new Scalar(0, 0, 200), new Scalar(180, 60, 255));
            using var labels = new Mat();
            using var stats = new Mat();
            using var centroids = new Mat();
            int count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids);
            var clean = new Mat(mask.Size(), MatType.CV_8UC1, Scalar.Black);
            glyphs = 0;
            for (int i = 1; i < count; i++)
            {
                int top = stats.At<int>(i, (int)ConnectedComponentsTypes.Top);
                int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
                int h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
                int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
                if (top is < 2 or > 11 || h is < 12 or > 21 || w is < 3 or > 16 || area is < 25 or > 200) continue;
                using var glyph = labels.InRange(new Scalar(i), new Scalar(i));
                clean.SetTo(Scalar.White, glyph);
                glyphs++;
            }
            return clean;
        }

        private static string ReadWhiteText(Mat image, Rectangle area, string? whitelist) =>
            MaskedTextOcr.Read(image, area, new Scalar(0, 0, 200), new Scalar(180, 60, 255), whitelist);

        private static readonly string RecallArrowTemplate = Path.Combine("bearhunt", "recall-arrow.png");  // Marching panel's return arrow: 0.94-1.00 on gathering and reinforcing rows, <= 0.82 on a rally's eye
        private static readonly string RecallTitleTemplate = Path.Combine("bearhunt", "recall-title.png");  // "Recall squad?" popup: 1.00, <= 0.32 elsewhere
        private static readonly Rectangle RecallArrowArea = new Rectangle(180, 230, 70, 410);   // the panel's 6 rows, 61 px apart, at either panel offset
        private const double RecallArrowThreshold = 0.90;
        private static readonly Rectangle RecallTitleArea = new Rectangle(200, 400, 320, 100);
        private static readonly System.Drawing.Point RecallConfirmPoint = new System.Drawing.Point(512, 789);
        private const int MaxRecalls = 8;
        protected const string NoMarchesToRecall = "no marches to recall";

        /// <summary>
        /// Every Marching panel row with a return arrow (gathering, reinforcing) > Recall squad? > Confirm, on the map.
        /// Rallies (an eye instead of the arrow) stay.
        /// </summary>
        protected async Task<string> RecallMarchesAsync(string character, int instance, LogService logger, CancellationToken cancellationToken)
        {
            int recalled = 0;
            for (int i = 0; i < MaxRecalls; i++)
            {
                var arrow = await MatchAsync(RecallArrowTemplate, RecallArrowArea, RecallArrowThreshold, instance, logger);
                if (!arrow.found) break;
                await ClickCenterInRectAsync(instance, logger, arrow.rect);
                await Task.Delay(1200, cancellationToken);
                if (!(await MatchAsync(RecallTitleTemplate, RecallTitleArea, Threshold, instance, logger)).found)
                {
                    logger.LogWarning($"[{character}] {Name}: no Recall popup after the return arrow");
                    break;
                }
                await ClickAsync(instance, logger, RecallConfirmPoint);
                await Task.Delay(1500, cancellationToken);
                recalled++;
            }
            return recalled > 0 ? $"recalled {recalled} marches" : NoMarchesToRecall;
        }

        private static readonly TimeSpan MarchesHomeLook = TimeSpan.FromSeconds(3);

        /// <summary>
        /// Waits on the map until the Marching tracker shows no march out (it hides when none is) on two looks in a row;
        /// false after <paramref name="timeout"/>. Marches a recall missed (their return arrow still shows) are recalled again.
        /// </summary>
        protected async Task<bool> WaitForMarchesHomeAsync(TimeSpan timeout, int instance, LogService logger, CancellationToken cancellationToken)
        {
            var until = DateTime.UtcNow + timeout;
            int clearLooks = 0;
            while (DateTime.UtcNow < until)
            {
                var tracker = await ReadMarchTrackerAsync(instance, logger);
                string recalled = await RecallMarchesAsync(Name, instance, logger, cancellationToken);
                clearLooks = tracker.NoneOut && recalled == NoMarchesToRecall ? clearLooks + 1 : 0;
                if (clearLooks >= 2) return true;
                if (clearLooks == 0) logger.LogInfo($"{Name}: waiting for the marches, {tracker.Busy}/{tracker.Total} out ({tracker.FirstRow}), {recalled}");
                await Task.Delay(MarchesHomeLook, cancellationToken);
            }
            return false;
        }

        #endregion

        #region War screen

        protected async Task<bool> OpenWarAsync(string character, int instance, LogService logger, CancellationToken cancellationToken)
        {
            var menu = await MatchAsync(AllianceMenuTemplate, AllianceMenuArea, Threshold, instance, logger);
            if (!menu.found)
            {
                logger.LogWarning($"[{character}] {Name}: Alliance button not found ({menu.confidence:F2})");
                return false;
            }
            await ClickCenterInRectAsync(instance, logger, menu.rect);
            await Task.Delay(2000, cancellationToken);

            var tile = await MatchAsync(WarTileTemplate, WarTileArea, Threshold, instance, logger);
            if (!tile.found)
            {
                logger.LogWarning($"[{character}] {Name}: War tile not found ({tile.confidence:F2})");
                await ClickAsync(instance, logger, BackPoint);
                await Task.Delay(1500, cancellationToken);
                return false;
            }
            await ClickCenterInRectAsync(instance, logger, tile.rect);
            if (await WaitForAsync(() => IsOnWarAsync(instance, logger), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), cancellationToken)) return true;
            logger.LogWarning($"[{character}] {Name}: War screen did not open");
            return false;
        }

        protected async Task<bool> IsOnWarAsync(int instance, LogService logger) =>
            (await MatchAsync(WarTitleTemplate, WarTitleArea, Threshold, instance, logger)).found;

        /// <summary>War screen > Alliance screen > map</summary>
        protected async Task LeaveWarAsync(int instance, LogService logger, CancellationToken cancellationToken)
        {
            for (int i = 0; i < 2; i++)
            {
                await ClickAsync(instance, logger, BackPoint);
                await Task.Delay(1500, cancellationToken);
            }
        }

        private async Task BackToWarAsync(int instance, LogService logger, CancellationToken cancellationToken)
        {
            for (int i = 0; i < 3 && !await IsOnWarAsync(instance, logger); i++)
            {
                await ClickAsync(instance, logger, BackPoint);
                await Task.Delay(1500, cancellationToken);
            }
        }

        #endregion

        #region Auto-join

        private static readonly string AutoJoinOnTemplate = Path.Combine("autojoinrally", "autojoin-on.png");     // "Auto-joining..." button
        private static readonly string AutoJoinTitleTemplate = Path.Combine("autojoinrally", "autojoin-title.png");
        private static readonly string AutoJoinStopTemplate = Path.Combine("bearhunt", "autojoin-stop.png");      // the popup's orange Stop: 1.00, <= 0.38 elsewhere
        private static readonly Rectangle AutoJoinButtonArea = new Rectangle(200, 1170, 320, 100);
        // The popup's height follows its event rows (title at y 105, buttons at 1095 since Cesares Fury's row, 2026-12-05)
        private static readonly Rectangle AutoJoinTitleArea = new Rectangle(200, 30, 320, 260);
        private static readonly Rectangle AutoJoinPopupButtonsArea = new Rectangle(40, 960, 640, 300);
        private const int AutoJoinCloseX = 667;   // the popup's X, level with its title
        /// <summary>What <see cref="SwitchAutoJoinOffAsync"/> returns when auto-join was on and is now off</summary>
        protected const string AutoJoinSwitchedOff = "auto-join switched off";

        /// <summary>Alliance > War > "Auto-joining..." > the popup's Stop (the cycle's Auto Join Rally switches it on again)</summary>
        protected async Task<string> SwitchAutoJoinOffAsync(string character, int instance, LogService logger, CancellationToken cancellationToken)
        {
            if (!await OpenWarAsync(character, instance, logger, cancellationToken)) return "auto-join: War screen did not open";
            try
            {
                var on = await MatchAsync(AutoJoinOnTemplate, AutoJoinButtonArea, Threshold, instance, logger);
                if (!on.found) return "auto-join already off";

                await ClickCenterInRectAsync(instance, logger, on.rect);
                await Task.Delay(2000, cancellationToken);
                var title = await MatchAsync(AutoJoinTitleTemplate, AutoJoinTitleArea, Threshold, instance, logger);
                if (!title.found)
                    return "auto-join: popup did not open";

                string result = await TapAutoJoinStopAsync(character, instance, logger, cancellationToken);
                await ClickAsync(instance, logger, new System.Drawing.Point(AutoJoinCloseX, title.rect.Y + title.rect.Height / 2));
                await Task.Delay(1500, cancellationToken);
                return result;
            }
            finally
            {
                await LeaveWarAsync(instance, logger, cancellationToken);
            }
        }

        private async Task<string> TapAutoJoinStopAsync(string character, int instance, LogService logger, CancellationToken cancellationToken)
        {
            var stop = await MatchAsync(AutoJoinStopTemplate, AutoJoinPopupButtonsArea, Threshold, instance, logger);
            if (!stop.found)
            {
                logger.LogWarning($"[{character}] {Name}: Auto-Join's Stop button not found ({stop.confidence:F2})");
                return "auto-join: Stop not found";
            }
            await ClickCenterInRectAsync(instance, logger, stop.rect);
            await Task.Delay(1500, cancellationToken);
            return AutoJoinSwitchedOff;
        }

        #endregion

        #region Join buttons

        /// <summary>A green join "+" and whether its row is a blue "Def. Lineup" (else a red attack "Rally")</summary>
        internal readonly record struct JoinButton(System.Drawing.Point Center, bool Defensive);

        /// <summary>
        /// Join buttons on screen, minus our own rally and the rows at <paramref name="skipped"/> (screen y of "+"s already tried or passed over);
        /// when none are left, scrolls the list down slowly (full rallies show a grey "+") until it stops moving. A scroll clears
        /// <paramref name="skipped"/>: the rows moved, so those positions now hold other rallies (2026-11-10: a fresh rally's "+"
        /// landed near a joined one's old spot after the scroll and the joins stopped at 2).
        /// </summary>
        private protected async Task<List<JoinButton>> FindJoinButtonsWithScrollAsync(string character, int instance, LogService logger, CancellationToken cancellationToken, List<int>? skipped = null)
        {
            var screenshot = await TakeScreenshotAsync(instance, logger);
            var buttons = WithoutOwnRally(NotSkipped(FindJoinButtons(screenshot), skipped), screenshot, character, logger);
            int scrolls = 0;
            while (buttons.Count == 0 && screenshot != null && scrolls++ < MaxScrolls)
            {
                await SwipeAsync(instance, logger, ListScrollFrom, ListScrollTo, 1500);
                await Task.Delay(1000, cancellationToken);
                var next = await TakeScreenshotAsync(instance, logger);
                if (next == null || SameList(screenshot, next)) break;     // the end of the list
                screenshot = next;
                skipped?.Clear();
                buttons = WithoutOwnRally(NotSkipped(FindJoinButtons(screenshot), skipped), screenshot, character, logger);
            }
            return buttons;
        }

        /// <summary>The War list didn't move: its rows are the same on both screenshots (only timers and troop counts tick)</summary>
        internal static bool SameList(byte[] a, byte[] b)
        {
            using var ma = Cv2.ImDecode(a, ImreadModes.Grayscale);
            using var mb = Cv2.ImDecode(b, ImreadModes.Grayscale);
            var roi = ListArea.Intersect(new Rect(0, 0, Math.Min(ma.Width, mb.Width), Math.Min(ma.Height, mb.Height)));
            using var ra = new Mat(ma, roi);
            using var rb = new Mat(mb, roi);
            using var diff = new Mat();
            Cv2.Absdiff(ra, rb, diff);
            return Cv2.Mean(diff).Val0 < 3.0;
        }

        private static List<JoinButton> NotSkipped(List<JoinButton> buttons, List<int>? skipped) =>
            skipped == null ? buttons : buttons.Where(b => !skipped.Exists(y => Math.Abs(y - b.Center.Y) < 40)).ToList();

        /// <summary>The green join "+" buttons on the War > Rally list, top to bottom (grey ones are skipped)</summary>
        internal static List<JoinButton> FindJoinButtons(byte[]? screenshot)
        {
            var result = new List<JoinButton>();
            if (screenshot == null) return result;
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            using var region = new Mat(image, JoinColumn.Intersect(new Rect(0, 0, image.Width, image.Height)));
            using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
            using var mask = hsv.InRange(new Scalar(40, 120, 120), new Scalar(80, 255, 255));
            using var labels = new Mat();
            using var stats = new Mat();
            using var centroids = new Mat();
            int count = Cv2.ConnectedComponentsWithStats(mask, labels, stats, centroids);
            for (int i = 1; i < count; i++)
            {
                int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width);
                int h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
                int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
                // the button: 59x57, 2,506 green pixels
                if (area < 1800 || w is < 45 or > 75 || h is < 45 or > 75) continue;
                int x = stats.At<int>(i, (int)ConnectedComponentsTypes.Left) + w / 2 + JoinColumn.X;
                int y = stats.At<int>(i, (int)ConnectedComponentsTypes.Top) + h / 2 + JoinColumn.Y;
                result.Add(new JoinButton(new System.Drawing.Point(x, y), IsDefensiveRow(image, y)));
            }
            return result.OrderBy(b => b.Center.Y).ToList();
        }

        /// <summary>
        /// The row header above a join button (~170 px up): blue "Def. Lineup" (HSV hue 110, sat 134) or red "Rally"
        /// (hue 3, sat 159). Looks along x=100 between 120 and 260 px above the button for the first saturated pixel.
        /// </summary>
        private static bool IsDefensiveRow(Mat image, int plusY)
        {
            using var hsv = image.CvtColor(ColorConversionCodes.BGR2HSV);
            for (int y = plusY - 120; y >= Math.Max(0, plusY - 260); y--)
            {
                var px = hsv.At<Vec3b>(y, 100);
                if (px.Item1 < 100 || px.Item2 < 150) continue;
                if (px.Item0 is >= 95 and <= 125) return true;
                if (px.Item0 <= 12 || px.Item0 >= 168) return false;
            }
            return false;
        }

        /// <summary>"+" > team flag (its saved troops and ratio) > Deploy. True when the game went back to the War list.</summary>
        protected async Task<bool> JoinAsync(string character, System.Drawing.Point plus, int team, int instance, LogService logger, CancellationToken cancellationToken)
        {
            var list = await TakeScreenshotAsync(instance, logger);
            await ClickAsync(instance, logger, plus);
            // polled instead of a fixed 2 s: goes on as soon as the deploy screen is up (the first look >= 700 ms after the tap,
            // past the 500 ms screenshot cache, which still holds the War list)
            if (!await WaitForDeployScreenAsync(true, instance, logger, cancellationToken))
            {
                logger.LogWarning($"[{character}] {Name}: no deploy screen after the join button");
                await RememberNotJoinableAsync(character, list, plus.Y, instance, logger);
                await BackToWarAsync(instance, logger, cancellationToken);
                return false;
            }

            // the deploy screen closing is the success; the War list can take longer to show (bear hunt 2026-11-08: joined, but not back on War after 2.5 s)
            if (await DeployWithFlagAsync(team, instance, logger, cancellationToken))
            {
                logger.LogInfo($"[{character}] {Name}: joined a rally with team {team}");
                // the War list gets 2 s to show up before the back taps start
                if (!await IsOnWarAsync(instance, logger)
                    && !await WaitForAsync(() => IsOnWarAsync(instance, logger), TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(500), cancellationToken))
                {
                    await BackToWarAsync(instance, logger, cancellationToken);
                }
                return true;
            }
            await CancelPopupOverDeployAsync(character, instance, logger, cancellationToken);
            logger.LogWarning($"[{character}] {Name}: Deploy stayed open (no free march?)");
            await BackToWarAsync(instance, logger, cancellationToken);
            return false;
        }

        private static readonly System.Drawing.Point PopupCancelPoint = new System.Drawing.Point(208, 789);

        /// <summary>
        /// A "Confirmation" popup over the deploy screen (its Deploy button dimmed): "You won't arrive in time without a Speedup!
        /// Send anyway?" (Flamedragon, 41 km from the rally, 2026-12-20) or "Other Troops are marching toward the same target".
        /// The join isn't worth it: the orange Cancel (left; Confirm and "Don't show this again today" are never tapped).
        /// </summary>
        private async Task CancelPopupOverDeployAsync(string character, int instance, LogService logger, CancellationToken cancellationToken)
        {
            var shot = await TakeScreenshotAsync(instance, logger);
            if (shot == null || !TerrorRallyTask.IsDeployDimmed(shot)) return;
            logger.LogInfo($"[{character}] {Name}: a confirmation popup over Deploy (too far to arrive in time?), cancelled");
            await SaveDebugScreenshotAsync(instance, logger, $"join-popup-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "rallies"));
            await ClickAsync(instance, logger, PopupCancelPoint);
            await Task.Delay(1500, cancellationToken);
        }

        /// <summary>On the deploy screen: team flag (its saved troops and ratio) > Deploy. True when the screen closed (sent); false = still open (no free march?)</summary>
        protected async Task<bool> DeployWithFlagAsync(int team, int instance, LogService logger, CancellationToken cancellationToken)
        {
            await SelectFlagAsync(team, instance, logger, cancellationToken);
            await ClickAsync(instance, logger, DeployPoint);
            // polled instead of a fixed 2.5 s: sent as soon as the deploy screen is gone
            return await WaitForDeployScreenAsync(false, instance, logger, cancellationToken);
        }

        /// <summary>
        /// Waits up to ~3 s for the deploy screen to show (<paramref name="shown"/>) or close. First look after 700 ms (past the
        /// 500 ms screenshot cache), then every 500 ms. A deploy screen that shows gets 300 ms more to settle before the flag tap.
        /// </summary>
        private protected async Task<bool> WaitForDeployScreenAsync(bool shown, int instance, LogService logger, CancellationToken cancellationToken)
        {
            if (!await PollAsync(async () => (await MatchAsync(DeployButtonTemplate, DeployButtonArea, Threshold, instance, logger)).found == shown, 6, cancellationToken))
                return false;
            if (shown) await Task.Delay(300, cancellationToken);
            return true;
        }

        /// <summary>
        /// Checks <paramref name="condition"/> up to <paramref name="looks"/> times after a tap: first after 700 ms (past the 500 ms
        /// screenshot cache, which still holds the screen from before the tap), then every 500 ms. Replaces a fixed wait with an early exit.
        /// </summary>
        private protected static async Task<bool> PollAsync(Func<Task<bool>> condition, int looks, CancellationToken cancellationToken)
        {
            await Task.Delay(700, cancellationToken);
            for (int look = 0; look < looks; look++)
            {
                if (look > 0) await Task.Delay(500, cancellationToken);
                if (await condition()) return true;
            }
            return false;
        }

        /// <summary>
        /// Taps team flag <paramref name="team"/> on the deploy screen. 1-7 show whole (8 is cut off at the strip's right end but its
        /// left half takes the tap); 9-12 first need the strip dragged to its end (slow drag, no fling).
        /// </summary>
        protected async Task SelectFlagAsync(int team, int instance, LogService logger, CancellationToken cancellationToken)
        {
            if (team > 8)
            {
                await SwipeAsync(instance, logger, new System.Drawing.Point(560, 122), new System.Drawing.Point(60, 122), 1500);
                await Task.Delay(1000, cancellationToken);
            }
            await ClickAsync(instance, logger, FlagPoint(team));
            await Task.Delay(1500, cancellationToken);
            // flags 9-12 are tapped at estimated spots (not calibrated yet): keep what the strip looked like
            if (team > 8)
                await SaveDebugScreenshotAsync(instance, logger, $"flag-{team}-{DateTime.Now:HHmmss}.png", System.IO.Path.Combine("screenshots", "flags"));
        }

        /// <summary>
        /// Team flags along the top of the deploy screen, 74 px apart: 1-8 as the screen opens; 9-12 with the strip dragged to its end,
        /// estimated as flag 12 mirroring flag 1's margin at the strip's right end (~600) - calibrate from logs/screenshots/flags/
        /// </summary>
        internal static System.Drawing.Point FlagPoint(int team)
        {
            team = Math.Clamp(team, 1, Bot.Core.Models.TeamFlags.MaxFlag);
            return team <= 8
                ? new System.Drawing.Point(63 + 74 * (team - 1), 122)
                : new System.Drawing.Point(557 - 74 * (Bot.Core.Models.TeamFlags.MaxFlag - team), 122);
        }

        #endregion
    }
}
