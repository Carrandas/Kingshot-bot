using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Utils;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// The Blizzard Brawl matches (played by hand on llsa and Asli, 2026-12-03 14:00 UTC window).
    /// Entry needs every march home, no other governor's reinforcement in the city and auto-join off; then Same-Gen > "Ready"
    /// on "Match Found" (25 s; it sits where "Cancel Matching" is, so it is only tapped on a match). A room that doesn't fill
    /// drops back to the page: queue again. On the battlefield (30 s prep, then 9:30): the free teleport into a crate pool,
    /// then Gather on every free crate (150 points, 30 s; a red pin above = someone's) with the 6 marches, and every minute
    /// the Rocket Bombs (one free every ~2 min) on the Vault of Valor's garrison (always an enemy). Rockets and the Medkit
    /// count as airdrop items. Crates alone gave 3,070-6,585 a match; the buildings are held by far stronger players.
    /// Never Back on the battlefield ("Quit game?", Confirm at the popup spot), no locator inside a match.
    /// </summary>
    public partial class BlizzardBrawlTask
    {
        // Templates (blizzardbrawl/), measured on the 2026-12-03 screens: 0.94-1.00 on their screen, <= 0.58 elsewhere
        internal const string SameGenTemplate = "same-gen.png";            // "Same-Gen Battle" button (both page layouts)
        internal const string ReadyTemplate = "ready.png";                 // "Ready" on "Match Found"
        internal const string MatchmakingGuideTemplate = "mm-guide.png";   // "[Blizzard Brawl] Matchmaking Guide" (a requirement is red)
        internal const string ReinforcementToastTemplate = "reinf-toast.png"; // "Reinforcement still in the wilderness"
        internal const string GuideTitleTemplate = "guide-title.png";      // the guide popup on entering
        internal const string AirdropItemsTemplate = "airdrop-items.png";  // "Airdrop Items" panel: on the battlefield
        internal const string MatchPointsTemplate = "match-points.png";    // "My Match Points" banner: the match is over
        internal const string CrateTemplate = "crate.png";                 // a Blizzard Crate barrel: 0.80-0.90
        internal const string CratePinTemplate = "crate-pin.png";          // red pin above a crate someone gathers
        internal const string GatherTemplate = "gather.png";               // crate card "Gather" (0.60 on Teleport/Occupy)
        internal const string DeployTemplate = "deploy.png";               // the deploy screen's Deploy
        internal const string RocketCardTemplate = "rocket-card.png";      // the Rocket Bomb icon on a target's card
        internal const string UseTemplate = "use.png";                     // item tooltip "Use" (above or below the icon)
        internal const string TeleportTemplate = "teleport.png";           // empty tile card "Teleport"
        internal const string TeleportFreeTemplate = "teleport-free.png";  // placement "Advanced Teleporter Free"
        internal const string TeleportConfirmTemplate = "teleport-confirm.png"; // "Teleport to here?"
        internal const string ReinforcementsTemplate = "reinforcements.png"; // own city popup "Reinforcements"
        internal const string ExpelAllTemplate = "expel-all.png";          // Ally Reinforcements "Expel All"
        internal const string ClaimTemplate = "claim.png";                 // reward row "Claim": 1.00, <= 0.40 elsewhere
        internal const string RewardsTitleTemplate = "rewards-title.png";
        internal const string ProfileTitleTemplate = "profile-title.png";  // "Governor Profile" (the avatar was tapped)
        private static readonly Rectangle ProfileTitleArea = new(60, 0, 400, 90);
        private static readonly Point TopLeftBackPoint = new(48, 40);

        private static readonly Rectangle FullScreen = new(0, 0, 720, 1280);
        private static readonly Rectangle SameGenArea = new(0, 1000, 720, 280);
        private static readonly Rectangle ReadyArea = new(150, 1040, 420, 150);
        private static readonly Rectangle GuideTitleArea = new(250, 220, 220, 100);
        private static readonly Rectangle AirdropItemsArea = new(200, 930, 320, 80);
        private static readonly Rectangle MatchPointsArea = new(150, 40, 420, 110);
        private static readonly Rectangle PopupArea = new(0, 300, 720, 200);
        private static readonly Rectangle CardArea = new(0, 150, 720, 1000);
        private static readonly Rectangle DeployArea = new(380, 1150, 340, 120);
        private static readonly Rectangle CrateSearchArea = new(0, 100, 720, 830);   // above the Airdrop Items panel
        private static readonly Rectangle ClaimArea = new(470, 200, 200, 950);

        private static readonly Point GuideClosePoint = new(636, 268);
        private static readonly Point MatchmakingGuideClosePoint = new(666, 395);
        private static readonly Point PopupConfirmPoint = new(511, 789);      // Confirm Expel All (Cancel at the left)
        private static readonly Point TeleportBarClosePoint = new(652, 1100); // the orange X of the teleport mode bar
        private static readonly Point ContinuePoint = new(360, 1215);         // "Tap anywhere to continue"
        private static readonly Point RewardsPoint = new(645, 300);
        private static readonly Point RewardsClosePoint = new(668, 157);
        private static readonly Point MedkitPoint = new(410, 1030);
        private static readonly Point PoolTilePoint = new(300, 700);          // an empty tile with the map centred on a pool
        private static readonly Point VaultMinimapPoint = new(592, 180);
        private static readonly Point VaultPoint = new(330, 430);             // the Vault with the map centred on it
        private static readonly Point OwnCityPoint = new(350, 575);           // Town > World centres the map on our city
        // the three crate pools on the Battle Map (top right): top left, top right, bottom
        internal static readonly Point[] PoolMinimapPoints = { new(545, 160), new(640, 160), new(592, 222) };

        private static readonly TimeSpan QueueTimeout = TimeSpan.FromMinutes(8);
        private static readonly TimeSpan MatchTimeout = TimeSpan.FromMinutes(12);
        private static readonly TimeSpan RocketInterval = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan MedkitAfter = TimeSpan.FromMinutes(7);
        private static readonly TimeSpan CrateRetry = TimeSpan.FromSeconds(45);
        private static readonly TimeSpan MarchesHomeTimeout = TimeSpan.FromMinutes(5);
        private const double CrateThreshold = 0.72, PinThreshold = 0.7;
        private const int MaxRequeues = 12;

        private enum QueueResult { Entered, Requirements, Failed }

        /// <summary>The mode's (or ▶'s) pass: prep, then up to MatchesPerWindow matches while the window and the attempts last</summary>
        private async Task<TaskExecutionDetails> RunMatchesAsync(AccountSettings account, string character, LogService logger, CancellationToken ct)
        {
            int instance = account.InstanceNumber;
            var settings = account.BlizzardBrawlSettings;
            if (!BlizzardBrawlSchedule.CanQueue(DateTime.UtcNow)) return TaskExecutionDetails.SkippedBecause("No matchmaking window open");
            var deadline = DateTime.UtcNow + RunTimeout - TimeSpan.FromMinutes(2);
            var locator = new LocatorService(logger, account, TaskType);

            BlizzardBrawlStatus.SetState(character, "calling the marches home");
            string autoJoin = await PrepAsync(character, locator, instance, logger, ct);
            bool restoreAutoJoin = autoJoin == AutoJoinSwitchedOff;

            var results = new List<string>();
            try
            {
                if (!await OpenTabAsync(instance, logger, ct)) return TaskExecutionDetails.Failed("No Blizzard Brawl tab");
                int? attempts = await PlayWindowAsync(settings, character, deadline, locator, results, instance, logger, ct);
                int claimed = await ClaimRewardsAsync(instance, logger, ct);
                string summary = $"{results.Count} match(es){(results.Count > 0 ? $" ({string.Join("; ", results)})" : "")}, {AttemptsText(attempts)}"
                    + (claimed > 0 ? $", {claimed} reward(s) claimed" : "");
                logger.LogInfo($"[{character}] Blizzard Brawl: {summary}");
                BlizzardBrawlStatus.SetState(character, summary);
                return results.Count > 0 || attempts == 0 ? TaskExecutionDetails.Succeeded(summary) : TaskExecutionDetails.Failed(summary);
            }
            finally
            {
                // never mid-match: the pass only ends on the page or after a match
                await locator.EnsureViewAsync(ViewType.BaseView, instance, CancellationToken.None);
                if (restoreAutoJoin) await RestoreAutoJoinAsync(account, character, logger);
            }
        }

        /// <summary>
        /// On the page: matches until MatchesPerWindow, no attempts, or no room for another; adds each match's result to
        /// <paramref name="results"/>. Returns the attempts last read.
        /// </summary>
        private async Task<int?> PlayWindowAsync(BlizzardBrawlSettings settings, string character, DateTime deadline, LocatorService locator,
            List<string> results, int instance, LogService logger, CancellationToken ct)
        {
            int? attempts = await ReadAttemptsAsync(settings, character, instance, logger);
            bool prepAgain = true;
            while (results.Count < settings.MatchesPerWindow && attempts is not 0 && CanQueue(deadline))
            {
                BlizzardBrawlStatus.SetState(character, $"matchmaking (match {results.Count + 1})");
                var queued = await QueueAsync(character, instance, logger, ct);
                if (queued == QueueResult.Requirements && prepAgain)
                {
                    prepAgain = false;   // one more prep per pass: a second refusal means something we can't fix
                    await PrepAsync(character, locator, instance, logger, ct);
                    if (!await OpenTabAsync(instance, logger, ct)) break;
                    continue;
                }
                if (queued != QueueResult.Entered) break;

                BlizzardBrawlStatus.SetState(character, $"playing match {results.Count + 1}");
                results.Add(await PlayMatchAsync(character, instance, logger, ct));
                await LeaveResultsAsync(instance, logger, ct);
                attempts = await ReadAttemptsAsync(settings, character, instance, logger);
            }
            return attempts;
        }

        /// <summary>Room for a whole match: in a window with 15 min left, and before the pass's own deadline</summary>
        private static bool CanQueue(DateTime deadline) =>
            BlizzardBrawlSchedule.CanQueue(DateTime.UtcNow) && deadline - DateTime.UtcNow >= TimeSpan.FromMinutes(13);

        /// <summary>The entry conditions: marches home (recall), auto-join off, other governors' reinforcements expelled</summary>
        private async Task<string> PrepAsync(string character, LocatorService locator, int instance, LogService logger, CancellationToken ct)
        {
            await locator.EnsureViewAsync(ViewType.BaseView, instance, ct);
            await locator.EnsureViewAsync(ViewType.MapView, instance, ct);
            string recalled = await RecallMarchesAsync(character, instance, logger, ct);
            string autoJoin = await SwitchAutoJoinOffAsync(character, instance, logger, ct);
            await locator.EnsureViewAsync(ViewType.BaseView, instance, ct);
            await locator.EnsureViewAsync(ViewType.MapView, instance, ct);
            if (!await WaitForMarchesHomeRecallingAsync(character, instance, logger, ct))
                logger.LogWarning($"[{character}] Blizzard Brawl: marches still out after {MarchesHomeTimeout.TotalMinutes:F0} min");
            string expelled = await ExpelReinforcementsAsync(instance, logger, ct);
            await locator.EnsureViewAsync(ViewType.BaseView, instance, ct);
            logger.LogInfo($"[{character}] Blizzard Brawl: {recalled}, {autoJoin}, {expelled}");
            return autoJoin;
        }

        /// <summary>
        /// Waits on the map until no march is out, recalling again every 30 s: on 2026-12-03 19:00 Asli's first recall
        /// tap opened no popup right after the character switch and a second round left 2 of 6 gatherers out
        /// </summary>
        private async Task<bool> WaitForMarchesHomeRecallingAsync(string character, int instance, LogService logger, CancellationToken ct)
        {
            var until = DateTime.UtcNow + MarchesHomeTimeout;
            while (DateTime.UtcNow < until)
            {
                var tracker = await ReadMarchTrackerAsync(instance, logger);
                if (tracker.Busy == 0) return true;
                await SaveShotAsync(instance, logger, "marches-out");   // beta: what the panel shows while marches are out
                string again = await RecallMarchesAsync(character, instance, logger, ct);
                logger.LogInfo($"[{character}] Blizzard Brawl: {tracker.Busy} march(es) out ({tracker.FirstRow}), {again}");
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
            return (await ReadMarchTrackerAsync(instance, logger)).Busy == 0;
        }

        /// <summary>On the map (centred on our city): city > Reinforcements > Expel All > Confirm, when anyone is in it</summary>
        private async Task<string> ExpelReinforcementsAsync(int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, OwnCityPoint);
            await Task.Delay(1500, ct);
            var button = await MatchAsync(ReinforcementsTemplate, new Rectangle(0, 1100, 720, 180), Threshold, instance, logger);
            if (!button.found) return "no city popup";
            await ClickCenterInRectAsync(instance, logger, button.rect);
            await Task.Delay(2000, ct);
            var expel = await MatchAsync(ExpelAllTemplate, new Rectangle(0, 1150, 720, 130), Threshold, instance, logger);
            if (!expel.found) return "no reinforcements in the city";   // "No reinforcements to show" has no button
            await ClickCenterInRectAsync(instance, logger, expel.rect);
            await Task.Delay(1500, ct);
            await ClickAsync(instance, logger, PopupConfirmPoint);
            await Task.Delay(1500, ct);
            return "reinforcements expelled";
        }

        /// <summary>
        /// Same-Gen, then the room: Ready on "Match Found", the guide closed, until the battlefield shows. Back on the page
        /// (a room that didn't fill): queue again. A requirement popup or the reinforcement toast: Requirements.
        /// </summary>
        private async Task<QueueResult> QueueAsync(string character, int instance, LogService logger, CancellationToken ct)
        {
            var until = DateTime.UtcNow + QueueTimeout;
            var lastQueue = DateTime.MinValue;
            int queues = 0;
            while (DateTime.UtcNow < until)
            {
                var shot = await TakeScreenshotAsync(instance, logger);
                if (shot == null) { await Task.Delay(1000, ct); continue; }
                if (Sees(shot, AirdropItemsTemplate, AirdropItemsArea, instance, logger))
                {
                    logger.LogInfo($"[{character}] Blizzard Brawl: on the battlefield");
                    return QueueResult.Entered;
                }
                var step = await QueueStepAsync(shot, lastQueue, instance, logger, ct);
                if (step == QueueStep.Queued)
                {
                    lastQueue = DateTime.UtcNow;
                    if (++queues > MaxRequeues) return QueueResult.Failed;
                }
                else if (step == QueueStep.Requirements)
                {
                    logger.LogWarning($"[{character}] Blizzard Brawl: matchmaking refused (march out or reinforcement in the city)");
                    await SaveShotAsync(instance, logger, "requirements");
                    return QueueResult.Requirements;
                }
                await Task.Delay(700, ct);
            }
            await SaveShotAsync(instance, logger, "no-match");
            return QueueResult.Failed;
        }

        private enum QueueStep { Waiting, Queued, Tapped, Requirements }

        /// <summary>One look at the screen while queueing</summary>
        private async Task<QueueStep> QueueStepAsync(byte[] shot, DateTime lastQueue, int instance, LogService logger, CancellationToken ct)
        {
            var ready = MatchScreenshot(shot, ReadyTemplate, ReadyArea, Threshold, instance, logger);
            if (ready.found)
            {
                await ClickCenterInRectAsync(instance, logger, ready.rect);
                await Task.Delay(1500, ct);
                return QueueStep.Tapped;
            }
            if (Sees(shot, GuideTitleTemplate, GuideTitleArea, instance, logger))
            {
                await ClickAsync(instance, logger, GuideClosePoint);
                return QueueStep.Tapped;
            }
            if (Sees(shot, MatchmakingGuideTemplate, PopupArea, instance, logger))
            {
                await ClickAsync(instance, logger, MatchmakingGuideClosePoint);
                await Task.Delay(1000, ct);
                return QueueStep.Requirements;
            }
            if (Sees(shot, ReinforcementToastTemplate, PopupArea, instance, logger)) return QueueStep.Requirements;
            // the page itself (no overlay over it): queue (again)
            if (DateTime.UtcNow - lastQueue > TimeSpan.FromSeconds(8) && Sees(shot, TitleTemplate, TitleArea, instance, logger))
            {
                var button = MatchScreenshot(shot, SameGenTemplate, SameGenArea, Threshold, instance, logger);
                if (!button.found) return QueueStep.Waiting;
                await ClickCenterInRectAsync(instance, logger, button.rect);
                await Task.Delay(1500, ct);
                return QueueStep.Queued;
            }
            return QueueStep.Waiting;
        }

        private bool Sees(byte[] shot, string template, Rectangle area, int instance, LogService logger) =>
            MatchScreenshot(shot, template, area, Threshold, instance, logger).found;

        /// <summary>Where the match stands: gathers sent, rockets and medkits used, and per-crate retry times</summary>
        private sealed class MatchState
        {
            public int Gathers, Rockets, Medkits;
            public DateTime Start = DateTime.UtcNow, LastRockets = DateTime.UtcNow;
            public bool MedkitTried;
            public Point Pool;
            public readonly Dictionary<Point, DateTime> Tried = new();
        }

        /// <summary>Teleport into a crate pool, then crates and rockets until the "My Match Points" card</summary>
        private async Task<string> PlayMatchAsync(string character, int instance, LogService logger, CancellationToken ct)
        {
            var state = new MatchState { Pool = PoolMinimapPoints[Random.Shared.Next(PoolMinimapPoints.Length)] };
            await TeleportToPoolAsync(state.Pool, instance, logger, ct);
            while (DateTime.UtcNow - state.Start < MatchTimeout)
            {
                var shot = await TakeScreenshotAsync(instance, logger);
                if (shot == null) { await Task.Delay(1000, ct); continue; }
                if (Sees(shot, MatchPointsTemplate, MatchPointsArea, instance, logger)) break;
                if (!Sees(shot, AirdropItemsTemplate, AirdropItemsArea, instance, logger))
                {
                    await RecoverBattlefieldAsync(shot, instance, logger, ct);
                    continue;
                }
                if (DateTime.UtcNow - state.LastRockets > RocketInterval)
                {
                    await UseItemsAsync(state, instance, logger, ct);
                    continue;
                }
                await GatherNextAsync(shot, state, instance, logger, ct);
            }
            string result = $"{state.Gathers} crates, {state.Rockets} rockets, {state.Medkits} medkit";
            logger.LogInfo($"[{character}] Blizzard Brawl: match over: {result}");
            return result;
        }

        /// <summary>
        /// Not the battlefield's normal view: close the teleport bar, a popup, the deploy screen or the Governor Profile by
        /// their own buttons (never Back; the top-left arrow only where it is a back arrow, on the battlefield it is the avatar)
        /// </summary>
        private async Task RecoverBattlefieldAsync(byte[] shot, int instance, LogService logger, CancellationToken ct)
        {
            if (Sees(shot, TeleportFreeTemplate, new Rectangle(0, 300, 720, 600), instance, logger))
                await ClickAsync(instance, logger, TeleportBarClosePoint);
            else if (Sees(shot, GuideTitleTemplate, GuideTitleArea, instance, logger))
                await ClickAsync(instance, logger, GuideClosePoint);
            else if (Sees(shot, DeployTemplate, DeployArea, instance, logger) || Sees(shot, ProfileTitleTemplate, ProfileTitleArea, instance, logger))
                await ClickAsync(instance, logger, TopLeftBackPoint);
            await Task.Delay(1000, ct);
        }

        /// <summary>The Battle Map's pool > an empty tile > Teleport > Free > Confirm; a step that doesn't show leaves the town where it is</summary>
        private async Task TeleportToPoolAsync(Point pool, int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, pool);
            await Task.Delay(1000, ct);
            await ClickAsync(instance, logger, PoolTilePoint);
            await Task.Delay(1000, ct);
            if (!await TapIfSeenAsync(TeleportTemplate, new Rectangle(0, 450, 720, 700), instance, logger, ct)) return;
            await Task.Delay(500, ct);
            if (!await TapIfSeenAsync(TeleportFreeTemplate, new Rectangle(0, 300, 720, 600), instance, logger, ct)) return;
            await Task.Delay(500, ct);
            if (!await TapIfSeenAsync(TeleportConfirmTemplate, new Rectangle(150, 520, 420, 140), instance, logger, ct))
            {
                // the placement didn't take (a taken tile): leave teleport mode
                await ClickAsync(instance, logger, TeleportBarClosePoint);
                await Task.Delay(1000, ct);
                return;
            }
            // the Confirm button under the question
            await ClickAsync(instance, logger, new Point(360, 789));
            await Task.Delay(1500, ct);
        }

        /// <summary>Taps the template's centre when it shows within ~3 s</summary>
        private async Task<bool> TapIfSeenAsync(string template, Rectangle area, int instance, LogService logger, CancellationToken ct)
        {
            for (int look = 0; look < 4; look++)
            {
                await Task.Delay(800, ct);
                var match = await MatchAsync(template, area, Threshold, instance, logger);
                if (!match.found) continue;
                if (template == TeleportConfirmTemplate) return true;   // the question: its Confirm is below the text
                await ClickCenterInRectAsync(instance, logger, match.rect);
                return true;
            }
            return false;
        }

        /// <summary>One free crate: tap it, Gather (only on a free crate's card), Deploy</summary>
        private async Task GatherNextAsync(byte[] shot, MatchState state, int instance, LogService logger, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var crate = FindFreeCrates(shot).FirstOrDefault(p => !state.Tried.Any(t => Near(t.Key, p, 35) && now - t.Value < CrateRetry));
            if (crate == Point.Empty)
            {
                await Task.Delay(1500, ct);
                return;
            }
            state.Tried[crate] = now;
            await ClickAsync(instance, logger, crate);
            await Task.Delay(800, ct);
            var gather = await MatchAsync(GatherTemplate, CardArea, 0.9, instance, logger);
            if (!gather.found) return;   // someone's crate (Scout/Attack): the next tap replaces the card
            await ClickCenterInRectAsync(instance, logger, gather.rect);
            await Task.Delay(1100, ct);
            var deploy = await MatchAsync(DeployTemplate, DeployArea, Threshold, instance, logger);
            if (!deploy.found)
            {
                await Task.Delay(1000, ct);   // all 6 marches out: Gather opens nothing
                return;
            }
            await ClickCenterInRectAsync(instance, logger, deploy.rect);
            await Task.Delay(1000, ct);
            state.Gathers++;
        }

        private static bool Near(Point a, Point b, int distance) => Math.Abs(a.X - b.X) <= distance && Math.Abs(a.Y - b.Y) <= distance;

        /// <summary>
        /// Every minute: Battle Map > Vault of Valor > the card's Rocket Bomb > Use, while rockets are left; once after 7 min
        /// the Medkit (heals the injured; counts as an item). Then back to the pool.
        /// </summary>
        private async Task UseItemsAsync(MatchState state, int instance, LogService logger, CancellationToken ct)
        {
            state.LastRockets = DateTime.UtcNow;
            await ClickAsync(instance, logger, VaultMinimapPoint);
            await Task.Delay(1200, ct);
            for (int i = 0; i < 6; i++)
            {
                await ClickAsync(instance, logger, VaultPoint);
                await Task.Delay(1000, ct);
                if (!await TapIfSeenAsync(RocketCardTemplate, new Rectangle(0, 150, 720, 1000), instance, logger, ct)) break;
                if (!await TapIfSeenAsync(UseTemplate, FullScreen, instance, logger, ct)) break;
                state.Rockets++;
                await Task.Delay(800, ct);
            }
            if (!state.MedkitTried && DateTime.UtcNow - state.Start > MedkitAfter)
            {
                state.MedkitTried = true;
                await ClickAsync(instance, logger, MedkitPoint);
                if (await TapIfSeenAsync(UseTemplate, FullScreen, instance, logger, ct)) state.Medkits++;
                await Task.Delay(800, ct);
            }
            await ClickAsync(instance, logger, state.Pool);
            await Task.Delay(1200, ct);
        }

        /// <summary>"Tap anywhere to continue" through the result cards until the event page shows again</summary>
        private async Task LeaveResultsAsync(int instance, LogService logger, CancellationToken ct)
        {
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(2500, ct);
                if (await IsOnTabAsync(instance, logger)) return;
                await ClickAsync(instance, logger, ContinuePoint);
            }
        }

        /// <summary>Rewards > Claim on every reached row (claimed rows move down, the next one comes to the top) > close</summary>
        private async Task<int> ClaimRewardsAsync(int instance, LogService logger, CancellationToken ct)
        {
            if (!await IsOnTabAsync(instance, logger)) return 0;
            await ClickAsync(instance, logger, RewardsPoint);
            if (!await WaitForAsync(async () => (await MatchAsync(RewardsTitleTemplate, new Rectangle(200, 120, 320, 80), Threshold, instance, logger)).found,
                    TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(700), ct)) return 0;
            int claimed = 0;
            for (int i = 0; i < 12; i++)
            {
                var claim = await MatchAsync(ClaimTemplate, ClaimArea, 0.9, instance, logger);
                if (!claim.found) break;
                await ClickCenterInRectAsync(instance, logger, claim.rect);
                await Task.Delay(1500, ct);
                claimed++;
            }
            await ClickAsync(instance, logger, RewardsClosePoint);
            await Task.Delay(1200, ct);
            return claimed;
        }

        /// <summary>Back on: Auto Join Rally's own Enable step (from the city). Never throws: the result is only logged.</summary>
        private static async Task RestoreAutoJoinAsync(AccountSettings account, string character, LogService logger)
        {
            try
            {
                var autoJoin = new AutoJoinRallyTask();
                await autoJoin.InitializeAsync(logger);
                string? result = await autoJoin.SwitchOnFromBaseAsync(account, logger, CancellationToken.None);
                logger.LogInfo($"[{character}] Blizzard Brawl: {result ?? "auto-join could not be switched on again"}");
            }
            catch (Exception ex) when (ex is not Exceptions.BotLostException)
            {
                logger.LogWarning($"[{character}] Blizzard Brawl: switching auto-join on again failed: {ex.Message}");
            }
        }

        #region Screen reading (screenshot tested)

        private static Mat? _crate, _pin;

        private static Mat LoadTemplate(ref Mat? cache, string name) =>
            cache ??= Cv2.ImRead(Path.Combine(AppContext.BaseDirectory, "templates", "images", "blizzardbrawl", name), ImreadModes.Color);

        /// <summary>
        /// The crates on the battlefield nobody gathers (no red pin above them), best match first. Leaves out the Battle Map,
        /// the Marching panel and the Airdrop Items panel.
        /// </summary>
        internal static List<Point> FindFreeCrates(byte[] screenshot)
        {
            var crate = LoadTemplate(ref _crate, CrateTemplate);
            var pin = LoadTemplate(ref _pin, CratePinTemplate);
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            var area = new Rect(CrateSearchArea.X, CrateSearchArea.Y, CrateSearchArea.Width, CrateSearchArea.Height);
            using var region = new Mat(image, area);
            using var scores = region.MatchTemplate(crate, TemplateMatchModes.CCoeffNormed);
            using var pins = region.MatchTemplate(pin, TemplateMatchModes.CCoeffNormed);

            var found = new List<(Point Centre, float Score)>();
            int rows = scores.Rows, cols = scores.Cols;
            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < cols; x++)
                {
                    float s = scores.At<float>(y, x);
                    if (s > CrateThreshold) found.Add((new Point(x + crate.Width / 2, y + area.Y + crate.Height / 2), s));
                }
            }

            var crates = new List<Point>();
            foreach (var (centre, _) in found.OrderByDescending(f => f.Score))
            {
                if (crates.Any(c => Near(c, centre, 40)) || IsCovered(centre) || HasPin(pins, centre, area.Y)) continue;
                crates.Add(centre);
            }
            return crates;
        }

        /// <summary>The Battle Map (top right) and the Marching panel (top left) cover the map there</summary>
        private static bool IsCovered(Point p) => (p.X > 460 && p.Y < 310) || (p.X < 260 && p.Y < 480);

        /// <summary>A red pin in the band 20-85 px above the crate (pin match coordinates are its top left)</summary>
        private static bool HasPin(Mat pins, Point crate, int offsetY)
        {
            int y0 = Math.Max(0, crate.Y - offsetY - 85), y1 = Math.Min(pins.Rows, crate.Y - offsetY - 20);
            int x0 = Math.Max(0, crate.X - 45), x1 = Math.Min(pins.Cols, crate.X + 15);
            if (y1 <= y0 || x1 <= x0) return false;
            using var band = new Mat(pins, new Rect(x0, y0, x1 - x0, y1 - y0));
            band.MinMaxLoc(out _, out double max);
            return max > PinThreshold;
        }

        #endregion
    }
}
