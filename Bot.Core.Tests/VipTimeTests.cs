using Bot.Core.Tasks.Modules;
using NUnit.Framework;
using System;

namespace Bot.Core.Tests
{
    /// <summary>Collect VIP's purchase rule: the popup's "Ends in" text, bought when under a day is left</summary>
    [TestFixture]
    public class VipTimeTests
    {
        [TestCase("Ends in: 20:09:29", 0, 20, 9, 29)]
        [TestCase("Endsin:00:00:00", 0, 0, 0, 0)]
        [TestCase("Ends in: 29d 23:59:10", 29, 23, 59, 10)]
        [TestCase("Ends in: 1d 02:03:04", 1, 2, 3, 4)]
        public void ParsesTimeLeft(string text, int d, int h, int m, int s) =>
            Assert.That(CollectVipTask.ParseTimeLeft(text), Is.EqualTo(new TimeSpan(d, h, m, s)));

        [TestCase("")]
        [TestCase("Ends in:")]
        [TestCase("Ends in: 29d")]
        public void UnreadableIsNull(string text) => Assert.That(CollectVipTask.ParseTimeLeft(text), Is.Null);

        [Test]
        public void BuysOnlyUnderADay()
        {
            Assert.That(CollectVipTask.ShouldBuy(new TimeSpan(20, 9, 29)), Is.True);
            Assert.That(CollectVipTask.ShouldBuy(TimeSpan.Zero), Is.True);
            Assert.That(CollectVipTask.ShouldBuy(new TimeSpan(1, 0, 0, 0)), Is.False);
            Assert.That(CollectVipTask.ShouldBuy(new TimeSpan(29, 23, 0, 0)), Is.False);
            Assert.That(CollectVipTask.ShouldBuy(null), Is.False, "unreadable: never buy");
        }
    }
}
