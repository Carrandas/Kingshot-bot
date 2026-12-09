using Bot.Core.Logging;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;
using System.Drawing;

namespace Bot.Core.IntegrationTests
{
    /// <summary>
    /// Fishing Tournament screens on 2026-12-08 (two Normal Casts and the rewards by hand on llsa). Expected values are what the
    /// screens showed; the city's chat lines are blacked out.
    /// </summary>
    [TestFixture]
    public class FishingTests
    {
        private static readonly LogService Logger = new(0);

        [TestCase("fishing-tournament-8bait.png", 8)]
        [TestCase("fishing-tournament-9bait.png", 9)]
        [TestCase("fishing-tournament-chest.png", 8)]
        [TestCase("fishing-tournament-1bait.png", 1)]    // read "10" at scale 2
        public void Bait(string screenshot, int expected) =>
            Assert.That(FishingTask.ReadBait(Fixtures.Load(screenshot)), Is.EqualTo(expected));

        [TestCase("fishing-tournament-8bait.png", true)]
        [TestCase("fishing-guild-glow.png", false)]
        [TestCase("fishing-guide-milestone.png", false)]
        public void TournamentTab(string screenshot, bool expected)
        {
            var shot = Fixtures.Load(screenshot);
            var task = new FishingTask();
            Assert.That(task.IsTournamentTab(shot, 0, Logger), Is.EqualTo(expected));
            Assert.That(task.IsEventPage(shot, 0, Logger), Is.True);   // the header shows on every tab
        }

        [TestCase("fishing-city.png", true)]
        [TestCase("fishing-city-2.png", true)]   // another animation frame: 0.46 with the first template alone
        [TestCase("fishing-city-3.png", true)]   // 0.74 with the best of the three
        [TestCase("fishing-tournament-8bait.png", false)]
        public void EventIcon(string screenshot, bool expected) =>
            Assert.That(new FishingTask().HasEventIcon(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));

        [TestCase("fishing-normal-cast.png", true, false, false)]
        [TestCase("fishing-haul.png", false, true, false)]
        [TestCase("fishing-new-card.png", false, false, true)]
        [TestCase("fishing-guide-card.png", false, false, false)]   // "Tap anywhere to exit" on a Guide card
        [TestCase("fishing-tournament-8bait.png", false, false, false)]
        public void RoundScreens(string screenshot, bool normalCast, bool retreat, bool cont)
        {
            var shot = Fixtures.Load(screenshot);
            var task = new FishingTask();
            Assert.That(task.HasNormalCast(shot, 0, Logger), Is.EqualTo(normalCast));
            Assert.That(task.HasRetreat(shot, 0, Logger), Is.EqualTo(retreat));
            Assert.That(task.HasContinue(shot, 0, Logger), Is.EqualTo(cont));
        }

        [TestCase("fishing-tournament-chest.png", true)]
        [TestCase("fishing-tournament-9bait.png", true)]
        [TestCase("fishing-tournament-8bait.png", false)]   // claimed
        public void Chest(string screenshot, bool expected) =>
            Assert.That(FishingTask.HasChest(Fixtures.Load(screenshot)), Is.EqualTo(expected));

        [TestCase("fishing-missions-claim.png", true)]
        [TestCase("fishing-missions-claimed.png", false)]   // grey Claims only
        [TestCase("fishing-guide-seen.png", false)]         // the Guide's grey Claim
        public void GreenClaim(string screenshot, bool expected) =>
            Assert.That(new FishingTask().GreenClaim(Fixtures.Load(screenshot), 0, Logger) != null, Is.EqualTo(expected));

        [Test]
        public void GuildGlow()
        {
            var cell = FishingTask.GlowingGuildCell(Fixtures.Load("fishing-guild-glow.png"));   // level 3 glows at y ~715
            Assert.That(cell, Is.Not.Null);
            Assert.That(cell!.Value.Y, Is.InRange(670, 760));
            // levels 7-9 glow under the claimed 6; the first window over the threshold sat on 7's top edge (tapped y 760, a gap)
            var lower = FishingTask.GlowingGuildCell(Fixtures.Load("fishing-guild-glow-2.png"));
            Assert.That(lower, Is.Not.Null);
            Assert.That(lower!.Value.Y, Is.InRange(830, 880));
            Assert.That(FishingTask.GlowingGuildCell(Fixtures.Load("fishing-guild-done.png")), Is.Null);   // 3 and 4 claimed, 5+ not reached
        }

        [TestCase("fishing-guild-claim-all.png", true)]   // Asli: levels 4-6 to claim
        [TestCase("fishing-guild-glow.png", false)]
        [TestCase("fishing-guild-glow-2.png", false)]
        [TestCase("fishing-tournament-8bait.png", false)]
        public void GuildClaimAll(string screenshot, bool expected) =>
            Assert.That(FishingTask.HasGuildClaimAll(Fixtures.Load(screenshot)), Is.EqualTo(expected));

        [Test]
        public void GuideMilestone()
        {
            Assert.That(FishingTask.GlowingMilestoneX(Fixtures.Load("fishing-guide-milestone.png")), Is.InRange(190, 240));   // the 180 chest
            Assert.That(FishingTask.GlowingMilestoneX(Fixtures.Load("fishing-guide-seen.png")), Is.Null);
        }

        [Test]
        public void NewCards()
        {
            // 9 red dots before the first card was opened, 8 after (the Neon Tetra top left)
            var before = FishingTask.NewCards(Fixtures.Load("fishing-guide-milestone.png"));
            var after = FishingTask.NewCards(Fixtures.Load("fishing-guide-seen.png"));
            Assert.That(before, Has.Count.EqualTo(9));
            Assert.That(after, Has.Count.EqualTo(8));
            Assert.That(before, Does.Contain(new Point(113, 575)));
            Assert.That(after, Does.Not.Contain(new Point(113, 575)));
        }
    }
}
