using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Bot.Core.Models
{
    public enum TaskType
    {
        Startup,
        AccountDetection,
        Farming,
        AutoHunt,
        AutoHeal,
        Recovery,
        AutoAllianceHelp,
        TroopTraining,
        ConquestCollect,
        ClaimMail,
        ChangeAccount,
        AutoBuild,
        AutoClaimHero,
        AutoShield,
        CollectVip,
        ClaimMissions,
        ResidentWelcome,
        AllianceTechnology,
        AutoTechnology,
        CollectRewards,
        PetAdventure,
        CollectOnlineRewards,
        Journey,
        TruegoldCrucible,
        AllianceTriumph,
        WaterEssence,
        NomadicMerchant,
        AllianceChests,
        SuggestionBox,
        AllianceMobilization,
        PetSkill,
        MysticTrial,
        AutoJoinRally,
        Arena,
        CastleBattle,  // not in the cycle: the Bot tab's Castle Battle mode runs it
        BearHunt,      // in the cycle: reads the next bear once a day; the Bot tab's Bear Hunt mode does the bear
        CollectBank,   // the bank vault in the Deals hub, on its own 24h timer
        VoyageOfLight,  // timed Deals event: Claim All + Dispatch All every 8h
        VikingVengeance, // not in the cycle: the Viking Vengeance mode runs it (reinforce online members)
        AlchemyJunction, // timed event: claim brews, play the Brew Workshop minigame
        GovernorDuel,    // timed event on the Events screen: the day's 10 challenges, then the milestone chest
        ChampionsWay,    // 3-day event: 10 own rallies on the Elite Rebel once per event, then the kill chests
        EternitysReach,  // in the cycle: signs up for the character's slot and reads the start; the Eternity's Reach mode plays the battle
        BlizzardBrawl,   // in the cycle: reads the attempts and claims the rewards once a day; the Blizzard Brawl mode plays the matches
        CesaresFury,     // 3-day event: Scout > Attack the Cesares level after level until one survives, once per event
        AllianceChampionship, // after a Monday/Tuesday bear (Bear Hunt mode): register / update the middle lane troops, 40/20/40
        TerrorRally,     // every cycle after Farming: own Terror rallies (max level, one infantry) until the march queues are full
        Fishing,         // beta, once a day: idle Normal Casts until the bait is gone, then the Fishing Tournament's free rewards
        BuccaneerBounty  // event, once a day late: Harbor Drill claims, then red (optionally blue) chests with the keys, free refreshes
    }

    public class AccountSettings : INotifyPropertyChanged
    {
        public AccountSettings()
        {
            // Ensure collections are always initialized
            TaskSequence = new ObservableCollection<TaskType>();
            EnabledTasks = new ObservableCollection<TaskType>();
            HiddenTasks = new ObservableCollection<TaskType>();
            TaskSettings = new Dictionary<string, string>();
            FarmingTargets = new ObservableCollection<FarmingTarget>();
            Characters = new ObservableCollection<CharacterEntry>();
            AutoHuntSettings = new AutoHuntSettings();
            AutoBuildSettings = new AutoBuildSettings();
            AutoShieldSettings = new AutoShieldSettings();
            FarmingSettings = new FarmingSettings();
            TroopTrainingSettings = new TroopTrainingSettings();
            FarmingBoostSettings = new FarmingBoostSettings();
            AllianceTechnologySettings = new AllianceTechnologySettings();
            ConquestCollectSettings = new ConquestCollectSettings();
            ArenaSettings = new ArenaSettings();
            AllianceMobilizationSettings = new AllianceMobilizationSettings();
            ChampionsWaySettings = new ChampionsWaySettings();
            TerrorRallySettings = new TerrorRallySettings();
            CesaresFurySettings = new CesaresFurySettings();
            TruegoldCrucibleSettings = new TruegoldCrucibleSettings();
            VipSettings = new VipSettings();
            CastleBattleSettings = new CastleBattleSettings();
            BearHuntSettings = new BearHuntSettings();
            VikingVengeanceSettings = new VikingVengeanceSettings();
            EternitysReachSettings = new EternitysReachSettings();
            BlizzardBrawlSettings = new BlizzardBrawlSettings();
            BuccaneerBountySettings = new BuccaneerBountySettings();

            // Subscribe to nested settings PropertyChanged events to propagate changes
            TroopTrainingSettings.PropertyChanged += (sender, e) => OnPropertyChanged($"TroopTrainingSettings.{e.PropertyName}");
            FarmingBoostSettings.PropertyChanged += (sender, e) => OnPropertyChanged($"FarmingBoostSettings.{e.PropertyName}");
            AllianceTechnologySettings.PropertyChanged += (sender, e) => OnPropertyChanged($"AllianceTechnologySettings.{e.PropertyName}");
            ConquestCollectSettings.PropertyChanged += (sender, e) => OnPropertyChanged($"ConquestCollectSettings.{e.PropertyName}");
            ArenaSettings.PropertyChanged += (sender, e) => OnPropertyChanged($"ArenaSettings.{e.PropertyName}");
            AllianceMobilizationSettings.PropertyChanged += (sender, e) => OnPropertyChanged($"AllianceMobilizationSettings.{e.PropertyName}");
            ChampionsWaySettings.PropertyChanged += (sender, e) => OnPropertyChanged($"ChampionsWaySettings.{e.PropertyName}");
            TerrorRallySettings.PropertyChanged += (sender, e) => OnPropertyChanged($"TerrorRallySettings.{e.PropertyName}");
            CesaresFurySettings.PropertyChanged += (sender, e) => OnPropertyChanged($"CesaresFurySettings.{e.PropertyName}");
            TruegoldCrucibleSettings.PropertyChanged += (sender, e) => OnPropertyChanged($"TruegoldCrucibleSettings.{e.PropertyName}");
            VipSettings.PropertyChanged += (sender, e) => OnPropertyChanged($"VipSettings.{e.PropertyName}");
            BuccaneerBountySettings.PropertyChanged += (sender, e) => OnPropertyChanged($"BuccaneerBountySettings.{e.PropertyName}");
        }
        
        private string _accountName = string.Empty;
        [JsonPropertyName("accountName")]
        public string AccountName
        {
            get => _accountName;
            set
            {
                if (_accountName != value)
                {
                    _accountName = value;
                    OnPropertyChanged();
                }
            }
        }

        private int _instanceNumber;
        [JsonPropertyName("instanceNumber")]
        public int InstanceNumber
        {
            get => _instanceNumber;
            set
            {
                if (_instanceNumber != value)
                {
                    _instanceNumber = value;
                    OnPropertyChanged();
                }
            }
        }

        [JsonPropertyName("taskSequence")]
        public ObservableCollection<TaskType> TaskSequence { get; set; }

        [JsonPropertyName("enabledTasks")]
        public ObservableCollection<TaskType> EnabledTasks { get; set; }

        /// <summary>Tasks unticked under Settings > Tasks: left off the Bot tab's task list and never run, whatever EnabledTasks says</summary>
        [JsonPropertyName("hiddenTasks")]
        public ObservableCollection<TaskType> HiddenTasks { get; set; }

        [JsonPropertyName("taskSettings")]
        public Dictionary<string, string> TaskSettings { get; set; }

        [JsonPropertyName("farmingTargets")]
        public ObservableCollection<FarmingTarget> FarmingTargets { get; set; }

        /// <summary>Characters on this instance's game login, refreshed each time Change Account opens the Characters screen.</summary>
        [JsonPropertyName("characters")]
        public ObservableCollection<CharacterEntry> Characters { get; set; }

        private bool _isEnabled = true;
        [JsonPropertyName("isEnabled")]
        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (_isEnabled != value)
                {
                    _isEnabled = value;
                    OnPropertyChanged();
                }
            }
        }

        private string? _customConfigPath;
        [JsonPropertyName("customConfigPath")]
        public string? CustomConfigPath
        {
            get => _customConfigPath;
            set
            {
                if (_customConfigPath != value)
                {
                    _customConfigPath = value;
                    OnPropertyChanged();
                }
            }
        }

        public AutoHuntSettings AutoHuntSettings { get; set; }
        
        [JsonPropertyName("autoBuildSettings")]
        public AutoBuildSettings AutoBuildSettings { get; set; }

        [JsonPropertyName("autoShieldSettings")]
        public AutoShieldSettings AutoShieldSettings { get; set; }

        [JsonPropertyName("farmingSettings")]
        public FarmingSettings FarmingSettings { get; set; }

        [JsonPropertyName("troopTrainingSettings")]
        public TroopTrainingSettings TroopTrainingSettings { get; set; }

        [JsonPropertyName("farmingBoostSettings")]
        public FarmingBoostSettings FarmingBoostSettings { get; set; }

        [JsonPropertyName("allianceTechnologySettings")]
        public AllianceTechnologySettings AllianceTechnologySettings { get; set; }

        [JsonPropertyName("conquestCollectSettings")]
        public ConquestCollectSettings ConquestCollectSettings { get; set; }

        [JsonPropertyName("arenaSettings")]
        public ArenaSettings ArenaSettings { get; set; }

        [JsonPropertyName("allianceMobilizationSettings")]
        public AllianceMobilizationSettings AllianceMobilizationSettings { get; set; }

        [JsonPropertyName("championsWaySettings")]
        public ChampionsWaySettings ChampionsWaySettings { get; set; }

        [JsonPropertyName("terrorRallySettings")]
        public TerrorRallySettings TerrorRallySettings { get; set; }

        [JsonPropertyName("cesaresFurySettings")]
        public CesaresFurySettings CesaresFurySettings { get; set; }

        [JsonPropertyName("truegoldCrucibleSettings")]
        public TruegoldCrucibleSettings TruegoldCrucibleSettings { get; set; }

        [JsonPropertyName("vipSettings")]
        public VipSettings VipSettings { get; set; }

        [JsonPropertyName("buccaneerBountySettings")]
        public BuccaneerBountySettings BuccaneerBountySettings { get; set; }

        [JsonPropertyName("castleBattleSettings")]
        public CastleBattleSettings CastleBattleSettings { get; set; }

        [JsonPropertyName("bearHuntSettings")]
        public BearHuntSettings BearHuntSettings { get; set; }

        [JsonPropertyName("vikingVengeanceSettings")]
        public VikingVengeanceSettings VikingVengeanceSettings { get; set; }

        [JsonPropertyName("eternitysReachSettings")]
        public EternitysReachSettings EternitysReachSettings { get; set; }

        [JsonPropertyName("blizzardBrawlSettings")]
        public BlizzardBrawlSettings BlizzardBrawlSettings { get; set; }

        private bool _doNotShutdown = false;
        [JsonPropertyName("doNotShutdown")]
        public bool DoNotShutdown
        {
            get => _doNotShutdown;
            set
            {
                if (_doNotShutdown != value)
                {
                    _doNotShutdown = value;
                    OnPropertyChanged();
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
} 