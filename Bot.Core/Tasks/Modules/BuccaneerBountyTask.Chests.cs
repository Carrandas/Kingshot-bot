using Bot.Core.Logging;
using Bot.Core.Utils;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// The chests tab: a 3x3 board of red (Splendid), blue and brown chests, each opened for 60 Corsair Keys. The red ones
    /// are opened (the blue ones too with <see cref="Models.BuccaneerBountySettings.OpenBlueChests"/>), then the board is
    /// refreshed while the Refresh button is green ("Free", 3 a day; then orange, 90 keys) and the keys last.
    /// A chest tap opens "Tips: Use 60 Corsair Key to open this chest?" (Confirm; never "Don't show this again today"); with
    /// too few keys it opens "Get More" (a real-money key pack), closed by its X.
    /// </summary>
    public partial class BuccaneerBountyTask
    {
        internal enum Chest { None, Red, Blue, Brown, Opened }

        internal const string OpenChestPopupTemplate = "open-chest-popup.png";   // "Use 60 Corsair Key to open this chest?"
        internal const string GetMoreTemplate = "get-more.png";                  // the key pack popup's title
        internal static readonly Rectangle OpenChestPopupArea = new(60, 520, 600, 130);
        internal static readonly Rectangle GetMoreArea = new(200, 140, 320, 100);
        private static readonly Point ConfirmPoint = new(511, 789);
        private static readonly Point GetMoreClosePoint = new(666, 189);
        private static readonly Point RefreshPoint = new(200, 1198);

        // Board cells: centres x 147/360/573, y 720/885/1050; a 150x110 box around each chest
        private static readonly int[] CellX = { 147, 360, 573 };
        private static readonly int[] CellY = { 720, 885, 1050 };
        private const int CellLeft = 75, CellTop = 60, CellWidth = 150, CellHeight = 110;

        // Colour shares per mille of a cell (2026-12-16, five boards):
        //   red   (H <= 6 or >= 172, S > 150, V > 90): closed red 98-113, opened red 1-2, others 0
        //   gold  (H 18-32, S > 150, V > 170): red chests 349-369 (open or not), opened blue 15 (its reward card), others 0
        //   blue  (H 105-125, S > 150, V 61-174; the water is H 99-102 and brighter): closed blue 51-54, opened blue 34, others 0
        //   wood  (H 8-18, S > 110, V 61-199): brown 91-93
        private const int MinRed = 50, MinGold = 200, MinBlue = 45, MaxBlueGold = 8, MinWood = 50;

        // "240" next to the key icon: white digits (the news ticker right of it starts at x ~240)
        internal static readonly Rectangle KeysArea = new(88, 390, 80, 40);
        private const int KeysPerChest = 60;

        // The Refresh button: green when free (813 per mille), orange when it costs 90 keys (831-833), neither under a popup
        internal static readonly Rect RefreshButtonArea = new(75, 1165, 250, 70);
        private const int MinButtonShare = 500;

        private const int MaxSteps = 40;   // opens + refreshes per run: ~3 refreshes and a handful of chests a day

        internal sealed record ChestsResult(int Opened, int Refreshes, bool Done, string Stop);

        private enum OpenOutcome { Opened, NoKeys, NoPopup }

        private async Task<ChestsResult> OpenChestsAsync(string character, bool openBlue, int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, ChestsTabPoint);
            if (!await WaitForAsync(async () => (await MatchAsync(ChestsTitleTemplate, TitleArea, Threshold, instance, logger)).found,
                    TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(700), ct))
            {
                await StepFailedAsync(character, "chests tab did not open", "no-chests-tab", instance, logger);
                return new ChestsResult(0, 0, false, "the chests tab did not open");
            }
            await WaitForBoardAsync(instance, logger, ct);

            var run = new ChestRun();
            for (int step = 0; step < MaxSteps; step++)
            {
                var stop = await ChestStepAsync(run, character, openBlue, instance, logger, ct);
                if (stop != null) return new ChestsResult(run.Opened, run.Refreshes, stop.Value.Done, stop.Value.Reason);
            }
            return new ChestsResult(run.Opened, run.Refreshes, false, $"{MaxSteps} steps, the most per run");
        }

        private sealed class ChestRun
        {
            public int Opened;
            public int Refreshes;
            public readonly HashSet<int> Tried = new();   // cells whose tap gave no popup: left alone until the next refresh
        }

        /// <summary>One chest opened, or one free refresh. Returns why to stop (Done = the day's chests are finished), or null.</summary>
        private async Task<(bool Done, string Reason)?> ChestStepAsync(ChestRun run, string character, bool openBlue, int instance, LogService logger, CancellationToken ct)
        {
            var shot = await TakeScreenshotAsync(instance, logger);
            if (shot == null) return (false, "no screenshot");
            int? keys = ReadKeys(shot);
            if (keys < KeysPerChest) return (true, $"{keys} key(s) left");

            var board = ReadBoard(shot);
            int cell = Enumerable.Range(0, board.Length).FirstOrDefault(i => Wanted(board[i], openBlue) && !run.Tried.Contains(i), -1);
            if (cell >= 0)
            {
                logger.LogInfo($"[{character}] Buccaneer Bounty: opening the {board[cell]} chest in cell {cell + 1} ({keys?.ToString() ?? "?"} keys)");
                return Record(run, cell, await OpenChestAsync(cell, instance, logger, ct));
            }

            if (!RefreshIsFree(shot)) return (true, "no free refresh left");
            logger.LogInfo($"[{character}] Buccaneer Bounty: free refresh ({keys?.ToString() ?? "?"} keys)");
            await ClickAsync(instance, logger, RefreshPoint);
            run.Refreshes++;
            run.Tried.Clear();
            await Task.Delay(1000, ct);
            await WaitForBoardAsync(instance, logger, ct);
            return null;
        }

        /// <summary>Counts an open; a tap without popup leaves the cell alone until the next refresh. Out of keys stops.</summary>
        private static (bool Done, string Reason)? Record(ChestRun run, int cell, OpenOutcome outcome)
        {
            switch (outcome)
            {
                case OpenOutcome.NoKeys: return (true, "out of keys (Get More closed)");
                case OpenOutcome.Opened: run.Opened++; break;
                default: run.Tried.Add(cell); break;
            }
            return null;
        }

        private static bool Wanted(Chest chest, bool openBlue) => chest == Chest.Red || (openBlue && chest == Chest.Blue);

        /// <summary>The board is empty for a moment after a refresh (and while the tab opens): wait until chests show</summary>
        private async Task WaitForBoardAsync(int instance, LogService logger, CancellationToken ct)
        {
            await WaitForAsync(async () =>
            {
                var shot = await TakeScreenshotAsync(instance, logger);
                return shot != null && ReadBoard(shot).Any(c => c != Chest.None);
            }, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(700), ct);
        }

        /// <summary>Tap a chest > the Tips popup's Confirm. Get More (too few keys) is closed by its X.</summary>
        private async Task<OpenOutcome> OpenChestAsync(int cell, int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, CellCentre(cell));
            for (int look = 0; look < 5; look++)
            {
                await Task.Delay(700, ct);   // past the 500 ms screenshot cache
                var shot = await TakeScreenshotAsync(instance, logger);
                if (shot == null) continue;
                if (MatchScreenshot(shot, GetMoreTemplate, GetMoreArea, Threshold, instance, logger).found)
                {
                    await ClickAsync(instance, logger, GetMoreClosePoint);
                    await Task.Delay(1200, ct);
                    return OpenOutcome.NoKeys;
                }
                if (MatchScreenshot(shot, OpenChestPopupTemplate, OpenChestPopupArea, Threshold, instance, logger).found)
                {
                    await ClickAsync(instance, logger, ConfirmPoint);
                    await Task.Delay(2500, ct);   // the lid opens, the reward card shows on the chest
                    return OpenOutcome.Opened;
                }
                // "Don't show this again today" ticked by hand: the chest opens without the popup
                if (ReadBoard(shot)[cell] == Chest.Opened) return OpenOutcome.Opened;
            }
            return OpenOutcome.NoPopup;
        }

        private static Point CellCentre(int cell) => new(CellX[cell % 3], CellY[cell / 3]);

        #region Screen reading (screenshot tested)

        /// <summary>The nine chests, row by row from the top left</summary>
        internal static Chest[] ReadBoard(byte[] shot)
        {
            using var image = Cv2.ImDecode(shot, ImreadModes.Color);
            using var hsv = image.CvtColor(ColorConversionCodes.BGR2HSV);
            var board = new Chest[9];
            for (int cell = 0; cell < 9; cell++)
            {
                var centre = CellCentre(cell);
                using var region = new Mat(hsv, new Rect(centre.X - CellLeft, centre.Y - CellTop, CellWidth, CellHeight));
                board[cell] = Classify(region);
            }
            return board;
        }

        private static Chest Classify(Mat hsv)
        {
            double total = hsv.Rows * hsv.Cols / 1000.0;
            int Share(Scalar low, Scalar high)
            {
                using var mask = hsv.InRange(low, high);
                return (int)(Cv2.CountNonZero(mask) / total);
            }
            int red = Share(new Scalar(0, 151, 91), new Scalar(6, 255, 255)) + Share(new Scalar(172, 151, 91), new Scalar(180, 255, 255));
            if (red >= MinRed) return Chest.Red;
            int gold = Share(new Scalar(18, 151, 171), new Scalar(32, 255, 255));
            if (gold >= MinGold) return Chest.Opened;   // an opened red chest: the gold glow stays, the red goes
            if (Share(new Scalar(8, 111, 61), new Scalar(18, 255, 199)) >= MinWood) return Chest.Brown;
            int blue = Share(new Scalar(105, 151, 61), new Scalar(125, 255, 174));
            if (blue >= MinBlue && gold <= MaxBlueGold) return Chest.Blue;
            return blue > 0 || gold > 0 ? Chest.Opened : Chest.None;
        }

        /// <summary>The Corsair Keys left; null when unreadable (the popups still guard every open)</summary>
        internal static int? ReadKeys(byte[] shot)
        {
            string text = MaskedTextOcr.Read(shot, KeysArea, new Scalar(0, 0, 200), new Scalar(180, 60, 255), "0123456789");
            return int.TryParse(text.Replace(" ", ""), out int keys) ? keys : null;
        }

        /// <summary>True while the Refresh button is green ("Free"); orange = it costs keys</summary>
        internal static bool RefreshIsFree(byte[] shot)
        {
            using var image = Cv2.ImDecode(shot, ImreadModes.Color);
            using var region = new Mat(image, RefreshButtonArea);
            using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
            using var green = hsv.InRange(new Scalar(45, 121, 121), new Scalar(75, 255, 255));
            return Cv2.CountNonZero(green) * 1000 / (RefreshButtonArea.Width * RefreshButtonArea.Height) >= MinButtonShare;
        }

        internal bool HasOpenChestPopup(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, OpenChestPopupTemplate, OpenChestPopupArea, Threshold, instance, logger).found;

        internal bool HasGetMore(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, GetMoreTemplate, GetMoreArea, Threshold, instance, logger).found;

        #endregion
    }
}
