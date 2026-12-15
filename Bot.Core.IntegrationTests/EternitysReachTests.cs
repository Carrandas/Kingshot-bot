using Bot.Core.Logging;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;
using Screen = Bot.Core.Tasks.Modules.EternitysReachTask.BattleScreen;

namespace Bot.Core.IntegrationTests
{
    /// <summary>
    /// Eternity's Reach (llsa, 2026-12-01): the Events tab signed up for 14:00 UTC with "Opens In 00:51:26", and the
    /// time slot popup (03:00, 05:00, 11:00 ended; 14:00 signed up; 16:00, 18:00 open); Asli before ("Registration
    /// closes in", "Sign up now") and after signing up for 18:00 ("Opens In 04:33:24")
    /// </summary>
    [TestFixture]
    public class EternitysReachTests
    {
        private static readonly LogService Logger = new(0);

        // The battle on llsa 2026-12-01 14:00 UTC, frame by frame (no other players' names on these):
        // er-w52 tab "Setting up the battlefield", er-j8 tab "Enter", er-b1 Shield popup, er-b2 guide, er-b3 battlefield
        // (countdown), er-s9 soldier card below the soldier, er-h1 card above it, er-v2 "unlimited" popup, er-v5 deploy
        // screen, er-k6 skills (no popup), er-k4 popup above the node, er-k7 popup below, er-end6 result card,
        // er-home1 tab after Retreat, er-r4 battlefield with a card open and 6/6 marching, er-a6 tab signed up
        private static readonly string[] Frames = { "w52", "j8", "b1", "b2", "b3", "s9", "h1", "v2", "v5", "k4", "k7", "k6", "end6", "home1", "r4", "a6" };

        [TestCase(Screen.SettingUp, "w52")]
        [TestCase(Screen.Enter, "j8")]
        [TestCase(Screen.Shield, "b1")]
        [TestCase(Screen.Guide, "b2")]
        [TestCase(Screen.Battlefield, "b3", "s9", "h1", "r4")]
        [TestCase(Screen.Attack, "s9", "h1", "r4")]
        [TestCase(Screen.Unlimited, "v2")]
        [TestCase(Screen.Deploy, "v5")]
        [TestCase(Screen.Skills, "k4", "k7", "k6")]
        [TestCase(Screen.LearnSkills, "k4", "k7")]
        [TestCase(Screen.BattleEnded, "end6")]
        [TestCase(Screen.Retreat, "end6")]
        public void BattleScreen_OnlyWhereItShows(Screen screen, params string[] shownOn)
        {
            var task = new EternitysReachTask();
            Assert.Multiple(() =>
            {
                foreach (var frame in Frames)
                    Assert.That(task.Find(Fixtures.Load($"er-{frame}.png"), screen, 0, Logger).found, Is.EqualTo(shownOn.Contains(frame)), $"{screen} on {frame}");
            });
        }

        [TestCase("s9", 360, 1115)]   // card below the soldier
        [TestCase("h1", 360, 522)]    // card above it
        public void Attack_TappedWhereTheCardIs(string frame, int x, int y)
        {
            var (found, rect) = new EternitysReachTask().Find(Fixtures.Load($"er-{frame}.png"), Screen.Attack, 0, Logger);
            Assert.That(found, Is.True);
            Assert.That(Math.Abs(rect.X + rect.Width / 2 - x) < 15 && Math.Abs(rect.Y + rect.Height / 2 - y) < 15, Is.True, $"{rect}");
        }

        [TestCase("eternitysreach-signed-up.png", 0, 51, 26)]
        [TestCase("eternitysreach-signed-up-18.png", 4, 33, 24)]
        public void Countdown_SignedUpTab(string screenshot, int h, int m, int s)
        {
            string text = EternitysReachTask.ReadCountdown(Fixtures.Load(screenshot));
            Assert.That(EternitysReachTask.ParseCountdown(text), Is.EqualTo(new TimeSpan(h, m, s)), $"read '{text}'");
        }

        [TestCase(3, 0)]
        [TestCase(14, 3)]
        [TestCase(16, 4)]
        [TestCase(18, 5)]
        public void SlotRow_FoundByItsTime(int hour, int row) =>
            Assert.That(EternitysReachTask.FindSlotRow(Fixtures.Load("eternitysreach-slots.png"), TimeSpan.FromHours(hour)), Is.EqualTo(row));

