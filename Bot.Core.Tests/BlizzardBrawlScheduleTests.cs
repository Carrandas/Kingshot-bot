using Bot.Core.Services;
using NUnit.Framework;

namespace Bot.Core.Tests
{
    /// <summary>Blizzard Brawl: the four daily matchmaking windows (02, 09, 14, 19 UTC, 2 h each)</summary>
    [TestFixture]
    public class BlizzardBrawlScheduleTests
    {
        private static DateTime Utc(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);

        [Test]
        public void OpenUntil_InsideAndBetweenWindows()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BlizzardBrawlSchedule.OpenUntil(Utc(3, 14)), Is.EqualTo(Utc(3, 16)));
                Assert.That(BlizzardBrawlSchedule.OpenUntil(Utc(3, 15, 59)), Is.EqualTo(Utc(3, 16)));
                Assert.That(BlizzardBrawlSchedule.OpenUntil(Utc(3, 16)), Is.Null);
                Assert.That(BlizzardBrawlSchedule.OpenUntil(Utc(3, 12, 15)), Is.Null);
                Assert.That(BlizzardBrawlSchedule.OpenUntil(Utc(4, 2, 30)), Is.EqualTo(Utc(4, 4)));
            });
        }

        [Test]
        public void CanQueue_NeedsRoomForAWholeMatch()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BlizzardBrawlSchedule.CanQueue(Utc(3, 19, 30)), Is.True);
                Assert.That(BlizzardBrawlSchedule.CanQueue(Utc(3, 20, 45)), Is.True);
                Assert.That(BlizzardBrawlSchedule.CanQueue(Utc(3, 20, 50)), Is.False);
                Assert.That(BlizzardBrawlSchedule.CanQueue(Utc(3, 22)), Is.False);
            });
        }

        [Test]
        public void NextQueueUtc_IsNowOrTheNextWindow()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BlizzardBrawlSchedule.NextQueueUtc(Utc(3, 14, 30)), Is.EqualTo(Utc(3, 14, 30)));
                Assert.That(BlizzardBrawlSchedule.NextQueueUtc(Utc(3, 12, 15)), Is.EqualTo(Utc(3, 14)));
                Assert.That(BlizzardBrawlSchedule.NextQueueUtc(Utc(3, 15, 50)), Is.EqualTo(Utc(3, 19)));
                Assert.That(BlizzardBrawlSchedule.NextQueueUtc(Utc(3, 22)), Is.EqualTo(Utc(4, 2)));
            });
        }

        [Test]
        public void NextPickedQueueUtc_SkipsWindowsNotPicked()
        {
            var picked = new[] { TimeSpan.FromHours(14), TimeSpan.FromHours(19) };
            Assert.Multiple(() =>
            {
                Assert.That(BlizzardBrawlSchedule.NextPickedQueueUtc(picked, Utc(3, 12, 15)), Is.EqualTo(Utc(3, 14)));
                Assert.That(BlizzardBrawlSchedule.NextPickedQueueUtc(picked, Utc(3, 14, 30)), Is.EqualTo(Utc(3, 14, 30)));
                Assert.That(BlizzardBrawlSchedule.NextPickedQueueUtc(picked, Utc(3, 15, 50)), Is.EqualTo(Utc(3, 19)));
                Assert.That(BlizzardBrawlSchedule.NextPickedQueueUtc(picked, Utc(3, 21)), Is.EqualTo(Utc(4, 14)));
            });
        }
    }
}
