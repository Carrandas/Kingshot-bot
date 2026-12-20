using System.ComponentModel;
using System.Runtime.CompilerServices;
using Bot.Core.LDPlayer;
using Bot.Core.Logging;
using Bot.Core.Config;
using Bot.Core.Models;
using Bot.Core.Tasks;
using Bot.Core.Services;
using Bot.Core.Utils;
using System.Linq;
using System.Windows.Input;
using System;
using System.Threading;
using Microsoft.Extensions.DependencyInjection;
using System.IO;

namespace Bot.GUI.ViewModels
{
    public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
    {
        // Singleton instance to prevent multiple service initializations
        private static MainViewModel? _instance;
        private static readonly object _lock = new object();
        
        public InstanceViewModel InstanceVM { get; }
        public ConfigViewModel ConfigVM { get; }

        private string _currentLogMessage = string.Empty;
        public string CurrentLogMessage
        {
            get => _currentLogMessage;
            set { 
                _currentLogMessage = value; 
                OnPropertyChanged(); 
            }
        }

        public ICommand StopCommand { get; }
        public ICommand LaunchBotCommand { get; }
        public ICommand PauseResumeCommand { get; }
        
        private bool _isBotPaused = false;
        public bool IsBotPaused
        {
            get => _isBotPaused;
            set { 
                _isBotPaused = value; 
                OnPropertyChanged(); 
                OnPropertyChanged(nameof(PauseResumeButtonText));
            }
        }
        
        public string PauseResumeButtonText => _isBotPaused ? "▶  Resume" : "⏸  Pause";
        
        // Check if bot is running from either cycle management or individual instances
        public bool IsBotRunning 
        { 
            get 
            { 
                lock (_individualInstanceLock)
                {
                    return _cycleService.IsRunning || _hasRunningIndividualInstances;
                }
            } 
        }

        private readonly InstanceManager _instanceManager;
        private readonly GuiLogService _logger;
        private readonly TaskManager _taskManager;
        private readonly CycleManagementService _cycleService;
        private readonly ExclusiveModeRunner _modes;
        private readonly IUserNotificationService _userNotifications;
        private BotConfig? _currentConfig;
        private CancellationTokenSource _botCancellationTokenSource;
        private bool _isStoppingEverything = false;
        
        // Track individual instance execution state
        private volatile bool _hasRunningIndividualInstances = false;
        private bool _autoLaunchDone; // the --launch argument fires only once per app start
        private readonly object _individualInstanceLock = new object();

        public static MainViewModel Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        if (_instance == null)
                        {
                            _instance = new MainViewModel();
                        }
                    }
                }
                return _instance;
            }
        }

        private MainViewModel()
        {
            _botCancellationTokenSource = new CancellationTokenSource();
            _logger = new GuiLogService(AppendLog);
            _modes = new ExclusiveModeRunner(new ModeHost(this), _logger);
            _userNotifications = new UserNotificationService(_logger, _logger);
            CurrentLogMessage = "";
            
            try
            {
                _userNotifications.ShowStatus("Initializing KingshotAuto...", NotificationType.Info);
                
                // LogService.PurgeAllLogs(); // Disabled to prevent file access errors
                
                _userNotifications.ShowStatus("Searching for LDPlayer installation...", NotificationType.Info);
                var (ldConsolePath, dnConsolePath) = FindLdPlayerConsolePaths();

                _userNotifications.ShowStatus("Setting up services...", NotificationType.Info);
                
                var services = new ServiceCollection();
                var serviceProvider = services.BuildServiceProvider();
                
                if (ldConsolePath != null && dnConsolePath != null)
                {
                    _instanceManager = new InstanceManager(ldConsolePath, dnConsolePath, _logger);
                    _logger.LogInfo($"Found LDPlayer at: {ldConsolePath}", category: LogCategories.System);
                }
                else
                {
                    // Create a dummy instance manager that will handle the not-found case
                    _instanceManager = new InstanceManager("", "", _logger);
                }

                _taskManager = new TaskManager(_logger, serviceProvider, _userNotifications);
                _cycleService = new CycleManagementService(_logger, _taskManager);
                
                _cycleService.OnCycleStarted += OnCycleStarted;
                _cycleService.OnCycleCompleted += OnCycleCompleted;
                _cycleService.OnWaitingBetweenCycles += OnWaitingBetweenCycles;
                _cycleService.OnStatusUpdate += OnCycleStatusUpdate;
                
                _userNotifications.ShowStatus("Loading configuration...", NotificationType.Info);
                _currentConfig = BotConfig.LoadFromFile("configs/default_config.json", _logger);
                // Create a default account if none exists
                if (_currentConfig.Accounts.Count == 0)
                {
                    _currentConfig.Accounts.Add(new AccountSettings { AccountName = "Default Account", InstanceNumber = 0 });
                }
                InstanceVM = new InstanceViewModel(_instanceManager, this, _currentConfig.Accounts[0]);
                ConfigVM = new ConfigViewModel(_currentConfig, _logger);
                
                // Subscribe to configuration changes to refresh instance list
                ConfigVM.ConfigurationChanged += InitializeGuiFromConfig;
                
                _userNotifications.ShowSuccess("KingshotAuto initialized successfully! Ready to use.");
                
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error in MainViewModel constructor: {ex}", category: LogCategories.System);
                _userNotifications.ShowError($"Failed to initialize application: {ex.Message}");

                throw; // Rethrow to prevent partial initialization
            }
            
            _ = Task.Run(InitializeTaskManagerAsync, CancellationToken.None);

            InitializeGuiFromConfig();

            StopCommand = new AsyncRelayCommand(_ => ExecuteStopCommandAsync());

            LaunchBotCommand = new AsyncRelayCommand(_ => LaunchCycle(runOnce: false, resume: true));
            LaunchNewCycleCommand = new AsyncRelayCommand(_ => LaunchCycle(runOnce: false, resume: false));
            RunOnceCommand = new AsyncRelayCommand(_ => LaunchCycle(runOnce: true, resume: false));

            PauseResumeCommand = new AsyncRelayCommand(_ => ExecutePauseResumeCommandAsync());

            Dashboard = new TaskDashboardViewModel(this, _cycleService, _taskManager, ConfigVM);

            // Bear Hunt switch: look twice a minute whether a bear's prep time has come
            var bearTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            bearTimer.Tick += async (_, _) =>
            {
                try { await CheckBearScheduleAsync(); }
                catch (Exception ex) { _logger.LogError($"Bear Hunt schedule check failed: {ex}"); }
                try { await CheckVikingScheduleAsync(); }
                catch (Exception ex) { _logger.LogError($"Viking Vengeance schedule check failed: {ex}"); }
                try { await CheckCastleScheduleAsync(); }
                catch (Exception ex) { _logger.LogError($"Castle Battle schedule check failed: {ex}"); }
                try { await CheckEternitysReachScheduleAsync(); }
                catch (Exception ex) { _logger.LogError($"Eternity's Reach schedule check failed: {ex}"); }
                try { await CheckBlizzardBrawlScheduleAsync(); }
                catch (Exception ex) { _logger.LogError($"Blizzard Brawl schedule check failed: {ex}"); }
            };
            bearTimer.Start();
        }

        private (string? ldConsolePath, string? dnConsolePath) FindLdPlayerConsolePaths()
        {
            try
            {
                var ldConsolePath = LDPlayerHelper.GetLDPlayerConsolePath();
                var dnConsolePath = LDPlayerHelper.GetDNPlayerConsolePath();
                _userNotifications.ShowSuccess("LDPlayer found and ready");
                return (ldConsolePath, dnConsolePath);
            }
            catch (FileNotFoundException ex)
            {
                _userNotifications.ShowError("LDPlayer not found on this system!",
                    troubleshootingHint: "You can manually set the LDPlayer path in the settings if auto-detection fails.");
                _logger.LogError($"LDPlayer not found: {ex.Message}", category: LogCategories.System);
                return (null, null);
            }
        }

        private async Task InitializeTaskManagerAsync()
        {
            try
            {
                await _taskManager.InitializeAsync(CancellationToken.None);
                _logger.LogInfo("TaskManager initialized successfully");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error initializing TaskManager: {ex.Message}");
            }
        }

        private async Task ExecuteStopCommandAsync()
        {
            _logger.LogInfo("StopCommand executed");
            try { await StopEverythingAsync(); }
            catch (Exception ex) { _logger.LogError($"Error in StopCommand: {ex}"); }
        }

        private async Task ExecutePauseResumeCommandAsync()
        {
            _logger.LogInfo("PauseResumeCommand executed");
            try {
                if (!IsBotRunning)
                {
                    _userNotifications.ShowWarning("Cannot pause/resume - bot is not running", "Please start the bot first");
                    return;
                }

                if (CycleManagementService.IsPaused)
                {
                    await _cycleService.ResumeAsync();
                    IsBotPaused = false;
                    _userNotifications.ShowSuccess("Bot resumed successfully");
                    UpdateInstanceStatusToPausedOrRunning(false);
                }
                else
                {
                    await _cycleService.PauseAsync();
                    IsBotPaused = true;
                    _userNotifications.ShowStatus("Bot paused - it stops at its next tap", NotificationType.Info);
                    UpdateInstanceStatusToPausedOrRunning(true);
                }
            } catch (Exception ex) {
                _logger.LogError($"Error in PauseResumeCommand: {ex}");
                _userNotifications.ShowError($"Failed to pause/resume bot: {ex.Message}");
            }
        }

        public TaskDashboardViewModel Dashboard { get; }
        public ICommand RunOnceCommand { get; }
        /// <summary>Starts the cycles with a cycle at once, whatever countdown the last run left</summary>
        public ICommand LaunchNewCycleCommand { get; }

        /// <summary>Starts the cycle service: repeating cycles, or a single cycle (Run once). <paramref name="resume"/>: carry on with the saved countdown to the next cycle.</summary>
        private async Task LaunchCycle(bool runOnce, bool resume)
        {
                _logger.LogInfo($"LaunchBotCommand executed{(runOnce ? " (run once)" : "")}");
                try {
                    // Clean up any existing ADB connections before starting
                    await AdbConnectionManager.CloseAllConnections(_logger);
                    
                    _currentConfig = ConfigVM.GetCurrentBotConfig();
                    if (_currentConfig == null)
                    {
                        _logger.LogError("LaunchBotCommand: Current config is null (from ConfigVM). Cannot start.");
                        _userNotifications.ShowError("Configuration not available", troubleshootingHint: "Cannot start bots without proper configuration.");
                        return;
                    }

                    if (_botCancellationTokenSource.IsCancellationRequested)
                    {
                        _botCancellationTokenSource.Dispose();
                        _botCancellationTokenSource = new CancellationTokenSource();
                    }

                    _logger.LogInfo("LaunchBotCommand: Starting cycle service (cycle mode is always enabled).");
                    _userNotifications.ShowStatus("Launching cycle management...", NotificationType.Info);
                    
                    _userNotifications.ShowStatus($"Cycle settings: {_currentConfig.CycleManagement.MinWaitTimeBetweenCyclesMinutes}-{_currentConfig.CycleManagement.MaxWaitTimeBetweenCyclesMinutes}min intervals, shutdown: {_currentConfig.CycleManagement.ShutdownEmulatorsAfterCycle}", NotificationType.Info);
                    
                    _currentConfig.CycleManagement.MaxCycles = runOnce ? 1 : 0;
                    _ = Task.Run(async () => await _cycleService.StartCycleAsync(_currentConfig, _botCancellationTokenSource.Token, resume), _botCancellationTokenSource.Token);
                }
                catch (Exception ex) {
                    _logger.LogError($"Error in LaunchBotCommand: {ex}", category: LogCategories.System);
                    _userNotifications.ShowError($"Failed to launch bots: {ex.Message}");
                }
        }

        /// <summary>Dashboard play button: one task on one character. Stop cancels it like a cycle.</summary>
        public async Task<TaskExecutionDetails> RunSingleTaskAsync(AccountSettings account, TaskType taskType, string? characterName)
        {
            if (IsBotRunning) return TaskExecutionDetails.Failed("The bot is already running");
            if (_botCancellationTokenSource.IsCancellationRequested)
            {
                _botCancellationTokenSource.Dispose();
                _botCancellationTokenSource = new CancellationTokenSource();
            }

            SetIndividualInstanceRunning(true);
            try
            {
                return await Task.Run(() => _cycleService.RunSingleTaskAsync(account, taskType, characterName, _botCancellationTokenSource.Token), _botCancellationTokenSource.Token);
            }
            catch (OperationCanceledException)
            {
                return TaskExecutionDetails.Failed("Cancelled");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Single run of {taskType} failed: {ex}", category: LogCategories.TaskExecution);
                return TaskExecutionDetails.Failed(ex.Message);
            }
            finally
            {
                SetIndividualInstanceRunning(false);
            }
        }

        /// <summary>
        /// Castle Battle mode: stops the cycle, then runs Castle Battle passes on every ticked character of the instance
        /// (switching between them) until Stop or the settings' max hours after the start. A schedule that was running starts
        /// again when the time is up (not after Stop). <paramref name="startUtc"/> null: the saved battle while it is due, else now.
        /// Started before the battle, each character first does the prep (recall, teleport), then the mode waits for the start.
        /// </summary>
        /// <param name="flamedragon">The Flamedragon Tyrant battlefield (already entered): the same loop plus the Escort hunt, from now for
        /// <see cref="FlamedragonEndUtc"/>, no prep</param>
        public async Task RunCastleBattleAsync(AccountSettings account, DateTime? startUtc = null, string? onlyCharacter = null, bool flamedragon = false)
        {
            if (_modes.IsBusy) return;
            var settings = account.CastleBattleSettings;
            var start = flamedragon ? DateTime.UtcNow : CastleBattleMode.ResolveStart(settings, startUtc, DateTime.UtcNow);
            var endsUtc = flamedragon ? FlamedragonEndUtc(start) : start + settings.EventLength;
            bool prep = !flamedragon && CastleBattleMode.NeedsPrep(start, DateTime.UtcNow);
            if (!flamedragon) CastleBattleMode.MarkHandled(start);
            string title = flamedragon ? "Flamedragon" : "Castle Battle";
            await _modes.RunAsync(title, "⚔",
                begin: () =>
                {
                    _logger.LogInfo($"⚔ {title} started: battle at {start.ToLocalTime():HH:mm} ({start:HH:mm} UTC), until {endsUtc.ToLocalTime():HH:mm}{(prep ? "; recall and teleport first" : "")}", category: LogCategories.UserAction);
                    CastleBattleStatus.Start(start, endsUtc, prep, flamedragon);
                },
                body: async token =>
                {
                    if (prep)
                    {
                        await CastleBattlePrepAsync(account, onlyCharacter, start, token);
                        await ConfigVM.SaveConfigIfNotApplyingAsync();   // the home spots, should the app restart during the battle
                    }
                    await CastleBattleLoopAsync(account, onlyCharacter, endsUtc, token);
                    ShowCastleBattleHomeSpots(account, onlyCharacter, start);
                },
                end: async () =>
                {
                    CastleBattleStatus.Stop();
                    if (!flamedragon) CastleBattleMode.End(settings, DateTime.UtcNow);
                    await ConfigVM.SaveConfigIfNotApplyingAsync();
                });
        }

        /// <summary>The battlefield is contested 12:00-17:00 UTC (2026-12-20: "Palace Contested 04:58:19" at 12:01:41); Stop ends it earlier</summary>
        private static DateTime FlamedragonEndUtc(DateTime nowUtc)
        {
            var end = nowUtc.Date.AddHours(17);
            return nowUtc < end ? end : nowUtc.AddHours(5);
        }

        /// <summary>The ticked characters (or the one asked for); null = never scanned, whoever is active</summary>
        private static System.Collections.Generic.List<string?> CastleBattleCharacters(AccountSettings account, string? onlyCharacter)
        {
            var characters = onlyCharacter != null
                ? new System.Collections.Generic.List<string?> { onlyCharacter }
                : account.Characters.Where(c => c.Enabled).Select(c => (string?)c.Name).ToList();
            if (characters.Count == 0) characters.Add(null);
            return characters;
        }

        /// <summary>One prep pass per character (recall, wait for the troops, teleport), then wait for the battle to start</summary>
        private async Task CastleBattlePrepAsync(AccountSettings account, string? onlyCharacter, DateTime startUtc, CancellationToken token)
        {
            foreach (var name in CastleBattleCharacters(account, onlyCharacter))
                await RunCastleBattlePassAsync(account, name, token);
            CastleBattleStatus.SetPreparing(false);

            if (DateTime.UtcNow < startUtc)
                _logger.LogInfo($"⚔ Castle Battle: prep done, waiting for the battle at {startUtc.ToLocalTime():HH:mm}");
            while (DateTime.UtcNow < startUtc)
            {
                var left = startUtc - DateTime.UtcNow;
                await Task.Delay(left < TimeSpan.FromSeconds(30) ? left : TimeSpan.FromSeconds(30), token);
            }
        }

        private async Task CastleBattleLoopAsync(AccountSettings account, string? onlyCharacter, DateTime endsUtc, CancellationToken token)
        {
            while (DateTime.UtcNow < endsUtc)
            {
                token.ThrowIfCancellationRequested();
                var characters = CastleBattleCharacters(account, onlyCharacter);
                CastleBattleStatus.FlamedragonLeaveAfterPass = characters.Count > 1;

                foreach (var name in characters.TakeWhile(_ => DateTime.UtcNow < endsUtc))
                {
                    await RunCastleBattlePassAsync(account, name, token);
                }
                // one character: nothing to switch to, so give the rallies a moment between passes
                if (characters.Count == 1) await Task.Delay(TimeSpan.FromSeconds(20), token);
            }
        }

        /// <summary>
        /// After the battle (time up, not Stop): where each city stood before the teleport, to move back by hand (a battle in
        /// our own kingdom has no go-back button; the teleport back is not automated yet)
        /// </summary>
        private void ShowCastleBattleHomeSpots(AccountSettings account, string? onlyCharacter, DateTime startUtc)
        {
            var spots = CastleBattleCharacters(account, onlyCharacter)
                .Where(name => name != null)
                .Select(name => (Name: name!, Spot: account.CastleBattleSettings.HomeSpotFor(name!)))
                .Where(c => c.Spot != null && c.Spot.BattleUtc == startUtc)
                .Select(c => $"{c.Name} to {c.Spot}")
                .ToList();
            if (spots.Count == 0) return;
            string text = $"Castle Battle over: move back by hand: {string.Join(", ", spots)}";
            _logger.LogWarning($"⚔ {text}");
            _userNotifications.ShowStatus(text, NotificationType.Warning);
        }

        private async Task RunCastleBattlePassAsync(AccountSettings account, string? name, CancellationToken token)
        {
            var active = CharacterRoster.GetActiveName(account.InstanceNumber);
            if (name != null && (active == null || !CharacterRoster.SameName(active, name)))
                CastleBattleStatus.Set(name, CastleBattlePhase.Switching);

            var result = await _cycleService.RunSingleTaskAsync(account, TaskType.CastleBattle, name, token);
            token.ThrowIfCancellationRequested();
            if (!result.Success)
            {
                _logger.LogWarning($"⚔ Castle Battle pass{(name != null ? $" on {name}" : "")} failed: {result.Message}");
                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
        }

        /// <summary>
        /// Bear Hunt mode: stops the cycle, then calls the troops home, sends the own rallies and joins the alliance's
        /// rallies on every ticked character until the bear is over (or Stop). A schedule that was running starts again
        /// afterwards (not after Stop). <paramref name="bearStartUtc"/> null: the saved bear when it is on, else now.
        /// </summary>
        /// <param name="skipPrep">Treat every character as prepared (a restart during the bear: auto-join, recalls and pet buffs are done)</param>
        public async Task RunBearHuntAsync(AccountSettings account, DateTime? bearStartUtc = null, string? onlyCharacter = null, bool skipPrep = false)
        {
            if (_modes.IsBusy) return;
            var settings = account.BearHuntSettings;
            var start = BearHuntMode.ResolveStart(settings, bearStartUtc, DateTime.UtcNow);
            await _modes.RunAsync("Bear Hunt", "🐻",
                begin: () =>
                {
                    _logger.LogInfo($"🐻 Bear Hunt started: bear at {start.ToLocalTime():HH:mm} ({start:HH:mm} UTC), trap {settings.Trap}", category: LogCategories.UserAction);
                    BearHuntMode.Begin(account, start, onlyCharacter, skipPrep);
                },
                body: async token =>
                {
                    await BearHuntRunner.RunAsync(account, start, onlyCharacter,
                        (name, t) => _cycleService.RunSingleTaskAsync(account, TaskType.BearHunt, name, t), _logger, token);
                    if (settings.JoinsChampionshipAfter(start)) await JoinAllianceChampionshipAsync(account, onlyCharacter, token);
                    // over by itself (not stopped by hand): close the emulator like after a cycle
                    if (_currentConfig?.CycleManagement.ShutdownEmulatorsAfterCycle != false) await _cycleService.ShutdownInstanceAfterModeAsync(account);
                },
                end: async () =>
                {
                    BearHuntMode.End(settings, DateTime.UtcNow);
                    await ConfigVM.SaveConfigIfNotApplyingAsync();
                });
        }

        /// <summary>
        /// After a Monday/Tuesday bear (gear already back): every character registers or updates its Alliance Championship
        /// troops while the bear prep's pet buffs are still on. The active character goes first (one switch fewer).
        /// </summary>
        private async Task JoinAllianceChampionshipAsync(AccountSettings account, string? onlyCharacter, CancellationToken token)
        {
            var characters = BearHuntRunner.Characters(account, onlyCharacter);
            var active = CharacterRoster.GetActiveName(account.InstanceNumber);
            var ordered = characters.OrderBy(c => active != null && CharacterRoster.SameName(c, active) ? 0 : 1).ToList();
            foreach (var name in ordered)
            {
                token.ThrowIfCancellationRequested();
                _logger.LogInfo($"🏆 Alliance Championship on {name}");
                var result = await _cycleService.RunSingleTaskAsync(account, TaskType.AllianceChampionship, account.Characters.Count > 0 ? name : null, token);
                if (!result.Success) _logger.LogWarning($"🏆 Alliance Championship on {name} failed: {result.Message}");
            }
        }

        /// <summary>
        /// Viking Vengeance mode: stops the cycle, every character recalls its marches and reinforces the online members
        /// (the main character last), the game stays open on the main character until the event is over, then the troops
        /// are recalled and a schedule that was running starts again. <paramref name="startUtc"/> null: the saved event
        /// while it is due, else now (a test by hand).
        /// </summary>
        public async Task RunVikingVengeanceAsync(AccountSettings account, DateTime? startUtc = null, string? onlyCharacter = null)
        {
            if (_modes.IsBusy) return;
            var settings = account.VikingVengeanceSettings;
            var start = VikingVengeanceMode.ResolveStart(settings, startUtc, DateTime.UtcNow);
            await _modes.RunAsync("Viking Vengeance", "⚔",
                begin: () =>
                {
                    _logger.LogInfo($"⚔ Viking Vengeance started: event at {start.ToLocalTime():HH:mm} ({start:HH:mm} UTC), until {(start + settings.EventLength).ToLocalTime():HH:mm}", category: LogCategories.UserAction);
                    VikingVengeanceMode.Begin(account, start);
                },
                body: async token =>
                {
                    await VikingVengeanceMode.RunAsync(account, start, onlyCharacter,
                        (name, t) => _cycleService.RunSingleTaskAsync(account, TaskType.VikingVengeance, name, t), _logger, token);
                    if (_currentConfig?.CycleManagement.ShutdownEmulatorsAfterCycle != false) await _cycleService.ShutdownInstanceAfterModeAsync(account);
                },
                end: async () =>
                {
                    VikingVengeanceMode.End(settings, DateTime.UtcNow);
                    await ConfigVM.SaveConfigIfNotApplyingAsync();
                });
        }

        /// <summary>
        /// Rally mode: stops the cycle, then sends own Terror rallies on one character (null: the active one) over and over,
        /// at most <see cref="TerrorRallySettings.ModeQueues"/> out at once, until Stop, the settings' hours, or another mode
        /// (bear, Viking, ...) is due. Then Run on schedule starts (also when it wasn't running): the daily tasks go on.
        /// </summary>
        public async Task RunRallyModeAsync(AccountSettings account, string? character = null)
        {
            if (_modes.IsBusy) return;
            var settings = account.TerrorRallySettings;
            var endsUtc = DateTime.UtcNow.AddHours(settings.ModeHours);
            await _modes.RunAsync("Rally mode", "🦁",
                begin: () =>
                {
                    _logger.LogInfo($"🦁 Rally mode started{(character != null ? $" on {character}" : "")}: {settings.ModeQueues} Terror rallies at once, until {endsUtc.ToLocalTime():HH:mm}", category: LogCategories.UserAction);
                    RallyModeStatus.Start(character, settings.ModeQueues, endsUtc);
                },
                body: token => RallyModeLoopAsync(account, character, endsUtc, token),
                end: () =>
                {
                    _logger.LogInfo($"🦁 Rally mode over: {RallyModeStatus.TotalSent} Terror rallies sent");
                    RallyModeStatus.Stop();
                    return Task.CompletedTask;
                },
                resumeSchedule: true);
        }

        private async Task RallyModeLoopAsync(AccountSettings account, string? character, DateTime endsUtc, CancellationToken token)
        {
            while (DateTime.UtcNow < endsUtc && RallyModeStatus.EndRequestedFor == null)
            {
                var now = DateTime.UtcNow;
                var next = RallyModePlanner.NextPassUtc(RallyModeStatus.Sends(), RallyModeStatus.Limit, RallyModeStatus.NoStaminaUntil, now);
                if (next > now)
                {
                    RallyModeStatus.SetState($"{RallyModeStatus.TotalSent} sent; next look at {next.ToLocalTime():HH:mm}");
                    await WaitForRallyModeAsync(next < endsUtc ? next : endsUtc, token);
                    continue;
                }

                RallyModeStatus.SetState("sending rallies");
                int before = RallyModeStatus.TotalSent;
                var result = await _cycleService.RunSingleTaskAsync(account, TaskType.TerrorRally, character, token);
                token.ThrowIfCancellationRequested();
                _logger.LogInfo($"🦁 Rally mode pass: {result.Message}");
                // a pass waits on the map itself; only a failed step that sent nothing waits a bit before the next try
                if (!result.Success && RallyModeStatus.TotalSent == before) await WaitForRallyModeAsync(DateTime.UtcNow + RallyModePlanner.IdleWait, token);
            }
            if (RallyModeStatus.EndRequestedFor is string other) _logger.LogInfo($"🦁 Rally mode ends: {other} is due");
        }

        /// <summary>Waits until <paramref name="untilUtc"/> in steps of 30 s, ending early when another mode asks for the game</summary>
        private static async Task WaitForRallyModeAsync(DateTime untilUtc, CancellationToken token)
        {
            while (DateTime.UtcNow < untilUtc && RallyModeStatus.EndRequestedFor == null)
            {
                var left = untilUtc - DateTime.UtcNow;
                await Task.Delay(left < TimeSpan.FromSeconds(30) ? left : TimeSpan.FromSeconds(30), token);
            }
        }

        /// <summary>A scheduled mode may start: nothing runs, or only the Rally mode (which makes way)</summary>
        private bool ModesBusyForSchedule => _modes.IsBusy && !RallyModeStatus.IsRunning;

        /// <summary>A scheduled mode is due while the Rally mode runs: ask it to end; the next timer tick starts the other mode</summary>
        private bool MakeWayFromRallyMode(string mode)
        {
            if (!RallyModeStatus.IsRunning) return false;
            if (RallyModeStatus.EndRequestedFor == null) _logger.LogInfo($"🦁 {mode} is due: ending the Rally mode");
            RallyModeStatus.RequestEnd(mode);
            return true;
        }

        /// <summary>Viking Vengeance on: start the mode once a known event's prep time has come (a bear or battle running first wins)</summary>
        private async Task CheckVikingScheduleAsync()
        {
            if (ModesBusyForSchedule) return;
            var due = VikingVengeanceMode.FindDue(ConfigVM.Accounts, DateTime.UtcNow);
            if (due.Account == null) return;
            if (MakeWayFromRallyMode("Viking Vengeance")) return;
            await RunVikingVengeanceAsync(due.Account, due.StartUtc);
        }

        /// <summary>
        /// Eternity's Reach mode: stops the cycle, then one long pass on the character: marches home, auto-join off, join at
        /// the start and play until the end. A schedule that was running starts again afterwards. <paramref name="character"/>
        /// null: the active one. <paramref name="startUtc"/> null: its saved start while due, else its slot today, else now.
        /// </summary>
        public async Task RunEternitysReachAsync(AccountSettings account, string? character = null, DateTime? startUtc = null)
        {
            if (_modes.IsBusy) return;
            var settings = account.EternitysReachSettings;
            var start = EternitysReachMode.ResolveStart(settings, character, startUtc, DateTime.UtcNow);
            await _modes.RunAsync("Eternity's Reach", "⛰",
                begin: () =>
                {
                    _logger.LogInfo($"⛰ Eternity's Reach started{(character != null ? $" on {character}" : "")}: battle at {start.ToLocalTime():HH:mm} ({start:HH:mm} UTC)", category: LogCategories.UserAction);
                    EternitysReachMode.Begin(account, character, start);
                },
                body: async token =>
                {
                    var result = await _cycleService.RunSingleTaskAsync(account, TaskType.EternitysReach, character, token);
                    token.ThrowIfCancellationRequested();
                    if (!result.Success) _logger.LogWarning($"⛰ Eternity's Reach pass failed: {result.Message}");
                    if (_currentConfig?.CycleManagement.ShutdownEmulatorsAfterCycle != false) await _cycleService.ShutdownInstanceAfterModeAsync(account);
                },
                end: async () =>
                {
                    EternitysReachMode.End(settings, character, DateTime.UtcNow);
                    await ConfigVM.SaveConfigIfNotApplyingAsync();
                });
        }

        /// <summary>Eternity's Reach on: start the mode once a character's prep time has come (a mode already running wins)</summary>
        private async Task CheckEternitysReachScheduleAsync()
        {
            if (ModesBusyForSchedule) return;
            var due = EternitysReachMode.FindDue(ConfigVM.Accounts, DateTime.UtcNow);
            if (due.Account == null) return;
            if (MakeWayFromRallyMode("Eternity's Reach")) return;
            await RunEternitysReachAsync(due.Account, due.Character, due.StartUtc);
        }

        /// <summary>
        /// Blizzard Brawl mode: stops the cycle, then plays up to the set number of matches on each ticked character while
        /// the matchmaking window lasts; a schedule that was running starts again afterwards. <paramref name="windowStartUtc"/>
        /// null: started by hand (the window open now, else now).
        /// </summary>
        public async Task RunBlizzardBrawlAsync(AccountSettings account, DateTime? windowStartUtc = null, string? onlyCharacter = null)
        {
            if (_modes.IsBusy) return;
            var now = DateTime.UtcNow;
            var window = windowStartUtc ?? BlizzardBrawlSchedule.WindowStart(now) ?? now;
            await _modes.RunAsync("Blizzard Brawl", "❄",
                begin: () =>
                {
                    _logger.LogInfo($"❄ Blizzard Brawl started{(onlyCharacter != null ? $" on {onlyCharacter}" : "")}: window until {(window + BlizzardBrawlSchedule.SlotLength).ToLocalTime():HH:mm}", category: LogCategories.UserAction);
                    BlizzardBrawlMode.Begin(window);
                },
                body: async token =>
                {
                    await BlizzardBrawlMode.RunAsync(account, onlyCharacter,
                        (name, t) => _cycleService.RunSingleTaskAsync(account, TaskType.BlizzardBrawl, name, t), _logger, token);
                    if (_currentConfig?.CycleManagement.ShutdownEmulatorsAfterCycle != false) await _cycleService.ShutdownInstanceAfterModeAsync(account);
                },
                end: async () =>
                {
                    BlizzardBrawlMode.End();
                    await ConfigVM.SaveConfigIfNotApplyingAsync();
                });
        }

        /// <summary>Blizzard Brawl on: start the mode at a picked matchmaking window while the event runs (a mode already running wins)</summary>
        private async Task CheckBlizzardBrawlScheduleAsync()
        {
            if (ModesBusyForSchedule) return;
            var due = BlizzardBrawlMode.FindDue(ConfigVM.Accounts, DateTime.UtcNow);
            if (due.Account == null) return;
            if (MakeWayFromRallyMode("Blizzard Brawl")) return;
            await RunBlizzardBrawlAsync(due.Account, due.WindowStartUtc);
        }

        /// <summary>Castle Battle on: start the mode once a known battle's prep time has come (a mode already running wins)</summary>
        private async Task CheckCastleScheduleAsync()
        {
            if (ModesBusyForSchedule) return;
            var due = CastleBattleMode.FindDue(ConfigVM.Accounts, DateTime.UtcNow);
            if (due.Account == null) return;
            if (MakeWayFromRallyMode("Castle Battle")) return;
            await RunCastleBattleAsync(due.Account, due.StartUtc);
        }

        /// <summary>The Bear Hunt switch: start the mode on the first instance with it on once its bear's prep time has come</summary>
        private async Task CheckBearScheduleAsync()
        {
            if (_modes.IsBusy && !CastleBattleStatus.IsRunning && !RallyModeStatus.IsRunning) return;
            // the task's switch on the Bot tab is the Bear Hunt switch; the GUI's own account objects (a reload replaces them)
            var due = BearHuntMode.FindDue(ConfigVM.Accounts, DateTime.UtcNow);
            if (due.SettingsChanged) await ConfigVM.SaveConfigIfNotApplyingAsync();
            if (due.Account == null) return;
            if (CastleBattleStatus.IsRunning)
            {
                _logger.LogWarning("🐻 Bear time, but the Castle Battle is running: not starting the Bear Hunt");
                return;
            }
            if (MakeWayFromRallyMode("Bear Hunt")) return;
            await RunBearHuntAsync(due.Account, due.StartUtc);
        }

        /// <summary>Lets <see cref="ExclusiveModeRunner"/> stop, restart and flag the cycle</summary>
        private sealed class ModeHost(MainViewModel owner) : IModeHost
        {
            public bool IsBotRunning => owner.IsBotRunning;

            public bool IsOnSchedule => owner._cycleService.IsRunning && owner._currentConfig?.CycleManagement.MaxCycles == 0;

            public Task StopCycleAsync() => owner.StopEverythingAsync();

            public CancellationToken FreshToken()
            {
                if (owner._botCancellationTokenSource.IsCancellationRequested)
                {
                    owner._botCancellationTokenSource.Dispose();
                    owner._botCancellationTokenSource = new CancellationTokenSource();
                }
                return owner._botCancellationTokenSource.Token;
            }

            public void SetBusy(bool busy) => owner.SetIndividualInstanceRunning(busy);

            public void RestartSchedule() => owner.LaunchBotCommand.Execute(null);
        }

        private DateTime _lastInitializeGuiCall = DateTime.MinValue;
        private const int INITIALIZE_GUI_DEBOUNCE_MS = 100;

        public void InitializeGuiFromConfig() 
        {
            // Debounce rapid successive calls to prevent infinite loops
            var now = DateTime.Now;
            if ((now - _lastInitializeGuiCall).TotalMilliseconds < INITIALIZE_GUI_DEBOUNCE_MS)
            {
                _logger.LogInfo("InitializeGuiFromConfig call debounced");
                return;
            }
            _lastInitializeGuiCall = now;

            _logger.LogInfo("InitializeGuiFromConfig called");
            try {
                // Set global flag to prevent config saves during reload
                ConfigViewModel.SetGlobalConfigReloading(true);
                
                // Get current config using the same method but without triggering a reload
                _currentConfig = ConfigVM.GetCurrentBotConfig();
                if (_currentConfig == null) {
                    _userNotifications.ShowWarning("Configuration issue", "GUI might not reflect current settings.");
                    return;
                }
                
                _logger.LogInfo($"Loaded config with {_currentConfig.Accounts.Count} accounts for GUI instance display.");

                InstanceVM.Instances.Clear();
                _logger.LogInfo("Cleared InstanceVM.Instances");
                foreach (var acc in _currentConfig.Accounts)
                {
                    var instanceItem = new InstanceItemViewModel(acc, _instanceManager, this);
                    instanceItem.Status = BotRuntimeStatus.Stopped;
                    InstanceVM.Instances.Add(instanceItem);
                    _logger.LogInfo($"Adding instance to GUI: {acc.AccountName} (Instance {acc.InstanceNumber})");
                }
                _logger.LogInfo($"InstanceVM.Instances now has {InstanceVM.Instances.Count} items");

                AutoLaunchFromCommandLine(_currentConfig);

            } catch (Exception ex) {
                _logger.LogError($"Error in InitializeGuiFromConfig: {ex}", category: LogCategories.Configuration);
                _userNotifications.ShowError($"Failed to load configuration: {ex.Message}");
            }
            finally {
                // Clear global flag after reload is complete
                ConfigViewModel.SetGlobalConfigReloading(false);
            }
        }

        private static bool HasArg(string[] args, string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);

        private static string? ArgValue(string[] args, string name)
        {
            int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        /// <summary>Command line switches for unattended runs: --schedule / --cycle (continue the countdown) / --new-cycle / --once, --castle-battle, --flamedragon, --bear-hunt, --viking, --eternitys-reach, --blizzard-brawl, --rally, --task, --launch. Only the first one that applies runs.</summary>
        private void AutoLaunchFromCommandLine(BotConfig config)
        {
            if (_autoLaunchDone) return;

            var args = Environment.GetCommandLineArgs();
            Func<bool>[] switches =
            {
                () => TryAutoStartCycle(args), () => TryAutoCastleBattle(args, config), () => TryAutoFlamedragon(args, config),
                () => TryAutoBearHunt(args, config), () => TryAutoViking(args, config), () => TryAutoEternitysReach(args, config),
                () => TryAutoBlizzardBrawl(args, config), () => TryAutoRally(args, config), () => TryAutoRunTask(args, config),
                () => TryAutoLaunchInstances(args)
            };
            _autoLaunchDone = Array.Exists(switches, tryStart => tryStart());
        }

        // "--schedule" (or the older "--cycle") presses Run on schedule (continues the countdown), "--new-cycle" starts a cycle at once, "--once" presses Run once
        private bool TryAutoStartCycle(string[] args)
        {
            var (command, what) = CycleLaunchFor(args);
            if (command == null) return false;

            _logger.LogInfo($"Auto-starting: {what}");
            // The first call comes from the constructor, before the commands exist: run it once that has finished
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => (command() as ICommand)?.Execute(null));
            return true;
        }

        private (Func<ICommand?>? command, string what) CycleLaunchFor(string[] args)
        {
            if (HasArg(args, "--once")) return (() => RunOnceCommand, "one cycle (--once)");
            if (HasArg(args, "--new-cycle")) return (() => LaunchNewCycleCommand, "the cycle service with a new cycle (--new-cycle)");
            if (HasArg(args, "--schedule") || HasArg(args, "--cycle")) return (() => LaunchBotCommand, "the cycle service on schedule, continuing the countdown (--schedule)");
            return (null, "");
        }

        // "--task <TaskType> [--character <name>]" presses ▶ for one task on the first instance, e.g. --task MysticTrial --character llsa
        private bool TryAutoRunTask(string[] args, BotConfig config)
        {
            if (ArgValue(args, "--task") is not string taskArg || config.Accounts.FirstOrDefault() is not AccountSettings taskAccount)
            {
                return false;
            }

            AutoRunSingleTask(args, taskArg, taskAccount);
            return true;
        }

        // "--castle-battle" presses Castle Battle on the first instance
        private bool TryAutoCastleBattle(string[] args, BotConfig config)
        {
            if (!HasArg(args, "--castle-battle") || config.Accounts.FirstOrDefault() is not AccountSettings battleAccount)
            {
                return false;
            }

            // "--character <name>": only that character, e.g. to try it on one
            var characterArg = ArgValue(args, "--character");
            var character = characterArg == null ? null
                : battleAccount.Characters.FirstOrDefault(c => CharacterRoster.SameName(c.Name, characterArg))?.Name ?? characterArg;
            _logger.LogInfo($"Auto-starting the Castle Battle{(character != null ? $" on {character} only" : "")} (--castle-battle)");
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () => await RunCastleBattleAsync(battleAccount, onlyCharacter: character));
            return true;
        }

        // "--flamedragon [--character <name>]": the Castle Battle loop on the Flamedragon Tyrant battlefield (entered by hand)
        private bool TryAutoFlamedragon(string[] args, BotConfig config)
        {
            if (!HasArg(args, "--flamedragon") || config.Accounts.FirstOrDefault() is not AccountSettings battleAccount)
            {
                return false;
            }

            var characterArg = ArgValue(args, "--character");
            var character = characterArg == null ? null
                : battleAccount.Characters.FirstOrDefault(c => CharacterRoster.SameName(c.Name, characterArg))?.Name ?? characterArg;
            _logger.LogInfo($"Auto-starting the Flamedragon battle{(character != null ? $" on {character} only" : "")} (--flamedragon)");
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () => await RunCastleBattleAsync(battleAccount, onlyCharacter: character, flamedragon: true));
            return true;
        }

        // "--bear-hunt [--character <name>]" presses Bear Hunt on the first instance: the saved bear when it is on, else a bear starting now.
        // "--bear-hunt-no-prep" does the same without the prep (a restart during the bear); "--bear-at 20:00" names a bear (UTC, today) instead
        private bool TryAutoBearHunt(string[] args, BotConfig config)
        {
            bool skipPrep = HasArg(args, "--bear-hunt-no-prep");
            if (!(skipPrep || HasArg(args, "--bear-hunt")) || config.Accounts.FirstOrDefault() is not AccountSettings bearAccount)
            {
                return false;
            }

            var characterArg = ArgValue(args, "--character");
            var character = characterArg == null ? null
                : bearAccount.Characters.FirstOrDefault(c => CharacterRoster.SameName(c.Name, characterArg))?.Name ?? characterArg;
            var bearAt = BearAtArg(ArgValue(args, "--bear-at"), DateTime.UtcNow);
            _logger.LogInfo($"Auto-starting the Bear Hunt{BearHuntArgsText(character, bearAt, skipPrep)}");
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () => await RunBearHuntAsync(bearAccount, bearAt, character, skipPrep));
            return true;
        }

        private static string BearHuntArgsText(string? character, DateTime? bearAt, bool skipPrep) =>
            (character != null ? $" on {character} only" : "")
            + (bearAt != null ? $" for the bear at {bearAt:HH:mm} UTC" : "")
            + (skipPrep ? " without prep (--bear-hunt-no-prep)" : " (--bear-hunt)");

        /// <summary>"--bear-at 20:00": a bear other than the saved one (e.g. the other trap), today at that UTC time</summary>
        private static DateTime? BearAtArg(string? value, DateTime nowUtc) =>
            TimeSpan.TryParseExact(value, @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var time)
                ? DateTime.SpecifyKind(nowUtc.Date + time, DateTimeKind.Utc)
                : null;

        // "--rally [--character <name>]" presses Rally mode on the first instance: Terror rallies on that character (else the active one)
        private bool TryAutoRally(string[] args, BotConfig config)
        {
            if (!HasArg(args, "--rally") || config.Accounts.FirstOrDefault() is not AccountSettings rallyAccount)
            {
                return false;
            }

            var characterArg = ArgValue(args, "--character");
            var character = characterArg == null ? null
                : rallyAccount.Characters.FirstOrDefault(c => CharacterRoster.SameName(c.Name, characterArg))?.Name ?? characterArg;
            _logger.LogInfo($"Auto-starting the Rally mode{(character != null ? $" on {character}" : "")} (--rally)");
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () => await RunRallyModeAsync(rallyAccount, character));
            return true;
        }

        // "--viking [--character <name>]" presses Viking Vengeance on the first instance: the saved event while it is due, else one starting now (a test)
        private bool TryAutoViking(string[] args, BotConfig config)
        {
            if (!HasArg(args, "--viking") || config.Accounts.FirstOrDefault() is not AccountSettings vikingAccount)
            {
                return false;
            }

            var characterArg = ArgValue(args, "--character");
            var character = characterArg == null ? null
                : vikingAccount.Characters.FirstOrDefault(c => CharacterRoster.SameName(c.Name, characterArg))?.Name ?? characterArg;
            _logger.LogInfo($"Auto-starting Viking Vengeance{(character != null ? $" on {character} only" : "")} (--viking)");
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () => await RunVikingVengeanceAsync(vikingAccount, null, character));
            return true;
        }

        // "--eternitys-reach [--character <name>]" presses Eternity's Reach on the first instance: the character's saved start
        // while due, else its slot today, else now (a test)
        private bool TryAutoEternitysReach(string[] args, BotConfig config)
        {
            if (!HasArg(args, "--eternitys-reach") || config.Accounts.FirstOrDefault() is not AccountSettings reachAccount)
            {
                return false;
            }

            var characterArg = ArgValue(args, "--character");
            var character = characterArg == null ? null
                : reachAccount.Characters.FirstOrDefault(c => CharacterRoster.SameName(c.Name, characterArg))?.Name ?? characterArg;
            _logger.LogInfo($"Auto-starting Eternity's Reach{(character != null ? $" on {character}" : "")} (--eternitys-reach)");
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () => await RunEternitysReachAsync(reachAccount, character));
            return true;
        }

        // "--blizzard-brawl [--character <name>]" presses Blizzard Brawl on the first instance (matches while a window is open)
        private bool TryAutoBlizzardBrawl(string[] args, BotConfig config)
        {
            if (!HasArg(args, "--blizzard-brawl") || config.Accounts.FirstOrDefault() is not AccountSettings brawlAccount)
            {
                return false;
            }

            var characterArg = ArgValue(args, "--character");
            var character = characterArg == null ? null
                : brawlAccount.Characters.FirstOrDefault(c => CharacterRoster.SameName(c.Name, characterArg))?.Name ?? characterArg;
            _logger.LogInfo($"Auto-starting Blizzard Brawl{(character != null ? $" on {character}" : "")} (--blizzard-brawl)");
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () => await RunBlizzardBrawlAsync(brawlAccount, null, character));
            return true;
        }

        // "--launch" on the command line presses Launch on every instance once, for unattended runs
        private bool TryAutoLaunchInstances(string[] args)
        {
            if (!HasArg(args, "--launch"))
            {
                return false;
            }

            foreach (var instance in InstanceVM.Instances)
            {
                _logger.LogInfo($"Auto-launching instance {instance.InstanceNumber} (--launch)");
                instance.StartInstanceCommand.Execute(null);
            }
            return true;
        }

        private void AutoRunSingleTask(string[] args, string taskArg, AccountSettings taskAccount)
        {
            if (!Enum.TryParse<TaskType>(taskArg, true, out var taskType))
            {
                _logger.LogWarning($"--task: unknown task '{taskArg}'");
                return;
            }

            var characterArg = ArgValue(args, "--character");
            var character = characterArg == null ? null
                : taskAccount.Characters.FirstOrDefault(c => CharacterRoster.SameName(c.Name, characterArg))?.Name ?? characterArg;
            _logger.LogInfo($"Auto-running {taskType}{(character != null ? $" on {character}" : "")} (--task)");
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () =>
                await RunSingleTaskAsync(taskAccount, taskType, character));
        }

        public void AppendLog(string message)
        {
            // This method now handles user notifications from the UserNotificationService
            // Pass the formatted message to the GUI
            // Ensure thread safety for UI property updates
            if (System.Windows.Application.Current?.Dispatcher.CheckAccess() == true)
            {
                CurrentLogMessage = message;
                ParseAndUpdateCurrentTask(message);
            }
            else
            {
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    CurrentLogMessage = message;
                    ParseAndUpdateCurrentTask(message);
                });
            }
        }
        
        private void ParseAndUpdateCurrentTask(string message)
        {
            try
            {
                // Parse LDPlayer status messages first (higher priority for status determination)
                if (message.Contains("Parsed status: Instance "))
                {
                    ParseLDPlayerStatus(message);
                    return;
                }
                
                // Parse USER notification format: |USER|NotificationType|timestamp|message
                if (message.StartsWith("|USER|"))
                {
                    var parts = message.Split('|');
                    if (parts.Length >= 4)
                    {
                        var actualMessage = string.Join("|", parts.Skip(3)); // Rejoin in case message contains |

                        if (ShowCycleWaitOnInstances(actualMessage))
                        {
                            return;
                        }

                        var (taskType, accountName) = ParseTaskAnnouncement(actualMessage);

                        // Update instance if we found task and account info
                        if (!string.IsNullOrEmpty(taskType) && !string.IsNullOrEmpty(accountName))
                        {
                            UpdateInstanceTask(taskType, accountName);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // Silently ignore parsing errors to avoid disrupting the logging flow
                _logger.LogWarning($"Failed to parse task status from message: {ex.Message}", category: LogCategories.UserAction);
            }
        }

        /// <summary>"Waiting {n} minutes before next cycle": the cycle is over, so the last task shown is finished. True when the message was one.</summary>
        private bool ShowCycleWaitOnInstances(string actualMessage)
        {
            var waitMatch = System.Text.RegularExpressions.Regex.Match(actualMessage, @"Waiting ([\d.,]+) minutes before next cycle", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
            if (!waitMatch.Success)
            {
                return false;
            }

            var minutes = (int)Math.Round(double.Parse(waitMatch.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture));
            foreach (var inst in InstanceVM.Instances)
                inst.LastTask = $"Done, next cycle in {minutes} min";
            return true;
        }

        private static (string? taskType, string? accountName) ParseTaskAnnouncement(string actualMessage)
        {
            // Pattern 1: "Running {taskType} for {accountName}"
            if (actualMessage.Contains("Running ") && actualMessage.Contains(" for "))
            {
                return ParseRunningMessage(actualMessage);
            }
            // Pattern 2: "Starting {count} tasks for {accountName}: {taskList}"
            if (actualMessage.Contains("Starting ") && actualMessage.Contains(" tasks for "))
            {
                return ParseStartingTasksMessage(actualMessage);
            }
            // Pattern 3: "Attempting recovery for {taskType} on {accountName}..."
            if (actualMessage.Contains("Attempting recovery for ") && actualMessage.Contains(" on "))
            {
                return ParseRecoveryMessage(actualMessage);
            }
            return (null, null);
        }

        private static (string? taskType, string? accountName) ParseRunningMessage(string actualMessage)
        {
            var runningIndex = actualMessage.IndexOf("Running ");
            var forIndex = actualMessage.IndexOf(" for ", runningIndex);

            if (runningIndex < 0 || forIndex <= runningIndex)
            {
                return (null, null);
            }

            var taskType = actualMessage.Substring(runningIndex + 8, forIndex - runningIndex - 8).Trim();
            var remainingText = actualMessage.Substring(forIndex + 5);

            // Extract account name (everything before " (Shield:" if present, or entire remaining text)
            var accountName = remainingText;
            var shieldIndex = remainingText.IndexOf(" (Shield:");
            if (shieldIndex > 0)
            {
                accountName = remainingText.Substring(0, shieldIndex).Trim();
            }
            return (taskType, accountName);
        }

        private static (string? taskType, string? accountName) ParseStartingTasksMessage(string actualMessage)
        {
            var forIndex = actualMessage.IndexOf(" tasks for ");
            var colonIndex = actualMessage.IndexOf(": ", forIndex);

            if (forIndex <= 0)
            {
                return (null, null);
            }

            var startIndex = forIndex + 11; // Length of " tasks for "
            var endIndex = colonIndex > 0 ? colonIndex : actualMessage.Length;
            return ("Starting tasks", actualMessage.Substring(startIndex, endIndex - startIndex).Trim());
        }

        private static (string? taskType, string? accountName) ParseRecoveryMessage(string actualMessage)
        {
            var recoveryIndex = actualMessage.IndexOf("Attempting recovery for ");
            var onIndex = actualMessage.IndexOf(" on ", recoveryIndex);

            if (recoveryIndex < 0 || onIndex <= recoveryIndex)
            {
                return (null, null);
            }

            var taskType = actualMessage.Substring(recoveryIndex + 24, onIndex - recoveryIndex - 24).Trim() + " (Recovery)";
            var remainingText = actualMessage.Substring(onIndex + 4);
            return (taskType, remainingText.Replace("...", "").Trim());
        }

        private void UpdateInstanceTask(string taskType, string accountName)
        {
            var instance = InstanceVM.Instances.FirstOrDefault(i =>
            {
                if (_currentConfig?.Accounts == null) return false;
                var account = _currentConfig.Accounts.FirstOrDefault(a => a.InstanceNumber == i.InstanceNumber);
                return account?.AccountName == accountName;
            });

            if (instance != null)
            {
                // Update task information (status is now handled by LDPlayer status parsing)
                instance.LastTask = taskType;
            }
        }

        private void ParseLDPlayerStatus(string message)
        {
            try
            {
                // Debug: Log the message we're trying to parse
                _logger.LogInfo($"[DEBUG] Parsing LDPlayer status: '{message}'", category: LogCategories.UserAction);
                
                // Parse: "Parsed status: Instance 1 (Tuna): Fully Ready | PID: 758244 | VBox: 755772 | Windows: 3542156/5967260 | Updated: 20:22:19"
                var match = System.Text.RegularExpressions.Regex.Match(message, 
                    @"Parsed status: Instance (\d+) \(([^)]+)\): ([^|]+)", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
                
                if (match.Success)
                {
                    var instanceNumber = int.Parse(match.Groups[1].Value);
                    var accountName = match.Groups[2].Value.Trim();
                    var status = match.Groups[3].Value.Trim();
                    
                    _logger.LogInfo($"[DEBUG] Parsed: Instance {instanceNumber}, Account: '{accountName}', Status: '{status}'", category: LogCategories.UserAction);
                    
                    var instance = InstanceVM.Instances.FirstOrDefault(i => i.InstanceNumber == instanceNumber);
                    if (instance != null)
                    {
                        _logger.LogInfo($"[DEBUG] Found matching instance {instanceNumber}, current status: {instance.Status}", category: LogCategories.UserAction);
                        
                        // Update status based on LDPlayer state
                        if (status == "Fully Ready")
                        {
                            // Reset manual stop flag when LDPlayer shows as running
                            instance.IsManuallyStopped = false;
                            // Set to Running regardless of current status for debugging
                            instance.Status = BotRuntimeStatus.Running;
                            _logger.LogInfo($"[DEBUG] Set instance {instanceNumber} to Running", category: LogCategories.UserAction);
                        }
                        else if (status == "Not Running")
                        {
                            instance.Status = BotRuntimeStatus.Stopped;
                            if (string.IsNullOrEmpty(instance.LastTask) || 
                                instance.LastTask == "Initializing..." || 
                                instance.LastTask.Contains("Starting tasks"))
                            {
                                instance.LastTask = "Idle";
                            }
                            _logger.LogInfo($"[DEBUG] Set instance {instanceNumber} to Stopped", category: LogCategories.UserAction);
                        }
                    }
                    else
                    {
                        _logger.LogWarning($"[DEBUG] Could not find instance {instanceNumber} in GUI", category: LogCategories.UserAction);
                    }
                }
                else
                {
                    _logger.LogWarning($"[DEBUG] Regex did not match message: '{message}'", category: LogCategories.UserAction);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to parse LDPlayer status: {ex.Message}", category: LogCategories.UserAction);
            }
        }

        private async Task RunBotTasksForInstance(InstanceItemViewModel instance, CancellationToken cancellationToken)
        {
            try
            {
                _currentConfig = ConfigVM.GetCurrentBotConfig();
                if (_currentConfig == null)
                {
                    _userNotifications.ShowError($"Cannot run tasks for instance {instance.InstanceNumber}", troubleshootingHint: "Configuration not loaded");
                    return;
                }

                var accountSettings = _currentConfig.Accounts.FirstOrDefault(a => a.InstanceNumber == instance.InstanceNumber);
                if (accountSettings == null)
                {
                    _userNotifications.ShowError($"No account configuration found for instance {instance.InstanceNumber}", troubleshootingHint: "Check your configuration settings");
                    return;
                }
                
                instance.LastTask = "Initializing...";
                _userNotifications.ShowStatus($"Starting bot tasks for {accountSettings.AccountName} (Instance {instance.InstanceNumber})", NotificationType.Info);
                _userNotifications.ShowProgress("Connecting to device", 10, "Initializing ADB connection...");
                
                // Set status to Running before starting tasks
                instance.Status = BotRuntimeStatus.Running;
                _userNotifications.ShowProgress("Bot tasks", 50, "Running automation tasks...");
                var success = await _taskManager.RunTasksForAccountAsync(accountSettings, cancellationToken: cancellationToken);
                
                if (success)
                {
                    instance.LastTask = "All tasks completed";
                    instance.Status = BotRuntimeStatus.Stopped;
                    _userNotifications.ShowSuccess($"Instance {instance.InstanceNumber}: All tasks completed successfully");
                }
                else
                {
                    instance.LastTask = "Tasks failed";
                    instance.Status = BotRuntimeStatus.Stopped;
                    _userNotifications.ShowError($"Instance {instance.InstanceNumber}: Bot tasks failed", 
                        troubleshootingHint: "Check the log files for detailed error information. Common issues: ADB connection, LDPlayer not responding, or app not found.");
                }
            }
            catch (OperationCanceledException)
            {
                instance.LastTask = "Cancelled";
                instance.Status = BotRuntimeStatus.Stopped;
                _userNotifications.ShowWarning($"Instance {instance.InstanceNumber}: Bot tasks cancelled");
                _logger.LogInfo($"Bot tasks cancelled for instance {instance.InstanceNumber}", category: LogCategories.TaskExecution);
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error running bot tasks for instance {instance.InstanceNumber}: {ex}", category: LogCategories.TaskExecution);
                instance.LastTask = $"Error: {ex.Message}";
                instance.Status = BotRuntimeStatus.Stopped;
                _userNotifications.ShowError($"Instance {instance.InstanceNumber}: Bot error occurred", 
                    troubleshootingHint: $"Error details: {ex.Message}");
            }
        }

        private async Task StopEverythingAsync()
        {
            // Prevent multiple simultaneous stop attempts
            if (_isStoppingEverything) return;
            _isStoppingEverything = true;

            _logger.LogInfo("StopEverything called", category: LogCategories.UserAction);
            _userNotifications.ShowStatus("Stopping all operations...", NotificationType.Warning);
            
            try {
                // First cancel all ongoing operations
                await _botCancellationTokenSource.CancelAsync();
                _logger.LogInfo("Cancel token triggered", category: LogCategories.System);

                // Reset pause state when stopping
                if (CycleManagementService.IsPaused)
                {
                    _logger.LogInfo("Resetting pause state during stop", category: LogCategories.System);
                    PauseGate.Resume(); // a single run (▶) has no cycle stop to release the waiting tap
                    IsBotPaused = false;
                }

                // Then stop cycle management (run in background)
                if (_cycleService.IsRunning)
                {
                    _logger.LogInfo("Stopping cycle management", category: LogCategories.System);
                    
                    // Use the async version directly
                    await _cycleService.StopCycleAsync();
                }
                
                // Wait a moment for operations to stop
                await Task.Delay(500, CancellationToken.None);
                
                // Close all ADB connections in background
                _logger.LogInfo("Closing all ADB connections", category: LogCategories.ADB);
                await AdbConnectionManager.CloseAllConnections(_logger);

                // Update instance statuses
                if (_instanceManager != null)
                {
                    foreach (var instance in InstanceVM.Instances)
                    {
                        instance.Status = BotRuntimeStatus.Stopped;
                    }
                }
                
                // Reset task statuses
                _logger.LogInfo("Resetting startup status for all instances", category: LogCategories.System);
                _taskManager.ResetStartupStatus();

                // Create new cancellation token source for future operations
                _botCancellationTokenSource.Dispose();
                _botCancellationTokenSource = new CancellationTokenSource();

                _userNotifications.ShowSuccess("All operations stopped successfully");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error in StopEverything: {ex}");
                _userNotifications.ShowError("Error stopping bot", troubleshootingHint: ex.Message);
            }
            finally
            {
                _isStoppingEverything = false;
            }
        }

        private void UpdateInstanceStatusToPausedOrRunning(bool isPaused)
        {
            try
            {
                foreach (var instance in InstanceVM.Instances)
                {
                    if (instance.Status == BotRuntimeStatus.Running || instance.Status == BotRuntimeStatus.Paused)
                    {
                        instance.Status = isPaused ? BotRuntimeStatus.Paused : BotRuntimeStatus.Running;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error updating instance statuses: {ex.Message}");
            }
        }

        public async System.Threading.Tasks.Task RunBotTasksForSpecificInstance(InstanceItemViewModel instance)
        {
            try
            {
                if (instance == null)
                {
                    _userNotifications.ShowError("Cannot run tasks", troubleshootingHint: "Instance is null");
                    return;
                }
                
                _logger.LogInfo($"RunBotTasksForSpecificInstance called for {instance.AccountName}");
                
                // Mark individual instance as running
                SetIndividualInstanceRunning(true);
                
                // Get the current config
                _currentConfig = ConfigVM.GetCurrentBotConfig();
                if (_currentConfig == null)
                {
                    _userNotifications.ShowError($"Cannot run tasks for instance {instance.InstanceNumber}", troubleshootingHint: "Configuration not loaded");
                    return;
                }

                // Find the account settings for this instance
                var accountSettings = _currentConfig.Accounts.FirstOrDefault(a => a.InstanceNumber == instance.InstanceNumber);
                if (accountSettings == null)
                {
                    _userNotifications.ShowError($"No account configuration found for instance {instance.InstanceNumber}", troubleshootingHint: "Check your configuration settings");
                    return;
                }

                // Create a new cancellation token source for this instance; kept on the instance so Stop can cancel it
                using var singleRunCts = new CancellationTokenSource();
                instance.RunCts = singleRunCts;

                // Run the tasks
                try
                {
                    await RunBotTasksForInstance(instance, singleRunCts.Token);
                }
                finally
                {
                    instance.RunCts = null;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error running specific instance: {ex.Message}", category: LogCategories.TaskExecution);
                _userNotifications.ShowError($"Error running instance {instance?.AccountName}", troubleshootingHint: ex.Message);
            }
            finally
            {
                // Mark individual instance as no longer running
                SetIndividualInstanceRunning(false);
            }
        }

        private void OnCycleStarted(int cycleNumber, TimeSpan waitTime)
        {
            _userNotifications.ShowStatus($"Cycle {cycleNumber} started", NotificationType.Info);
        }

        private void OnCycleCompleted(int cycleNumber, bool success)
        {
            if (success)
                _userNotifications.ShowSuccess($"Cycle {cycleNumber} completed successfully");
            else
                _userNotifications.ShowError($"Cycle {cycleNumber} completed with errors");
        }

        private void OnWaitingBetweenCycles(TimeSpan waitTime)
        {
            _userNotifications.ShowStatus($"Waiting {waitTime.TotalMinutes:F1} minutes before next cycle", NotificationType.Info);
        }

        private void OnCycleStatusUpdate(string status)
        {
            // Synchronize pause state based on cycle service status
            if (status == "Paused" && !IsBotPaused)
            {
                IsBotPaused = true;
            }
            else if (status == "Running" && IsBotPaused)
            {
                IsBotPaused = false;
            }
        }

        // Helper methods to track individual instance execution state
        private void SetIndividualInstanceRunning(bool isRunning)
        {
            lock (_individualInstanceLock)
            {
                if (_hasRunningIndividualInstances != isRunning)
                {
                    _hasRunningIndividualInstances = isRunning;
                    _logger.LogInfo($"Individual instance execution state changed: {isRunning}");
                }
            }
        }

        public void Dispose()
        {
            try
            {
                // Unsubscribe from events to prevent memory leaks
                if (ConfigVM != null)
                {
                    ConfigVM.ConfigurationChanged -= InitializeGuiFromConfig;
                }
                
                if (_cycleService != null)
                {
                    _cycleService.OnCycleStarted -= OnCycleStarted;
                    _cycleService.OnCycleCompleted -= OnCycleCompleted;
                    _cycleService.OnWaitingBetweenCycles -= OnWaitingBetweenCycles;
                    _cycleService.OnStatusUpdate -= OnCycleStatusUpdate;
                    _cycleService.Dispose();
                }
                
                _botCancellationTokenSource?.Dispose();
            }
            catch (Exception ex)
            {
                _logger?.LogError($"Error disposing MainViewModel: {ex.Message}");
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
} 