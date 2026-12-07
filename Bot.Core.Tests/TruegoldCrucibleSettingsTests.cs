using System;
using System.Text.Json;
using Bot.Core.Models;
using NUnit.Framework;

namespace Bot.Core.Tests
{
    [TestFixture]
    public class TruegoldCrucibleSettingsTests
    {
        [Test]
        public void Defaults_TwentyOnMonday_OneOnOtherDays()
        {
            var settings = new TruegoldCrucibleSettings();
            Assert.That(settings.SuperRefinesFor(DayOfWeek.Monday), Is.EqualTo(20));
            foreach (var day in new[] { DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday })
                Assert.That(settings.SuperRefinesFor(day), Is.EqualTo(1), day.ToString());
        }

        [Test]
        public void CustomCounts_NegativeCountsAsZero()
        {
            var settings = new TruegoldCrucibleSettings { MondaySuperRefines = 5, DailySuperRefines = -3 };
            Assert.That(settings.SuperRefinesFor(DayOfWeek.Monday), Is.EqualTo(5));
            Assert.That(settings.SuperRefinesFor(DayOfWeek.Friday), Is.EqualTo(0));
        }

        [Test]
        public void OldConfigWithoutTheSettings_GetsTheDefaults()
        {
            var account = JsonSerializer.Deserialize<AccountSettings>("{\"accountName\":\"llsa\"}")!;
            Assert.That(account.TruegoldCrucibleSettings.SuperRefinesFor(DayOfWeek.Monday), Is.EqualTo(20));
        }
    }
}
