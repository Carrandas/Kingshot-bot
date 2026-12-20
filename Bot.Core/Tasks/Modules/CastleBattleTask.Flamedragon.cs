using Bot.Core.LDPlayer;
using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Utils;
using OpenCvSharp;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// The Flamedragon Tyrant battlefield (played by hand on Asli and llsa 2026-12-20): the castle battle loop with the user's
    /// order of things: 1) at every 30-minute refresh, the Dragonborn Escort hunt (search > Search > the card's Attack > Deploy,
    /// repeated until no target or no free march: the crowd takes them all within ~1.5 min); 2) rally joins (only while the red
    /// rally icon shows in the right column) and the garrison, while fewer than <see cref="FlamedragonMaxInjured"/> are injured;
    /// 3) heals in between. The battlefield's heal icon has no percentage: the injured count comes from the Heal Injured popup
    /// ("Severely Injured 122,926/∞", no cap). Pyrocrystal mining is left alone (others attack the node: troops lost).
    /// </summary>
    public partial class CastleBattleTask
    {
        private static readonly string BattleSearchTemplate = Path.Combine("flamedragon", "search-icon.png");   // left column magnifier in its dark circle: 0.90-1.00, <= 0.69 elsewhere
        private const double BattleSearchThreshold = 0.8;
        private static readonly string EscortAttackTemplate = Path.Combine("flamedragon", "escort-attack.png"); // the Escort card's orange Attack: 0.90-1.00, <= 0.69 elsewhere
        private static readonly string RallyIconTemplate = Path.Combine("flamedragon", "rally-icon.png");       // red rally target icon, right column (badge cut off): 0.90-1.00, <= 0.79 elsewhere
        private static readonly string EscortLabelTemplate = Path.Combine("flamedragon", "escort-label.png");   // search panel open ("Dragonborn Escort" tile): 0.90-1.00, <= 0.69 elsewhere
        // battlefield only: the Alliance Crystal Skills button (right column): 0.90-1.00 on the battlefield map, <= 0.60 on the home map
        private static readonly string CrystalButtonTemplate = Path.Combine("flamedragon", "crystal-button.png");
        // "Away From Battlefield Warning: Leave Flamedragon Tyrant battlefield now?" (Town tapped): 1.00, <= 0.50 elsewhere
        private static readonly string LeaveWarningTemplate = Path.Combine("flamedragon", "leave-warning.png");
        private static readonly Rectangle LeaveWarningArea = new(0, 300, 720, 400);
        private static readonly Point LeaveCancelPoint = new(208, 789);     // the warning's orange Cancel (Confirm on the right leaves)
        private static readonly string EventIconTemplate = Path.Combine("flamedragon", "event-icon.png");   // right column "Flamedragon" icon, animated: 0.86-1.00 (city, home map, battlefield), <= 0.49 on pages/popups
        private const double EventIconThreshold = 0.75;
        private static readonly Rectangle EventIconArea = new(590, 250, 130, 500);
        private static readonly string GoOccupyTemplate = Path.Combine("flamedragon", "go-occupy.png");     // event page's teal Go Occupy: 0.90-1.00, <= 0.50 elsewhere
        private static readonly Rectangle GoOccupyArea = new(150, 1050, 420, 200);

        // (45,958) on the battlefield at 12:00 UTC, (45,875) from 13:30 UTC (the left column moved up); the city map's is at 44,876
        private static readonly Rectangle BattleSearchArea = new(0, 780, 140, 300);
        private static readonly Rectangle EscortCardArea = new(100, 300, 520, 500);      // the card sits above the Escort, which the search centres
        private static readonly Rectangle RallyIconArea = new(590, 300, 130, 800);       // moves down the right column with the event icons
        private static readonly Rectangle EscortLabelArea = new(100, 830, 300, 200);
        private static readonly Rectangle CrystalButtonArea = new(590, 600, 130, 500);
        private static readonly Point EscortTilePoint = new(218, 910);                   // search panel: "Dragonborn Escort" (Pyrocrystals is right of it)
        private static readonly Point LevelMinusPoint = new(70, 1053);
        private static readonly Point PanelSearchPoint = new(360, 1215);
        private static readonly Rectangle PanelSearchButtonArea = new(220, 1180, 280, 70);   // teal when it can search, grey ("Refreshing Soon") otherwise
        private const int SearchButtonMinTeal = 3000;
        private static readonly Rectangle InjuredCountArea = new(155, 268, 200, 42);     // Heal Injured popup: "122,926/∞" under "Severely Injured"

        private const int FlamedragonMaxInjured = 150_000;   // user 2026-12-20: above it only heal (the battlefield's infirmary has no cap)
        private const int MaxHuntSends = 6;                  // six march queues

        // the auto tasks (Alliance Help, Auto Heal) go to the city: Town on the battlefield asks "Leave Flamedragon Tyrant
        // battlefield now?" (2026-12-20), and the locator's recovery could confirm it
        protected override bool SkipAutoTasks => CastleBattleStatus.Flamedragon;

        private static readonly ConcurrentDictionary<string, int> _injured = new(StringComparer.OrdinalIgnoreCase);

        private enum HuntStep { Sent, NoPanel, SearchGrey, NoTarget, NoDeploy, QueueFull }

        /// <summary>One Flamedragon pass: hunt when a refresh is due, then rallies and heals (see the class summary)</summary>
        private async Task<TaskExecutionDetails> FlamedragonPassAsync(AccountSettings account, string character, CastleBattleSettings settings, LogService logger, CancellationToken cancellationToken)
        {
            int instance = account.InstanceNumber;
            var locator = new LocatorService(logger, account, TaskType);
            if (!await EnsureOnBattlefieldAsync(character, locator, instance, logger, cancellationToken))
                return TaskExecutionDetails.Failed("Not on the Flamedragon battlefield");

            string hunt = await HuntIfDueAsync(character, instance, logger, cancellationToken);
            if (hunt.Length > 0) await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);

            var march = await ReadMarchesAsync(character, instance, logger);
            bool garrisoned = Classify(march) == CastleBattlePhase.Garrisoned;
            int joined = await JoinIfFitAsync(account, character, settings, march, garrisoned, locator, logger, cancellationToken);

            int healed = await HealAsync(character, settings, instance, logger, cancellationToken, () => FlamedragonHunt.RefreshSoon(DateTime.UtcNow));
            await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);
            // the count was unknown or too high before the heals
            if (joined == 0 && !garrisoned)
                joined = await JoinIfFitAsync(account, character, settings, await ReadMarchesAsync(character, instance, logger), false, locator, logger, cancellationToken);

            string garrison = garrisoned ? await HandleGarrisonAsync(character, settings, instance, logger, cancellationToken) : "";
            if (garrisoned) await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);
            if (joined > 0) CastleBattleStatus.Set(character, CastleBattlePhase.JoinedWaitingToMarch, $"joined {joined}");
            else ReportMarchState(character, await ReadMarchesAsync(character, instance, logger));

            string left = CastleBattleStatus.FlamedragonLeaveAfterPass ? await HuntThenLeaveAsync(character, locator, instance, logger, cancellationToken) : "";
            return TaskExecutionDetails.Succeeded(PassSummary(character, hunt, $"healed {healed} rounds, joined {joined} rallies{garrison}") + left);
        }

        /// <summary>
        /// On the battlefield map, else back in through the event's Go Occupy: a character switch leaves the battlefield (the
        /// game opens in the city). Off the battlefield the search would hit beasts and the joins the kingdom's rallies.
        /// </summary>
        private async Task<bool> EnsureOnBattlefieldAsync(string character, LocatorService locator, int instance, LogService logger, CancellationToken cancellationToken)
        {
            await StayOnBattlefieldAsync(character, instance, logger, cancellationToken);
            await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);
            // the battlefield draws slowly after a switch (llsa 13:29 UTC: map found, Crystal Skills button 0.2 s later still missing)
            if (await WaitForAsync(() => IsOnBattlefieldAsync(instance, logger), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(1), cancellationToken)
                || await GoOccupyAsync(character, locator, instance, logger, cancellationToken)) return true;

            logger.LogWarning($"[{character}] Flamedragon: not on the battlefield (no Crystal Skills button) and Go Occupy didn't bring it back");
            await SaveDebugScreenshotAsync(instance, logger, $"not-on-battlefield-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "flamedragon"));
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return false;
        }

        /// <summary>
        /// End of a pass with two characters: the heals stop 45 s before a refresh, so this character hunts it first (Asli
        /// 13:59:26 UTC left instead), then leaves the battlefield for the switch
        /// </summary>
        private async Task<string> HuntThenLeaveAsync(string character, LocatorService locator, int instance, LogService logger, CancellationToken cancellationToken)
        {
            string late = FlamedragonHunt.RefreshSoon(DateTime.UtcNow) ? await HuntIfDueAsync(character, instance, logger, cancellationToken) : "";
            if (late.Length > 0) await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);
            return late + await LeaveBattlefieldAsync(character, instance, logger, cancellationToken);
        }

        private static string PassSummary(string character, string hunt, string rest)
        {
            string injured = _injured.TryGetValue(character, out int n) ? $", {n:N0} injured" : "";
            return hunt.Length > 0 ? $"{hunt.TrimStart(',', ' ')}; {rest}{injured}" : $"{rest}{injured}";
        }

        // the battlefield's right column has the Crystal Skills button; the home kingdom map a compass in its place (coordinate
        // pill "#196 X:774 Y:729" there, "X:257 Y:195" on the battlefield). From 13:30 UTC on 2026-12-20 the compass was taken
        // for the battlefield for two hours: the passes healed and joined from the home map, the hunts found no Escort tile
        private async Task<bool> IsOnBattlefieldAsync(int instance, LogService logger) =>
            (await MatchAsync(CrystalButtonTemplate, CrystalButtonArea, Threshold, instance, logger)).found;

        /// <summary>
        /// Back onto the battlefield after a character switch (llsa 2026-12-20: the game opened in the city): the right
        /// column's Flamedragon event icon > event page > **Go Occupy** (template: the red Leave Battlefield is next to it,
        /// never tapped) > the battlefield. True once the Crystal Skills button shows.
        /// </summary>
        private async Task<bool> GoOccupyAsync(string character, LocatorService locator, int instance, LogService logger, CancellationToken cancellationToken)
        {
            var icon = await MatchAsync(EventIconTemplate, EventIconArea, EventIconThreshold, instance, logger);
            if (!icon.found)
            {
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                icon = await MatchAsync(EventIconTemplate, EventIconArea, EventIconThreshold, instance, logger);
                if (!icon.found) return false;
            }
            logger.LogInfo($"[{character}] Flamedragon: not on the battlefield, event icon > Go Occupy");
            await ClickCenterInRectAsync(instance, logger, icon.rect);
            Rectangle go = default;
            if (!await PollAsync(async () =>
                {
                    var m = await MatchAsync(GoOccupyTemplate, GoOccupyArea, Threshold, instance, logger);
                    go = m.rect;
                    return m.found;
                }, 16, cancellationToken))
            {
                await SaveDebugScreenshotAsync(instance, logger, $"no-go-occupy-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "flamedragon"));
                return false;
            }
            // llsa 13:29 UTC: one tap left the page open (too early, the page still settling?); by hand the tap loaded the battlefield
            for (int tap = 0; tap < 3; tap++)
            {
                await Task.Delay(1500, cancellationToken);
                await ClickCenterInRectAsync(instance, logger, go);
                // the battlefield loads slowly with the crowd
                if (await WaitForAsync(() => IsOnBattlefieldAsync(instance, logger), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(1), cancellationToken))
                {
                    // the bottom icons draw after the right column (llsa 15:35:54 UTC: no heal icon yet, taken for 0 injured)
                    await Task.Delay(4000, cancellationToken);
                    return true;
                }
                if (!(await MatchAsync(GoOccupyTemplate, GoOccupyArea, Threshold, instance, logger)).found) break;
                logger.LogInfo($"[{character}] Flamedragon: still on the event page after Go Occupy, tapping it again");
            }
            await SaveDebugScreenshotAsync(instance, logger, $"go-occupy-stuck-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "flamedragon"));
            if ((await MatchAsync(GoOccupyTemplate, GoOccupyArea, Threshold, instance, logger)).found)
                await ClickAsync(instance, logger, BackPoint);
            return false;
        }

        private static readonly Point TownPoint = new(652, 1202);          // bottom right Town (the locator's map-view.png)
        private static readonly Point LeaveConfirmPoint = new(512, 789);

        /// <summary>
        /// For the switch to the next character (it needs the city): Town > "Leave Flamedragon Tyrant battlefield now? You can
        /// return to the battlefield through Events later" > Confirm. By hand 2026-12-20 the marches out kept going; the next pass
        /// on this character comes back through Go Occupy. "Don't show this again today" is never ticked.
        /// </summary>
        private async Task<string> LeaveBattlefieldAsync(string character, int instance, LogService logger, CancellationToken cancellationToken)
        {
            await ClickAsync(instance, logger, TownPoint);
            if (!await PollAsync(async () => (await MatchAsync(LeaveWarningTemplate, LeaveWarningArea, Threshold, instance, logger)).found, 10, cancellationToken))
            {
                // from 13:50 UTC on 2026-12-20 Town went straight to the city (the switch after it took the usual 12 s)
                logger.LogInfo($"[{character}] Flamedragon: no leave warning after Town (straight to the city)");
                return ", left the battlefield";
            }
            await ClickAsync(instance, logger, LeaveConfirmPoint);
            await Task.Delay(5000, cancellationToken);   // the city loads
            logger.LogInfo($"[{character}] Flamedragon: left the battlefield for the character switch");
            return ", left the battlefield";
        }

        /// <summary>The "leave the battlefield?" warning on screen: Cancel</summary>
        private async Task StayOnBattlefieldAsync(string character, int instance, LogService logger, CancellationToken cancellationToken)
        {
            if (!(await MatchAsync(LeaveWarningTemplate, LeaveWarningArea, Threshold, instance, logger)).found) return;
            logger.LogWarning($"[{character}] Flamedragon: \"Leave the battlefield?\" warning, cancelled");
            await ClickAsync(instance, logger, LeaveCancelPoint);
            await Task.Delay(1500, cancellationToken);
        }

        /// <summary>Rally joins when the rally icon shows, nothing is garrisoned, the injured count is known and low, and no hunt is about to start</summary>
        private async Task<int> JoinIfFitAsync(AccountSettings account, string character, CastleBattleSettings settings, MarchInfo march, bool garrisoned,
            LocatorService locator, LogService logger, CancellationToken cancellationToken)
        {
            int instance = account.InstanceNumber;
            if (garrisoned || FlamedragonHunt.RefreshSoon(DateTime.UtcNow)) return 0;
            if (!_injured.TryGetValue(character, out int injured) || injured >= FlamedragonMaxInjured)
            {
                logger.LogInfo($"[{character}] Flamedragon: {(injured > 0 ? $"{injured:N0} injured" : "injured count unknown")}, healing before joining");
                return 0;
            }
            if (!(await MatchAsync(RallyIconTemplate, RallyIconArea, Threshold, instance, logger)).found) return 0;

            int joined = await JoinRalliesAsync(account, character, settings, march, logger, cancellationToken);
            await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);
            return joined;
        }

        /// <summary>The injured count in the open Heal Injured popup (Flamedragon only), kept per character for the join check</summary>
        private async Task ReadInjuredCountAsync(string character, int instance, LogService logger)
        {
            if (!CastleBattleStatus.Flamedragon) return;
            var screenshot = await TakeScreenshotAsync(instance, logger);
            if (screenshot == null || ReadInjuredCount(screenshot) is not int count) return;
            _injured[character] = count;
            logger.LogInfo($"[{character}] Flamedragon: {count:N0} injured");
        }

        /// <summary>"122,926/∞" (dark text) under "Severely Injured"; null when it doesn't read</summary>
        internal static int? ReadInjuredCount(byte[] screenshot)
        {
            string text = MaskedTextOcr.Read(screenshot, InjuredCountArea, new Scalar(0, 0, 0), new Scalar(180, 255, 130), "0123456789,./");
            var m = Regex.Match(text, @"^\s*(\d{1,3}(?:[,.]\d{3})*|\d+)", RegexOptions.None, RegexTimeouts.Default);
            return m.Success && int.TryParse(m.Groups[1].Value.Replace(",", "").Replace(".", ""), out int n) ? n : null;
        }

        #region Escort hunt

        /// <summary>
        /// A refresh less than <see cref="FlamedragonHunt.Lead"/> away: wait on the map for it. Then, when this character hasn't
        /// hunted the current refresh: send marches at Escorts until there are none or no march is free.
        /// </summary>
        private async Task<string> HuntIfDueAsync(string character, int instance, LogService logger, CancellationToken cancellationToken)
        {
            var now = DateTime.UtcNow;
            if (!FlamedragonHunt.IsDue(character, now) && FlamedragonHunt.RefreshSoon(now))
            {
                var wait = FlamedragonHunt.NextRefresh(now) - now + TimeSpan.FromSeconds(2);
                logger.LogInfo($"[{character}] Flamedragon: Escorts refresh in {wait.TotalSeconds:F0} s, waiting for them");
                CastleBattleStatus.Set(character, CastleBattlePhase.Hunting, "waiting for the refresh");
                await Task.Delay(wait, cancellationToken);
            }
            if (!FlamedragonHunt.IsDue(character, DateTime.UtcNow)) return "";

            CastleBattleStatus.Set(character, CastleBattlePhase.Hunting);
            int sent = 0;
            var step = HuntStep.Sent;
            while (sent < MaxHuntSends && (step = await SendAtEscortAsync(sent == 0, instance, logger, cancellationToken)) == HuntStep.Sent)
                sent++;
            if (step != HuntStep.Sent) await CloseSearchPanelAsync(instance, logger, cancellationToken);
            FlamedragonHunt.MarkHunted(character, DateTime.UtcNow);
            logger.LogInfo($"[{character}] Flamedragon: sent {sent} marches at Escorts (stopped: {step})");
            return $", sent {sent} at Escorts ({step})";
        }

        /// <summary>
        /// (Search icon >) Dragonborn Escort, Lv. 1 > Search > the card's Attack > Deploy (the game's own troop pick). The panel
        /// often comes back by itself after a deploy (r_130008), so an open panel is where a send starts too.
        /// </summary>
        private async Task<HuntStep> SendAtEscortAsync(bool first, int instance, LogService logger, CancellationToken cancellationToken)
        {
            if (!await OpenSearchPanelAsync(instance, logger, cancellationToken)) return HuntStep.NoPanel;
            if (first)
            {
                // the panel keeps the last tile and level (Pyrocrystals Lv. 2 seen): Escort, then down to Lv. 1
                await ClickAsync(instance, logger, EscortTilePoint);
                await Task.Delay(700, cancellationToken);
                for (int i = 0; i < 3; i++)
                {
                    await ClickAsync(instance, logger, LevelMinusPoint);
                    await Task.Delay(400, cancellationToken);
                }
                await Task.Delay(500, cancellationToken);
            }
            var panel = await TakeScreenshotAsync(instance, logger);
            if (panel == null || CountTeal(panel, PanelSearchButtonArea) < SearchButtonMinTeal) return HuntStep.SearchGrey;

            var attack = await SearchEscortAsync(instance, logger, cancellationToken);
            if (attack == null) return HuntStep.NoTarget;   // "No suitable targets found near your City!": the panel stays open
            await ClickCenterInRectAsync(instance, logger, attack.Value);
            if (!await WaitForDeployScreenLaggyAsync(true, instance, logger, cancellationToken))
            {
                await SaveDebugScreenshotAsync(instance, logger, $"hunt-no-deploy-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "flamedragon"));
                return HuntStep.NoDeploy;
            }
            await ClickAsync(instance, logger, DeployPoint);
            if (await WaitForDeployScreenLaggyAsync(false, instance, logger, cancellationToken)) return HuntStep.Sent;

            // still open: no free march ("March Queue limit reached!"); the deploy screen's own back arrow, only while it is
            // still there (on the battlefield map that spot is the avatar)
            await SaveDebugScreenshotAsync(instance, logger, $"hunt-deploy-stayed-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "flamedragon"));
            if ((await MatchAsync(DeployButtonTemplate, DeployButtonArea, Threshold, instance, logger)).found)
                await ClickAsync(instance, logger, BackPoint);
            await Task.Delay(1500, cancellationToken);
            return HuntStep.QueueFull;
        }

        private const int SearchTries = 3;

        /// <summary>
        /// Search, then the Escort card's Attack. A miss searches again: 12:30:07 the search scrolled the map into a crowd of cities
        /// and no card opened within 5 s (the lag, or another march took the Escort). Null after <see cref="SearchTries"/> misses.
        /// </summary>
        private async Task<Rectangle?> SearchEscortAsync(int instance, LogService logger, CancellationToken cancellationToken)
        {
            for (int tryNo = 0; tryNo < SearchTries; tryNo++)
            {
                if (!await IsSearchPanelOpenAsync(instance, logger)) return null;
                await ClickAsync(instance, logger, PanelSearchPoint);
                Rectangle attack = default;
                if (await PollAsync(async () =>
                    {
                        var m = await MatchAsync(EscortAttackTemplate, EscortCardArea, Threshold, instance, logger);
                        attack = m.rect;
                        return m.found;
                    }, 12, cancellationToken))
                    return attack;
                logger.LogInfo($"Flamedragon: no Escort card after Search {tryNo + 1}/{SearchTries}");
                await SaveDebugScreenshotAsync(instance, logger, $"hunt-no-card-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "flamedragon"));
            }
            return null;
        }

        /// <summary>The deploy screen showing or closing, with twice the usual wait: the crowd makes the game lag</summary>
        private async Task<bool> WaitForDeployScreenLaggyAsync(bool shown, int instance, LogService logger, CancellationToken cancellationToken)
        {
            for (int look = 0; look < 2; look++)
                if (await WaitForDeployScreenAsync(shown, instance, logger, cancellationToken)) return true;
            return false;
        }

        private async Task<bool> IsSearchPanelOpenAsync(int instance, LogService logger) =>
            (await MatchAsync(EscortLabelTemplate, EscortLabelArea, Threshold, instance, logger)).found;

        /// <summary>The search panel, open already or through the search icon</summary>
        private async Task<bool> OpenSearchPanelAsync(int instance, LogService logger, CancellationToken cancellationToken)
        {
            if (await IsSearchPanelOpenAsync(instance, logger)) return true;
            var icon = await MatchAsync(BattleSearchTemplate, BattleSearchArea, BattleSearchThreshold, instance, logger);
            if (!icon.found)
            {
                logger.LogWarning("Flamedragon: no search icon on the battlefield");
                await SaveDebugScreenshotAsync(instance, logger, $"no-search-icon-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "flamedragon"));
                return false;
            }
            await ClickCenterInRectAsync(instance, logger, icon.rect);
            // the crowd lags the panel (both 15:00 UTC hunts: nothing seen within 4 s)
            if (await PollAsync(() => IsSearchPanelOpenAsync(instance, logger), 16, cancellationToken)) return true;
            logger.LogWarning("Flamedragon: the search icon did not open the search panel");
            await SaveDebugScreenshotAsync(instance, logger, $"no-search-panel-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "flamedragon"));
            // Asli 15:00 UTC: the tap opened War
            if (await IsOnWarAsync(instance, logger)) await ClickAsync(instance, logger, BackPoint);
            return false;
        }

        /// <summary>
        /// Closes the search panel, only while it is seen, with Android's back key (not calibrated yet: the by-hand close wasn't
        /// recorded). Never the top-left back spot: on the battlefield that is the avatar.
        /// </summary>
        private async Task CloseSearchPanelAsync(int instance, LogService logger, CancellationToken cancellationToken)
        {
            if (await IsSearchPanelOpenAsync(instance, logger))
            {
                var adb = await AdbConnectionManager.GetConnectionAsync(instance, logger, cancellationToken);
                if (adb != null) await adb.InputKeyEventAsync(AndroidBackKey, cancellationToken);
                await Task.Delay(1200, cancellationToken);
            }
        }

        private const int AndroidBackKey = 4;   // KeyEvent.KEYCODE_BACK

        #endregion
    }
}
