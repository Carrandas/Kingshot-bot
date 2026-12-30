using Bot.Core.Logging;
using Bot.Core.Services;
using NUnit.Framework;

namespace Bot.Core.IntegrationTests
{
    /// <summary>The Governor Profile page after the 2026-12-21 update (llsa, 2026-12-27)</summary>
    [TestFixture]
    public class AccountIdTests
    {
        [TestCase("profile-llsa.png", "110408389")]
        [TestCase("town-asli.png", null)]
        [TestCase("popup-welcome-back.png", null)]
        public void AccountId_FromTheProfilePage(string screenshot, string? expected) =>
            Assert.That(AccountDetectionService.ReadAccountId(Fixtures.Load(screenshot), new LogService(0)), Is.EqualTo(expected));
    }
}
