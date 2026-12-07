using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Tasks;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;
using System;

namespace Bot.Core.Tests
{
    /// <summary>Cesares Fury: settings defaults, the level text, the run timeout and the calendar bar name</summary>
    [TestFixture]
    public class CesaresFuryTests
    {
        [Test]
        public void Settings_DefaultToLegendInsaneFlag8AndStaminaItems()
        {
            var settings = new AccountSettings().CesaresFurySettings;
            Assert.Multiple(() =>
            {
                Assert.That(settings.LegendTier, Is.True);
                Assert.That(settings.Difficulty, Is.EqualTo(5));
                Assert.That(settings.AttackFlag, Is.EqualTo(8));
                Assert.That(settings.UseStaminaItems, Is.True);
            });
        }

        [Test]
        public void Settings_ChangeIsReportedThroughTheAccount()
        {
            var account = new AccountSettings();
            string? changed = null;
            account.PropertyChanged += (_, e) => changed = e.PropertyName;
            account.CesaresFurySettings.AttackFlag = 3;
            Assert.That(changed, Is.EqualTo("CesaresFurySettings.AttackFlag"));
        }

        [TestCase("Lv. 4", 4)]
        [TestCase("Lv.12", 12)]
        [TestCase("Lv.", null)]
        [TestCase("", null)]
        public void ParseLevel(string text, int? expected) =>
            Assert.That(CesaresFuryTask.ParseLevel(text), Is.EqualTo(expected));

        [Test]
        public void RunTimeout_Is50Minutes()
        {
            var modules = TaskManager.CreateTaskModules(new LogService(0), new NoServices());
            Assert.That(TaskManager.RunTimeout(modules[TaskType.CesaresFury]), Is.EqualTo(TimeSpan.FromMinutes(50)));
        }

        [TestCase("Cesares Fury", true)]
        [TestCase("Cesares", true)]          // the label cut off by the bar's end
        [TestCase("Champion's Way", false)]
        public void CalendarBar(string label, bool expected) =>
            Assert.That(EventCalendar.SameEvent(label, EventCalendar.BarNames[TaskType.CesaresFury]), Is.EqualTo(expected));

        private sealed class NoServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
