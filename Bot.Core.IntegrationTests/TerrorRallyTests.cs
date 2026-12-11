using Bot.Core.Logging;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.IntegrationTests
{
    /// <summary>
    /// Terror Rally screens on 2026-12-08 (two Lv. 8 Titan Roc rallies by hand on llsa). Expected values are what the screens showed.
    /// </summary>
    [TestFixture]
    public class TerrorRallyTests
    {
        private static readonly LogService Logger = new(0);

        // A popup over the deploy screen dims its Deploy button (vs 198-205): "Other Troops are marching toward the same
        // target. Deploy anyway?" after Deploy (llsa 2026-12-11), and Get More
        [TestCase("terror-same-target.png", true)]
        [TestCase("terror-deploy-under-getmore.png", true)]
        [TestCase("terror-deploy.png", false)]
        [TestCase("terror-deploy-cleared.png", false)]
        [TestCase("rallymode-marching-two-own.png", false)]
        public void DeployDimmed(string screenshot, bool expected) =>
            Assert.That(TerrorRallyTask.IsDeployDimmed(Fixtures.Load(screenshot)), Is.EqualTo(expected));

        // Rally mode: own rallies in the Marching panel = teal icon + eye button (llsa 2026-12-11, confirmed in the game)
        [TestCase("rallymode-marching-own-and-join.png", 1)]   // own "Rallying" (teal) above a joined one (beige)
        [TestCase("rallymode-marching-two-own.png", 2)]        // own rally marching to X:841 Y:791 (lion) + own "Rallying"
        [TestCase("castle-march-rallying.png", 0)]             // a joined castle rally
        [TestCase("eternitysreach-marching-6of6.png", 0)]      // gathering (teal, return arrow), returning and attacking marches
        public void OwnRallies(string screenshot, int expected) =>
            Assert.That(new TerrorRallyTask().CountOwnRallies(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));

        [TestCase("terror-search-panel.png", true)]    // Terror selected, Lv. 8
        [TestCase("terror-card.png", true)]            // the panel stays under the card
        [TestCase("terror-hold-rally.png", false)]
        [TestCase("terror-deploy.png", false)]
        public void SearchPanel(string screenshot, bool expected)
        {
            var task = new TerrorRallyTask();
            var shot = Fixtures.Load(screenshot);
            Assert.That(task.IsSearchPanel(shot, 0, Logger), Is.EqualTo(expected));
            Assert.That(task.HasTerrorTile(shot, 0, Logger), Is.EqualTo(expected));
        }

        [TestCase("terror-card.png", true)]             // Lv. 8 Titan Roc, Rally 25
        [TestCase("terror-search-panel.png", false)]
        [TestCase("terror-deploy.png", false)]
        [TestCase("terror-hold-rally.png", false)]
        public void Rally(string screenshot, bool expected) =>
            Assert.That(new TerrorRallyTask().HasRally(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));

        [TestCase("terror-hold-rally.png", true)]       // 3 min ticked by default
        [TestCase("terror-hold-rally-unticked-synthetic.png", false)]   // the empty 5 min box pasted over the 3 min one (only read on this popup)
        public void ThreeMinTicked(string screenshot, bool expected) =>
            Assert.That(TerrorRallyTask.IsThreeMinTicked(Fixtures.Load(screenshot)), Is.EqualTo(expected));

        [TestCase("terror-deploy.png", true, true)]
        [TestCase("terror-deploy-cleared.png", true, false)]      // "Quick Select" after Clear All: never tapped
        [TestCase("terror-deploy-queue-full.png", true, false)]   // "March Queue limit reached!" over the cleared screen
        [TestCase("terror-card.png", false, false)]
        public void DeployScreen(string screenshot, bool deploy, bool clearAll)
        {
            var task = new TerrorRallyTask();
            var shot = Fixtures.Load(screenshot);
            Assert.That(task.IsDeployScreen(shot, 0, Logger), Is.EqualTo(deploy));
            Assert.That(task.HasClearAll(shot, 0, Logger), Is.EqualTo(clearAll));
        }
    }
}
