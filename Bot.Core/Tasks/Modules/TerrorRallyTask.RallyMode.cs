using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Utils;
using OpenCvSharp;
using System;
using System.Threading;
using System.Threading.Tasks;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// The Rally mode's pass: it stays on the map, where the Marching panel shows every march, and sends a rally as soon as fewer
    /// than the mode's limit of own rallies are out (and a queue is free); between sends it looks every
    /// <see cref="RallyModePlanner.MapLookInterval"/>. Own rallies are the panel rows with a teal icon and the eye button
    /// (<see cref="CountOwnRallies"/>); joined rallies have a beige icon, gathering rows the return arrow, marches and returns
    /// the "»" button. The pass ends after <see cref="RallyModePlanner.PassLength"/> (the task time limit), when the mode ends
    /// or a step fails; the mode then starts the next one.
    /// </summary>
    public partial class TerrorRallyTask
    {
        // the eye button of a rally row (cut from llsa's own "Rallying" row, 2026-12-11): 0.95-1.00 on own and joined rally rows,
        // <= 0.80 on the return arrow (gathering) and "»" (marching, returning) buttons
        internal const string MarchingEyeTemplate = "marching-eye.png";
        private const double EyeThreshold = 0.90;
        private const int PanelRows = 6;
        private const int RowPitch = 61;                       // the panel's rows, 61 px apart (as RallyTaskBase.RecallArrowArea)
        private const int FirstIconY = 270;                    // icon centre of the first row, x 35, radius ~16
        private const int IconX = 35;
        private const int IconRadius = 16;
        // teal icon (own rally, gathering): 0.10 (lion of a marching rally, mostly white) - 0.64 of the circle at hue 80-100;
        // beige icon (joined rally, marching, returning): 0.00 teal, 0.39-0.72 beige (hue 8-25)
        private const double OwnTealMin = 0.05;
        private const double OwnBeigeMax = 0.20;
        private const int MaxMissedPopups = 3;

        /// <summary>The own rallies in the Marching panel: rows with the eye button and a teal icon</summary>
        internal int CountOwnRallies(byte[] shot, int instance, LogService logger)
        {
            using var image = Cv2.ImDecode(shot, ImreadModes.Color);
            using var hsv = image.CvtColor(ColorConversionCodes.BGR2HSV);
            int own = 0;
            int firstIconY = FirstIconY + ReadMarchTracker(shot).PanelOffset;
            for (int row = 0; row < PanelRows; row++)
            {
                int y = firstIconY + row * RowPitch;
                if (!MatchScreenshot(shot, MarchingEyeTemplate, new Rectangle(180, y - 30, 70, 60), EyeThreshold, instance, logger).found) continue;
                var (teal, beige) = IconColours(hsv, y);
                if (teal >= OwnTealMin && beige < OwnBeigeMax) own++;
            }
            return own;
        }

        /// <summary>Shares of the row's icon circle that are teal and beige</summary>
        internal static (double Teal, double Beige) IconColours(Mat hsv, int y)
        {
            using var circle = new Mat(hsv.Size(), MatType.CV_8UC1, Scalar.Black);
            Cv2.Circle(circle, new OpenCvSharp.Point(IconX, y), IconRadius, Scalar.White, -1);
            using var teal = hsv.InRange(new Scalar(80, 80, 0), new Scalar(100, 255, 255));
            using var beige = hsv.InRange(new Scalar(8, 30, 120), new Scalar(25, 110, 255));
            using var tealIn = new Mat();
            using var beigeIn = new Mat();
            Cv2.BitwiseAnd(teal, circle, tealIn);
            Cv2.BitwiseAnd(beige, circle, beigeIn);
            double area = Cv2.CountNonZero(circle);
            return (Cv2.CountNonZero(tealIn) / area, Cv2.CountNonZero(beigeIn) / area);
        }

        private async Task<(int Sent, Outcome Last)> RallyModePassAsync(string character, TerrorRallySettings settings, LocatorService locator, int instance, LogService logger, CancellationToken ct)
        {
            int sent = 0;
            var passEnds = DateTime.UtcNow + RallyModePlanner.PassLength;
            int missedPopups = 0;
            while (await WaitForFreeSlotAsync(character, passEnds, locator, instance, logger, ct) is string note)
            {
                var last = await SendRallyAsync(character, settings, instance, logger, ct);
                if (last == Outcome.NoStamina) RallyModeStatus.RecordNoStamina(DateTime.UtcNow);
                missedPopups = last is Outcome.NoHoldRally or Outcome.SameTarget ? missedPopups + 1 : 0;
                // a popup we don't know yet (e.g. someone else rallied this Terror) would repeat on every look: end the pass
                if (missedPopups >= MaxMissedPopups) return (sent, last);
                if (last is Outcome.QueueFull or Outcome.NoHoldRally or Outcome.SameTarget)
                {
                    // the panel showed a free queue but an auto-join took it first: Deploy stays open, or the card's Rally opens
                    // no Hold a rally popup (2026-12-09 and 12-11 screenshots: the Marching list full); or other troops already
                    // march to that Terror (the next search finds another). Keep waiting on the map
                    await locator.EnsureViewAsync(ViewType.MapView, instance, ct);
                    continue;
                }
                if (last != Outcome.Sent) return (sent, last);
                sent++;
                RallyModeStatus.RecordSent(DateTime.UtcNow);
                logger.LogInfo($"[{character}] Terror Rally: {note} before rally {sent}");
                logger.LogInfo($"[{character}] Terror Rally: rally {sent} sent");
                await locator.EnsureViewAsync(ViewType.MapView, instance, ct);
            }
            return (sent, Outcome.Sent);
        }

        /// <summary>Looks at the Marching panel every <see cref="RallyModePlanner.MapLookInterval"/> until an own-rally slot is free (its note) or the pass is over (null)</summary>
        private async Task<string?> WaitForFreeSlotAsync(string character, DateTime passEnds, LocatorService locator, int instance, LogService logger, CancellationToken ct)
        {
            string? lastWait = null;
            while (RallyModeStatus.PassGoesOn(DateTime.UtcNow, passEnds))
            {
                var (free, note) = await RallyModeFreeSlotsAsync(instance, logger);
                if (free > 0) return note;
                if (note != lastWait) logger.LogInfo($"[{character}] Terror Rally: {note}, waiting on the map");
                lastWait = note;
                await Task.Delay(RallyModePlanner.MapLookInterval, ct);
                await locator.EnsureViewAsync(ViewType.MapView, instance, ct);   // a card or bubble can cover the panel
            }
            return null;
        }

        /// <summary>
        /// Free own-rally slots from the Marching panel: none while every queue is busy; else the limit minus the own rallies
        /// out, the larger of the panel's count and the send log (a rally just sent may not show yet). An unreadable count
        /// (0/0 with digits) leaves the send log alone.
        /// </summary>
        private async Task<(int Free, string Note)> RallyModeFreeSlotsAsync(int instance, LogService logger)
        {
            var marches = await ReadMarchTrackerAsync(instance, logger);
            if (marches.Total > 0 && marches.Busy >= marches.Total) return (0, $"Marching {marches.Busy}/{marches.Total}, every queue is busy");
            var now = DateTime.UtcNow;
            int? own = null;
            if (marches.Total > 0)   // the panel shows (no count: hidden with no march out, or covered: the send log decides)
            {
                var shot = await TakeScreenshotAsync(instance, logger);
                if (shot != null) own = CountOwnRallies(shot, instance, logger);
            }
            if (own is int count) RallyModeStatus.RecordMarching(count, now);
            int logged = RallyModeStatus.Limit - (RallyModeStatus.FreeSlots(now) ?? 0);
            int outNow = Math.Max(own ?? 0, logged);
            return (RallyModeStatus.Limit - outNow, $"Marching {marches.Busy}/{marches.Total}, own rallies {own?.ToString() ?? "?"} (log {logged})");
        }
    }
}
