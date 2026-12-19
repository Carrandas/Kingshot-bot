using System;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.Tests
{
    /// <summary>Which Heal Injured box gets the batch (0 infantry, 1 cavalry, 2 archers)</summary>
    [TestFixture]
    public class CastleBattleHealTests
    {
        [Test]
        public void FirstBatchGoesToTheMostInjured()
        {
            Assert.That(CastleBattleTask.PickHealTarget(new int?[] { 38_790, 15_516, 50_250 }, 1000, null), Is.EqualTo((2, 1000)));
        }

        [Test]
        public void StaysOnTheTypedTypeWhileItHasAFullBatch()
        {
            // archers have more now, but infantry still has a full batch: no retyping
            Assert.That(CastleBattleTask.PickHealTarget(new int?[] { 1_000, 15_516, 50_250 }, 1000, (0, 1000)), Is.EqualTo((0, 1000)));
        }

        [Test]
        public void MovesOnWhenTheTypeRunsOut()
        {
            Assert.That(CastleBattleTask.PickHealTarget(new int?[] { 400, 15_516, 9_000 }, 1000, (0, 1000)), Is.EqualTo((1, 1000)));
        }

        [Test]
        public void HealsWhatIsLeftOfTheLastType()
        {
            Assert.That(CastleBattleTask.PickHealTarget(new int?[] { 0, 0, 350 }, 1000, (1, 1000)), Is.EqualTo((2, 350)));
        }

        [Test]
        public void UnreadableCountsKeepTheLastType()
        {
            Assert.That(CastleBattleTask.PickHealTarget(new int?[] { null, null, null }, 900, (1, 1000)), Is.EqualTo((1, 900)));
        }

        [Test]
        public void TooBigBatchReachesWhatTheHelpCoversInAFewTries()
        {
            // 2026-12-19: the help covered ~120 while the saved batch was 1,100
            int amount = 1100;
            int tries = 0;
            while (amount > 120) { amount = CastleBattleTask.LowerHealAmount(amount); tries++; }
            Assert.That(tries, Is.LessThanOrEqualTo(4));
            Assert.That(amount, Is.GreaterThanOrEqualTo(50));
        }

        [Test]
        public void NeverBelowTheMinimum()
        {
            Assert.That(CastleBattleTask.LowerHealAmount(60), Is.EqualTo(50));
        }

        [Test]
        public void NextBatchFromTheTimeTheHelpTookOff()
        {
            // 1,000 troops take 20:00; the help took 2:00 off: it covers ~100, 90% of that = 90
            int next = CastleBattleTask.NextHealAmount(1000, TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(18));
            Assert.That(next, Is.EqualTo(90));
        }

        [Test]
        public void TimerThatDidNotReadHalves()
        {
            Assert.That(CastleBattleTask.NextHealAmount(1000, null, TimeSpan.FromMinutes(18)), Is.EqualTo(500));
            Assert.That(CastleBattleTask.NextHealAmount(1000, TimeSpan.FromMinutes(20), null), Is.EqualTo(500));
            Assert.That(CastleBattleTask.NextHealAmount(1000, TimeSpan.FromMinutes(18), TimeSpan.FromMinutes(18)), Is.EqualTo(500));
        }

        [Test]
        public void NextBatchIsAlwaysSmaller()
        {
            // the help nearly covered it: 90% of it, so the same batch never fails again
            Assert.That(CastleBattleTask.NextHealAmount(300, TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(1)), Is.EqualTo(260));
            Assert.That(CastleBattleTask.NextHealAmount(100, TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(1)), Is.EqualTo(80));
        }

        [TestCase("00:06:31", 391)]
        [TestCase("01:02:03", 3723)]
        [TestCase("414:10:31", null)]
        [TestCase("1:02:03", null)]
        [TestCase("06:31", null)]
        [TestCase("", null)]
        public void ParsesTheHealingTimer(string text, int? seconds)
        {
            Assert.That(CastleBattleTask.ParseHealTimer(text)?.TotalSeconds, Is.EqualTo(seconds));
        }

        [Test]
        public void ClimbsAQuarterWithinAPass()
        {
            Assert.That(CastleBattleTask.ClimbHealAmount(60), Is.EqualTo(80));
            Assert.That(CastleBattleTask.ClimbHealAmount(200), Is.EqualTo(250));
            Assert.That(CastleBattleTask.ClimbHealAmount(20), Is.EqualTo(30));
        }

        [Test]
        public void EachPassClimbsAboutTenPercent()
        {
            Assert.That(CastleBattleTask.RaiseHealAmount(1000), Is.EqualTo(1100));
            Assert.That(CastleBattleTask.RaiseHealAmount(120), Is.EqualTo(130));
            Assert.That(CastleBattleTask.RaiseHealAmount(50), Is.EqualTo(60));
        }
    }
}
