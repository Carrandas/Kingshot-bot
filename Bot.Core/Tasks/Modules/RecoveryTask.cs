using Bot.Core.Models;
using Bot.Core.Logging;
using Bot.Core.LDPlayer;
using Bot.Core.Services;
using System.Threading.Tasks;
using System.Threading;
using System;
using Bot.Core.Utils;
using Bot.Core.ImageDetection;
using Bot.Core.Config;
using System.IO;
using System.Collections.Generic;
using System.Drawing;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Linq;

namespace Bot.Core.Tasks.Modules
{
    public class RecoveryTask : BaseTaskWithCommonPatterns
    {
        public override TaskType TaskType => TaskType.Recovery;
        public override string Name => "Recovery Mode";
        protected override string GetImageFolderName() => "recovery";
        
        private new readonly UnifiedTemplateMatchingService _templateMatcher;
        private TaskType? _lastFailedTaskType;


        public RecoveryTask()
        {
            _templateMatcher = new UnifiedTemplateMatchingService(new LogService());
        }

        public void SetLastFailedTask(TaskType taskType)
        {
            _lastFailedTaskType = taskType;
        }

        private static readonly Dictionary<TaskType, string> FriendlyTaskNames = new()
        {
            [TaskType.AutoHunt] = "Auto Hunt",
            [TaskType.AutoHeal] = "Auto Heal",
            [TaskType.Farming] = "Farming",
            [TaskType.AutoAllianceHelp] = "Alliance Help",
            [TaskType.ClaimMail] = "Claim Mail",
            [TaskType.ConquestCollect] = "Conquest Collect",
            [TaskType.TroopTraining] = "Troop Training",
            [TaskType.ChangeAccount] = "Change Account",
            [TaskType.AutoBuild] = "Auto Build",
            [TaskType.Startup] = "Startup",
            [TaskType.Recovery] = "Recovery",
            [TaskType.AutoShield] = "Auto Shield",
            [TaskType.CollectVip] = "Collect VIP",
            [TaskType.ClaimMissions] = "Claim Missions",
            [TaskType.CollectRewards] = "Collect Store Rewards",
            [TaskType.CollectBank] = "Collect Bank",
            [TaskType.VoyageOfLight] = "Voyage of Light",
            [TaskType.GovernorDuel] = "Governor Duel",
            [TaskType.ChampionsWay] = "Champion's Way",
            [TaskType.CesaresFury] = "Cesares Fury",
            [TaskType.AlchemyJunction] = "Alchemy Junction",
            [TaskType.CollectOnlineRewards] = "Collect Online Rewards",
            [TaskType.PetAdventure] = "Pet Adventure",
            [TaskType.Journey] = "Journey",
            [TaskType.PetSkill] = "Pet Skill",
            [TaskType.MysticTrial] = "Mystic Trial",
            [TaskType.Arena] = "Arena",
            [TaskType.AutoJoinRally] = "Auto Join Rally",
            [TaskType.CastleBattle] = "Castle Battle",
            [TaskType.BearHunt] = "Read events",
            [TaskType.VikingVengeance] = "Viking Vengeance",
            [TaskType.AllianceChampionship] = "Alliance Championship",
            [TaskType.TerrorRally] = "Terror Rally",
            [TaskType.Fishing] = "Fishing",
            [TaskType.BuccaneerBounty] = "Buccaneer Bounty",
            [TaskType.EternitysReach] = "Eternity's Reach",
            [TaskType.BlizzardBrawl] = "Blizzard Brawl",
            [TaskType.TruegoldCrucible] = "Truegold Crucible",
            [TaskType.AllianceTriumph] = "Alliance Triumph",
            [TaskType.WaterEssence] = "Water Essence",
            [TaskType.NomadicMerchant] = "Nomadic Merchant",
            [TaskType.AllianceChests] = "Alliance Chests",
            [TaskType.SuggestionBox] = "Suggestion Box",
            [TaskType.AllianceMobilization] = "Alliance Mobilization",
        };

        private static string GetUserFriendlyTaskName(TaskType taskType)
        {
            return FriendlyTaskNames.TryGetValue(taskType, out var name) ? name : taskType.ToString();
        }

