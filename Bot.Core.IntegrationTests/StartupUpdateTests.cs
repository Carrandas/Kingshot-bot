using Bot.Core.Logging;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;
using System.Drawing;

namespace Bot.Core.IntegrationTests
{
    /// <summary>
    /// The game update of 2026-12-26 (1.14.27 > 1.15.23), walked by hand: the game's Update popup, its Google Play page
    /// before and while installing, and the resource popup of the first start after it.
    /// </summary>
    [TestFixture]
    public class StartupUpdateTests
    {
        private const string Popup = "startup-game-update.png";
        private const string Play = "startup-play-update.png";
        private const string Installing = "startup-play-installing.png";
        private const string Resources = "startup-resource-download.png";

        private static readonly LogService Logger = new(0);

        [TestCase(Popup, true)]
        [TestCase(Play, false)]
        [TestCase(Installing, false)]
        [TestCase(Resources, false)]
        [TestCase("town-asli.png", false)]
        [TestCase("popup-welcome-back.png", false)]
        public void GameUpdatePopup(string screenshot, bool expected) =>
            AssertButton(new StartupTask().FindGameUpdate(Fixtures.Load(screenshot), 0, Logger), expected, new Point(360, 952));

        /// <summary>Right of Uninstall; gone (one wide Cancel) while the update downloads</summary>
        [TestCase(Play, true)]
        [TestCase(Installing, false)]
        [TestCase(Popup, false)]
        [TestCase("town-asli.png", false)]
        public void PlayStoreUpdate(string screenshot, bool expected) =>
            AssertButton(new StartupTask().FindPlayUpdate(Fixtures.Load(screenshot), 0, Logger), expected, new Point(534, 517));

        [TestCase(Resources, true)]
        [TestCase(Popup, false)]
        [TestCase("town-asli.png", false)]
        [TestCase("popup-welcome-back.png", false)]
        public void ResourceDownload(string screenshot, bool expected) =>
            AssertButton(new StartupTask().FindDownloadNow(Fixtures.Load(screenshot), 0, Logger), expected, new Point(503, 841));

        private static void AssertButton(Rectangle? found, bool expected, Point centre)
        {
            Assert.That(found.HasValue, Is.EqualTo(expected));
            if (found is not { } r) return;
            Assert.That(r.X + r.Width / 2, Is.EqualTo(centre.X).Within(10));
            Assert.That(r.Y + r.Height / 2, Is.EqualTo(centre.Y).Within(10));
        }
    }
}
