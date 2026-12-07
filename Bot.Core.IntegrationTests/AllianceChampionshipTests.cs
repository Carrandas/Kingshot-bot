using Bot.Core.Logging;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.IntegrationTests
{
    /// <summary>Alliance Championship screens, registered by hand 2026-12-07 (middle lane, 40/20/40)</summary>
    [TestFixture]
    public class AllianceChampionshipTests
    {
        private static readonly LogService Logger = new(0);

        [TestCase("championship-register.png", "Register")]               // not registered yet
        [TestCase("championship-troops.png", "Troops")]                   // "(Already registered)"
        [TestCase("championship-dispatch.png", "Dispatch")]               // middle lane selected, not registered
        [TestCase("championship-update-troops.png", "UpdateTroops")]      // middle lane selected, registered
        [TestCase("championship-mine.png", "Mine")]                       // just deployed: "Middle Lane(Mine)", lane not selected
        [TestCase("championship-welcome.png", "Welcome")]                 // a character's first Register: "Tap anywhere to exit"
        [TestCase("championship-lane-unselected.png", "None")]            // the card tapped again: no buttons
        [TestCase("championship-tab-strip.png", "None")]
        public void Screen(string screenshot, string expected) =>
            Assert.That(new AllianceChampionshipTask().ReadScreen(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));

        [TestCase("championship-tab-strip.png", true)]
        [TestCase("championship-register.png", false)]   // selected: the icon is drawn larger
        public void Tab(string screenshot, bool expected) =>
            Assert.That(new AllianceChampionshipTask().HasTab(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));

        [TestCase("championship-register.png", true)]
        [TestCase("championship-troops.png", true)]
        [TestCase("championship-tab-strip.png", false)]
        [TestCase("championship-dispatch.png", false)]
        [TestCase("championship-welcome.png", false)]   // its "Alliance Championship" heading is not the page title
        public void Page(string screenshot, bool expected) =>
            Assert.That(new AllianceChampionshipTask().IsOnPage(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));
    }
}
