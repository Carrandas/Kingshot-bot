using Bot.Core.Logging;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.IntegrationTests
{
    /// <summary>
    /// Auto-Join popup on llsa, 2026-12-07: with the Cesares Fury row under "Select type" the popup is taller and its title
    /// sits at y 105 (the old search area started at 110 and the task failed from 2026-12-05). The rally leader's name on
    /// the War screen is blacked out.
    /// </summary>
    [TestFixture]
    public class AutoJoinRallyTests
    {
        private static readonly LogService Logger = new(0);

        [TestCase("autojoin-popup-enable.png", true)]
        [TestCase("autojoin-popup-restart.png", true)]
        [TestCase("autojoin-war.png", false)]
        public void PopupTitle(string screenshot, bool expected) =>
            Assert.That(new AutoJoinRallyTask().HasPopupTitle(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));

        [TestCase("autojoin-popup-enable.png", "Enable")]     // auto-join off
        [TestCase("autojoin-popup-restart.png", "Restart")]   // after Enable: on, 8 h timer
        [TestCase("autojoin-war.png", null)]
        public void PopupButton(string screenshot, string? expected) =>
            Assert.That(new AutoJoinRallyTask().PopupAction(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));
    }
}
