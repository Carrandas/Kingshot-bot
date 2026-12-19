using Bot.Core.Models;
using Bot.Core.Tasks;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.Tests
{
    /// <summary>Buccaneer Bounty's settings and its late-day schedule (like Arena's "run after", but on by default)</summary>
    [TestFixture]
    public class BuccaneerBountyTests
    {
        [Test]
        public void Defaults_RedChestsOnly_LateInTheDay()
        {
            var settings = new BuccaneerBountySettings();

            Assert.That(settings.OpenBlueChests, Is.False);
            Assert.That(settings.RunAfterEnabled, Is.True);
            Assert.That(settings.RunAfterTime(), Is.EqualTo(new TimeSpan(21, 0, 0)));
        }

        [TestCase("24:00")]
        [TestCase("late")]
        public void RunAfter_IgnoresAnInvalidTime(string text) =>
            Assert.That(new BuccaneerBountySettings { RunAfterUtc = text }.RunAfterTime(), Is.Null);

        [Test]
        public void NextRun_IsTheRunAfterTimeTodayOrTomorrow()
        {
            string key = "test-" + Guid.NewGuid().ToString("N");
            var task = new BuccaneerBountyTask();
            var later = DateTime.UtcNow.AddMinutes(30);
            if (later.Date != DateTime.UtcNow.Date) Assert.Ignore("Too close to midnight UTC");
            var account = new AccountSettings();
            account.BuccaneerBountySettings.RunAfterUtc = later.ToString("HH:mm");
            var todayStart = DateTime.UtcNow.Date + new TimeSpan(later.Hour, later.Minute, 0);

            Assert.That(task.GetNextRunUtc(key, account), Is.EqualTo(todayStart));
            DailyGate.MarkDone(TaskType.BuccaneerBounty, key);
            Assert.That(task.GetNextRunUtc(key, account), Is.EqualTo(todayStart.AddDays(1)));
        }

        [Test]
        public void NextRun_WithoutRunAfter_IsNowUntilDoneThenTheReset()
        {
            string key = "test-" + Guid.NewGuid().ToString("N");
            var task = new BuccaneerBountyTask();
            var account = new AccountSettings();
            account.BuccaneerBountySettings.RunAfterEnabled = false;

            Assert.That(task.GetNextRunUtc(key, account), Is.Null);
            DailyGate.MarkDone(TaskType.BuccaneerBounty, key);
            Assert.That(task.GetNextRunUtc(key, account), Is.EqualTo(Schedule.NextUtcMidnight));
        }
    }
}
