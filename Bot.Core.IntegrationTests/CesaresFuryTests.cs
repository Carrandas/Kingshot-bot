using Bot.Core.Logging;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.IntegrationTests
{
    /// <summary>
    /// Cesares Fury screens on Asli, 2026-12-05 (Legend's Initiation > Insane picked, Lv. 1-3 played by hand). Expected values are
    /// what the screens showed; the chat line is blacked out on the map shots.
    /// </summary>
    [TestFixture]
    public class CesaresFuryTests
    {
        private static readonly LogService Logger = new(0);

        [TestCase("cesares-difficulty.png", "Difficulty")]   // Champion's / Legend's Initiation, Easy … Insane
        [TestCase("cesares-challenge.png", "Difficulty")]    // Insane's bubble with Challenge
        [TestCase("cesares-accept.png", "Unknown")]          // "Accept Challenge" over a blurred page
        [TestCase("cesares-page-1.png", "Page")]
        [TestCase("cesares-page-4.png", "Page")]
        [TestCase("cesares-completed.png", "Completed")]     // Lv. 25 beaten: "… Insane completed", no Scout
        [TestCase("cesares-card.png", "Card")]               // "Lv. 3 Cesares Footpad", Rally / Attack
        [TestCase("cesares-deploy.png", "Unknown")]
        [TestCase("cesares-map-shortcut.png", "Unknown")]
        [TestCase("cesares-tab-strip.png", "Unknown")]       // Kingdom of Power page
        public void Screen(string screenshot, string expected) =>   // the enum is internal: compared by name
            Assert.That(new CesaresFuryTask().ReadScreen(Fixtures.Load(screenshot), 0, Logger).ToString(), Is.EqualTo(expected));

        [TestCase("cesares-page-1.png", 1)]
        [TestCase("cesares-page-2.png", 2)]
        [TestCase("cesares-page-3.png", 3)]
        [TestCase("cesares-page-4.png", 4)]
        [TestCase("cesares-completed.png", 25)]
        public void Level(string screenshot, int expected) =>
            Assert.That(CesaresFuryTask.ReadLevel(Fixtures.Load(screenshot)), Is.EqualTo(expected));

        [TestCase("cesares-map-shortcut.png", true)]
        [TestCase("cesares-map-no-shortcut.png", false)]   // before the challenge was accepted
        [TestCase("cesares-card.png", false)]              // the card covers it
        public void Shortcut(string screenshot, bool expected) =>
            Assert.That(new CesaresFuryTask().HasShortcut(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));

        [TestCase("cesares-tab-strip.png", true)]
        [TestCase("cesares-page-1.png", false)]   // selected: only its icon shows
        public void Tab(string screenshot, bool expected) =>
            Assert.That(new CesaresFuryTask().HasTab(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));

        [TestCase("cesares-deploy.png", true)]   // flag 8 picked, Deploy 8
        [TestCase("cesares-card.png", false)]
        public void DeployScreen(string screenshot, bool expected) =>
            Assert.That(new CesaresFuryTask().IsDeployScreen(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));
    }
}
