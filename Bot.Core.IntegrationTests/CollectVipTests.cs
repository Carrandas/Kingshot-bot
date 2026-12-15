using Bot.Core.Logging;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;
using System;

namespace Bot.Core.IntegrationTests
{
    /// <summary>
    /// Collect VIP's "is the VIP screen in front" check, and the VIP time purchase (llsa 2026-12-14: VIP 9, 20:09 left).
    /// Towns, popups and other screens must never count as the VIP screen (the task taps the title bar to close "popups"
    /// while the check fails).
    /// </summary>
    [TestFixture]
    public class CollectVipTests
    {
        [TestCase("town-asli.png")]
        [TestCase("town-ilsa-events-dot.png")]
        [TestCase("popup-welcome-back.png")]
        [TestCase("training-panel-llsa-idle.png")]
        [TestCase("mobilization-hammer.png")]
        [TestCase("vip-get-more-20h.png")]
        public void VipScreen_NotOnOtherScreens(string screenshot) =>
            Assert.That(new CollectVipTask().IsVipScreen(Fixtures.Load(screenshot), 0, new LogService(0)), Is.False);

        [Test]
        public void VipScreen_Found() =>
            Assert.That(new CollectVipTask().IsVipScreen(Fixtures.Load("vip-screen-llsa.png"), 0, new LogService(0)), Is.True);

        [TestCase("vip-get-more-20h.png", true)]
        [TestCase("vip-screen-llsa.png", false)]
        [TestCase("town-asli.png", false)]
        [TestCase("popup-welcome-back.png", false)]
        public void GetMorePopup(string screenshot, bool expected) =>
            Assert.That(new CollectVipTask().IsGetMore(Fixtures.Load(screenshot), 0, new LogService(0)), Is.EqualTo(expected));

        /// <summary>Lapsed VIP (llsa 2026-12-15): "Locked" instead of the time, the 30d row still in place</summary>
        [TestCase("vip-get-more-locked.png", true)]
        [TestCase("vip-get-more-20h.png", false)]
        [TestCase("vip-purchase-confirm.png", false)]
        [TestCase("vip-screen-llsa.png", false)]
        public void VipLocked(string screenshot, bool expected) =>
            Assert.That(new CollectVipTask().IsVipLocked(Fixtures.Load(screenshot), 0, new LogService(0)), Is.EqualTo(expected));

        [Test]
        public void ThirtyDayBuy_OnTheLockedPopup()
        {
            var shot = Fixtures.Load("vip-get-more-locked.png");
            Assert.That(new CollectVipTask().IsGetMore(shot, 0, new LogService(0)), Is.True);
            var rect = new CollectVipTask().FindThirtyDayBuy(shot, 0, new LogService(0));
            Assert.That(rect, Is.Not.Null);
            Assert.That(rect!.Value.Y, Is.InRange(650, 690));
        }

        [Test]
        public void TimeLeft_ReadFromThePopup()
        {
            var task = new CollectVipTask();
            string text = task.ReadEndsIn(Fixtures.Load("vip-get-more-20h.png"), new LogService(0));
            Assert.That(CollectVipTask.ParseTimeLeft(text), Is.EqualTo(new TimeSpan(20, 9, 29)), text);
        }

        /// <summary>The 30d row is the third one (Buy &amp; Use 10,000 at 494,668); never the 1,000 or 3,000 rows</summary>
        [Test]
        public void ThirtyDayBuy_IsTheThirdRow()
        {
            var rect = new CollectVipTask().FindThirtyDayBuy(Fixtures.Load("vip-get-more-20h.png"), 0, new LogService(0));
            Assert.That(rect, Is.Not.Null);
            Assert.That(rect!.Value.Y, Is.InRange(650, 690));
        }

        [TestCase("vip-screen-llsa.png")]
        [TestCase("town-asli.png")]
        [TestCase("vip-get-more-no-30d-edited.png")]   // the 30d row painted over: the 24h / 7d rows must not stand in
        public void ThirtyDayBuy_NotElsewhere(string screenshot) =>
            Assert.That(new CollectVipTask().FindThirtyDayBuy(Fixtures.Load(screenshot), 0, new LogService(0)), Is.Null);
    
        /// <summary>Buy &amp; Use's "Purchase: Confirm to spend 10,000 gems" popup (llsa 2026-12-15): its 10,000 button at 222,755</summary>
        [Test]
        public void PurchaseConfirm_Found()
        {
            var rect = new CollectVipTask().FindPurchaseConfirm(Fixtures.Load("vip-purchase-confirm.png"), 0, new LogService(0));
            Assert.That(rect, Is.Not.Null);
            Assert.That(rect!.Value.Y, Is.InRange(740, 780));
        }

        [TestCase("vip-get-more-20h.png")]
        [TestCase("vip-screen-llsa.png")]
        [TestCase("town-asli.png")]
        [TestCase("popup-welcome-back.png")]
        public void PurchaseConfirm_NotElsewhere(string screenshot) =>
            Assert.That(new CollectVipTask().FindPurchaseConfirm(Fixtures.Load(screenshot), 0, new LogService(0)), Is.Null);
    }
}
