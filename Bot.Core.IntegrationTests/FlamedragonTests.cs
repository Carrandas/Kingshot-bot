using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.IntegrationTests
{
    /// <summary>Flamedragon Tyrant battlefield, Asli 2026-12-20: the Heal Injured popup's "Severely Injured" count (no cap, "/∞")</summary>
    [TestFixture]
    public class FlamedragonTests
    {
        [TestCase("flamedragon-heal-123526.png", 123_526)]
        [TestCase("flamedragon-heal-122926.png", 122_926)]
        public void ReadsInjuredCount(string screenshot, int expected)
        {
            Assert.That(CastleBattleTask.ReadInjuredCount(Fixtures.Load(screenshot)), Is.EqualTo(expected));
        }
    }
}
