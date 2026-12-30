using Bot.Core.Models;
using Bot.Core.Logging;
using Bot.Core.Utils;
using Bot.Core.ImageDetection;
using Bot.Core.Services;
using Bot.Core.Exceptions;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Drawing;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// One pass of the castle battle for the active character (the Bot tab's Castle Battle mode repeats it on every
    /// ticked character until Stop):
    /// 1. heal: Heal icon > Heal > Help, repeated until the icon is gone;
    /// 2. read the Marching tracker (top left of the map) for the character's state: rallying, marching, garrisoned, back;
    /// 3. Alliance > War > Rally: join every rally with a green "+" (grey = already in or full) with the offensive team
    ///    flag (red "Rally") or the defensive one (blue "Def. Lineup"); each flag keeps its own troops and ratio.
    /// Not in the cycle's task list. Before a scheduled battle (<see cref="CastleBattleStatus.Preparing"/>) a pass is the
    /// prep instead: recall every march, wait until the troops are home, teleport near the castle.
    /// </summary>
    public partial class CastleBattleTask : RallyTaskBase
    {
        public override TaskType TaskType => TaskType.CastleBattle;
        public override string Name => "Castle Battle";

        // This folder
        private const string HealTitleTemplate = "heal-title.png";         // "Heal Injured": 1.00, <= 0.31 elsewhere
        private const string HealButtonHealTemplate = "heal-btn-heal.png";
        private const string HealButtonHelpTemplate = "heal-btn-help.png";
        private const string HealButtonSpeedupsTemplate = "heal-btn-speedups.png";
        private const string HealCancelTitleTemplate = "heal-cancel-title.png";  // "Cancel healing" confirmation: 1.00, <= 0.38 elsewhere
        private const string BattleHealIconTemplate = "heal-icon-battle.png"; // the battle's heal icon (handshake + green "+"): 1.00, <= 0.41 elsewhere
        private static readonly string HealIconTemplate = Path.Combine("autoheal", "heal.png");
        // a batch still healing (help didn't cover it): bandaged hand in an animated green ring; 0.81-1.00, <= 0.43 elsewhere
        private const string HealingIconTemplate = "heal-icon-healing.png";
        private const double HealingIconThreshold = 0.70;

        private static readonly Rectangle HealIconArea = new Rectangle(480, 880, 238, 200);
        private static readonly Rectangle HealTitleArea = new Rectangle(200, 160, 320, 90);
        // right button of Heal Injured, Heal or Help in turn; Finish (gems) is left of it at (308,937)
        private static readonly Rectangle HealHelpButtonArea = new Rectangle(425, 898, 185, 75);
        private static readonly System.Drawing.Point HealHelpPoint = new System.Drawing.Point(517, 937);
        private static readonly System.Drawing.Point HealClosePoint = new System.Drawing.Point(597, 198);
        // Heal Injured rows: Truegold Infantry, Cavalry, Archers (amount box, and the "name count" title)
        private static readonly System.Drawing.Point[] HealBoxes =
        {
            new System.Drawing.Point(541, 405), new System.Drawing.Point(541, 548), new System.Drawing.Point(541, 690)
        };
        private static readonly Rectangle[] HealRowTitleAreas =
        {
            new Rectangle(228, 326, 300, 34), new Rectangle(228, 470, 300, 34), new Rectangle(228, 613, 300, 34)
        };
        // Quick Select (left button, the Cancel healing spot while a batch heals) toggles: with any box filled it puts every row to 0,
        // also the rows scrolled out of sight (llsa has 6: a hidden Apex Archer row at its max made every batch "too many", 2026-12-19),
        // and scrolls the list to the top; with none filled it fills all to the max. None filled: "Select a target to heal" (1.00, <= 0.52 elsewhere)
        internal const string HealNoneSelectedTemplate = "heal-none-selected.png";
        internal static readonly Rectangle HealSummaryArea = new Rectangle(60, 800, 600, 100);
        private static readonly System.Drawing.Point QuickSelectPoint = new System.Drawing.Point(135, 937);
        private static readonly System.Drawing.Point NumberOkPoint = new System.Drawing.Point(640, 1217);      // OK of the input bar
        private static readonly System.Drawing.Point CancelHealingPoint = new System.Drawing.Point(135, 937);
        private static readonly System.Drawing.Point CancelConfirmPoint = new System.Drawing.Point(512, 789);
        private static readonly Rectangle HealCancelTitleArea = new Rectangle(200, 400, 320, 100);

        private static readonly Rectangle HealPercentArea = new Rectangle(512, 978, 92, 26);   // under the heal icon
        private const int HealBlocksJoinPercent = 70;   // at 70% or more: only heal, no rallies
        private const double HealThreshold = 0.65;  // as Auto Heal
        private const int MaxJoinsPerPass = 1;      // the game allows one rally at a time (a second join gives an error)
        // a batch the help doesn't cover is halved (each failed try costs ~15 s; 2026-12-19 the help covered only ~120 while
        // the saved batch was 1,100: 10 tries at 100 fewer each); each pass climbs back ~10%
        private const int MinHealAmount = 50;
        private const int MaxHealRounds = 50;         // Heal / Help taps per pass, then rallies get their turn (18 allies online covered ~1,000 a batch)
        private static readonly TimeSpan MarchesHomeTimeout = TimeSpan.FromMinutes(8);   // gatherers far out take a few minutes

        protected override async Task<TaskExecutionDetails> ExecuteTaskLogicAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken, bool isReRun = false, IUserNotificationService? userNotifications = null)
        {
            int instance = account.InstanceNumber;
            string character = CharacterRoster.GetActiveName(instance) ?? account.AccountName;
            var settings = account.CastleBattleSettings;
            if (!settings.IsValid) return TaskExecutionDetails.Failed("Castle Battle settings: the teams must be flags 1-12");
            if (CastleBattleStatus.Preparing) return await PrepareAsync(account, character, settings, logger, cancellationToken, userNotifications);

            try
            {
                if (CastleBattleStatus.Flamedragon) return await FlamedragonPassAsync(account, character, settings, logger, cancellationToken);

                var locator = new LocatorService(logger, account, TaskType);
                await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);

                // rallies first while the infirmary has room (heal icon below HealBlocksJoinPercent): they leave on a timer;
                // at or above it only heal, since a full infirmary loses troops
                int? healPercent = await ReadHealPercentAsync(instance, logger);
                var march = await ReadMarchesAsync(character, instance, logger);
                int joined = 0;
                bool garrisoned = Classify(march) == CastleBattlePhase.Garrisoned;
                // holding a building: no rally joins (the game allows only one of the two); reinforced or recalled after the heals
                if (garrisoned) logger.LogInfo($"[{character}] Castle Battle: garrisoned, no rally joins");
                else if (healPercent >= HealBlocksJoinPercent)
                {
                    logger.LogInfo($"[{character}] Castle Battle: heal icon at {healPercent}%, healing before joining");
                    CastleBattleStatus.Set(character, CastleBattlePhase.Healing, $"{healPercent}% injured");
                }
                else
                {
                    joined = await JoinRalliesAsync(account, character, settings, march, logger, cancellationToken);
                    await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);
                }

                int healed = await HealAsync(character, settings, instance, logger, cancellationToken);
                await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);
                // after the heals: the heal tap right after a garrison deploy often missed (the map still moving)
                string garrison = garrisoned ? await HandleGarrisonAsync(character, settings, instance, logger, cancellationToken) : "";
                if (garrisoned) await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);
                if (joined > 0) CastleBattleStatus.Set(character, CastleBattlePhase.JoinedWaitingToMarch, $"joined {joined}");
                else ReportMarchState(character, await ReadMarchesAsync(character, instance, logger));

                return TaskExecutionDetails.Succeeded($"healed {healed} rounds, joined {joined} rallies{garrison}");
            }
            catch (OperationCanceledException)
            {
                return TaskExecutionDetails.Failed("Task was cancelled");
            }
            catch (Exception ex) when (ex is not BotLostException)
            {
                logger.LogError($"[{character}] Castle Battle: {ex.Message}");
                return TaskExecutionDetails.Failed(ex.Message);
            }
        }

        #region Prep

        /// <summary>Before the battle: recall every march, wait until the troops are home, then teleport near the castle</summary>
        private async Task<TaskExecutionDetails> PrepareAsync(AccountSettings account, string character, CastleBattleSettings settings, LogService logger, CancellationToken cancellationToken, IUserNotificationService? userNotifications)
        {
            int instance = account.InstanceNumber;
            try
            {
                var locator = new LocatorService(logger, account, TaskType);
                await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);
                string homeSpot = settings.Teleport ? await SaveHomeSpotAsync(account, character, settings, logger, cancellationToken) : "";
                CastleBattleStatus.Set(character, CastleBattlePhase.Recalling);
                string recalled = await RecallMarchesAsync(character, instance, logger, cancellationToken);
                bool home = await WaitForMarchesHomeAsync(MarchesHomeTimeout, instance, logger, cancellationToken);
                if (!home) logger.LogWarning($"[{character}] Castle Battle: marches still out after {MarchesHomeTimeout.TotalMinutes:F0} min");

                string teleport = "no teleport (off)";
                if (settings.Teleport)
                {
                    CastleBattleStatus.Set(character, CastleBattlePhase.Teleporting);
                    teleport = home
                        ? await TeleportNearCastleAsync(character, instance, logger, userNotifications)
                        : "no teleport (troops still out: a city can't move with marches out)";
                }
                await locator.EnsureViewAsync(ViewType.MapView, instance, cancellationToken);

                string result = $"{recalled}; {homeSpot}{teleport}";
                CastleBattleStatus.Set(character, CastleBattlePhase.WaitingForBattle, teleport);
                logger.LogInfo($"[{character}] Castle Battle prep: {result}");
                return TaskExecutionDetails.Succeeded(result);
            }
            catch (OperationCanceledException)
            {
                return TaskExecutionDetails.Failed("Task was cancelled");
            }
            catch (Exception ex) when (ex is not BotLostException)
            {
                logger.LogError($"[{character}] Castle Battle prep: {ex.Message}");
                return TaskExecutionDetails.Failed(ex.Message);
            }
        }

        /// <summary>
        /// Teleport near the castle, next to the alliance's cities but not in the first row around it. Not built yet:
        /// the map, the castle and the relocate screens still need calibration screenshots. Until then it saves what the
        /// map shows (logs/screenshots/castlebattle/) and asks for a teleport by hand.
        /// </summary>
        private async Task<string> TeleportNearCastleAsync(string character, int instance, LogService logger, IUserNotificationService? userNotifications)
        {
            await SaveDebugScreenshotAsync(instance, logger, $"teleport-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "castlebattle"));
            logger.LogWarning($"[{character}] Castle Battle: teleport near the castle is not built yet, teleport {character} by hand");
            userNotifications?.ShowStatus($"Castle Battle: teleport {character} near the castle by hand", NotificationType.Warning);
            return "teleport by hand (not built yet)";
        }

        #endregion

        #region Heal

        private enum HealButton { None, Heal, Help, Speedups }

        /// <summary>
        /// Heal icon > "Heal Injured" popup, then up to 50 rounds of Heal > Help, starting at the saved batch + ~10% (Castle Battle tab).
        /// Help heals the batch at once while the allies' auto-help covers it ("900 Soldiers healed!", the button turns
        /// back to Heal). When it no longer does (the button turns into Speedups: allies went offline), Cancel healing >
        /// Confirm and half the batch from then on. Speedups and the gold Finish (gems) are never tapped. Returns the batches healed.
        /// </summary>
        /// <param name="stopEarly">Checked before each batch: true ends the heals (Flamedragon: an Escort refresh is near)</param>
        private async Task<int> HealAsync(string character, CastleBattleSettings settings, int instance, LogService logger, CancellationToken cancellationToken, Func<bool>? stopEarly = null)
        {
            if (!await OpenHealPopupAsync(character, instance, logger, cancellationToken)) return 0;
            CastleBattleStatus.Set(character, CastleBattlePhase.Healing);
            await ReadInjuredCountAsync(character, instance, logger);

            // each pass first tries ~10% more than last time and climbs while the help covers it; a batch it doesn't cover
            // goes to what the help covers (Healing timer) for the rest of the pass
            var batch = new HealBatch { Amount = RaiseHealAmount(settings.HealAmountFor(character)) };
            int healed = 0;
            int lastCovered = 0;
            for (int round = 0; round < MaxHealRounds && stopEarly?.Invoke() != true; round++)
            {
                var button = await ReadHealButtonAsync(instance, logger);
                if (button == HealButton.None) break;
                if (button == HealButton.Heal)
                {
                    await StartBatchAsync(batch, round, instance, logger, cancellationToken);
                    button = HealButton.Help;   // Heal turns into Help: tapped at once (the check after Help guards Speedups)
                }
                if (!await FinishBatchAsync(button, character, batch, instance, logger, cancellationToken)) continue;
                healed++;
                lastCovered = batch.Typed?.Value ?? batch.Amount;
                CastleBattleStatus.CountHeal(character);
                batch.Climb(character, logger);
            }

            SaveHealAmount(character, settings, batch, healed, lastCovered, logger);
            await ReadInjuredCountAsync(character, instance, logger);
            await CloseHealPopupAsync(instance, logger, cancellationToken);
            return healed;
        }

        /// <summary>Only an amount that healed (or one lowered after a failure) is kept: an untried raise is not</summary>
        private static void SaveHealAmount(string character, CastleBattleSettings settings, HealBatch batch, int healed, int lastCovered, LogService logger)
        {
            int keep = batch.Capped || lastCovered == 0 ? batch.Amount : lastCovered;
            if (healed > 0 || keep < settings.HealAmountFor(character)) settings.SetHealAmountFor(character, keep);
            logger.LogInfo($"[{character}] Castle Battle: healed {healed} batches, batch now {keep}");
        }

        /// <summary>The heal batch of one pass</summary>
        private sealed class HealBatch
        {
            private const int ClimbEvery = 5;   // covered batches in a row before trying 25% more (60 when ~240 was free, 2026-12-19)

            public int Amount { get; set; }
            public (int Type, int Value)? Typed { get; set; }
            /// <summary>The Healing bar's timer right after Heal, before the allies' help</summary>
            public TimeSpan? FullTime { get; set; }
            /// <summary>A batch failed this pass: <see cref="Amount"/> is what the help covers, no more climbing</summary>
            public bool Capped { get; set; }
            private int _streak;

            public void Climb(string character, LogService logger)
            {
                if (Capped || ++_streak < ClimbEvery) return;
                _streak = 0;
                Amount = ClimbHealAmount(Amount);
                logger.LogInfo($"[{character}] Castle Battle: help covers the batch, trying {Amount}");
            }

            public void Failed(int next)
            {
                Amount = next;
                Capped = true;
                _streak = 0;
                FullTime = null;
            }
        }

        /// <summary>Within a pass, after <c>ClimbEvery</c> covered batches: 25% more, rounded to tens</summary>
        internal static int ClimbHealAmount(int amount) => Math.Max(amount + 10, RoundToTens(amount * 5 / 4));

        /// <summary>
        /// Help, then covered (button back to Heal) or not: wait out a short rest, else cancel with a smaller batch.
        /// Speedups already showing = healing from before this pass that the help didn't cover.
        /// </summary>
        private async Task<bool> FinishBatchAsync(HealButton button, string character, HealBatch batch, int instance, LogService logger, CancellationToken cancellationToken)
        {
            int size = batch.Typed?.Value ?? batch.Amount;
            if (button == HealButton.Help && await HelpCoveredAsync(character, size, instance, logger, cancellationToken)) return true;
            var (covered, next, cancelled) = await HandleUncoveredBatchAsync(character, batch.Amount, size, batch.FullTime, instance, logger, cancellationToken);
            // from now on the batch the help covers (waited out too: then only the batch box is retyped)
            batch.Failed(next);
            if (cancelled) batch.Typed = null;   // Cancel healing refills the boxes: type them all again
            return covered;
        }

        private const int InjuredReadEvery = 10;   // rounds between injured-count reads while the same batch repeats

        /// <summary>
        /// Heal with the batch. Kept quick for repeats (an auto-clicker on Heal/Help healed faster by hand, user 2026-12-19):
        /// the injured counts are read only for a new batch and every <see cref="InjuredReadEvery"/> rounds, the Healing
        /// timer only for a new batch (the same batch takes the same time).
        /// </summary>
        private async Task StartBatchAsync(HealBatch batch, int round, int instance, LogService logger, CancellationToken cancellationToken)
        {
            bool readInjured = batch.Typed == null || round % InjuredReadEvery == 0;
            var now = await StartHealAsync(batch.Amount, batch.Typed, readInjured, instance, logger, cancellationToken);
            if (now != batch.Typed || batch.FullTime == null) batch.FullTime = await ReadHealTimerAsync(instance, logger);
            batch.Typed = now;
        }

        /// <summary>
        /// Puts the batch on one troop type (infantry, cavalry or archers; 0 in the other boxes): the one typed last while
        /// it has a full batch left, else the one with the most injured. Types only when that changed, then Heal. Returns what is in the boxes now.
        /// </summary>
        private async Task<(int Type, int Value)?> StartHealAsync(int amount, (int Type, int Value)? typed, bool readInjured, int instance, LogService logger, CancellationToken cancellationToken)
        {
            var screenshot = readInjured ? await TakeScreenshotAsync(instance, logger) : null;
            // unread counts (null) keep the typed batch: no retyping
            var injured = screenshot != null ? ReadInjured(screenshot) : new int?[3];
            var want = PickHealTarget(injured, amount, typed);
            // same type, new size (the batch climbing): the other boxes are still 0, only this one is retyped
            if (typed is { } last && last.Type == want.Type && last.Value != want.Value)
                await TypeIntoBoxAsync(HealBoxes[want.Type], want.Value, instance, logger, cancellationToken);
            else if (typed != want) await TypeHealAmountAsync(want.Type, want.Value, injured, instance, logger, cancellationToken);
            await ClickAsync(instance, logger, HealHelpPoint);
            await Task.Delay(500, cancellationToken);   // Heal turns into Help, tapped next
            return want;
        }

        /// <summary>
        /// The box and amount for the next batch: the type typed last while it has a full batch left (retyping three boxes
        /// costs ~15 s), else the one with the most injured; a type with fewer injured than the batch gets what is left.
        /// </summary>
        internal static (int Type, int Value) PickHealTarget(int?[] injured, int amount, (int Type, int Value)? typed)
        {
            int type = typed is { } last && (injured[last.Type] ?? amount) >= amount ? last.Type : Array.IndexOf(injured, injured.Max());
            if (type < 0 || injured[type] == null) type = typed?.Type ?? 0;   // counts didn't read: keep the last type
            int value = injured[type] is int count && count > 0 ? Math.Min(amount, count) : amount;
            return (type, value);
        }

        /// <summary>Injured infantry, cavalry and archers from the popup rows ("Truegold Infantry 38,790"); null where unreadable</summary>
        internal static int?[] ReadInjured(byte[] screenshot)
        {
            var counts = new int?[HealRowTitleAreas.Length];
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            for (int i = 0; i < counts.Length; i++)
            {
                string text = MaskedTextOcr.Read(image, HealRowTitleAreas[i], new Scalar(0, 0, 0), new Scalar(180, 255, 110), null);
                var m = Regex.Match(text, @"(\d[\d,.]*)\s*$", RegexOptions.None, RegexTimeouts.Default);
                if (m.Success && int.TryParse(m.Groups[1].Value.Replace(",", "").Replace(".", ""), out int n)) counts[i] = n;
            }
            return counts;
        }

        /// <summary>Help, then: did the allies' help cover the batch (button back to Heal) or not (Speedups)?</summary>
        private async Task<bool> HelpCoveredAsync(string character, int amount, int instance, LogService logger, CancellationToken cancellationToken)
        {
            await ClickAsync(instance, logger, HealHelpPoint);
            // the allies' helps arrive over a few seconds (late ones after ~5 s seen 2026-11-21): only Speedups that stays is a batch too big
            for (int i = 0; i < 8; i++)
            {
                await Task.Delay(700, cancellationToken);
                if (await ReadHealButtonAsync(instance, logger) != HealButton.Speedups) return true;
            }
            logger.LogInfo($"[{character}] Castle Battle: {amount} troops is too many to heal for free");
            return false;
        }

        private async Task<bool> OpenHealPopupAsync(string character, int instance, LogService logger, CancellationToken cancellationToken)
        {
            var icon = await FindHealIconAsync(instance, logger);
            if (icon.found) await ClickCenterInRectAsync(instance, logger, icon.rect);
            else
            {
                // no heal icon = nothing injured (both characters 14:35 UTC 2026-12-20): else the unknown count blocked every join
                if (CastleBattleStatus.Flamedragon) _injured[character] = 0;
                return false;
            }
            await Task.Delay(1500, cancellationToken);
            if ((await MatchAsync(HealTitleTemplate, HealTitleArea, Threshold, instance, logger)).found) return true;
            logger.LogWarning($"[{character}] Castle Battle: the heal icon did not open Heal Injured");
            return false;
        }

        /// <summary>The battle or the normal heal icon; looks a few times, as the icon can change while it animates</summary>
        private async Task<(bool found, Rectangle rect)> FindHealIconAsync(int instance, LogService logger)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0) await Task.Delay(700);
                var icon = await MatchAsync(BattleHealIconTemplate, HealIconArea, Threshold, instance, logger);
                if (!icon.found) icon = await MatchAsync(HealIconTemplate, HealIconArea, HealThreshold, instance, logger);
                if (!icon.found) icon = await MatchAsync(HealingIconTemplate, HealIconArea, HealingIconThreshold, instance, logger);
                if (icon.found) return (true, icon.rect);
            }
            return (false, Rectangle.Empty);
        }

        /// <summary>The right button of the open Heal Injured popup; None when the popup is gone or the button is none of these</summary>
        private async Task<HealButton> ReadHealButtonAsync(int instance, LogService logger)
        {
            if (!(await MatchAsync(HealTitleTemplate, HealTitleArea, Threshold, instance, logger)).found) return HealButton.None;
            // button texts: 0.99 on their own button, <= 0.41 on the others
            if ((await MatchAsync(HealButtonSpeedupsTemplate, HealHelpButtonArea, Threshold, instance, logger)).found) return HealButton.Speedups;
            if ((await MatchAsync(HealButtonHelpTemplate, HealHelpButtonArea, Threshold, instance, logger)).found) return HealButton.Help;
            if ((await MatchAsync(HealButtonHealTemplate, HealHelpButtonArea, Threshold, instance, logger)).found) return HealButton.Heal;
            return HealButton.None;
        }

        /// <summary>The batch in one box (0 = infantry, 1 = cavalry, 2 = archers), 0 in the other two</summary>
        private async Task TypeHealAmountAsync(int type, int amount, int?[] injured, int instance, LogService logger, CancellationToken cancellationToken)
        {
            // the popup (and Cancel healing) can fill boxes to their max, also rows below the fold: Quick Select clears them all.
            // When that fails, zero the three visible boxes as before. A type with no injured has no row (the rows below move up):
            // skip rows without a count, or the input bar's OK lands on the bottom bar's Town and closes the popup.
            if (!await ClearHealBoxesAsync(instance, logger, cancellationToken))
            {
                bool anyRead = injured.Any(n => n != null);
                for (int i = 0; i < HealBoxes.Length; i++)
                {
                    if (i != type && (!anyRead || injured[i] != null)) await TypeIntoBoxAsync(HealBoxes[i], 0, instance, logger, cancellationToken);
                }
            }
            await TypeIntoBoxAsync(HealBoxes[type], amount, instance, logger, cancellationToken);
        }

        /// <summary>Every heal box to 0 with Quick Select (it toggles: a tap at none filled fills them all, so look between taps)</summary>
        private async Task<bool> ClearHealBoxesAsync(int instance, LogService logger, CancellationToken cancellationToken)
        {
            // a popup refilled to the max took three taps to clear (the first two change nothing, 2026-12-19): look after each tap
            var none = await MatchAsync(HealNoneSelectedTemplate, HealSummaryArea, Threshold, instance, logger);
            if (none.found) return true;
            double confidence = none.confidence;
            for (int tap = 0; tap < 3; tap++)
            {
                // the same spot is Cancel healing while a batch heals: only tap it next to Heal
                if (await ReadHealButtonAsync(instance, logger) != HealButton.Heal) break;
                await ClickAsync(instance, logger, QuickSelectPoint);
                bool cleared = await PollAsync(async () =>
                {
                    none = await MatchAsync(HealNoneSelectedTemplate, HealSummaryArea, Threshold, instance, logger);
                    confidence = none.confidence;
                    return none.found;
                }, 2, cancellationToken);   // ~1.7 s: llsa and Asli needed 3 taps, the first two showed nothing, the third cleared within 1 s (2026-12-19)
                if (cleared) return true;
            }
            logger.LogWarning($"Castle Battle: Quick Select did not clear the heal boxes ({confidence:F2}), zeroing them one by one");
            await SaveDebugScreenshotAsync(instance, logger, $"heal-not-cleared-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "castlebattle"));
            return false;
        }

        private async Task TypeIntoBoxAsync(System.Drawing.Point box, int value, int instance, LogService logger, CancellationToken cancellationToken)
        {
            await ClickAsync(instance, logger, box);
            await Task.Delay(1200, cancellationToken);
            await TypeIntoFocusedFieldAsync(instance, logger, value.ToString());
            await Task.Delay(800, cancellationToken);
            await ClickAsync(instance, logger, NumberOkPoint);
            await Task.Delay(1000, cancellationToken);
        }

        /// <summary>
        /// Speedups after the help: 15 s or less left = wait it out, then go on with the batch the help covers (a 54 s wait left llsa idle, 2026-12-19);
        /// else cancel and go on with the batch the help covers, from the time it took off (halved when the timer didn't read).
        /// </summary>
        private async Task<(bool Covered, int Amount, bool Cancelled)> HandleUncoveredBatchAsync(string character, int amount, int batch, TimeSpan? fullTime, int instance, LogService logger, CancellationToken cancellationToken)
        {
            var left = await ReadHealTimerAsync(instance, logger);
            if (left <= WaitOutHealing)
            {
                logger.LogInfo($"[{character}] Castle Battle: {left.Value.TotalSeconds:0} s left on the batch, waiting, then a smaller batch");
                await Task.Delay(left.Value + TimeSpan.FromSeconds(2), cancellationToken);
                return (true, fullTime == null ? amount : NextHealAmount(batch, fullTime, left), false);
            }
            int next = NextHealAmount(batch, fullTime, left);
            var (covered, newAmount) = await CancelTooBigBatchAsync(character, amount, next, instance, logger, cancellationToken);
            return (covered, newAmount, true);
        }

        /// <summary>A batch the help didn't cover: cancel it and go on with <paramref name="next"/>. Healed = the help came in late after all.</summary>
        private async Task<(bool Healed, int Amount)> CancelTooBigBatchAsync(string character, int amount, int next, int instance, LogService logger, CancellationToken cancellationToken)
        {
            var cancel = await CancelHealingAsync(instance, logger, cancellationToken);
            if (cancel != CancelResult.Cancelled) return (cancel == CancelResult.HealedAnyway, amount);
            logger.LogInfo($"[{character}] Castle Battle: heal amount lowered to {next}");
            return (false, next);
        }

        // Healing bar's timer ("00:06:31", white on green, left of the orange "-"); 2026-12-19: 310 troops still had 6:31 after the help
        private static readonly Rectangle HealTimerArea = new Rectangle(445, 828, 115, 34);
        private const double HealMargin = 0.9;   // the helps vary a little with who is online
        private static readonly TimeSpan WaitOutHealing = TimeSpan.FromSeconds(15);   // less left after the help: wait instead of cancelling (a cancel + retype takes ~10 s)

        private async Task<TimeSpan?> ReadHealTimerAsync(int instance, LogService logger)
        {
            await Task.Delay(600);   // past the 500 ms screenshot cache
            var screenshot = await TakeScreenshotAsync(instance, logger);
            return screenshot == null ? null : ReadHealTimer(screenshot);
        }

        /// <summary>The Healing bar's remaining time; null when it doesn't read</summary>
        internal static TimeSpan? ReadHealTimer(byte[] screenshot) =>
            ParseHealTimer(MaskedTextOcr.Read(screenshot, HealTimerArea, new Scalar(0, 0, 200), new Scalar(180, 60, 255), "0123456789:"));

        internal static TimeSpan? ParseHealTimer(string text)
        {
            // the whole read must be the timer: banners over the bar ("70 Soldiers healed!") gave "414:10:31" on 2026-12-19
            var m = Regex.Match(text ?? "", @"^\s*(\d{2}):(\d{2}):(\d{2})\s*$", RegexOptions.None, RegexTimeouts.Default);
            if (!m.Success) return null;
            int h = int.Parse(m.Groups[1].Value), min = int.Parse(m.Groups[2].Value), s = int.Parse(m.Groups[3].Value);
            return h < 24 && min < 60 && s < 60 ? new TimeSpan(h, min, s) : null;
        }

        /// <summary>
        /// The batch the help covers: the healing time is per troop, so the time the help took off (<paramref name="full"/> -
        /// <paramref name="left"/>) covers that share of <paramref name="batch"/>; 90% of it, rounded down to tens. Without both
        /// times (or a timer that didn't drop) the batch is halved.
        /// </summary>
        internal static int NextHealAmount(int batch, TimeSpan? full, TimeSpan? left)
        {
            if (full is not { } f || left is not { } l || f <= TimeSpan.Zero || l >= f) return LowerHealAmount(batch);
            double covered = batch * (f - l).TotalSeconds / f.TotalSeconds * HealMargin;
            return Math.Max(MinHealAmount, Math.Min(batch - 10, (int)covered / 10 * 10));
        }

        /// <summary>The next pass's first try: ~10% more (at least 10), rounded to tens</summary>
        internal static int RaiseHealAmount(int amount) =>
            Math.Max(MinHealAmount, amount + Math.Max(10, RoundToTens(amount / 10)));

        /// <summary>After a batch the help didn't cover: half, rounded to tens, at least <see cref="MinHealAmount"/></summary>
        internal static int LowerHealAmount(int amount) => Math.Max(MinHealAmount, RoundToTens(amount / 2));

        private static int RoundToTens(int value) => (value + 5) / 10 * 10;

        private enum CancelResult { Cancelled, HealedAnyway, NotShown }

        /// <summary>
        /// Cancel healing > Confirm (refunds the resources). HealedAnyway when the healing finished first (a late help: on
        /// 2026-11-21 the infantry count dropped by the batch while no confirmation showed); NotShown when it still runs.
        /// </summary>
        private async Task<CancelResult> CancelHealingAsync(int instance, LogService logger, CancellationToken cancellationToken)
        {
            // that spot is Quick Select (fills every box to its max) once healing is done: tap it only while healing runs
            if (await ReadHealButtonAsync(instance, logger) != HealButton.Speedups) return CancelResult.HealedAnyway;
            await ClickAsync(instance, logger, CancelHealingPoint);
            bool shown = false;
            for (int i = 0; i < 6 && !shown; i++)
            {
                await Task.Delay(500, cancellationToken);
                shown = (await MatchAsync(HealCancelTitleTemplate, HealCancelTitleArea, Threshold, instance, logger)).found;
            }
            if (!shown)
            {
                // the tap then hit Quick Select: harmless, the next Heal types every box again
                if (await ReadHealButtonAsync(instance, logger) != HealButton.Speedups) return CancelResult.HealedAnyway;
                logger.LogWarning("Castle Battle: no Cancel healing confirmation");
                return CancelResult.NotShown;
            }
            await ClickAsync(instance, logger, CancelConfirmPoint);
            await Task.Delay(1200, cancellationToken);
            return CancelResult.Cancelled;
        }

        private async Task CloseHealPopupAsync(int instance, LogService logger, CancellationToken cancellationToken)
        {
            for (int i = 0; i < 3 && (await MatchAsync(HealTitleTemplate, HealTitleArea, Threshold, instance, logger)).found; i++)
            {
                await ClickAsync(instance, logger, HealClosePoint);
                await Task.Delay(1000, cancellationToken);
            }
        }

        internal static int CountTeal(byte[] screenshot, Rectangle area)
        {
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            using var region = new Mat(image, new Rect(area.X, area.Y, area.Width, area.Height));
            using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
            using var mask = hsv.InRange(new Scalar(80, 120, 150), new Scalar(100, 255, 255));
            return Cv2.CountNonZero(mask);
        }

        #endregion

        #region March state

        private async Task<MarchInfo> ReadMarchesAsync(string character, int instance, LogService logger)
        {
            var info = await ReadMarchTrackerAsync(instance, logger);
            logger.LogInfo($"[{character}] Castle Battle: marching {info.Busy}/{info.Total}, first row '{info.FirstRow}' ({Classify(info)})");
            return info;
        }

        /// <summary>Phase from the tracker's first row. Unknown texts are logged by the caller so they can be added.</summary>
        internal static CastleBattlePhase Classify(MarchInfo info)
        {
            string text = info.FirstRow.ToLowerInvariant();
            if (info.Busy == 0 && text.Length == 0) return CastleBattlePhase.WaitingForRally;
            if (text.Contains("rally")) return CastleBattlePhase.JoinedWaitingToMarch;
            if (text.Contains("garris") || text.Contains("station")) return CastleBattlePhase.Garrisoned;
            if (text.Contains("return")) return CastleBattlePhase.MarchingBack;
            if (Regex.IsMatch(text, @"x\s*[:;.]?\s*\d", RegexOptions.None, RegexTimeouts.Default)) return CastleBattlePhase.MarchingToTarget;
            return info.Busy == 0 ? CastleBattlePhase.WaitingForRally : CastleBattlePhase.MarchingToTarget;
        }

        private static void ReportMarchState(string character, MarchInfo info)
        {
            var phase = Classify(info);
            string detail = info.Total > 0 ? $"marches {info.Busy}/{info.Total}" : "";
            CastleBattleStatus.Set(character, phase, detail);
        }

        /// <summary>The percentage under the heal icon, from a fresh screenshot</summary>
        private async Task<int?> ReadHealPercentAsync(int instance, LogService logger)
        {
            var screenshot = await TakeScreenshotAsync(instance, logger);
            return screenshot == null ? null : ReadHealPercent(screenshot);
        }

        /// <summary>
        /// The percentage under the heal icon (green "36%", orange "89%"); null when there is no icon (nothing injured)
        /// or it doesn't read.
        /// </summary>
        internal static int? ReadHealPercent(byte[] screenshot)
        {
            string text = MaskedTextOcr.Read(screenshot, HealPercentArea, new Scalar(10, 120, 170), new Scalar(85, 255, 255), "0123456789%");
            var m = Regex.Match(text, @"(\d{1,3})", RegexOptions.None, RegexTimeouts.Default);
            return m.Success && int.Parse(m.Groups[1].Value) <= 100 ? int.Parse(m.Groups[1].Value) : null;
        }

        #endregion

        #region Join rallies

        /// <summary>Alliance > War, then join every rally with a green "+" while march queues are free. Returns the joins.</summary>
        private async Task<int> JoinRalliesAsync(AccountSettings account, string character, CastleBattleSettings settings, MarchInfo march, LogService logger, CancellationToken cancellationToken)
        {
            int instance = account.InstanceNumber;
            var phase = Classify(march);
            if (!march.HasFreeQueue || phase != CastleBattlePhase.WaitingForRally)
            {
                logger.LogInfo($"[{character}] Castle Battle: already busy ({CastleBattleStatus.Describe(phase)}), not joining");
                CastleBattleStatus.Set(character, phase);
                return 0;
            }
            if (!await OpenWarAsync(character, instance, logger, cancellationToken)) return 0;

            int joined = 0;
            int free = march.Total > 0 ? march.Total - march.Busy : MaxJoinsPerPass;
            // a "+" that opened no deploy screen (the rally just joined stays green for a moment, or it just left) is skipped
            var tried = new List<int>();
            for (int attempt = 0; attempt < MaxJoinsPerPass + 3 && joined < Math.Min(free, MaxJoinsPerPass); attempt++)
            {
                var buttons = await FindJoinButtonsWithScrollAsync(character, instance, logger, cancellationToken, tried);
                logger.LogInfo($"[{character}] Castle Battle: {buttons.Count} rallies to join ({buttons.Count(b => b.Defensive)} Def. Lineup)");
                if (buttons.Count == 0) break;
                tried.Add(buttons[0].Center.Y);
                if (!await JoinButtonAsync(character, settings, buttons[0], instance, logger, cancellationToken)) continue;
                joined++;
                CastleBattleStatus.CountJoin(character);
                await Task.Delay(2000, cancellationToken);  // let the list refresh: the joined "+" turns grey
            }
            if (joined == 0) CastleBattleStatus.Set(character, CastleBattlePhase.WaitingForRally);

            await LeaveWarAsync(instance, logger, cancellationToken);
            return joined;
        }

        /// <summary>Blue "Def. Lineup" row: defending our building, so the defensive team flag; red "Rally": the offensive one</summary>
        private Task<bool> JoinButtonAsync(string character, CastleBattleSettings settings, JoinButton button, int instance, LogService logger, CancellationToken cancellationToken)
        {
            int team = button.Defensive ? settings.DefensiveTeam : settings.OffensiveTeam;
            CastleBattleStatus.Set(character, button.Defensive ? CastleBattlePhase.SendingDefense : CastleBattlePhase.JoiningRally);
            return JoinAsync(character, button.Center, team, instance, logger, cancellationToken);
        }

        #endregion
    }
}