        private static readonly ConcurrentDictionary<int, SemaphoreSlim> _recoveryLocks = new();

        private static SemaphoreSlim GetRecoveryLock(int instanceNumber)
        {
            return _recoveryLocks.GetOrAdd(instanceNumber, _ => new SemaphoreSlim(1, 1));
        }

        public override async Task<bool> CanExecuteAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken = default)
        {
            try
            {
                var ldConsolePath = LDPlayerHelper.GetLDPlayerConsolePath();
                var dnConsolePath = LDPlayerHelper.GetDNPlayerConsolePath();
                var instanceManager = new InstanceManager(ldConsolePath, dnConsolePath, logger);

                var isRunning = await instanceManager.IsInstanceRunningAsync(account.InstanceNumber, cancellationToken);
                if (!isRunning)
                {
                    logger.LogError($"[{account.AccountName}] Instance {account.InstanceNumber} is not running");
                    return true; // We can still execute recovery even if instance is not running
                }

                logger.LogInfo($"[{account.AccountName}] ✅ Recovery task can execute - instance {account.InstanceNumber} is running");
                return true;
            }
            catch (Exception ex)
            {
                logger.LogError($"[{account.AccountName}] Error checking if recovery task can execute: {ex.Message}");
                return true; // Allow recovery attempt even if check fails
            }
        }

        protected override Task OnInitializeAsync(LogService logger, CancellationToken cancellationToken)
        {
            logger.LogInfo("Recovery task initialized");
            return Task.CompletedTask;
        }

        private async Task<bool> TryEnhancedRecoveryAsync(
            AccountSettings account,
            LogService logger,
            CancellationToken cancellationToken,
            IUserNotificationService? userNotifications = null)
        {
            logger.LogInfo($"[{account.AccountName}] Starting enhanced recovery process...");

            var baseDir = AppContext.BaseDirectory;
            var locatorFolder = Path.Combine(baseDir, "templates", "images", "locator");
            var autohuntFolder = Path.Combine(baseDir, "templates", "images", "autohunt");

            // Define image paths
            var adClosePath = Path.Combine(baseDir, "templates", "images", "startup", "ad-close.png");
            var adClose2Path = Path.Combine(baseDir, "templates", "images", "startup", "ad-close2.png");
            var backArrowPath = Path.Combine(autohuntFolder, "back-arrow.png");
            var baseViewPath = Path.Combine(locatorFolder, "base-view.png");
            var mapViewPath = Path.Combine(locatorFolder, "map-view.png");

            // Verify all required images exist
            var requiredImages = new Dictionary<string, string>
            {
                { "ad-close.png", adClosePath },
                { "ad-close2.png", adClose2Path },
                { "back-arrow.png", backArrowPath },
                { "base-view.png", baseViewPath },
                { "map-view.png", mapViewPath }
            };

            var missingImage = requiredImages.FirstOrDefault(image => !File.Exists(image.Value));
            if (missingImage.Key != null)
            {
                logger.LogError($"[{account.AccountName}] Required image not found: {missingImage.Key}");
                return false;
            }

            var images = new RecoveryImages(adClosePath, adClose2Path, backArrowPath, baseViewPath, mapViewPath);

            const int MAX_RECOVERY_ATTEMPTS = 4;
            for (int attempt = 1; attempt <= MAX_RECOVERY_ATTEMPTS; attempt++)
            {
                logger.LogInfo($"[{account.AccountName}] Enhanced recovery attempt {attempt}/{MAX_RECOVERY_ATTEMPTS}");

                var outcome = await TryRecoveryAttemptAsync(account, logger, cancellationToken, userNotifications, images, attempt);
                if (outcome.HasValue) return outcome.Value;
            }

            logger.LogInfo($"[{account.AccountName}] Enhanced recovery failed after {MAX_RECOVERY_ATTEMPTS} attempts, falling back to instance restart");
            return false;
        }

        private const float ViewThreshold = 0.7f;   // same as LocatorService's base/map view check

        private sealed record RecoveryImages(string AdClose, string AdClose2, string BackArrow, string BaseView, string MapView);

