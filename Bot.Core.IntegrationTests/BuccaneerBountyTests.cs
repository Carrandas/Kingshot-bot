using Bot.Core.Logging;
using Bot.Core.Tasks.Modules;
using NUnit.Framework;
using System.Linq;

namespace Bot.Core.IntegrationTests
{
    /// <summary>
    /// Buccaneer Bounty screens on 2026-12-16 (Harbor Drill claims, two red and one blue chest opened and the three free
    /// refreshes used by hand on llsa). Expected values are what the screens showed; chat lines and the chests tab's news
    /// ticker (other players' names) are blacked out.
    /// </summary>
    [TestFixture]
    public class BuccaneerBountyTests
    {
        private static readonly LogService Logger = new(0);
        // Row by row from the top left: R red, B blue, W brown (wood), O opened, - none
        [TestCase("buccaneer-chests-240.png", "BBBBRWWBB")]
        [TestCase("buccaneer-chests-opened-red.png", "BBBBOWWBB")]
        [TestCase("buccaneer-chests-refreshing.png", "---------")]   // empty for a moment after Refresh
        [TestCase("buccaneer-chests-red-bottom.png", "WBWWWBRBW")]
        [TestCase("buccaneer-chests-opened-blue.png", "WOWWWBOBW")]  // opened blue: blue 34, closed 51-54
        [TestCase("buccaneer-chests-refresh-paid.png", "BBBWWRWWW")]
        [TestCase("buccaneer-chests-no-keys.png", "BBBWWOWWW")]
        public void Board(string screenshot, string expected)
        {
            var board = BuccaneerBountyTask.ReadBoard(Fixtures.Load(screenshot));
            Assert.That(string.Concat(board.Select(Letter)), Is.EqualTo(expected));
        }

        private static char Letter(BuccaneerBountyTask.Chest chest) => chest switch
        {
            BuccaneerBountyTask.Chest.Red => 'R',
            BuccaneerBountyTask.Chest.Blue => 'B',
            BuccaneerBountyTask.Chest.Brown => 'W',
            BuccaneerBountyTask.Chest.Opened => 'O',
            _ => '-',
        };

        [TestCase("buccaneer-chests-240.png", 240)]
        [TestCase("buccaneer-chests-opened-red.png", 180)]
        [TestCase("buccaneer-chests-red-bottom.png", 180)]
        [TestCase("buccaneer-chests-opened-blue.png", 60)]
        [TestCase("buccaneer-chests-refresh-paid.png", 60)]
        [TestCase("buccaneer-chests-no-keys.png", 0)]
        public void Keys(string screenshot, int expected) =>
            Assert.That(BuccaneerBountyTask.ReadKeys(Fixtures.Load(screenshot)), Is.EqualTo(expected));

        [TestCase("buccaneer-chests-240.png", true)]
        [TestCase("buccaneer-chests-opened-blue.png", true)]       // "Today's Free Refreshes: 1"
        [TestCase("buccaneer-chests-refresh-paid.png", false)]     // orange, 90 keys
        [TestCase("buccaneer-chests-no-keys.png", false)]
        [TestCase("buccaneer-open-popup.png", false)]
        public void RefreshFree(string screenshot, bool expected) =>
            Assert.That(BuccaneerBountyTask.RefreshIsFree(Fixtures.Load(screenshot)), Is.EqualTo(expected));

        [TestCase("buccaneer-open-popup.png", true, false)]
        [TestCase("buccaneer-get-more.png", false, true)]          // 0 keys: the real-money key pack, only its X is tapped
        [TestCase("buccaneer-chests-240.png", false, false)]
        public void Popups(string screenshot, bool openChest, bool getMore)
        {
            var shot = Fixtures.Load(screenshot);
            var task = new BuccaneerBountyTask();
            Assert.That(task.HasOpenChestPopup(shot, 0, Logger), Is.EqualTo(openChest));
            Assert.That(task.HasGetMore(shot, 0, Logger), Is.EqualTo(getMore));
        }

        [TestCase("buccaneer-city.png", true)]
        [TestCase("buccaneer-city-2.png", true)]    // the label scrolled on, a red dot
        [TestCase("buccaneer-chests-240.png", false)]
        public void EventIcon(string screenshot, bool expected) =>
            Assert.That(new BuccaneerBountyTask().HasEventIcon(Fixtures.Load(screenshot), 0, Logger), Is.EqualTo(expected));

        [TestCase("buccaneer-chests-240.png", true, false)]
        [TestCase("buccaneer-daily-drill.png", false, true)]
        [TestCase("buccaneer-harbor-drill-claim.png", false, true)]
        [TestCase("buccaneer-city.png", false, false)]
        public void Tabs(string screenshot, bool chests, bool harborDrill)
        {
            var shot = Fixtures.Load(screenshot);
            var task = new BuccaneerBountyTask();
            Assert.That(task.IsChestsTab(shot, 0, Logger), Is.EqualTo(chests));
            Assert.That(task.IsHarborDrillTab(shot, 0, Logger), Is.EqualTo(harborDrill));
        }

        [TestCase("buccaneer-daily-drill.png", true, false)]          // two Claims; the red dot is on Daily Drill
        [TestCase("buccaneer-daily-drill-done.png", false, true)]     // Continue only; the milestone 400 waits
        [TestCase("buccaneer-harbor-drill-claim.png", true, true)]
        [TestCase("buccaneer-harbor-drill-done.png", false, false)]   // Continue / Obtain Points only
        public void HarborDrill(string screenshot, bool claim, bool harborDot)
        {
            var shot = Fixtures.Load(screenshot);
            Assert.That(new BuccaneerBountyTask().HasClaim(shot, 0, Logger), Is.EqualTo(claim));
            Assert.That(BuccaneerBountyTask.HasHarborDot(shot), Is.EqualTo(harborDot));
        }
    }
}
