using Bot.Core.Models;
using Bot.Core.Services;
using NUnit.Framework;

namespace Bot.Core.Tests
{
    /// <summary>Rally mode: how many rallies a pass may send and when the next pass is due</summary>
    [TestFixture]
    public class RallyModeTests
    {
        private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

        private static DateTime MinutesAgo(double minutes) => Now.AddMinutes(-minutes);

        [Test]
        public void FreeSlots_LimitMinusTheRalliesStillOut()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RallyModePlanner.FreeSlots([], 2, Now), Is.EqualTo(2));
                Assert.That(RallyModePlanner.FreeSlots([MinutesAgo(1)], 2, Now), Is.EqualTo(1));
                Assert.That(RallyModePlanner.FreeSlots([MinutesAgo(1), MinutesAgo(2)], 2, Now), Is.EqualTo(0));
                // older than the lifetime: back home
                Assert.That(RallyModePlanner.FreeSlots([MinutesAgo(1), MinutesAgo(30)], 2, Now), Is.EqualTo(1));
                // more out than the limit (the limit was lowered): never negative
                Assert.That(RallyModePlanner.FreeSlots([MinutesAgo(1), MinutesAgo(2), MinutesAgo(3)], 2, Now), Is.EqualTo(0));
            });
        }

        [Test]
        public void NextPass_NowWithAFreeSlot_ElseWhenTheOldestOutComesBack_AtMostAMinute()
        {
            var lifetime = RallyModePlanner.RallyLifetime;
            var recheck = Now + RallyModePlanner.RecheckWhileFull;
            Assert.Multiple(() =>
            {
                Assert.That(RallyModePlanner.NextPassUtc([MinutesAgo(1)], 2, null, Now), Is.EqualTo(Now));
                // full: the tracker may show one back sooner, so a look after a minute
                Assert.That(RallyModePlanner.NextPassUtc([MinutesAgo(1), MinutesAgo(3)], 2, null, Now), Is.EqualTo(recheck));
                // the oldest is back within the minute by the lifetime
                Assert.That(RallyModePlanner.NextPassUtc([MinutesAgo(1), MinutesAgo(6.5)], 2, null, Now), Is.EqualTo(MinutesAgo(6.5) + lifetime));
                // 3 out with a limit of 2: a slot frees once two have come back
                Assert.That(RallyModePlanner.NextPassUtc([MinutesAgo(1), MinutesAgo(2), MinutesAgo(6.8)], 2, null, Now), Is.EqualTo(recheck));
            });
        }

        [Test]
        public void DropReturned_TrackerCountDropsTheOldestSends()
        {
            // llsa 2026-12-11 22:58: three sent in 3 min, the tracker read 1/6
            var sends = new List<DateTime> { MinutesAgo(3), MinutesAgo(1.8), MinutesAgo(0.7) };
            RallyModePlanner.DropReturned(sends, 1, Now);
            Assert.That(sends, Is.EqualTo(new List<DateTime> { MinutesAgo(0.7) }));
        }

        [Test]
        public void DropReturned_KeepsYoungSendsAndNeverAddsBack()
        {
            Assert.Multiple(() =>
            {
                // the tracker reads 0 right after a send: the send younger than the grace stays
                var young = new List<DateTime> { MinutesAgo(0.5) };
                RallyModePlanner.DropReturned(young, 0, Now);
                Assert.That(young, Has.Count.EqualTo(1));
                // gatherers make the count higher than the sends: nothing dropped
                var busy = new List<DateTime> { MinutesAgo(2), MinutesAgo(4) };
                RallyModePlanner.DropReturned(busy, 5, Now);
                Assert.That(busy, Has.Count.EqualTo(2));
                // sends past the lifetime are left alone (FreeSlots ignores them anyway)
                var old = new List<DateTime> { MinutesAgo(30), MinutesAgo(2) };
                RallyModePlanner.DropReturned(old, 1, Now);
                Assert.That(old, Has.Count.EqualTo(2));
            });
        }

        [Test]
        public void NextPass_WaitsForStamina()
        {
            var staminaAt = Now.AddMinutes(15);
            Assert.Multiple(() =>
            {
                Assert.That(RallyModePlanner.NextPassUtc([], 2, staminaAt, Now), Is.EqualTo(staminaAt));
                Assert.That(RallyModePlanner.NextPassUtc([], 2, Now.AddMinutes(-1), Now), Is.EqualTo(Now));
            });
        }

        [Test]
        public void Status_CapsOnlyWhileRunning()
        {
            try
            {
                Assert.That(RallyModeStatus.FreeSlots(Now), Is.Null, "the cycle task has no cap");
                RallyModeStatus.Start("Asli", 2, Now.AddHours(8));
                RallyModeStatus.RecordSent(DateTime.UtcNow);
                Assert.That(RallyModeStatus.FreeSlots(DateTime.UtcNow), Is.EqualTo(1));
            }
            finally
            {
                RallyModeStatus.Stop();
            }
        }

        [Test]
        public void Settings_ClampedToTheQueues()
        {
            var settings = new TerrorRallySettings { ModeQueues = 9, ModeHours = 0 };
            Assert.Multiple(() =>
            {
                Assert.That(settings.ModeQueues, Is.EqualTo(6));
                Assert.That(settings.ModeHours, Is.EqualTo(1));
                Assert.That(new TerrorRallySettings().ModeQueues, Is.EqualTo(2));
            });
        }
    }
}
