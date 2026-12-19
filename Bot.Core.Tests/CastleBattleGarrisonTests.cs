using System;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.Tests
{
    /// <summary>When a pass sends one more march into the building we garrison</summary>
    [TestFixture]
    public class CastleBattleGarrisonTests
    {
        private static readonly DateTime Now = new(2026, 12, 19, 12, 10, 0, DateTimeKind.Utc);

        [Test]
        public void GarrisonedWithAFreeQueueSends()
        {
            var march = new RallyTaskBase.MarchInfo(1, 6, "Garrisoned");
            Assert.That(CastleBattleTask.ShouldReinforceGarrison(march, null, Now), Is.True);
        }

        [Test]
        public void WaitsTwoMinutesBetweenSends()
        {
            var march = new RallyTaskBase.MarchInfo(2, 6, "Garrisoned");
            Assert.That(CastleBattleTask.ShouldReinforceGarrison(march, Now.AddSeconds(-90), Now), Is.False);
            Assert.That(CastleBattleTask.ShouldReinforceGarrison(march, Now.AddSeconds(-120), Now), Is.True);
        }

        [Test]
        public void NoFreeQueueSendsNothing()
        {
            var march = new RallyTaskBase.MarchInfo(6, 6, "Garrisoned");
            Assert.That(CastleBattleTask.ShouldReinforceGarrison(march, null, Now), Is.False);
        }

        [Test]
        public void NotGarrisonedSendsNothing()
        {
            Assert.That(CastleBattleTask.ShouldReinforceGarrison(new RallyTaskBase.MarchInfo(1, 6, "Rallying"), null, Now), Is.False);
            Assert.That(CastleBattleTask.ShouldReinforceGarrison(new RallyTaskBase.MarchInfo(0, 0, ""), null, Now), Is.False);
        }
    }
}
