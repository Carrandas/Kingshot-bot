using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.IntegrationTests
{
    /// <summary>Blizzard Brawl screens on 2026-12-03 (llsa and Asli). Expected values are what the screens showed.</summary>
    [TestFixture]
    public class BlizzardBrawlTests
    {
        [TestCase("bb-page.png", 6)]           // outside a window: the line at y 1232
        [TestCase("bb-page-open-6.png", 6)]    // matchmaking open: the page grows, the line at y 1197
        [TestCase("bb-page-open-5.png", 5)]
        [TestCase("bb-page-open-0.png", 0)]    // the 0 is red, with the "No attempts remaining" toast over the page
        public void Attempts(string screenshot, int expected) =>
            Assert.That(BlizzardBrawlTask.ReadAttempts(Fixtures.Load(screenshot)), Is.EqualTo(expected));

        // Asli's pool with 1:08 left: free crates top left, top middle, middle and right of middle; the crate right of
        // middle at (583,495) has a red pin over it (someone gathers it)
        [Test]
        public void FreeCrates()
        {
            var crates = BlizzardBrawlTask.FindFreeCrates(Fixtures.Load("bb-battlefield-crates.png"));
            bool Found(int x, int y) => crates.Exists(c => System.Math.Abs(c.X - x) <= 15 && System.Math.Abs(c.Y - y) <= 15);
            Assert.Multiple(() =>
            {
                Assert.That(Found(263, 343), Is.True, "top left");
                Assert.That(Found(476, 343), Is.True, "top middle");
                Assert.That(Found(370, 495), Is.True, "middle");
                Assert.That(Found(529, 533), Is.True, "right of middle");
                Assert.That(Found(583, 495), Is.False, "pinned");
                Assert.That(crates, Has.Count.EqualTo(4));
            });
        }
    }
}
