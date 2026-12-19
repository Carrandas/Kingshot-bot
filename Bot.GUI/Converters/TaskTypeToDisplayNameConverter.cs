using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Data;
using System.Text.RegularExpressions;
using Bot.Core.Models;

namespace Bot.GUI.Converters
{
    public class TaskTypeToDisplayNameConverter : IValueConverter
    {
        private static readonly HashSet<TaskType> SystemTasks = new()
        {
            TaskType.Startup,
            TaskType.Recovery,
            TaskType.AccountDetection,
            TaskType.CastleBattle,   // its own mode on the Bot tab, never in the cycle's task list
            TaskType.VikingVengeance, // its own mode too
            TaskType.AllianceChampionship // run by the Bear Hunt mode after a Monday/Tuesday bear
        };
        
        private static readonly HashSet<TaskType> DisabledTasks = new()
        {
            TaskType.AutoTechnology // Disabled as it's not ready for customers
        };

        private static readonly Dictionary<TaskType, string> DisplayNames = new()
        {
            { TaskType.AutoHunt, "Intel Missions" },
            { TaskType.AutoBuild, "Auto Build" },
            { TaskType.AutoHeal, "Auto Heal" },
            { TaskType.AutoAllianceHelp, "Alliance Help" },
            { TaskType.ClaimMail, "Claim Mail" },
            { TaskType.ConquestCollect, "Conquest Collect" },
            { TaskType.TroopTraining, "Troop Training" },
            { TaskType.Farming, "Farming" },
            { TaskType.ChangeAccount, "Change Account" },
            { TaskType.AutoClaimHero, "Auto Claim Hero" },
            { TaskType.AutoShield, "Auto Shield" },
            { TaskType.CollectVip, "Collect Vip" },
            { TaskType.ClaimMissions, "Claim Missions (BETA)" },
            { TaskType.ResidentWelcome, "Resident Welcome" },
            { TaskType.AllianceTechnology, "Alliance Technology" },
            { TaskType.CollectRewards, "Collect Store Rewards" },
            { TaskType.CollectBank, "Collect Bank" },
            { TaskType.VoyageOfLight, "Voyage of Light" },
            { TaskType.GovernorDuel, "Governor Duel" },
            { TaskType.ChampionsWay, "Champion's Way" },
            { TaskType.CesaresFury, "Cesares Fury" },
            { TaskType.AlchemyJunction, "Alchemy Junction" },
            { TaskType.PetAdventure, "Pet Adventure" },
            { TaskType.PetSkill, "Pet Skill" },
            { TaskType.MysticTrial, "Mystic Trial" },
            { TaskType.Arena, "Arena" },
            { TaskType.AutoJoinRally, "Auto Join Rally" },
            { TaskType.CastleBattle, "Castle Battle" },
            { TaskType.BearHunt, "Read events" },   // reads the Task List: the next bear and Viking Vengeance (the Bear Hunt tab runs the bear)
            { TaskType.VikingVengeance, "Viking Vengeance" },
            { TaskType.AllianceChampionship, "Alliance Championship" },
            { TaskType.TerrorRally, "Terror Rally" },
            { TaskType.Fishing, "Fishing (beta)" },
            { TaskType.BuccaneerBounty, "Buccaneer Bounty" },
            { TaskType.EternitysReach, "Eternity's Reach" },
            { TaskType.BlizzardBrawl, "Blizzard Brawl" },
            { TaskType.CollectOnlineRewards, "Collect Online Rewards" },
            { TaskType.Journey, "Journey" },
            { TaskType.TruegoldCrucible, "Truegold Crucible" },
            { TaskType.AllianceTriumph, "Alliance Triumph" },
            { TaskType.WaterEssence, "Water Essence" },
            { TaskType.NomadicMerchant, "Nomadic Merchant" },
            { TaskType.AllianceChests, "Alliance Chests" },
            { TaskType.SuggestionBox, "Suggestion Box" },
            { TaskType.AllianceMobilization, "Alliance Mobilization" }
        };

        public static string GetDisplayName(TaskType taskType) =>
            DisplayNames.TryGetValue(taskType, out var name) ? name : taskType.ToString();

        /// <summary>Tasks the user can enable and run: not the system tasks or the hidden ones.</summary>
        public static bool IsUserTask(TaskType taskType) => !SystemTasks.Contains(taskType) && !DisabledTasks.Contains(taskType);

        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            // If converting a collection, filter out system tasks and disabled tasks and convert the rest
            if (value is IEnumerable<TaskType> taskTypes)
            {
                return taskTypes
                    .Where(t => !SystemTasks.Contains(t) && !DisabledTasks.Contains(t))
                    .Select(t => DisplayNames.TryGetValue(t, out var name) ? name : t.ToString())
                    .ToList(); // Ensure it's materialized to prevent multiple enumeration
            }

            // If converting a single TaskType
            if (value is TaskType taskType)
            {
                if (SystemTasks.Contains(taskType) || DisabledTasks.Contains(taskType))
                    return null;
                return DisplayNames.TryGetValue(taskType, out var name) ? name : taskType.ToString();
            }

            return value?.ToString() ?? string.Empty;
        }

        public object? ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string displayName)
            {
                var pair = DisplayNames.FirstOrDefault(kvp => kvp.Value == displayName);
                if (pair.Value != null)
                {
                    return pair.Key;
                }

                // Try parsing the string directly as a TaskType
                if (Enum.TryParse<TaskType>(displayName, out var taskType) && !SystemTasks.Contains(taskType) && !DisabledTasks.Contains(taskType))
                {
                    return taskType;
                }
            }

            return null;
        }
    }
} 