        /// <summary>One recovery attempt. True: recovered, false: give up on the enhanced recovery, null: try again.</summary>
        private async Task<bool?> TryRecoveryAttemptAsync(
            AccountSettings account, LogService logger, CancellationToken cancellationToken,
            IUserNotificationService? userNotifications, RecoveryImages images, int attempt)
        {
            try
            {
                // Take a screenshot
                var adbController = await AdbMigrationHelper.GetConnectionAsync(account.InstanceNumber, logger, cancellationToken);
                if (adbController == null) return false;

                var screenshot = await AdbMigrationHelper.TakeScreenshotAsync(adbController, logger, cancellationToken);
                if (IsMissing(screenshot))
                {
                    logger.LogError($"[{account.AccountName}] Failed to capture screenshot");
                    return null;
                }

                if (await ClickNavigationElementsAsync(account, logger, cancellationToken, adbController, screenshot, images))
                {
                    await Task.Delay(500, cancellationToken); // Wait 0.5s after clicking
                }

                // Check for map views
                screenshot = await AdbMigrationHelper.TakeScreenshotAsync(adbController, logger, cancellationToken);
                if (IsMissing(screenshot)) return null;

                // The locator's 0.7: at 0.6 an unknown screen (base 0.60 on 2026-11-19) counted as recovered here while the
                // locator still saw no view, so the failed task restarted on the same screen every 30 s instead of the game
                var (foundBase, _, baseConfidence) = _templateMatcher.MatchTemplate(screenshot, images.BaseView, account.InstanceNumber, ViewThreshold);
                var (foundMap, _, mapConfidence) = _templateMatcher.MatchTemplate(screenshot, images.MapView, account.InstanceNumber, ViewThreshold);

                if (foundBase || foundMap)
                {
                    var viewName = foundBase ? "base" : "map";
                    logger.LogInfo($"[{account.AccountName}] ✅ Successfully recovered! Found {viewName} view");
                    userNotifications?.ShowSuccess($"Navigation recovered! Found {viewName} view");

                    await RestartFailedTaskAsync(account, logger, cancellationToken, userNotifications);
                    return true;
                }

                logger.LogInfo($"[{account.AccountName}] Maps not found yet (base {baseConfidence:F2}, map {mapConfidence:F2}), continuing recovery loop...");
            }
            catch (Exception ex)
            {
                logger.LogError($"[{account.AccountName}] Error during enhanced recovery attempt {attempt}: {ex.Message}");
            }
            return null;
        }

        private static bool IsMissing(byte[]? screenshot) => screenshot == null || screenshot.Length == 0;

        /// <summary>Taps every ad close button and back arrow found on the screenshot. True when something was tapped.</summary>
        private async Task<bool> ClickNavigationElementsAsync(
            AccountSettings account, LogService logger, CancellationToken cancellationToken, object adbController, byte[] screenshot, RecoveryImages images)
        {
            // Check for all navigation elements simultaneously. 0.8: these are blind taps on an unknown screen,
            // at 0.6 the X template matched random spots (0.61) next to gem-cost buttons
            bool clickedSomething = false;
            foreach (var (name, path) in new[] { ("ad-close.png", images.AdClose), ("ad-close2.png", images.AdClose2), ("back-arrow.png", images.BackArrow) })
            {
                var (found, rect, confidence) = _templateMatcher.MatchTemplate(screenshot, path, account.InstanceNumber, 0.8f);
                if (!found) continue;

                logger.LogInfo($"[{account.AccountName}] Found {name} (confidence: {confidence:F3}), clicking...");
                await AdbMigrationHelper.TapAsync(adbController, rect.GetCenter().X, rect.GetCenter().Y, logger, cancellationToken);
                clickedSomething = true;
            }
            return clickedSomething;
        }

