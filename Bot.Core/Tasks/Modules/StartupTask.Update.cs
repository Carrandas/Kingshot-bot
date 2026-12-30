using Bot.Core.ImageDetection;
using Bot.Core.LDPlayer;
using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Game updates (seen 2026-12-26, 1.14.27 > 1.15.23: the popup blocked eight cycles in a row).
    /// "Update: We have released a major new update!" > Update opens the game's Google Play page > Update there
    /// (264 MB, about a minute) > the game is started again > "Resource pack downloading..." > Download Now.
    /// </summary>
    public partial class StartupTask
    {
        private const string GamePackage = "com.run.tower.defense";

        private static readonly Rectangle GameUpdateArea = new Rectangle(200, 890, 320, 130);
        private static readonly Rectangle PlayUpdateArea = new Rectangle(360, 300, 360, 500);     // right half: Uninstall is the left button
        private static readonly Rectangle DownloadNowArea = new Rectangle(350, 700, 320, 260);    // right half: Enter Game is the left button
        internal const double UpdateButtonThreshold = 0.9;

        private static readonly TimeSpan PlayPageWait = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan InstallWait = TimeSpan.FromMinutes(10);
        private static readonly TimeSpan InstallPoll = TimeSpan.FromSeconds(5);

        /// <summary>What the startup timeout is extended by when an update is being installed</summary>
        public static readonly TimeSpan UpdateExtraTime = TimeSpan.FromMinutes(15);

        // Instances whose current startup began an update; TaskManager takes the mark to extend the startup timeout once
        private static readonly ConcurrentDictionary<int, bool> _updateStarted = new();

        /// <summary>True once after an update was started on the instance</summary>
        public static bool TakeUpdateStarted(int instanceNumber) => _updateStarted.TryRemove(instanceNumber, out _);

        internal static void MarkUpdateStarted(int instanceNumber) => _updateStarted[instanceNumber] = true;

        /// <summary>The Update button of the game's own "Update" popup, or null</summary>
        internal Rectangle? FindGameUpdate(byte[] screenshot, int instance, LogService logger) =>
            FindButton(screenshot, "game-update.png", GameUpdateArea, instance, logger);

        /// <summary>The Update button of the game's Google Play page, or null (also while it is installing)</summary>
        internal Rectangle? FindPlayUpdate(byte[] screenshot, int instance, LogService logger) =>
            FindButton(screenshot, "play-update.png", PlayUpdateArea, instance, logger);

        /// <summary>Download Now on the "Resource pack downloading..." popup, or null</summary>
        internal Rectangle? FindDownloadNow(byte[] screenshot, int instance, LogService logger) =>
            FindButton(screenshot, "download-now.png", DownloadNowArea, instance, logger);

        private Rectangle? FindButton(byte[] screenshot, string template, Rectangle area, int instance, LogService logger)
        {
            _templateMatcher ??= new UnifiedTemplateMatchingService(logger);
            var r = _templateMatcher.MatchTemplate(screenshot, Path.Combine(ImageTemplateFolder, template), instance,
                threshold: UpdateButtonThreshold, scales: new[] { 1.0 }, verboseLogging: false, searchArea: area);
            return r.found ? r.matchRect : null;
        }

        /// <summary>Taps Download Now when the resource popup shows. True when it was tapped.</summary>
        private async Task<bool> TapDownloadNowAsync(AccountSettings account, LogService logger, byte[] screenshot, CancellationToken cancellationToken)
        {
            if (FindDownloadNow(screenshot, account.InstanceNumber, logger) is not { } button) return false;
            logger.LogInfo($"[{account.AccountName}] New game resources: tapping Download Now");
            await ClickCenterInRectAsync(account.InstanceNumber, logger, button);
            await Task.Delay(2000, cancellationToken);
            return true;
        }

        /// <summary>
        /// Installs the game update when its popup shows, and starts the game again. Tried once per startup: a second
        /// popup means the Play Store had nothing newer. True when the screen was handled (look again).
        /// </summary>
        private async Task<bool> HandleGameUpdateAsync(
            AccountSettings account, LogService logger, byte[] screenshot, PostLoadState state, IUserNotificationService? userNotifications, CancellationToken cancellationToken)
        {
            if (await TapDownloadNowAsync(account, logger, screenshot, cancellationToken))
            {
                state.StartTime = DateTime.UtcNow;
                return true;
            }
            if (state.UpdateTried || FindGameUpdate(screenshot, account.InstanceNumber, logger) is not { } button) return false;

            state.UpdateTried = true;
            MarkUpdateStarted(account.InstanceNumber);
            UpdatePhaseStatus(account.InstanceNumber, account.AccountName, "Updating the game");
            logger.LogWarning($"[{account.AccountName}] Kingshot needs an update, installing it from the Play Store");
            userNotifications?.ShowWarning($"{account.AccountName}: Kingshot needs an update, installing it");

            if (!await InstallUpdateAsync(account, logger, button, cancellationToken))
            {
                userNotifications?.ShowWarning($"{account.AccountName}: the Kingshot update did not install, please update it in the Play Store");
                return false;
            }

            userNotifications?.ShowSuccess($"{account.AccountName}: Kingshot updated");
            await FindAndClickKingshotApp(account, logger, cancellationToken, userNotifications);
            await WaitForLoadingToCompleteInternal(account, logger, cancellationToken);
            state.StartTime = DateTime.UtcNow; // a fresh start of the game: the post-load sequence gets its full time again
            return true;
        }

        /// <summary>The popup's Update > the Play page's Update > wait until the installed version changed</summary>
        private async Task<bool> InstallUpdateAsync(AccountSettings account, LogService logger, Rectangle popupButton, CancellationToken cancellationToken)
        {
            int instance = account.InstanceNumber;
            if (await GetCachedADBController(instance, logger, cancellationToken) is not AdbControllerV2 adb) return false;
            var before = await adb.GetAppVersionAsync(GamePackage, cancellationToken);
            if (before == null)
            {
                logger.LogWarning($"[{account.AccountName}] Could not read the installed Kingshot version, not updating");
                return false;
            }

            await ClickCenterInRectAsync(instance, logger, popupButton);
            if (!await TapPlayUpdateAsync(account, logger, cancellationToken))
            {
                logger.LogWarning($"[{account.AccountName}] No Update button on the Play Store page");
                await SaveUpdateShotAsync(instance, logger, "play-no-update");
                return false;
            }

            var deadline = DateTime.UtcNow + InstallWait;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(InstallPoll, cancellationToken);
                // no version while the package is being replaced
                var now = await adb.GetAppVersionAsync(GamePackage, cancellationToken);
                if (now != null && now != before)
                {
                    logger.LogInfo($"[{account.AccountName}] Kingshot updated: {before} > {now}");
                    await Task.Delay(2000, cancellationToken);
                    return true;
                }
            }

            logger.LogWarning($"[{account.AccountName}] Kingshot is still {before} after {InstallWait.TotalMinutes:F0} minutes");
            await SaveUpdateShotAsync(instance, logger, "install-timeout");
            return false;
        }

        private async Task<bool> TapPlayUpdateAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken)
        {
            var deadline = DateTime.UtcNow + PlayPageWait;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(2000, cancellationToken);
                var screenshot = await TakeScreenshotAsync(account.InstanceNumber, logger);
                if (screenshot != null && FindPlayUpdate(screenshot, account.InstanceNumber, logger) is { } button)
                {
                    logger.LogInfo($"[{account.AccountName}] Play Store: tapping Update");
                    return await ClickCenterInRectAsync(account.InstanceNumber, logger, button);
                }
            }
            return false;
        }

        private Task SaveUpdateShotAsync(int instance, LogService logger, string what) =>
            SaveDebugScreenshotAsync(instance, logger, $"{what}-{DateTime.Now:yyyyMMdd-HHmmss}.png", Path.Combine("screenshots", "startup"));
    }
}
