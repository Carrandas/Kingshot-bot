using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;

namespace Bot.Core.Tests
{
    /// <summary>Eternity's Reach: per-character slots, when the mode starts and the countdown read</summary>
    [TestFixture]
    public class EternitysReachModeTests
    {
        private static readonly DateTime Battle = new(2026, 12, 1, 14, 0, 0, DateTimeKind.Utc);

        private static AccountSettings Account(bool enabled = true)
        {
            var account = new AccountSettings { AccountName = "A", InstanceNumber = 0 };
            account.EternitysReachSettings.Enabled = enabled;
            account.EternitysReachSettings.SlotsText = "llsa=14:00, Asli=18";
            return account;
        }

        [Test]
        public void SlotsText_ParsesPerCharacterTimes()
        {
            var settings = Account().EternitysReachSettings;
            Assert.Multiple(() =>
            {
                Assert.That(settings.SlotFor("llsa"), Is.EqualTo(TimeSpan.FromHours(14)));
                Assert.That(settings.SlotFor("Asli"), Is.EqualTo(TimeSpan.FromHours(18)));
                Assert.That(settings.SlotFor("Bob"), Is.Null);
                Assert.That(settings.SlotsText, Is.EqualTo("llsa=14:00, Asli=18:00"));
            });
        }

        [Test]
        public void SlotsText_RetypedKeepsTheSavedStartAndDropsBadEntries()
        {
            var settings = Account().EternitysReachSettings;
            settings.SetStart("llsa", Battle);
            settings.SlotsText = "llsa=16:00; Bob=25:00; nonsense";
            Assert.Multiple(() =>
            {
                Assert.That(settings.SlotFor("llsa"), Is.EqualTo(TimeSpan.FromHours(16)));
                Assert.That(settings.EntryFor("llsa")!.NextStartUtc, Is.EqualTo(Battle));
                Assert.That(settings.EntryFor("Asli"), Is.Null);
                Assert.That(settings.EntryFor("Bob"), Is.Null);
            });
        }

        [Test]
        public void FindDue_FromTheTenMinutePrepUntilShortlyBeforeTheEnd()
        {
            var account = Account();
            account.EternitysReachSettings.SetStart("llsa", Battle);
            var accounts = new[] { account };
            Assert.Multiple(() =>
            {
                Assert.That(EternitysReachMode.FindDue(accounts, Battle.AddMinutes(-11)).Account, Is.Null);
                Assert.That(EternitysReachMode.FindDue(accounts, Battle.AddMinutes(-10)).Character, Is.EqualTo("llsa"));
                Assert.That(EternitysReachMode.FindDue(accounts, Battle.AddMinutes(24)).StartUtc, Is.EqualTo(Battle));
                Assert.That(EternitysReachMode.FindDue(accounts, Battle.AddMinutes(25)).Account, Is.Null);
            });
        }

        [SetUp]
        public void ClearHandled() => EternitysReachStatus.ClearHandled();

        [Test]
        public void FindDue_NotAgainOnceTheModeRanForIt()
        {
            var account = Account();
            account.EternitysReachSettings.SetStart("llsa", Battle);
            EternitysReachMode.Begin(account, "llsa", Battle);
            EternitysReachMode.End(account.EternitysReachSettings, "llsa", Battle.AddMinutes(2));
            Assert.That(EternitysReachMode.FindDue(new[] { account }, Battle.AddMinutes(3)).Account, Is.Null);
        }

        [Test]
        public void FindDue_OffOrNoStartNeverStarts()
        {
            var off = Account(enabled: false);
            off.EternitysReachSettings.SetStart("llsa", Battle);
            Assert.Multiple(() =>
            {
                Assert.That(EternitysReachMode.FindDue(new[] { off }, Battle).Account, Is.Null);
                Assert.That(EternitysReachMode.FindDue(new[] { Account() }, Battle).Account, Is.Null);
            });
        }

        [Test]
        public void FindDue_TwoCharactersInTurn()
        {
            var account = Account();
            account.EternitysReachSettings.SetStart("llsa", Battle);
            account.EternitysReachSettings.SetStart("Asli", Battle.AddHours(4));
            var accounts = new[] { account };
            Assert.Multiple(() =>
            {
                Assert.That(EternitysReachMode.FindDue(accounts, Battle).Character, Is.EqualTo("llsa"));
                Assert.That(EternitysReachMode.FindDue(accounts, Battle.AddHours(1)).Account, Is.Null);
                Assert.That(EternitysReachMode.FindDue(accounts, Battle.AddHours(4).AddMinutes(-5)).Character, Is.EqualTo("Asli"));
                Assert.That(EternitysReachMode.NextModeStartUtc(accounts, Battle.AddHours(1)), Is.EqualTo(Battle.AddHours(4).AddMinutes(-10)));
            });
        }

        [Test]
        public void End_ForgetsTheStartOnlyOnceTheBattleIsOver()
        {
            var settings = Account().EternitysReachSettings;
            settings.SetStart("llsa", Battle);
            EternitysReachMode.End(settings, "llsa", Battle.AddMinutes(5));
            Assert.That(settings.EntryFor("llsa")!.NextStartUtc, Is.EqualTo(Battle));
            EternitysReachMode.End(settings, "llsa", Battle.AddMinutes(30));
            Assert.That(settings.EntryFor("llsa")!.NextStartUtc, Is.Null);
        }

