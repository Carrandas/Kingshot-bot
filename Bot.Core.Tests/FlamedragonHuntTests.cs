using Bot.Core.Services;
using NUnit.Framework;
using System;

namespace Bot.Core.Tests
{
    /// <summary>Escort refreshes at :00 and :30 UTC ("Next Refresh: 00:29:54" at 12:00:06, 2026-12-20)</summary>
    [TestFixture]
    public class FlamedragonHuntTests
    {
        private static DateTime Utc(int h, int m, int s = 0) => new(2026, 12, 20, h, m, s, DateTimeKind.Utc);

        [SetUp]
        public void Clear() => FlamedragonHunt.Reset();

        [Test]
        public void RefreshesOnTheHalfHour()
        {
            Assert.That(FlamedragonHunt.NextRefresh(Utc(12, 0, 6)), Is.EqualTo(Utc(12, 30)));
            Assert.That(FlamedragonHunt.LastRefresh(Utc(12, 47, 10)), Is.EqualTo(Utc(12, 30)));
        }

        [Test]
        public void DueRightAfterARefreshOncePerCharacter()
        {
            Assert.That(FlamedragonHunt.IsDue("Asli", Utc(12, 30, 5)), Is.True);
            FlamedragonHunt.MarkHunted("Asli", Utc(12, 31));
            Assert.That(FlamedragonHunt.IsDue("Asli", Utc(12, 32)), Is.False);
            Assert.That(FlamedragonHunt.IsDue("llsa", Utc(12, 32)), Is.True);
            Assert.That(FlamedragonHunt.IsDue("Asli", Utc(13, 0, 1)), Is.True);
        }

        [Test]
        public void NotDueOnceTheEscortsAreLongGone()
        {
            Assert.That(FlamedragonHunt.IsDue("Asli", Utc(12, 40)), Is.False);
        }

        [Test]
        public void RefreshSoonInTheLastSecondsBeforeIt()
        {
            Assert.That(FlamedragonHunt.RefreshSoon(Utc(12, 29, 30)), Is.True);
            Assert.That(FlamedragonHunt.RefreshSoon(Utc(12, 28, 0)), Is.False);
        }
    }
}
