using Bot.Core.Models;
using Bot.Core.Services;
using NUnit.Framework;

namespace Bot.Core.Tests
{
    /// <summary>Blizzard Brawl: when the mode starts and which characters it plays</summary>
    [TestFixture]
    public class BlizzardBrawlModeTests
    {
        private static DateTime Utc(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);

        private static AccountSettings Account(string windows = "14:00, 19:00")
        {
            var account = new AccountSettings { AccountName = "A", InstanceNumber = 0 };
            account.Characters.Add(new CharacterEntry { Name = "llsa", Enabled = true });
            account.Characters.Add(new CharacterEntry { Name = "Asli", Enabled = true });
            account.BlizzardBrawlSettings.WindowsText = windows;
            return account;
        }

        [SetUp]
        public void ClearHandled() => BlizzardBrawlStatus.ClearHandled();

        [Test]
        public void FindDue_OnlyInPickedOpenWindowsWhileTheEventIsOn()
        {
            var accounts = new[] { Account() };
            Assert.Multiple(() =>
            {
                Assert.That(BlizzardBrawlMode.FindDue(accounts, Utc(3, 14, 1), _ => true).WindowStartUtc, Is.EqualTo(Utc(3, 14)));
                Assert.That(BlizzardBrawlMode.FindDue(accounts, Utc(3, 9, 1), _ => true).Account, Is.Null, "09:00 not picked");
                Assert.That(BlizzardBrawlMode.FindDue(accounts, Utc(3, 15, 50), _ => true).Account, Is.Null, "too late for a match");
                Assert.That(BlizzardBrawlMode.FindDue(accounts, Utc(3, 14, 1), _ => false).Account, Is.Null, "not on the calendar");
            });
        }

        [Test]
        public void FindDue_NotAgainForAHandledWindow()
        {
            var accounts = new[] { Account() };
            BlizzardBrawlMode.Begin(Utc(3, 14));
            BlizzardBrawlMode.End();
            Assert.That(BlizzardBrawlMode.FindDue(accounts, Utc(3, 15), _ => true).Account, Is.Null);
        }

        [Test]
        public void Characters_LeavesOutThoseWithNoAttemptsLeft()
        {
            var account = Account();
            var now = Utc(3, 14);
            account.BlizzardBrawlSettings.SetAttempts("llsa", 0, now.AddHours(-1));
            account.BlizzardBrawlSettings.SetAttempts("Asli", 2, now.AddHours(-1));
            Assert.That(BlizzardBrawlMode.Characters(account, null, now), Is.EqualTo(new[] { "Asli" }));
            // a read from an earlier event doesn't count
            account.BlizzardBrawlSettings.SetAttempts("llsa", 0, now.AddDays(-10));
            Assert.That(BlizzardBrawlMode.Characters(account, null, now), Is.EqualTo(new[] { "llsa", "Asli" }));
            // nobody left: not due
            account.BlizzardBrawlSettings.SetAttempts("llsa", 0, now);
            account.BlizzardBrawlSettings.SetAttempts("Asli", 0, now);
            Assert.That(BlizzardBrawlMode.FindDue(new[] { account }, now.AddMinutes(1), _ => true).Account, Is.Null);
        }

        [Test]
        public void WindowsText_KeepsRealWindowsOnly()
        {
            var settings = new BlizzardBrawlSettings { WindowsText = "19, 14:00; 03:00 nonsense" };
            Assert.Multiple(() =>
            {
                Assert.That(settings.WindowsText, Is.EqualTo("14:00, 19:00"));
                Assert.That(new BlizzardBrawlSettings { WindowsText = "" }.Windows, Has.Count.EqualTo(4));
            });
        }
    }
}