        [Test]
        public void ResolveStart_SavedThenSlotTodayThenNow()
        {
            var settings = Account().EternitysReachSettings;
            var now = Battle.AddMinutes(-30);
            Assert.Multiple(() =>
            {
                Assert.That(EternitysReachMode.ResolveStart(settings, "Asli", null, now), Is.EqualTo(Battle.AddHours(4)));
                Assert.That(EternitysReachMode.ResolveStart(settings, "Bob", null, now), Is.EqualTo(now));
                Assert.That(EternitysReachMode.ResolveStart(settings, "llsa", Battle.AddHours(2), now), Is.EqualTo(Battle.AddHours(2)));
            });
            settings.SetStart("llsa", Battle);
            Assert.That(EternitysReachMode.ResolveStart(settings, "llsa", null, Battle.AddMinutes(-5)), Is.EqualTo(Battle));
        }

        [Test]
        public void StartFromCountdown_RoundsToTheMinute()
        {
            var now = new DateTime(2026, 12, 1, 13, 8, 34, DateTimeKind.Utc);
            Assert.Multiple(() =>
            {
                Assert.That(EternitysReachMode.StartFromCountdown(now, new TimeSpan(0, 51, 26)), Is.EqualTo(Battle));
                Assert.That(EternitysReachMode.StartFromCountdown(now, new TimeSpan(0, 51, 20)), Is.EqualTo(Battle));
                Assert.That(EternitysReachMode.StartFromCountdown(now, new TimeSpan(4, 51, 29)), Is.EqualTo(Battle.AddHours(4)));
            });
        }

        [Test]
        public void ParseCountdown_ReadsHoursMinutesSeconds()
        {
            Assert.Multiple(() =>
            {
                Assert.That(EternitysReachTask.ParseCountdown("00:51:26"), Is.EqualTo(new TimeSpan(0, 51, 26)));
                Assert.That(EternitysReachTask.ParseCountdown(" 4:05:09 "), Is.EqualTo(new TimeSpan(4, 5, 9)));
                Assert.That(EternitysReachTask.ParseCountdown("00:5"), Is.Null);
                Assert.That(EternitysReachTask.ParseCountdown("00:61:00"), Is.Null);
            });
        }

        [Test]
        public void NextCheckUtc_EveryOtherTuesday_WithoutATaskListRow()
        {
            var friday = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
            var offTuesday = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
            var eventDay = new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
            Assert.Multiple(() =>
            {
                Assert.That(EternitysReachTask.IsEventDay(new DateTime(2026, 12, 1, 14, 0, 0, DateTimeKind.Utc), null), Is.True);
                Assert.That(EternitysReachTask.IsEventDay(new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc), null), Is.True);
                Assert.That(EternitysReachTask.IsEventDay(new DateTime(2026, 11, 17, 3, 0, 0, DateTimeKind.Utc), null), Is.True);
                Assert.That(EternitysReachTask.IsEventDay(eventDay, null), Is.True);
                Assert.That(EternitysReachTask.IsEventDay(friday, null), Is.False);
                Assert.That(EternitysReachTask.IsEventDay(offTuesday, null), Is.False);
                Assert.That(EternitysReachTask.NextCheckUtc(friday, false, null), Is.EqualTo(eventDay.Date));
                Assert.That(EternitysReachTask.NextCheckUtc(offTuesday, true, null), Is.EqualTo(eventDay.Date));
                Assert.That(EternitysReachTask.NextCheckUtc(eventDay, false, null), Is.Null);
                Assert.That(EternitysReachTask.NextCheckUtc(eventDay, true, null), Is.EqualTo(eventDay.Date.AddDays(14)));
                Assert.That(EternitysReachTask.NextCheckUtc(new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc), false, null),
                    Is.EqualTo(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
            });
        }

        [Test]
        public void TaskListDay_CountsOffTheFortnight()
        {
            var friday = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
            var listed = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
            Assert.Multiple(() =>
            {
                Assert.That(EternitysReachTask.IsEventDay(listed.AddHours(9), listed), Is.True);
                Assert.That(EternitysReachTask.NextCheckUtc(friday, true, listed), Is.EqualTo(listed));
                Assert.That(EternitysReachTask.NextCheckUtc(listed.AddHours(1), false, listed), Is.Null);
                // after the listed day: back to the fortnight (an old row doesn't hold it)
                Assert.That(EternitysReachTask.NextCheckUtc(listed.AddDays(1), true, listed), Is.EqualTo(new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc)));
            });
        }

        [Test]
        public void TaskList_EternitysReachRow_GivesItsDay()
        {
            var items = new List<BearHuntSchedule.TaskListItem>
            {
                new(true, "Today"),
                new(false, "Bear Hunt - Trap 1", "UTC\n13:00"),
                new(true, "2026/12/22"),
                new(false, "Eternity's Reach", "UTC\n03:00"),
                new(false, "Castle Battle", "UTC\n12:00"),
            };
            var now = new DateTime(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);
            Assert.Multiple(() =>
            {
                Assert.That(BearHuntSchedule.NextEternitysReachDay(items, now), Is.EqualTo(new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc)));
                Assert.That(BearHuntSchedule.NextEternitysReachDay(items, new DateTime(2026, 12, 22, 20, 0, 0, DateTimeKind.Utc)), Is.Not.Null);
                Assert.That(BearHuntSchedule.NextEternitysReachDay(items, new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc)), Is.Null);
                Assert.That(BearHuntSchedule.NextEternitysReachDay(items.Take(2), now), Is.Null);
            });
        }
    }
}
