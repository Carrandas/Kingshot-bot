using Bot.Core.ImageDetection;
using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Utils;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// The Eternity's Reach mode's pass (played by hand on llsa 2026-12-01, 14:00 UTC: 91,900 Copper Ores, rank 94):
    /// prep (marches home, auto-join off), then the tab's "Enter" (shows at the start; a Shield confirmation and the guide
    /// pop up first). The battlefield opens with a ~2:30 countdown, then 30 minutes. Hunting: the search button (left)
    /// centres the map on the nearest Cesares Soldiers (Lv. 1-2) and opens its card > Attack > (once: "Soldiers ... are
    /// unlimited" > Confirm) > Deploy (soldiers are unlimited and never die, the limit is the 6 march queues). Kills give
    /// Frontier XP; the Frontier Skills unlock at 200/500/900/1500/2300 XP total and are free: right, right, left, left,
    /// right. At the end a "Battle ended" card > Retreat goes back to the Events tab.
    /// Never taps the map itself: an empty tile offers a teleport.
    /// </summary>
    public partial class EternitysReachTask
    {
        private static readonly TimeSpan MarchesHomeTimeout = TimeSpan.FromMinutes(6);
        private static readonly TimeSpan EnterWindow = TimeSpan.FromMinutes(10);     // after the start: still enter
        private static readonly TimeSpan EndGrace = TimeSpan.FromMinutes(6);         // ~2:30 countdown + the result card
        private static readonly TimeSpan SkillRetry = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan SkillDotRetry = TimeSpan.FromSeconds(10);  // the red dot stays up after a failed try

        // templates 0.98-1.00 on their screen, <= 0.57 elsewhere (measured on the 2026-12-01 battle)
        private const string EnterTemplate = "enter.png";                  // cyan "Enter" on the tab at the start
        private const string SettingUpTemplate = "setting-up.png";         // "Setting up the battlefield" (registration closed, before the start)
        private const string ShieldConfirmTemplate = "shield-confirm.png"; // "Entering ... Shield ... automatically" popup
        private const string GuideTitleTemplate = "guide-title.png";       // the guide popup shown on entering
        private const string SearchTemplate = "search.png";                // battlefield: search button, left (0.94-1.00 there, <= 0.57 elsewhere)
        private const string AttackTemplate = "attack.png";                // orange Attack on a soldier's card (above or below it)
        private const string UnlimitedConfirmTemplate = "unlimited-confirm.png"; // "Soldiers ... are unlimited" popup before the first deploy
        private const string SkillsTitleTemplate = "skills-title.png";     // "Frontier Skills"
        private const string LearnSkillsTemplate = "learn-skills.png";     // a node's popup: "Learn Skills" (above or below the node)
        private const string BattleEndedTemplate = "battle-ended.png";     // the result card
        private const string RetreatTemplate = "retreat.png";

        private static readonly Rectangle EnterArea = new(150, 1120, 420, 120);
        private static readonly Rectangle PopupTextArea = new(60, 500, 600, 200);
        private static readonly Rectangle GuideTitleArea = new(200, 240, 320, 90);
        private static readonly Rectangle SearchArea = new(0, 800, 110, 140);
        private static readonly Rectangle AttackArea = new(100, 150, 520, 1030);
        private static readonly Rectangle SkillsTitleArea = new(60, 0, 340, 80);
        private static readonly Rectangle LearnSkillsArea = new(0, 150, 720, 1130);
        private static readonly Rectangle BattleEndedArea = new(150, 420, 420, 120);
        private static readonly Rectangle RetreatArea = new(40, 760, 330, 100);
        private static readonly Rectangle DeployArea = new(0, 1120, 720, 160);   // the deploy screen's Deploy (1.00 there, <= 0.18 on the battlefield)

        private static readonly Point EnterPoint = new(360, 1180);
        private static readonly Point PopupConfirmPoint = new(512, 789);     // Shield popup: Confirm (Cancel at the left)
        private static readonly Point UnlimitedConfirmPoint = new(360, 789);
        private static readonly Point GuideClosePoint = new(636, 284);
        private static readonly Point SearchPoint = new(45, 870);
        private static readonly Point SkillsPoint = new(45, 960);            // the EXP flask with "779/900" under it
        private static readonly Point DeployButtonPoint = new(360, 1215);

        /// <summary>The screens and buttons the battle pass looks for</summary>
        public enum BattleScreen { Enter, SettingUp, Shield, Guide, Battlefield, Attack, Unlimited, Deploy, Skills, LearnSkills, BattleEnded, Retreat }

        private static readonly System.Collections.Generic.Dictionary<BattleScreen, (string Template, Rectangle Area)> Screens = new()
        {
            [BattleScreen.Enter] = (EnterTemplate, EnterArea),
            [BattleScreen.SettingUp] = (SettingUpTemplate, EnterArea),
            [BattleScreen.Shield] = (ShieldConfirmTemplate, PopupTextArea),
            [BattleScreen.Guide] = (GuideTitleTemplate, GuideTitleArea),
            [BattleScreen.Battlefield] = (SearchTemplate, SearchArea),
            [BattleScreen.Attack] = (AttackTemplate, AttackArea),
            [BattleScreen.Unlimited] = (UnlimitedConfirmTemplate, PopupTextArea),
            [BattleScreen.Deploy] = (DeployButtonTemplate, DeployArea),
            [BattleScreen.Skills] = (SkillsTitleTemplate, SkillsTitleArea),
            [BattleScreen.LearnSkills] = (LearnSkillsTemplate, LearnSkillsArea),
            [BattleScreen.BattleEnded] = (BattleEndedTemplate, BattleEndedArea),
            [BattleScreen.Retreat] = (RetreatTemplate, RetreatArea),
        };

        /// <summary>Where <paramref name="screen"/>'s template is on the screenshot (found = above the threshold)</summary>
        internal (bool found, Rectangle rect) Find(byte[] screenshot, BattleScreen screen, int instance, LogService logger)
        {
            var (template, area) = Screens[screen];
            var match = MatchScreenshot(screenshot, template, area, Threshold, instance, logger);
            return (match.found, match.rect);
        }

        private bool Sees(byte[] screenshot, BattleScreen screen, int instance, LogService logger) => Find(screenshot, screen, instance, logger).found;

        private async Task<(bool found, Rectangle rect)> FindAsync(BattleScreen screen, int instance, LogService logger)
        {
            var screenshot = await TakeScreenshotAsync(instance, logger);
            return screenshot == null ? (false, Rectangle.Empty) : Find(screenshot, screen, instance, logger);
        }

        /// <summary>Frontier Skill nodes in the order to learn: Lv. 1 right, Lv. 2 right, Lv. 3 left, Lv. 4 left, Lv. 5 right</summary>
        internal static readonly Point[] SkillPath = { new(518, 568), new(535, 716), new(170, 880), new(153, 1040), new(590, 1190) };

        private async Task<TaskExecutionDetails> RunBattleAsync(AccountSettings account, string character, LogService logger, CancellationToken ct)
        {
            int instance = account.InstanceNumber;
            var startUtc = EternitysReachStatus.StartUtc ?? DateTime.UtcNow;
            var locator = new LocatorService(logger, account, TaskType);
            await locator.EnsureViewAsync(ViewType.MapView, instance, ct);

            // started by hand, the start is a guess ("now"): prep anyway
            if (DateTime.UtcNow < startUtc + TimeSpan.FromMinutes(1)) await PrepAsync(character, locator, instance, logger, ct);

            EternitysReachStatus.SetState("waiting for the battle");
            var entered = await EnterBattlefieldAsync(character, startUtc, instance, logger, ct);
            if (entered == null)
            {
                await SaveDebugScreenshotAsync(instance, logger, $"no-enter-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "eternitysreach"));
                await locator.EnsureViewAsync(ViewType.BaseView, instance, ct);
                return TaskExecutionDetails.Failed("Could not enter the battlefield");
            }

            var (sent, skills, ended) = await PlayAsync(character, entered.Value, account.EternitysReachSettings.EventLength, instance, logger, ct);
            string result = $"sent {sent} attacks, learned {skills} skills{(ended ? "" : ", no result card seen")}";
            if (ended) result += "; " + await ClaimRewardsAfterBattleAsync(instance, logger, ct);
            logger.LogInfo($"[{character}] Eternity's Reach: {result}");
            EternitysReachStatus.SetState(result);
            await locator.EnsureViewAsync(ViewType.BaseView, instance, ct);
            return TaskExecutionDetails.Succeeded(result);
        }

        /// <summary>Before the start: every gathering march home and auto-join off (as asked; the battlefield's soldiers are separate)</summary>
        private async Task PrepAsync(string character, LocatorService locator, int instance, LogService logger, CancellationToken ct)
        {
            EternitysReachStatus.SetState("calling the marches home");
            string recalled = await RecallMarchesAsync(character, instance, logger, ct);
            string autoJoin = await SwitchAutoJoinOffAsync(character, instance, logger, ct);
            await locator.EnsureViewAsync(ViewType.MapView, instance, ct);
            if (!await WaitForMarchesHomeAsync(MarchesHomeTimeout, instance, logger, ct))
                logger.LogWarning($"[{character}] Eternity's Reach: marches still out after {MarchesHomeTimeout.TotalMinutes:F0} min");
            logger.LogInfo($"[{character}] Eternity's Reach: {recalled}, {autoJoin}");
            await locator.EnsureViewAsync(ViewType.BaseView, instance, ct);
        }

        /// <summary>Events > Eternity's Reach, wait for "Enter", then through the Shield popup and the guide onto the battlefield</summary>
        /// <returns>The battle's start (the tab's countdown when it showed one), or null when the battlefield didn't open</returns>
        private async Task<DateTime?> EnterBattlefieldAsync(string character, DateTime startUtc, int instance, LogService logger, CancellationToken ct)
        {
            if (!await OpenTabAsync(instance, logger, ct)) return null;
            // the tab's own countdown wins (a start guessed from the slot or "now" when started by hand)
            if (await ReadCountdownAsync(instance, logger) is TimeSpan countdown)
            {
                startUtc = EternitysReachMode.StartFromCountdown(DateTime.UtcNow, countdown);
                logger.LogInfo($"[{character}] Eternity's Reach: the tab says the battle opens at {startUtc:HH:mm} UTC");
            }
            while (!(await FindAsync(BattleScreen.Enter, instance, logger)).found)
            {
                // "Setting up the battlefield" until the start: keep waiting (a guessed start can be early)
                bool settingUp = (await FindAsync(BattleScreen.SettingUp, instance, logger)).found;
                if (!settingUp && DateTime.UtcNow > startUtc + EnterWindow) return null;
                if (DateTime.UtcNow > startUtc + EnterWindow + EnterWindow) return null;
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
            var enterUtc = DateTime.UtcNow;
            logger.LogInfo($"[{character}] Eternity's Reach: entering the battlefield");
            await ClickAsync(instance, logger, EnterPoint);
            if (!await PassEntryPopupsAsync(instance, logger, ct)) return null;
            return enterUtc > startUtc ? enterUtc : startUtc;   // a guessed start: "Enter" shows at the real one
        }

        /// <summary>The Shield confirmation, then the guide (each can be missing), until the battlefield's search button shows</summary>
        private async Task<bool> PassEntryPopupsAsync(int instance, LogService logger, CancellationToken ct)
        {
            for (int i = 0; i < 20; i++)
            {
                await Task.Delay(1500, ct);
                var screenshot = await TakeScreenshotAsync(instance, logger);
                if (screenshot == null) continue;
                if (Sees(screenshot, BattleScreen.Shield, instance, logger))
                    await ClickAsync(instance, logger, PopupConfirmPoint);
                else if (Sees(screenshot, BattleScreen.Guide, instance, logger))
                    await ClickAsync(instance, logger, GuideClosePoint);
                else if (Sees(screenshot, BattleScreen.Battlefield, instance, logger))
                    return true;
            }
            return false;
        }

        /// <summary>Until the result card (or the time is up): learn the next skill when due, keep the march queues hunting</summary>
        private async Task<(int sent, int skills, bool ended)> PlayAsync(string character, DateTime startUtc, TimeSpan length, int instance, LogService logger, CancellationToken ct)
        {
            var deadline = startUtc + length + EndGrace;
            int sent = 0, skills = 0;
            var nextSkillTry = DateTime.UtcNow + SkillRetry;
            var lastSkillTry = DateTime.MinValue;
            while (DateTime.UtcNow < deadline)
            {
                await WaitIfPausedAsync(ct);
                var screenshot = await TakeScreenshotAsync(instance, logger);
                if (screenshot == null) { await Task.Delay(2000, ct); continue; }

                if (Sees(screenshot, BattleScreen.BattleEnded, instance, logger))
                {
                    await SaveDebugScreenshotAsync(instance, logger, $"result-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "eternitysreach"));
                    await RetreatAsync(instance, logger, ct);
                    return (sent, skills, true);
                }
                if (!Sees(screenshot, BattleScreen.Battlefield, instance, logger))
                {
                    // a popup or screen of ours left open: the deploy screen's back arrow / a card; give it a moment
                    await RecoverToBattlefieldAsync(screenshot, instance, logger, ct);
                    continue;
                }

                if (skills < SkillPath.Length && SkillTryDue(screenshot, nextSkillTry, lastSkillTry))
                {
                    skills += await LearnSkillsAsync(character, skills, instance, logger, ct);
                    lastSkillTry = DateTime.UtcNow;
                    nextSkillTry = lastSkillTry + SkillRetry;
                    EternitysReachStatus.SetState($"hunting: {sent} attacks, {skills} skills");
                    continue;
                }

                if (ReadMarchTracker(screenshot).HasFreeQueue && await AttackNearestAsync(instance, logger, ct))
                {
                    sent++;
                    EternitysReachStatus.SetState($"hunting: {sent} attacks, {skills} skills");
                    continue;
                }
                await Task.Delay(3000, ct);
            }
            return (sent, skills, false);
        }

        /// <summary>
        /// Time to open the skills: the EXP flask's red dot (a skill can be learned) or the minute's fallback. Kills give
        /// copper only once skill 1 is learned; with the minute alone llsa learned it at 450 XP instead of 200 (2026-12-15).
        /// </summary>
        private static bool SkillTryDue(byte[] screenshot, DateTime nextTry, DateTime lastTry) =>
            DateTime.UtcNow >= nextTry || (DateTime.UtcNow >= lastTry + SkillDotRetry && HasSkillDot(screenshot));

        // the red dot at the EXP flask's top right (63-78, 927-941): ~190 red pixels with it, 0 without
        private static readonly OpenCvSharp.Rect SkillDotArea = new(50, 915, 45, 40);
        private const int MinSkillDotPixels = 60;

        /// <summary>True when the battlefield's EXP flask carries its red dot: a Frontier Skill is ready to learn</summary>
        internal static bool HasSkillDot(byte[] screenshot) => CountRedDotPixels(screenshot, SkillDotArea) >= MinSkillDotPixels;

        /// <summary>The bright saturated red pixels (a notification dot) in an area</summary>
        internal static int CountRedDotPixels(byte[] screenshot, OpenCvSharp.Rect area)
        {
            using var lease = DecodedScreenshotCache.Acquire(screenshot);
            var hsv = lease.HsvChannels;
            using var h = new OpenCvSharp.Mat(hsv[0], area);
            using var s = new OpenCvSharp.Mat(hsv[1], area);
            using var v = new OpenCvSharp.Mat(hsv[2], area);
            using var low = h.InRange(0, 8);
            using var high = h.InRange(172, 180);
            using var red = new OpenCvSharp.Mat();
            OpenCvSharp.Cv2.BitwiseOr(low, high, red);
            using var sat = s.InRange(150, 255);
            using var bright = v.InRange(150, 255);
            OpenCvSharp.Cv2.BitwiseAnd(red, sat, red);
            OpenCvSharp.Cv2.BitwiseAnd(red, bright, red);
            return OpenCvSharp.Cv2.CountNonZero(red);
        }

        /// <summary>Search > the card's Attack > (Confirm the "unlimited" note) > Deploy; false when nothing was sent (queues full, not started)</summary>
        private async Task<bool> AttackNearestAsync(int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, SearchPoint);
            await Task.Delay(1800, ct);
            var card = await TakeScreenshotAsync(instance, logger);
            if (card == null) return false;
            var attack = Find(card, BattleScreen.Attack, instance, logger);
            if (!attack.found) return false;
            if (IsTargeted(card))
            {
                // a march of ours is already on its way (search keeps picking the nearest soldier): wait for it
                await Task.Delay(3000, ct);
                return false;
            }
            await ClickCenterInRectAsync(instance, logger, attack.rect);

            for (int i = 0; i < 4; i++)
            {
                await Task.Delay(1000, ct);
                var screenshot = await TakeScreenshotAsync(instance, logger);
                if (screenshot == null) continue;
                if (Sees(screenshot, BattleScreen.Unlimited, instance, logger))
                {
                    await ClickAsync(instance, logger, UnlimitedConfirmPoint);
                    continue;
                }
                if (Sees(screenshot, BattleScreen.Deploy, instance, logger))
                {
                    await ClickAsync(instance, logger, DeployButtonPoint);
                    await Task.Delay(1500, ct);
                    return true;
                }
            }
            // no deploy screen: every queue is out, or the battle hasn't started; the card stays until the next search
            await Task.Delay(4000, ct);
            return false;
        }

        /// <summary>The Frontier Skills screen: the path's next nodes while each shows "Learn Skills"; the number learned</summary>
        private async Task<int> LearnSkillsAsync(string character, int learned, int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, SkillsPoint);
            if (!await WaitForAsync(async () => (await FindAsync(BattleScreen.Skills, instance, logger)).found,
                    TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(500), ct))
                return 0;

            int count = 0;
            for (int i = learned; i < SkillPath.Length; i++)
            {
                await ClickAsync(instance, logger, SkillPath[i]);
                await Task.Delay(1200, ct);
                var screenshot = await TakeScreenshotAsync(instance, logger);
                if (screenshot == null || !CanLearn(screenshot, instance, logger, out var learnRect)) break;   // not unlocked yet (XP)
                await ClickCenterInRectAsync(instance, logger, learnRect);
                await Task.Delay(1200, ct);
                count++;
                logger.LogInfo($"[{character}] Eternity's Reach: learned Frontier Skill {i + 1} ({(SkillPath[i].X < 360 ? "left" : "right")})");
            }
            await ClickAsync(instance, logger, BackPoint);   // the screen's back arrow (a node's popup closes with it)
            await Task.Delay(1500, ct);
            if ((await FindAsync(BattleScreen.Skills, instance, logger)).found)
            {
                await ClickAsync(instance, logger, BackPoint);
                await Task.Delay(1500, ct);
            }
            return count;
        }

        /// <summary>
        /// A node's popup with a teal "Learn Skills": a locked node shows the same button greyed out (the tap only toasts
        /// "Skill locked"; 2026-12-01 Asli: all five "learned" at 0 XP). Mean saturation: teal 120, grey 17.
        /// </summary>
        internal bool CanLearn(byte[] screenshot, int instance, LogService logger, out Rectangle rect)
        {
            (bool found, rect) = Find(screenshot, BattleScreen.LearnSkills, instance, logger);
            return found && VoyageOfLightTask.MeanSaturation(screenshot, rect) >= LearnMinSaturation;
        }

        private const double LearnMinSaturation = 70;

        // search centres the map on the soldier; our march's dotted line ends at it (bright green chevrons: H 70-78,
        // S 165-185, V 200-255; grass V ~100). Pixels in a ring around the soldier above the card: 200-300 with a line, 0 without
        private static readonly OpenCvSharp.Point SoldierCentre = new(360, 615);
        private const int RingInner = 45, RingOuter = 130, RingBottom = 690, MinLinePixels = 40;

        /// <summary>True when one of our marches' dotted lines already leads to the searched soldier</summary>
        internal static bool IsTargeted(byte[] screenshot)
        {
            using var lease = DecodedScreenshotCache.Acquire(screenshot);
            var hsv = lease.HsvChannels;
            using var h = hsv[0].InRange(66, 82);
            using var s = hsv[1].InRange(160, 200);
            using var v = hsv[2].InRange(195, 255);
            using var line = new OpenCvSharp.Mat();
            OpenCvSharp.Cv2.BitwiseAnd(h, s, line);
            OpenCvSharp.Cv2.BitwiseAnd(line, v, line);
            using var ring = new OpenCvSharp.Mat(line.Size(), OpenCvSharp.MatType.CV_8UC1, OpenCvSharp.Scalar.All(0));
            OpenCvSharp.Cv2.Circle(ring, SoldierCentre, RingOuter, OpenCvSharp.Scalar.All(255), -1);
            OpenCvSharp.Cv2.Circle(ring, SoldierCentre, RingInner, OpenCvSharp.Scalar.All(0), -1);
            OpenCvSharp.Cv2.Rectangle(ring, new OpenCvSharp.Rect(0, RingBottom, line.Width, line.Height - RingBottom), OpenCvSharp.Scalar.All(0), -1);
            OpenCvSharp.Cv2.BitwiseAnd(line, ring, line);
            return OpenCvSharp.Cv2.CountNonZero(line) >= MinLinePixels;
        }

        /// <summary>Not on the battlefield's map: close what is open (skills screen, deploy screen, a popup)</summary>
        private async Task RecoverToBattlefieldAsync(byte[] screenshot, int instance, LogService logger, CancellationToken ct)
        {
            if (Sees(screenshot, BattleScreen.Unlimited, instance, logger))
                await ClickAsync(instance, logger, UnlimitedConfirmPoint);
            else if (Sees(screenshot, BattleScreen.Skills, instance, logger) || Sees(screenshot, BattleScreen.Deploy, instance, logger))
                await ClickAsync(instance, logger, BackPoint);
            else if (Sees(screenshot, BattleScreen.Guide, instance, logger))
                await ClickAsync(instance, logger, GuideClosePoint);
            await Task.Delay(2000, ct);
        }

        /// <summary>The result card's Retreat: back to the Events tab</summary>
        private async Task RetreatAsync(int instance, LogService logger, CancellationToken ct)
        {
            var retreat = await FindAsync(BattleScreen.Retreat, instance, logger);
            if (retreat.found) await ClickCenterInRectAsync(instance, logger, retreat.rect);
            await Task.Delay(6000, ct);
        }
    }
}
