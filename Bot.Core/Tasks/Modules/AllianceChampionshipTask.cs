using Bot.Core.Exceptions;
using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Utils;
using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Alliance Championship (Events > its own tab): register the character's troops in the middle lane, 40% infantry /
    /// 20% cavalry / 40% archers. Registration runs Monday and Tuesday (UTC); the deployment is a snapshot of the troops'
    /// power when it is sent, so the Bear Hunt mode runs this after a Monday/Tuesday bear, while the bear prep's pet
    /// buffs are on (<see cref="BearHuntSettings.JoinAllianceChampionship"/>). Never run by the cycle.
    /// Not registered: Register > Team Deployment, the Middle Lane card (a tap toggles it; selected, Dispatch shows over
    /// the troops) > Dispatch > deploy screen > Balance > Deploy. Registered: the page says "(Already registered)" and
    /// the button is Troops; the lane button is Update Troops, and the deploy screen is back at 33/33/33, so the ratio is
    /// typed again. Done when the card reads "Middle Lane(Mine)". Repeatable: each run replaces the deployment.
    /// Never taps "No registrations", Team, View Deployment or the Balance popup's "All future deployments" box.
    /// Calibrated 2026-12-07.
    /// </summary>
    public class AllianceChampionshipTask : BaseTaskWithCommonPatterns
    {
        public override TaskType TaskType => TaskType.AllianceChampionship;
        public override string Name => "Alliance Championship";

        internal const string TabTemplate = "tab.png";                    // the tab's icon (unselected 1.00, selected 0.73, other tabs <= 0.24)
        internal const string TitleTemplate = "title.png";                // "Alliance Championship" on the page: 1.00 there, <= 0.38 elsewhere
        internal const string RegisterTemplate = "register.png";          // 1.00, <= 0.57 elsewhere
        internal const string TroopsTemplate = "troops.png";              // registered: 1.00, <= 0.56 elsewhere
        internal const string DispatchTemplate = "dispatch.png";          // lane selected, not registered: 1.00, <= 0.58 elsewhere
        internal const string UpdateTroopsTemplate = "update-troops.png"; // lane selected, registered: 1.00, <= 0.39 elsewhere
        internal const string WelcomeTemplate = "welcome-exit.png";       // first Register: "Welcome!" popup's "Tap anywhere to exit": 1.00, <= 0.55 elsewhere
        internal const string MineTemplate = "middle-lane-mine.png";      // "Middle Lane(Mine)": 0.99-1.00, <= 0.45 elsewhere
        private static readonly string DeployButtonTemplate = Path.Combine("mystictrial", "deploy-button.png");   // 1.00 on the deploy screen, <= 0.57 elsewhere

        internal static readonly Rectangle TitleArea = new(80, 220, 560, 100);
        internal static readonly Rectangle PageButtonArea = new(180, 1140, 360, 110);
        internal static readonly Rectangle LaneButtonArea = new(340, 680, 180, 140);
        internal static readonly Rectangle WelcomeArea = new(180, 1100, 360, 110);
        internal static readonly Rectangle MineArea = new(240, 860, 150, 80);
        private static readonly Rectangle DeployButtonArea = new(400, 1170, 300, 90);
        private static readonly Point MiddleLaneCard = new(360, 960);
        private static readonly Point BackPoint = new(48, 40);

        internal const double Threshold = 0.80;
        private const int Infantry = 40, Cavalry = 20, Archer = 40;

        protected override async Task<TaskExecutionDetails> ExecuteTaskLogicAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken, bool isReRun = false, IUserNotificationService? userNotifications = null)
        {
            if (!RunByHand.Value) return TaskExecutionDetails.SkippedBecause("Runs after a Monday/Tuesday Bear Hunt");
            try
            {
                int instance = account.InstanceNumber;
                var locator = new LocatorService(logger, account, TaskType);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                var result = await RegisterAsync(instance, logger, cancellationToken);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                logger.LogInfo($"[{account.AccountName}] Alliance Championship: {result.Message}");
                return result;
            }
            catch (OperationCanceledException)
            {
                return TaskExecutionDetails.Failed("Task was cancelled");
            }
            catch (Exception ex) when (ex is not BotLostException)
            {
                logger.LogError($"[{account.AccountName}] Error in Alliance Championship: {ex.Message}");
                return TaskExecutionDetails.Failed(ex.Message);
            }
        }

        private async Task<TaskExecutionDetails> RegisterAsync(int instance, LogService logger, CancellationToken ct)
        {
            if (!await OpenEventsScreenAsync(instance, logger, ct)) return TaskExecutionDetails.Failed("Events screen did not open");
            if (!await OpenEventsTabAsync(TabTemplate, Threshold, () => IsOnPageAsync(instance, logger), instance, logger, ct))
                return TaskExecutionDetails.SkippedBecause("Alliance Championship not on the Events screen");

            var (button, registered) = await FindPageButtonAsync(instance, logger, ct);
            if (button == null) return TaskExecutionDetails.SkippedBecause("Registration closed (no Register or Troops button)");
            if (!await LeavePageAsync(button.Value, instance, logger, ct)) return TaskExecutionDetails.Failed("Register / Troops did not open Team Deployment");

            if (!await OpenDeployScreenAsync(instance, logger, ct)) return TaskExecutionDetails.Failed("Middle lane's Dispatch / Update Troops did not open the deploy screen");
            if (!await SetTroopRatioAsync(Infantry, Cavalry, Archer, instance, logger, ct)) return TaskExecutionDetails.Failed("Could not set the troop ratio");

            var deploy = await MatchAsync(DeployButtonTemplate, DeployButtonArea, Threshold, instance, logger);
            if (!deploy.found) return TaskExecutionDetails.Failed("Deploy button not found");
            await ClickCenterInRectAsync(instance, logger, deploy.rect);
            bool mine = await WaitForAsync(() => HasAsync(MineTemplate, MineArea, instance, logger), TimeSpan.FromSeconds(6), TimeSpan.FromMilliseconds(500), ct);
            await ClickAsync(instance, logger, BackPoint);
            await Task.Delay(1500, ct);
            if (!mine) return TaskExecutionDetails.Failed("Deployed, but the middle lane does not show (Mine)");
            return TaskExecutionDetails.Succeeded($"{(registered ? "troops updated" : "registered")}: middle lane, {Infantry}/{Cavalry}/{Archer}");
        }

        private Task<bool> IsOnPageAsync(int instance, LogService logger) => HasAsync(TitleTemplate, TitleArea, instance, logger);

        private async Task<bool> HasAsync(string template, Rectangle area, int instance, LogService logger) =>
            (await MatchAsync(template, area, Threshold, instance, logger)).found;

        /// <summary>The page's Register (not registered) or Troops (registered) button; null when neither shows</summary>
        private async Task<(Rectangle? Button, bool Registered)> FindPageButtonAsync(int instance, LogService logger, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0) await Task.Delay(1000, ct);
                var register = await MatchAsync(RegisterTemplate, PageButtonArea, Threshold, instance, logger);
                if (register.found) return (register.rect, false);
                var troops = await MatchAsync(TroopsTemplate, PageButtonArea, Threshold, instance, logger);
                if (troops.found) return (troops.rect, true);
            }
            return (null, false);
        }

        /// <summary>
        /// Taps Register / Troops until the event page is gone: the first tap after opening the tab was lost while the
        /// page's guide hand still played (Asli, 2026-12-07), and a character's first Register opens a "Welcome!" popup
        /// instead (llsa, 2026-12-07), closed by a tap before tapping Register again
        /// </summary>
        private async Task<bool> LeavePageAsync(Rectangle button, int instance, LogService logger, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                await ClickCenterInRectAsync(instance, logger, button);
                bool left = await WaitForAsync(async () => !await IsOnPageAsync(instance, logger), TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(500), ct);
                await Task.Delay(1000, ct);   // the popup fades in
                var welcome = await MatchAsync(WelcomeTemplate, WelcomeArea, Threshold, instance, logger);
                if (welcome.found)
                {
                    logger.LogInfo($"{Name}: Welcome popup, closing it");
                    await ClickCenterInRectAsync(instance, logger, welcome.rect);
                    await Task.Delay(1500, ct);
                    continue;
                }
                if (left) return true;
                logger.LogInfo($"{Name}: still on the event page, tapping the button again");
            }
            return false;
        }

        /// <summary>Team Deployment: Dispatch / Update Troops over the middle lane (the card is tapped when it isn't selected) > the deploy screen</summary>
        private async Task<bool> OpenDeployScreenAsync(int instance, LogService logger, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var button = Rectangle.Empty;
                bool shown = await WaitForAsync(async () =>
                {
                    button = await FindLaneButtonAsync(instance, logger);
                    return !button.IsEmpty;
                }, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(500), ct);
                if (!shown)
                {
                    await ClickAsync(instance, logger, MiddleLaneCard);   // toggles the lane: only while its buttons are hidden (a first visit's "Tap on troops" tooltip takes one tap)
                    await Task.Delay(1500, ct);
                    continue;
                }
                await ClickCenterInRectAsync(instance, logger, button);
                if (await WaitForAsync(() => HasAsync(DeployButtonTemplate, DeployButtonArea, instance, logger), TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(500), ct))
                    return true;
            }
            return false;
        }

        private async Task<Rectangle> FindLaneButtonAsync(int instance, LogService logger)
        {
            var dispatch = await MatchAsync(DispatchTemplate, LaneButtonArea, Threshold, instance, logger);
            if (dispatch.found) return dispatch.rect;
            var update = await MatchAsync(UpdateTroopsTemplate, LaneButtonArea, Threshold, instance, logger);
            return update.found ? update.rect : Rectangle.Empty;
        }

        /// <summary>Screenshot tests: which page button / lane button / state the task sees</summary>
        internal string ReadScreen(byte[] shot, int instance, LogService logger)
        {
            if (MatchScreenshot(shot, RegisterTemplate, PageButtonArea, Threshold, instance, logger).found) return "Register";
            if (MatchScreenshot(shot, TroopsTemplate, PageButtonArea, Threshold, instance, logger).found) return "Troops";
            if (MatchScreenshot(shot, DispatchTemplate, LaneButtonArea, Threshold, instance, logger).found) return "Dispatch";
            if (MatchScreenshot(shot, UpdateTroopsTemplate, LaneButtonArea, Threshold, instance, logger).found) return "UpdateTroops";
            if (MatchScreenshot(shot, MineTemplate, MineArea, Threshold, instance, logger).found) return "Mine";
            if (MatchScreenshot(shot, WelcomeTemplate, WelcomeArea, Threshold, instance, logger).found) return "Welcome";
            return "None";
        }

        internal bool IsOnPage(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, TitleTemplate, TitleArea, Threshold, instance, logger).found;

        internal bool HasTab(byte[] shot, int instance, LogService logger) =>
            MatchScreenshot(shot, TabTemplate, EventsTabStripArea, Threshold, instance, logger).found;
    }
}
