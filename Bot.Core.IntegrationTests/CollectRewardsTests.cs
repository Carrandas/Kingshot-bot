using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.IntegrationTests
{
    /// <summary>
    /// The store's Weekly Deal tab on Asli 2026-12-21: the first milestone (200 gems) reached after the Free Weekly Deal
    /// Pack, then the same track after the gems were claimed by hand (grey box, green check).
    /// </summary>
    [TestFixture]
    public class CollectRewardsTests
    {
        [TestCase("weekly-deal-milestone.png", new[] { 0 })]
        [TestCase("weekly-deal-claimed.png", new int[0])]
        public void WeeklyDealMilestones(string screenshot, int[] expected)
        {
            Assert.That(CollectRewardsTask.ReachedMilestones(Fixtures.Load(screenshot)), Is.EqualTo(expected));
        }
    }
}
