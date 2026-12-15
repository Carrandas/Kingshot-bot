using Bot.Core.Logging;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.IntegrationTests
{
    /// <summary>
    /// Viking Vengeance's Defense Point rewards after the event (2026-12-15): the event tab's "Even more rewards" with its
    /// red dot > Defense Point (Wilson's Bounty, Lv. 1-4 Claims) > Claim All. The strip screenshot has the other players'
    /// names blacked out.
    /// </summary>
    [TestFixture]
    public class VikingRewardsTests
    {
        private static readonly LogService Logger = new(0);

        [TestCase("viking-tab-rewards-dot.png", true)]
        [TestCase("viking-tab-no-dot.png", false)]
        [TestCase("viking-defense-claim-all.png", false)]
        public void RewardsDot_WhenRewardsWait(string screenshot, bool waiting) =>
            Assert.That(VikingVengeanceTask.HasRewardsDot(Fixtures.Load(screenshot)), Is.EqualTo(waiting));

        [TestCase("viking-tab-rewards-dot.png", true)]
        [TestCase("viking-tab-no-dot.png", true)]
        [TestCase("viking-events-strip.png", false)]
        [TestCase("viking-defense-claim-all.png", false)]
        [TestCase("er-tab-rewards-dot.png", false)]
        public void EventTab(string screenshot, bool shown) =>
            Assert.That(new VikingVengeanceTask().IsOnEventTab(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(shown));

        [TestCase("viking-defense-claim-all.png", true)]
        [TestCase("viking-defense-claimed.png", true)]
        [TestCase("viking-tab-rewards-dot.png", false)]
        [TestCase("alchemy-bonanza-claim-all.png", false)]
        public void DefensePointScreen(string screenshot, bool shown) =>
            Assert.That(new VikingVengeanceTask().IsOnDefensePoint(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(shown));

        [Test]
        public void ClaimAll_WhileRewardsWait()
        {
            var rect = new VikingVengeanceTask().FindClaimAll(Fixtures.Load("viking-defense-claim-all.png"), 0, Logger);
            Assert.That(rect, Is.Not.Null);
            Assert.That(rect!.Value.Y, Is.InRange(1170, 1200));
        }

        [Test]
        public void ClaimAll_NotOnceClaimed() =>
            Assert.That(new VikingVengeanceTask().FindClaimAll(Fixtures.Load("viking-defense-claimed.png"), 0, Logger), Is.Null);
    }
}
