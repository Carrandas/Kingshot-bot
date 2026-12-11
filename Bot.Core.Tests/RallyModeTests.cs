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
        public void NextPass_NowWithAFreeSlot_ElseWhenTheOldestOutComesBack()
        {
            var lifetime = RallyModePlanner.RallyLifetime;
            Assert.Multiple(() =>
            {
                Assert.That(RallyModePlanner.NextPassUtc([MinutesAgo(1)], 2, null, Now), Is.EqualTo(Now));
                Assert.That(RallyModePlanner.NextPassUtc([MinutesAgo(1), MinutesAgo(3)], 2, null, Now), Is.EqualTo(MinutesAgo(3) + lifetime));
                // 3 out with a limit of 2: a slot frees once two have come back
                Assert.That(RallyModePlanner.NextPassUtc([MinutesAgo(1), MinutesAgo(2), MinutesAgo(3)], 2, null, Now), Is.EqualTo(MinutesAgo(2) + lifetime));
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
