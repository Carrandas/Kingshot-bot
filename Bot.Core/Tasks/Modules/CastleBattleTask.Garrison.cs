using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Reinforcing the building we garrison (walked by hand on Asli 2026-12-19, West Turret): the Marching tracker's
    /// "Garrisoned" row > its icon centres the map on the building and opens its popup (Recall, Turret Details, Battle Record,
    /// Garrison) > **Garrison** > the garrison list ("Garrisoned Governor 5/15") > **Dispatch Troops** > deploy screen > the
    /// defensive team flag > Deploy. While a march is garrisoned, one more goes every 2 minutes when a queue is free
    /// (user 2026-12-19). The popup's orange Recall sits next to Garrison: only the template-matched Garrison is tapped.
    /// </summary>
    public partial class CastleBattleTask
    {
        private const string GarrisonButtonTemplate = "garrison-button.png";     // building popup's "Garrison": 1.00, <= 0.44 elsewhere
        private const string DispatchTroopsTemplate = "dispatch-troops.png";     // garrison list's "Dispatch Troops": 1.00, <= 0.35 elsewhere
        private static readonly Rectangle GarrisonButtonArea = new(100, 600, 620, 600);   // the popup follows the building (1015 for a turret)
        private static readonly Rectangle DispatchTroopsArea = new(150, 1120, 420, 150);
        private static readonly System.Drawing.Point GarrisonedRowIcon = new(36, 266);    // tower icon of the tracker's first row
        internal static readonly TimeSpan GarrisonInterval = TimeSpan.FromMinutes(2);   // user 2026-12-19: 1 min left too little time for heals

        private static readonly ConcurrentDictionary<string, DateTime> _lastGarrisonUtc = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>A march garrisoned (tracker's first row), a free queue and the last dispatch at least <see cref="GarrisonInterval"/> ago</summary>
        internal static bool ShouldReinforceGarrison(MarchInfo march, DateTime? lastUtc, DateTime nowUtc) =>
            Classify(march) == CastleBattlePhase.Garrisoned
            && march.Total > 0 && march.Busy < march.Total
            && (lastUtc == null || nowUtc - lastUtc.Value >= GarrisonInterval);

        /// <summary>
        /// Garrisoned, after the heals: at <see cref="HealBlocksJoinPercent"/>% injured or more every garrisoned march is
        /// recalled (a full infirmary loses troops; user 2026-12-19), else one more march goes in when due. What was done, for the result.
        /// </summary>
        private async Task<string> HandleGarrisonAsync(string character, CastleBattleSettings settings, int instance, LogService logger, CancellationToken cancellationToken)
        {
            string? tooMany = await TooManyInjuredAsync(character, instance, logger);
            var march = await ReadMarchesAsync(character, instance, logger);
            if (Classify(march) != CastleBattlePhase.Garrisoned) return "";
            if (tooMany != null)
            {
                logger.LogInfo($"[{character}] Castle Battle: {tooMany} injured, recalling the garrison");
                CastleBattleStatus.Set(character, CastleBattlePhase.Recalling, $"{tooMany} injured");
                string recalled = await RecallMarchesAsync(character, instance, logger, cancellationToken);
                return $", {recalled} ({tooMany} injured)";
            }
            return await ReinforceGarrisonAsync(character, settings, march, instance, logger, cancellationToken)
                ? ", sent a march to the garrison" : "";
        }

        /// <summary>
        /// Too many injured to hold a building: the heal icon at <see cref="HealBlocksJoinPercent"/>% or more, on the Flamedragon
        /// battlefield (no percentage there) the last count read at <see cref="FlamedragonMaxInjured"/> or more. The amount, else null.
        /// </summary>
        private async Task<string?> TooManyInjuredAsync(string character, int instance, LogService logger)
        {
            if (CastleBattleStatus.Flamedragon)
                return _injured.TryGetValue(character, out int count) && count >= FlamedragonMaxInjured ? $"{count:N0}" : null;
            int? healPercent = await ReadHealPercentAsync(instance, logger);
            return healPercent >= HealBlocksJoinPercent ? $"{healPercent}%" : null;
        }

        /// <summary>Sends one more march into the garrisoned building when due. True when one was sent.</summary>
        private async Task<bool> ReinforceGarrisonAsync(string character, CastleBattleSettings settings, MarchInfo march, int instance, LogService logger, CancellationToken cancellationToken)
        {
            DateTime? last = _lastGarrisonUtc.TryGetValue(character, out var t) ? t : null;
            if (!ShouldReinforceGarrison(march, last, DateTime.UtcNow)) return false;

            CastleBattleStatus.Set(character, CastleBattlePhase.SendingDefense, "garrison");
            // a failed try waits the interval too, so a full garrison isn't opened on every pass
            _lastGarrisonUtc[character] = DateTime.UtcNow;
            bool sent = await DispatchToGarrisonAsync(character, settings.DefensiveTeam, instance, logger, cancellationToken);
            if (sent) logger.LogInfo($"[{character}] Castle Battle: sent team {settings.DefensiveTeam} to the garrison");
            return sent;
        }

        private async Task<bool> DispatchToGarrisonAsync(string character, int team, int instance, LogService logger, CancellationToken cancellationToken)
        {
            await ClickAsync(instance, logger, GarrisonedRowIcon);
            Rectangle garrison = default;
            if (!await PollAsync(async () =>
                {
                    var m = await MatchAsync(GarrisonButtonTemplate, GarrisonButtonArea, Threshold, instance, logger);
                    garrison = m.rect;
                    return m.found;
                }, 6, cancellationToken))
            {
                logger.LogWarning($"[{character}] Castle Battle: no Garrison button after the Garrisoned row");
                await SaveDebugScreenshotAsync(instance, logger, $"garrison-no-popup-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "castlebattle"));
                return false;
            }
            await ClickCenterInRectAsync(instance, logger, garrison);

            Rectangle dispatch = default;
            if (!await PollAsync(async () =>
                {
                    var m = await MatchAsync(DispatchTroopsTemplate, DispatchTroopsArea, Threshold, instance, logger);
                    dispatch = m.rect;
                    return m.found;
                }, 6, cancellationToken))
            {
                logger.LogWarning($"[{character}] Castle Battle: no Dispatch Troops on the garrison list");
                await SaveDebugScreenshotAsync(instance, logger, $"garrison-no-dispatch-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "castlebattle"));
                return false;
            }
            await ClickCenterInRectAsync(instance, logger, dispatch);

            if (!await WaitForDeployScreenAsync(true, instance, logger, cancellationToken))
            {
                // a full garrison or no free march: the list stays
                logger.LogWarning($"[{character}] Castle Battle: Dispatch Troops opened no deploy screen (garrison full?)");
                await SaveDebugScreenshotAsync(instance, logger, $"garrison-no-deploy-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "castlebattle"));
                return false;
            }
            if (await DeployWithFlagAsync(team, instance, logger, cancellationToken)) return true;

            logger.LogWarning($"[{character}] Castle Battle: garrison deploy stayed open (no free march?)");
            await ClickAsync(instance, logger, BackPoint);
            await Task.Delay(1000, cancellationToken);
            return false;
        }
    }
}