        // the battlefield shows the normal Marching tracker: the hunt sends only while a queue is free
        [TestCase("eternitysreach-marching-1of6.png", 1)]
        [TestCase("eternitysreach-marching-6of6.png", 6)]
        public void MarchTracker_OnTheBattlefield(string screenshot, int busy)
        {
            var info = RallyTaskBase.ReadMarchTracker(Fixtures.Load(screenshot));
            Assert.Multiple(() =>
            {
                Assert.That(info.Busy, Is.EqualTo(busy));
                Assert.That(info.Total, Is.EqualTo(6));
            });
        }

        // a locked node's popup shows the same "Learn Skills" greyed out (2026-12-01: tapped at 0 XP, counted as learned);
        // a learned Lv. 5 node shows "Use" instead
        [TestCase("er-learn-open.png", true)]
        [TestCase("er-learn-locked.png", false)]
        [TestCase("er-learn-use.png", false)]
        public void LearnSkills_OnlyWhenTheButtonIsTeal(string screenshot, bool canLearn) =>
            Assert.That(new EternitysReachTask().CanLearn(Fixtures.Load(screenshot), 0, Logger, out _), Is.EqualTo(canLearn));

        // search picks the nearest soldier again while our march is on its way: skip it when our dotted line leads to it
        [TestCase("er-targeted.png", true)]
        [TestCase("er-not-targeted.png", false)]
        public void Soldier_AlreadyTargeted(string screenshot, bool targeted) =>
            Assert.That(EternitysReachTask.IsTargeted(Fixtures.Load(screenshot)), Is.EqualTo(targeted));

        // the EXP flask's red dot = a skill is ready (llsa 2026-12-15: 270/500 XP with skill 1 not learned yet);
        // none at 0 XP (countdown) or with all five learned (2300/2300)
        [TestCase("er-dot-270xp.png", true)]
        [TestCase("er-b3.png", false)]
        [TestCase("er-dot-all-learned.png", false)]
        public void SkillDot_WhenASkillIsReady(string screenshot, bool ready) =>
            Assert.That(EternitysReachTask.HasSkillDot(Fixtures.Load(screenshot)), Is.EqualTo(ready));

        // the tab's Rewards button after the battle (llsa 2026-12-15): red dot while Copper Ore milestones wait
        [TestCase("er-tab-rewards-dot.png", true)]
        [TestCase("er-tab-no-dot.png", false)]
        [TestCase("er-reward-details.png", false)]
        [TestCase("er-battle-ended.png", false)]
        public void RewardsDot_WhenMilestonesWait(string screenshot, bool waiting) =>
            Assert.That(EternitysReachTask.HasRewardsDot(Fixtures.Load(screenshot)), Is.EqualTo(waiting));

        [TestCase("er-reward-details.png", true)]
        [TestCase("er-reward-details-claimed.png", true)]
        [TestCase("er-tab-rewards-dot.png", false)]
        [TestCase("er-battle-ended.png", false)]
        public void RewardDetails_Popup(string screenshot, bool shown) =>
            Assert.That(new EternitysReachTask().IsRewardDetails(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(shown));

        // Claim All (240,1035) while milestones wait; nothing once all are claimed (the 150,000 row "Not achieved")
        [Test]
        public void RewardDetails_ClaimAll()
        {
            var rect = new EternitysReachTask().FindClaim(Fixtures.Load("er-reward-details.png"), 0, Logger);
            Assert.That(rect, Is.Not.Null);
            Assert.That(rect!.Value.Y, Is.InRange(1020, 1050));
        }

        [Test]
        public void RewardDetails_NothingLeftToClaim() =>
            Assert.That(new EternitysReachTask().FindClaim(Fixtures.Load("er-reward-details-claimed.png"), 0, Logger), Is.Null);

        [Test]
        public void SlotRow_NoSuchSlot() =>
            Assert.That(EternitysReachTask.FindSlotRow(Fixtures.Load("eternitysreach-slots.png"), TimeSpan.FromHours(20)), Is.EqualTo(-1));
    }
}
