using Bot.Core.Exceptions;
using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Utils;
using OpenCvSharp;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Terror rallies, every cycle, until the march queues are full: map search (bottom left) > Terror > level "+" until the cap
    /// (greyed at the max) > Search > the Terror's card (the map centred on it, the search panel stays) > Rally > Hold a rally
    /// (3 min, ticked by default) > flag (default 8) > Clear All > one "+" on the first troop row (infantry) > Deploy. One troop
    /// leads the rally; the alliance's auto-join fills it. Runs after Farming, so the gatherers keep their queues.
    /// A second search finds another Terror. The flag's heroes are out with the first rally, so later rallies go without heroes
    /// (25 stamina instead of the flag's 20). Full queues: the tracker reads busy == total, or Deploy stays open ("March Queue limit
    /// reached!", e.g. an auto-join took the last queue): back out and stop. Short of stamina: the free Comforting Embrace, stamina
    /// items only when ticked. Calibrated on llsa 2026-12-08 by hand: one Lv. 8 Titan Roc rally sent; the second Deploy got "March Queue limit reached!" (4 gatherers + an auto-join took the queues). Bot run the same day: 2 rallies (the second without heroes) until Marching 6/6.
    /// </summary>
    public partial class TerrorRallyTask : RallyTaskBase
    {
        public override TaskType TaskType => TaskType.TerrorRally;
        public override string Name => "Terror Rally";

        // Scored on the 2026-12-08 screenshots (scratch walk on llsa)
        internal const string TerrorTileTemplate = "terror-tile.png";       // lion + "Terror" in the search panel: 1.00, <= 0.42 elsewhere
        internal const string SearchButtonTemplate = "search-button.png";   // the panel's "Search": 1.00, <= 0.53 elsewhere
        internal const string ClearAllTemplate = "clear-all.png";           // "Clear All" label: 1.00, 0.46 once it turned into "Quick Select"
        // Champion's Way's orange Rally: 0.99 on the Terror card, <= 0.46 on the other screens of the walk
        private static readonly string RallyTemplate = Path.Combine("championsway", ChampionsWayTask.RallyTemplate);
        // Champion's Way's "Deploy" over the stamina cost: 1.00 on this deploy screen (0.85 for a moment right after Clear All), <= 0.29 elsewhere
        private static readonly string DeployTemplate = Path.Combine("championsway", ChampionsWayTask.DeployTemplate);
        private static readonly string HoldRallyTemplate = Path.Combine("bearhunt", BearHuntTask.HoldRallyTemplate);   // 0.99, <= 0.33

        private static readonly Point SearchIconPoint = new(44, 876);          // the magnifier at the map's bottom left
        internal static readonly Rectangle TileArea = new(0, 820, 720, 200);    // the panel's target list (Beasts, Terror, ...)
        internal static readonly Rectangle SearchButtonArea = new(117, 1150, 480, 120);
        private static readonly Point LevelPlusPoint = new(487, 1053);          // greyed at the highest level
        internal static readonly Rectangle CardArea = new(100, 250, 520, 600);  // the card above the Terror (Rally at y ~490)
        internal static readonly Rectangle ClearAllArea = new(0, 1180, 160, 100);
        private static readonly Point InfantryPlusPoint = new(658, 717);        // "+" of the first troop row (Truegold / Apex Infantry)
        // "3 min(s)" box of the Hold a rally popup: 421 green pixels with the tick, 0 in the empty boxes
        internal static readonly Rect ThreeMinBox = new(106, 563, 50, 50);
        private static readonly Point ThreeMinPoint = new(130, 587);
        private static readonly Point SameTargetCancelPoint = new(208, 789);   // the orange Cancel of "Other Troops are marching toward the same target"
        internal const int TickPixels = 150;
        private static readonly Point TileListFrom = new(150, 900);             // drag the list back to its start (Terror is second)
        private static readonly Point TileListTo = new(600, 900);

        private const int LevelTaps = 10;          // more than any level needs: the "+" stops at the cap
        private const int MaxRallies = 6;          // 6 march queues
        private const int MaxStaminaRefills = 2;

        // A rally costs 20 with flag 8's hero, 25 without (the later rallies of a run): 3 items (+30) cover either in one
        // Get More; with 2 a hero-less rally opened Get More twice (4 items, llsa 2026-12-11)
        private protected override int StaminaItemsPerRefill => 3;
        private const int MaxTileDrags = 3;

        internal enum Outcome { Sent, QueueFull, NoPanel, NoTerrorTile, NoTerror, NoHoldRally, NoDeploy, NoClearAll, NoStamina, SameTarget }

        protected override async Task<TaskExecutionDetails> ExecuteTaskLogicAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken, bool isReRun = false, IUserNotificationService? userNotifications = null)
        {
            int instance = account.InstanceNumber;
            string character = CharacterRoster.GetActiveName(instance) ?? account.AccountName;
            try
            {
                var locator = new LocatorService(logger, account, TaskType);
                await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);
                var (sent, last) = await RallyUntilFullAsync(character, account.TerrorRallySettings, locator, instance, logger, cancellationToken);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                string result = $"{sent} Terror rally(ies) sent ({Describe(last)})";
                logger.LogInfo($"[{character}] Terror Rally: {result}");
                if (sent == 0 && last == Outcome.QueueFull) return TaskExecutionDetails.SkippedBecause("Every march queue is busy");
                return last is Outcome.QueueFull or Outcome.NoStamina or Outcome.Sent
                    ? TaskExecutionDetails.Succeeded(result)
                    : TaskExecutionDetails.Failed(result);
            }
            catch (OperationCanceledException)
            {
                return TaskExecutionDetails.Failed("Task was cancelled");
            }
            catch (Exception ex) when (ex is not BotLostException)
            {
                logger.LogError($"[{character}] Terror Rally: {ex.Message}");
                return TaskExecutionDetails.Failed(ex.Message);
            }
        }

        /// <summary>
        /// Rally after rally until the queues are full, a step fails or 6 went out (in the Rally mode: <see cref="RallyModePassAsync"/>).
        /// Returns the count and the last outcome.
        /// </summary>
        private async Task<(int Sent, Outcome Last)> RallyUntilFullAsync(string character, TerrorRallySettings settings, LocatorService locator, int instance, LogService logger, CancellationToken ct)
        {
            if (RallyModeStatus.IsRunning) return await RallyModePassAsync(character, settings, locator, instance, logger, ct);
            int sent = 0;
            var last = Outcome.Sent;
            while (sent < MaxRallies)
            {
                var marches = await ReadMarchTrackerAsync(instance, logger);
                if (marches.Total > 0 && marches.Busy >= marches.Total)
                {
                    logger.LogInfo($"[{character}] Terror Rally: Marching {marches.Busy}/{marches.Total}, every queue is busy");
                    return (sent, Outcome.QueueFull);
                }
                last = await SendRallyAsync(character, settings, instance, logger, ct);
                if (last != Outcome.Sent) return (sent, last);
                sent++;
                logger.LogInfo($"[{character}] Terror Rally: Marching {marches.Busy}/{marches.Total} before rally {sent}");
                logger.LogInfo($"[{character}] Terror Rally: rally {sent} sent");
                await locator.EnsureViewAsync(ViewType.MapView, instance, ct);   // a bubble or card can stay over the map
            }
            return (sent, last);
        }

        private static readonly System.Collections.Generic.Dictionary<Outcome, string> OutcomeTexts = new()
        {
            [Outcome.QueueFull] = "every march queue is busy",
            [Outcome.NoPanel] = "the search panel did not open",
            [Outcome.NoTerrorTile] = "no Terror in the search panel",
            [Outcome.NoTerror] = "the search found no Terror",
            [Outcome.NoHoldRally] = "no Hold a rally popup",
            [Outcome.NoDeploy] = "no deploy screen",
            [Outcome.NoClearAll] = "no Clear All on the deploy screen",
            [Outcome.NoStamina] = "out of stamina",
            [Outcome.SameTarget] = "other troops are marching to that Terror",
        };

        private static string Describe(Outcome outcome) =>
            outcome == Outcome.Sent ? AllSentText() : OutcomeTexts[outcome];

        private static string AllSentText() =>
            RallyModeStatus.IsRunning ? "the Rally mode's queues are in use" : $"{MaxRallies} rallies, the most per run";

        /// <summary>From the map: search > Terror at the max level > its card's Rally > Hold a rally > deploy screen > Deploy</summary>
        private async Task<Outcome> SendRallyAsync(string character, TerrorRallySettings settings, int instance, LogService logger, CancellationToken ct)
        {
            var found = await SearchTerrorAsync(instance, logger, ct);
            if (found != Outcome.Sent) return await StepFailedAsync(character, found, instance, logger);

            var opened = await OpenDeployScreenAsync(instance, logger, ct);
            if (opened != Outcome.Sent) return await StepFailedAsync(character, opened, instance, logger);

            if (!await PrepareTroopsAsync(settings.RallyFlag, instance, logger, ct))
            {
                var failed = await StepFailedAsync(character, Outcome.NoClearAll, instance, logger);
                await ClickAsync(instance, logger, BackPoint);   // never deploy the flag's full troops
                await Task.Delay(1500, ct);
                return failed;
            }
            return await DeployAsync(character, settings, instance, logger, ct);
        }

        /// <summary>Search panel > Terror > the highest level > Search, until the Terror's card shows its Rally</summary>
        private async Task<Outcome> SearchTerrorAsync(int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, SearchIconPoint);
            if (!await PollAsync(async () => (await MatchAsync(SearchButtonTemplate, SearchButtonArea, Threshold, instance, logger)).found, 6, ct))
                return Outcome.NoPanel;

            var tile = await FindTerrorTileAsync(instance, logger, ct);
            if (tile == null) return Outcome.NoTerrorTile;
            await ClickCenterInRectAsync(instance, logger, tile.Value);
            await Task.Delay(1000, ct);
            for (int i = 0; i < LevelTaps; i++)
            {
                await ClickAsync(instance, logger, LevelPlusPoint);
                await Task.Delay(150, ct);
            }
            await Task.Delay(500, ct);

            var search = await MatchAsync(SearchButtonTemplate, SearchButtonArea, Threshold, instance, logger);
            if (!search.found) return Outcome.NoPanel;
            await ClickCenterInRectAsync(instance, logger, search.rect);
            // the map flies to the Terror, then its card opens
            bool card = await PollAsync(async () => (await MatchAsync(RallyTemplate, CardArea, Threshold, instance, logger)).found, 8, ct);
            return card ? Outcome.Sent : Outcome.NoTerror;
        }

        /// <summary>
        /// The Terror tile in the panel's list. The panel reopens on the last target and scroll (Farming leaves Iron at the list's
        /// end: one slow drag brings Terror back, 0.60 while scrolled away, 1.00 unselected, 2026-12-08). Null when it never shows.
        /// </summary>
        private async Task<Rectangle?> FindTerrorTileAsync(int instance, LogService logger, CancellationToken ct)
        {
            for (int drag = 0; drag <= MaxTileDrags; drag++)
            {
                if (drag > 0)
                {
                    await SwipeAsync(instance, logger, TileListFrom, TileListTo, 1500);   // slow: no fling
                    await Task.Delay(1000, ct);
                }
                var tile = await MatchAsync(TerrorTileTemplate, TileArea, Threshold, instance, logger);
                if (tile.found) return tile.rect;
            }
            return null;
        }

        /// <summary>The card's Rally > Hold a rally (3 min) > the deploy screen</summary>
        private async Task<Outcome> OpenDeployScreenAsync(int instance, LogService logger, CancellationToken ct)
        {
            var rally = await MatchAsync(RallyTemplate, CardArea, Threshold, instance, logger);
            if (!rally.found) return Outcome.NoTerror;
            await ClickCenterInRectAsync(instance, logger, rally.rect);

            if (!await PollAsync(async () => (await MatchHoldRallyAsync(instance, logger)).found, 6, ct)) return Outcome.NoHoldRally;
            var hold = await MatchHoldRallyAsync(instance, logger);   // the screenshot cache: no new capture
            var shot = await TakeScreenshotAsync(instance, logger);
            if (shot != null && !IsThreeMinTicked(shot))
            {
                await ClickAsync(instance, logger, ThreeMinPoint);
                await Task.Delay(800, ct);
            }
            await ClickCenterInRectAsync(instance, logger, hold.rect);
            bool deploy = await PollAsync(async () => (await MatchAsync(DeployTemplate, DeployButtonArea, Threshold, instance, logger)).found, 6, ct);
            if (deploy) await Task.Delay(300, ct);
            return deploy ? Outcome.Sent : Outcome.NoDeploy;
        }

        private Task<(bool found, Rectangle rect, double confidence)> MatchHoldRallyAsync(int instance, LogService logger) =>
            MatchAsync(HoldRallyTemplate, BearHuntTask.HoldRallyArea, BearHuntTask.BearThreshold, instance, logger);

        /// <summary>
        /// Flag > Clear All > one "+" on the infantry row. False when Clear All isn't there (it turns into Quick Select once the
        /// troops are cleared, and Quick Select fills them again): the caller backs out instead of deploying.
        /// </summary>
        private async Task<bool> PrepareTroopsAsync(int flag, int instance, LogService logger, CancellationToken ct)
        {
            if (flag > 0) await SelectFlagAsync(flag, instance, logger, ct);
            var clear = await MatchAsync(ClearAllTemplate, ClearAllArea, Threshold, instance, logger);
            if (!clear.found) return false;
            await ClickCenterInRectAsync(instance, logger, clear.rect);
            await Task.Delay(1500, ct);
            await ClickAsync(instance, logger, InfantryPlusPoint);
            await Task.Delay(1000, ct);
            return true;
        }

        /// <summary>
        /// Deploy; Get More (stamina short) gets the free claim or items and Deploy again. Sent once the deploy screen closed;
        /// still open without Get More = no free march queue ("March Queue limit reached!"): back to the map.
        /// </summary>
        private async Task<Outcome> DeployAsync(string character, TerrorRallySettings settings, int instance, LogService logger, CancellationToken ct)
        {
            for (int attempt = 0; attempt <= MaxStaminaRefills; attempt++)
            {
                await ClickAsync(instance, logger, DeployPoint);
                await Task.Delay(2500, ct);
                var shot = await TakeScreenshotAsync(instance, logger);
                if (shot == null) continue;
                bool stamina = IsStaminaPopup(shot, instance, logger);
                if (!stamina && !MatchScreenshot(shot, DeployTemplate, DeployButtonArea, Threshold, instance, logger).found)
                    return IsDeployDimmed(shot) ? await LeaveSameTargetAsync(character, instance, logger, ct) : Outcome.Sent;
                if (!stamina) break;
                if (attempt == MaxStaminaRefills || !await RefillStaminaAsync(character, settings.UseStaminaItems, shot, instance, logger, ct))
                {
                    await CloseStaminaPopupAsync(instance, logger, ct);
                    await LeaveDeployScreenAsync(instance, logger, ct);
                    return Outcome.NoStamina;
                }
            }
            // the toast says why ("March Queue limit reached!" seen so far): kept while the task is new, a refusal for another reason shows there
            await SaveDebugScreenshotAsync(instance, logger, $"deploy-stayed-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "terrorrally"));
            logger.LogInfo($"[{character}] Terror Rally: Deploy stayed open, no free march queue (screenshot saved)");
            await LeaveDeployScreenAsync(instance, logger, ct);
            return Outcome.QueueFull;
        }

        private async Task LeaveDeployScreenAsync(int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, BackPoint);
            await Task.Delay(1500, ct);
        }

        /// <summary>
        /// The "Confirmation" popup after Deploy: "Other Troops are marching toward the same target. Deploy anyway?" (llsa
        /// 2026-12-11, another rally already heads to this Terror). The rally isn't sent: Cancel (left; Confirm on the right would
        /// send it), then Back off the deploy screen; the next search finds another Terror.
        /// </summary>
        private async Task<Outcome> LeaveSameTargetAsync(string character, int instance, LogService logger, CancellationToken ct)
        {
            logger.LogInfo($"[{character}] Terror Rally: {Describe(Outcome.SameTarget)}, cancelled");
            await ClickAsync(instance, logger, SameTargetCancelPoint);
            await Task.Delay(1500, ct);
            await LeaveDeployScreenAsync(instance, logger, ct);
            return Outcome.SameTarget;
        }

        // the Deploy button (teal, hue 80-100): value 198-205 on the deploy screen, 133 under a popup (Get More, "Other Troops are marching ...")
        private static readonly Rect DeployButtonColourArea = new(420, 1180, 260, 70);
        private const double DimmedDeployMaxValue = 170;

        /// <summary>The deploy screen under a popup: its Deploy button still teal, but darkened</summary>
        internal static bool IsDeployDimmed(byte[] shot)
        {
            using var image = Cv2.ImDecode(shot, ImreadModes.Color);
            using var region = new Mat(image, DeployButtonColourArea);
            using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
            var mean = Cv2.Mean(hsv);
            return mean.Val0 is > 80 and < 100 && mean.Val1 > 80 && mean.Val2 < DimmedDeployMaxValue;
        }

        private async Task<Outcome> StepFailedAsync(string character, Outcome outcome, int instance, LogService logger)
        {
            await SaveDebugScreenshotAsync(instance, logger, $"{outcome}-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "terrorrally"));
            logger.LogWarning($"[{character}] Terror Rally: {Describe(outcome)} (screenshot saved)");
            return outcome;   // the caller's EnsureViewAsync closes the panel, card or popup
        }

        #region Screen reading (screenshot tested)

        internal bool HasTerrorTile(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, TerrorTileTemplate, TileArea, Threshold, instance, logger).found;

        internal bool IsSearchPanel(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, SearchButtonTemplate, SearchButtonArea, Threshold, instance, logger).found;

        internal bool HasRally(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, RallyTemplate, CardArea, Threshold, instance, logger).found;

        internal bool HasClearAll(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, ClearAllTemplate, ClearAllArea, Threshold, instance, logger).found;

        internal bool IsDeployScreen(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, DeployTemplate, DeployButtonArea, Threshold, instance, logger).found;

        /// <summary>The Hold a rally popup's "3 min(s)" box carries the green tick</summary>
        internal static bool IsThreeMinTicked(byte[] screenshot)
        {
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            using var region = new Mat(image, ThreeMinBox);
            using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
            using var mask = hsv.InRange(new Scalar(40, 100, 100), new Scalar(85, 255, 255));
            return Cv2.CountNonZero(mask) >= TickPixels;
        }

        #endregion
    }
}
