using System;
using System.Text.Json.Serialization;
using System.Collections.Generic;
using System.Collections.Concurrent;

namespace Bot.Core.Models
{
    public class FarmingSettings
    {
        /// <summary>
        /// Maximum number of marches to send farming. 0 means unlimited (as many as possible).
        /// </summary>
        [JsonPropertyName("maxFarmingMarches")]
        public int MaxFarmingMarches { get; set; } = 0;

        /// <summary>
        /// Marches sent per instance and character in the current session (until the instance shuts down after the cycle).
        /// Per character: both characters of a login farm in the same cycle, and a count per instance alone left the second
        /// one at "4/4 already sent" (2026-12-03: llsa and Asli took turns not farming).
        /// </summary>
        private static readonly ConcurrentDictionary<(int Instance, string Character), int> _marchesSentCache = new();

        private static (int, string) Key(int instanceNumber) =>
            (instanceNumber, Services.CharacterRoster.NormalizeKey(Services.CharacterRoster.GetActiveName(instanceNumber) ?? string.Empty));

        /// <summary>Marches already sent by the instance's active character in the current session</summary>
        public static int GetMarchesSent(int instanceNumber) => _marchesSentCache.GetOrAdd(Key(instanceNumber), 0);

        /// <summary>One more march sent by the instance's active character</summary>
        public static void IncrementMarchesSent(int instanceNumber) =>
            _marchesSentCache.AddOrUpdate(Key(instanceNumber), 1, (_, value) => value + 1);

        /// <summary>Forgets the counts of every character on the instance (called when the instance shuts down)</summary>
        public static void ResetMarchesSent(int instanceNumber)
        {
            foreach (var key in _marchesSentCache.Keys)
            {
                if (key.Instance == instanceNumber) _marchesSentCache.TryRemove(key, out _);
            }
        }

        /// <summary>
        /// Check if the maximum march limit has been reached for this instance.
        /// Returns false if MaxFarmingMarches is 0 (unlimited).
        /// </summary>
        public bool HasReachedMarchLimit(int instanceNumber)
        {
            if (MaxFarmingMarches == 0) return false; // 0 means unlimited
            
            var marchesSent = GetMarchesSent(instanceNumber);
            return marchesSent >= MaxFarmingMarches;
        }

        /// <summary>
        /// Get the number of remaining marches for this instance.
        /// Returns -1 if unlimited (MaxFarmingMarches is 0).
        /// </summary>
        public int GetRemainingMarches(int instanceNumber)
        {
            if (MaxFarmingMarches == 0) return -1; // Unlimited
            
            var marchesSent = GetMarchesSent(instanceNumber);
            return Math.Max(0, MaxFarmingMarches - marchesSent);
        }
    }
}