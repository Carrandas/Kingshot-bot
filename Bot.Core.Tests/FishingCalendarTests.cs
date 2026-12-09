using Bot.Core.Models;
using Bot.Core.Services;
using NUnit.Framework;

namespace Bot.Core.Tests
{
    /// <summary>Fishing Tournament: a scheduled event task, matched to its calendar bar ("Fishing", 2026-12-08 to 12-10)</summary>
    [TestFixture]
    public class FishingCalendarTests
    {
        [TestCase("Fishing", true)]               // the bar's label as read on 2026-12-08
        [TestCase("Fishing Tournament", true)]
        [TestCase("Finder's Fortune", false)]
        public void CalendarBar(string label, bool expected) =>
            Assert.That(EventCalendar.SameEvent(label, EventCalendar.BarNames[TaskType.Fishing]), Is.EqualTo(expected));
    }
}