        /// <summary>If we have a last failed task, restart it</summary>
        private async Task RestartFailedTaskAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken, IUserNotificationService? userNotifications)
        {
            if (!_lastFailedTaskType.HasValue)
            {
                return;
            }

            var taskName = GetUserFriendlyTaskName(_lastFailedTaskType.Value);
            logger.LogInfo($"[{account.AccountName}] Restarting failed {taskName} task...");
            userNotifications?.ShowStatus($"Restarting {taskName} task...", NotificationType.Info);
            var taskInstance = TaskFactory.CreateTask(_lastFailedTaskType.Value);
            if (taskInstance != null)
            {
                await taskInstance.InitializeAsync(logger, cancellationToken);
                await taskInstance.ExecuteAsync(account, logger, cancellationToken, false, userNotifications);
            }
        }

        private (string triggerInfo, string warningMessage) DescribeTrigger()
        {
            if (!_lastFailedTaskType.HasValue)
            {
                return ("Recovery triggered by unknown task", "Bot appears to be lost, attempting recovery...");
            }

            var taskName = GetUserFriendlyTaskName(_lastFailedTaskType.Value);
            return ($"Recovery triggered by {taskName} task", $"Bot lost during {taskName} task, attempting recovery...");
        }

        private static async Task<TaskExecutionDetails> RestartInstanceAsync(
            AccountSettings account, LogService logger, CancellationToken cancellationToken, IUserNotificationService? userNotifications)
        {
            userNotifications?.ShowWarning("Navigation recovery failed, restarting emulator...", "This may take a few minutes");

            var ldConsolePath = LDPlayerHelper.GetLDPlayerConsolePath();
            var dnConsolePath = LDPlayerHelper.GetDNPlayerConsolePath();
            var instanceManager = new InstanceManager(ldConsolePath, dnConsolePath, logger);

            if (!await StopAndStartInstanceAsync(account, logger, cancellationToken, userNotifications, instanceManager))
            {
                return TaskExecutionDetails.Failed("Failed to start instance");
            }

            // Step 3: Wait for instance to be fully booted (with timeout protection for parallel instances)
            userNotifications?.ShowStatus("Waiting for emulator to fully boot...", NotificationType.Info);
            logger.LogInfo($"[{account.AccountName}] Waiting for instance to be fully booted...");
            await Task.Delay(20000, cancellationToken); // Wait for instance to fully boot

            // Note: We maintain semaphore ownership during recovery to ensure this instance
            // slot is not accidentally given to another account during the restart process

            // Step 4: Run startup task
            userNotifications?.ShowStatus("Initializing game after restart...", NotificationType.Info);
            logger.LogInfo($"[{account.AccountName}] Running startup task...");
            var startupTask = new StartupTask();
            await startupTask.InitializeAsync(logger, cancellationToken);
            var startupResult = await startupTask.ExecuteAsync(account, logger, cancellationToken, false, userNotifications);
            if (!startupResult.Success)
            {
                logger.LogError($"[{account.AccountName}] Startup task failed after recovery");
                userNotifications?.ShowError("Game initialization failed after restart", false, "The bot may need manual intervention");
                return TaskExecutionDetails.Failed("Startup task failed after recovery");
            }

            logger.LogInfo($"[{account.AccountName}] ✅ Instance {account.InstanceNumber} confirmed fully booted and responsive after recovery");
            userNotifications?.ShowSuccess("Emulator successfully restarted and ready!");
            return TaskExecutionDetails.Succeeded();
        }

        /// <summary>Steps 1 and 2: stops the instance and starts it again. False when it did not start.</summary>
        private static async Task<bool> StopAndStartInstanceAsync(
            AccountSettings account, LogService logger, CancellationToken cancellationToken, IUserNotificationService? userNotifications, InstanceManager instanceManager)
        {
            // Step 1: Stop the instance
            userNotifications?.ShowStatus("Stopping emulator instance...", NotificationType.Info);
            logger.LogInfo($"[{account.AccountName}] Stopping instance {account.InstanceNumber}...");
            await instanceManager.StopInstanceAsync(account.InstanceNumber, cancellationToken);
            await Task.Delay(5000, cancellationToken); // Wait for instance to fully stop

            // Step 2: Start the instance
            userNotifications?.ShowStatus("Starting emulator instance...", NotificationType.Info);
            logger.LogInfo($"[{account.AccountName}] Starting instance {account.InstanceNumber}...");
            var success = await instanceManager.StartInstanceAsync(account.InstanceNumber, cancellationToken);
            if (!success)
            {
                logger.LogError($"[{account.AccountName}] Failed to start instance {account.InstanceNumber}");
                userNotifications?.ShowError("Failed to restart emulator instance", false, "Check if LDPlayer is properly installed");
            }
            return success;
        }

        protected override async Task<TaskExecutionDetails> ExecuteTaskLogicAsync(
            AccountSettings account,
            LogService logger,
            CancellationToken cancellationToken,
            bool isReRun = false,
            IUserNotificationService? userNotifications = null)
        {
            try
            {
                // Log which task caused the recovery with detailed information
                var (triggerInfo, warningMessage) = DescribeTrigger();

                logger.LogInfo($"[{account.AccountName}] 🚀 {triggerInfo} - starting recovery process for instance {account.InstanceNumber}...");

                // Show GUI notification including the task that caused recovery
                userNotifications?.ShowWarning(warningMessage, "The bot will try to navigate back to a known state");
                
                // Acquire recovery lock to prevent other instances from starting
                if (!await GetRecoveryLock(account.InstanceNumber).WaitAsync(TimeSpan.FromSeconds(5), cancellationToken))
                {
                    logger.LogError($"[{account.AccountName}] Could not acquire recovery lock - another recovery may be in progress");
                    userNotifications?.ShowError("Recovery failed: Another recovery already in progress", true);
                    return TaskExecutionDetails.Failed("Could not acquire recovery lock");
                }

                try
                {
                    // Try enhanced recovery first
                    userNotifications?.ShowStatus("Attempting to recover bot navigation...", NotificationType.Info);
                    if (await TryEnhancedRecoveryAsync(account, logger, cancellationToken, userNotifications))
                    {
                        userNotifications?.ShowSuccess("Bot successfully recovered and back on track!");
                        return TaskExecutionDetails.Succeeded();
                    }

                    // If enhanced recovery fails, proceed with full instance restart
                    return await RestartInstanceAsync(account, logger, cancellationToken, userNotifications);
                }
                finally
                {
                    GetRecoveryLock(account.InstanceNumber).Release();
                }
            }
            catch (Exception ex)
            {
                logger.LogError($"[{account.AccountName}] 💥 Error during recovery: {ex.Message}");
                logger.LogError($"[{account.AccountName}] Stack trace: {ex.StackTrace}");
                userNotifications?.ShowError("Recovery process failed with an error", false, "Check logs for details or try manual restart");
                return TaskExecutionDetails.Failed($"Error during recovery: {ex.Message}");
            }
        }

    }

    // Helper class to create task instances
    public static class TaskFactory
    {
        private static readonly IConfigurationManager _configManager = ConfigurationManager.Instance;

        private static readonly Dictionary<TaskType, Func<LogService, BaseTaskWithCommonPatterns>> Factories = new()
        {
            [TaskType.AutoHunt] = _ => new AutoHuntTask(),
            [TaskType.AutoHeal] = logger => new AutoHealTask(logger),
            [TaskType.Farming] = _ => new FarmingTask(),
            [TaskType.AutoAllianceHelp] = _ => new AllianceHelpTask(),
            [TaskType.ClaimMail] = _ => new ClaimMailTask(),
            [TaskType.ConquestCollect] = _ => new ConquestCollectTask(),
            [TaskType.TroopTraining] = _ => new TroopTrainingTask(),
            [TaskType.ChangeAccount] = _ => new ChangeAccountTask(),
            [TaskType.AutoBuild] = _ => new AutoBuildTask(),
            [TaskType.Startup] = _ => new StartupTask(),
            [TaskType.Recovery] = _ => new RecoveryTask(),
            [TaskType.AutoShield] = _ => new AutoShieldTask(_configManager),
        };

        public static BaseTaskWithCommonPatterns? CreateTask(TaskType taskType)
        {
            var logger = new LogService(); // Create a new logger for each task
            return Factories.TryGetValue(taskType, out var factory) ? factory(logger) : null;
        }
    }
} 