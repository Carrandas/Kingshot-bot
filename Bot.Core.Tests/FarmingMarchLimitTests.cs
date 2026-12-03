using Bot.Core.Models;
using Bot.Core.Services;
using NUnit.Framework;

namespace Bot.Core.Tests
{
    /// <summary>The farming march limit counts per character: the second character of a cycle farms too</summary>
    [TestFixture]
    public class FarmingMarchLimitTests
    {
        private const int Instance = 97;   // an instance no other test uses

        [TearDown]
        public void Reset() => FarmingSettings.ResetMarchesSent(Instance);

        [Test]
        public void Limit_IsPerCharacter_AndResetClearsAll()
        {
            var settings = new FarmingSettings { MaxFarmingMarches = 4 };
            CharacterRoster.SetActive(Instance, "[KFC]Asli", 196);
            for (int i = 0; i < 4; i++) FarmingSettings.IncrementMarchesSent(Instance);
            Assert.That(settings.HasReachedMarchLimit(Instance), Is.True, "Asli sent 4");

            CharacterRoster.SetActive(Instance, "[KFC]llsa", 196);
            Assert.Multiple(() =>
            {
                Assert.That(settings.HasReachedMarchLimit(Instance), Is.False, "llsa has sent none");
                Assert.That(FarmingSettings.GetMarchesSent(Instance), Is.Zero);
            });

            FarmingSettings.IncrementMarchesSent(Instance);
            FarmingSettings.ResetMarchesSent(Instance);
            CharacterRoster.SetActive(Instance, "[KFC]Asli", 196);
            Assert.That(FarmingSettings.GetMarchesSent(Instance), Is.Zero, "reset clears every character");
        }
    }
}
