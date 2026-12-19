using Bot.Core.ImageDetection;
using Bot.Core.Logging;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;
using System;
using System.IO;

namespace Bot.Core.IntegrationTests
{
    /// <summary>Heal Injured on llsa 2026-12-19: Quick Select tapped once (every row 0) and twice (every row at its max)</summary>
    [TestFixture]
    public class CastleBattleHealScreenTests
    {
        [TestCase("castlebattle-heal-none-selected.png", true)]
        [TestCase("castlebattle-heal-all-selected.png", false)]
        public void NoneSelected(string screenshot, bool present)
        {
            using var matcher = new UnifiedTemplateMatchingService(new LogService(0));
            var template = Path.Combine(AppContext.BaseDirectory, "templates", "images", "castlebattle", CastleBattleTask.HealNoneSelectedTemplate);

            var result = matcher.MatchTemplate(Fixtures.Load(screenshot), template, 0,
                threshold: RallyTaskBase.Threshold, scales: new[] { 1.0 }, verboseLogging: false,
                searchArea: CastleBattleTask.HealSummaryArea);

            Assert.That(result.found, Is.EqualTo(present), $"confidence {result.confidence:F2}");
        }
    }
}
