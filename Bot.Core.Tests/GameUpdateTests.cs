using Bot.Core.LDPlayer;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.Tests
{
    [TestFixture]
    public class GameUpdateTests
    {
        [TestCase("    versionName=1.15.23\r\n", "1.15.23")]
        [TestCase("    versionName=1.15.23\n    versionName=1.0\n", "1.15.23")]
        [TestCase("", null)]
        [TestCase("    versionName=\n", null)]
        [TestCase(null, null)]
        public void VersionName(string? dumpsys, string? expected) =>
            Assert.That(AdbControllerV2.ParseVersionName(dumpsys), Is.EqualTo(expected));

        [Test]
        public void UpdateMark_ExtendsTheStartupOnce()
        {
            StartupTask.MarkUpdateStarted(911);
            Assert.That(StartupTask.TakeUpdateStarted(912), Is.False, "another instance");
            Assert.That(StartupTask.TakeUpdateStarted(911), Is.True);
            Assert.That(StartupTask.TakeUpdateStarted(911), Is.False);
        }

        [TestCase("1104083889", true)]
        [TestCase("34431520", true)]
        [TestCase("4546MQ", false)]     // the troop power, 454.6M
        [TestCase("454675", false)]
        [TestCase("inst0_LDPlayer_fallback", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void RealAccountId(string? id, bool expected) =>
            Assert.That(CharacterRoster.IsRealId(id), Is.EqualTo(expected));

        /// <summary>IDs saved wrong from 2026-12-21 on: read again, and replaced by the real one</summary>
        [Test]
        public void WrongSavedId_IsIgnoredAndReplaced()
        {
            var account = new AccountSettings { InstanceNumber = 913 };
            account.Characters.Add(new CharacterEntry { Name = "[KFC]llsa", Kingdom = 196, AccountId = "4546MQ" });
            CharacterRoster.SetActive(913, "[KFC]llsa", 196);
            Assert.That(CharacterRoster.ActiveKnownAccountId(account), Is.Null);

            CharacterRoster.LinkAccountId(account, "1104083889");
            Assert.That(CharacterRoster.ActiveKnownAccountId(account), Is.EqualTo("1104083889"));

            CharacterRoster.LinkAccountId(account, "4547MQ");
            Assert.That(CharacterRoster.ActiveKnownAccountId(account), Is.EqualTo("1104083889"));
        }
    }
}
