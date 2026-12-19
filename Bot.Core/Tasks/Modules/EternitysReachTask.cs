using Bot.Core.Exceptions;
using Bot.Core.Logging;
using Bot.Core.Models;
using Bot.Core.Services;
using Bot.Core.Utils;
using OpenCvSharp;
using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Eternity's Reach (Events > Eternity's Reach, a one-day event every other Tuesday; sign up and battle on the same day).
    /// In the cycle: open the tab, sign the character up for its slot (<see cref="EternitysReachSettings"/>) and read the
    /// "Opens In" countdown into the character's start, which the Eternity's Reach mode runs on (MainViewModel).
    /// In the mode (<see cref="EternitysReachStatus.IsRunning"/>): one long pass, see EternitysReachTask.Battle.cs.
    /// Calibrated on llsa 2026-12-01 (the 14:00 UTC battle).
    /// </summary>
    public partial class EternitysReachTask : RallyTaskBase, IScheduledTask, ILongRunningTask
    {
        public override TaskType TaskType => TaskType.EternitysReach;
        public override string Name => "Eternity's Reach";

        // like the other modes: no Alliance Help / Auto Heal side trips (they'd leave the battlefield)
        protected override bool SkipAutoTasks => EternitysReachStatus.IsRunning;

        public TimeSpan RunTimeout => TimeSpan.FromMinutes(55);

        internal const string TabTemplate = "tab.png";              // unselected tab label: 0.98-1.00, <= 0.41 elsewhere
        internal const string TitleTemplate = "title.png";          // "Eternity's Reach" page title: 1.00, <= 0.33 elsewhere
        internal const string OpensInTemplate = "opens-in.png";     // "Opens In" over the countdown (signed up): 1.00, <= 0.55 elsewhere ("Registration closes in")
        internal const string ChangeTimeTemplate = "change-time.png"; // "Change battle time" under the rewards (signed up): 1.00, <= 0.31 elsewhere
        internal const string SignUpTemplate = "sign-up.png";       // cyan "Sign up now" in the same spot (not signed up): 1.00, <= 0.30 elsewhere
        internal const string SlotsTitleTemplate = "slots-title.png"; // "Eternity's Reach" title of the time slot popup
        private const double TabThreshold = 0.85;

        internal static readonly Rectangle TitleArea = new(20, 200, 400, 80);
        internal static readonly Rectangle OpensInArea = new(200, 870, 320, 50);
        internal static readonly Rectangle CountdownArea = new(250, 912, 210, 54);   // "00:51:26", white on salmon
        internal static readonly Rectangle ChangeTimeArea = new(150, 1120, 420, 120);
        private static readonly Rectangle SlotsTitleArea = new(200, 140, 320, 80);

        // Time slot popup: six rows (03:00 ... 18:00), the checkbox at the right, the button under them ("Confirmation",
        // grey until a box is ticked, when not signed up; orange "Change battle time" when signed up)
        private const int FirstRowY = 403, RowStep = 101, RowCount = 6;
        private const int SlotTimeX = 160, SlotTimeWidth = 130, SlotTimeHeight = 44;
        private const int CheckboxX = 628;
        private static readonly Point SlotsConfirmPoint = new(360, 1007);
        private static readonly Point SlotsClosePoint = new(666, 180);

        protected override async Task<TaskExecutionDetails> ExecuteTaskLogicAsync(AccountSettings account, LogService logger, CancellationToken cancellationToken, bool isReRun = false, IUserNotificationService? userNotifications = null)
        {
            int instance = account.InstanceNumber;
            string character = account.Characters.Count == 0 ? account.AccountName : CharacterRoster.GetActiveName(instance) ?? account.AccountName;
            try
            {
                if (EternitysReachStatus.IsRunning) return await RunBattleAsync(account, character, logger, cancellationToken);

                var settings = account.EternitysReachSettings;
                if (!settings.Enabled && !RunByHand.Value) return TaskExecutionDetails.SkippedBecause("Eternity's Reach is off");
                string accountKey = Schedule.AccountKey(AccountDetectionTask.GetCachedAccountId(instance), account);
                if (DailyGate.DoneToday(TaskType, accountKey)) return TaskExecutionDetails.SkippedBecause("Already done today");
                if (!RunByHand.Value && !IsEventDay(DateTime.UtcNow, settings.NextEventDayUtc))
                    return TaskExecutionDetails.SkippedBecause("Not an Eternity's Reach day (Task List / every other Tuesday)");

                var locator = new LocatorService(logger, account, TaskType);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                string result = await SignUpAndReadAsync(settings, character, accountKey, instance, logger, cancellationToken);
                await locator.EnsureViewAsync(ViewType.BaseView, instance, cancellationToken);
                logger.LogInfo($"[{character}] Eternity's Reach: {result}");
                return TaskExecutionDetails.Succeeded(result);
            }
            catch (OperationCanceledException)
            {
                return TaskExecutionDetails.Failed("Task was cancelled");
            }
            catch (Exception ex) when (ex is not BotLostException)
            {
                logger.LogError($"[{character}] Eternity's Reach: {ex.Message}");
                return TaskExecutionDetails.Failed(ex.Message);
            }
        }

        public DateTime? GetNextRunUtc(string accountKey, AccountSettings account) =>
            NextCheckUtc(DateTime.UtcNow, DailyGate.DoneToday(TaskType, accountKey), account.EternitysReachSettings.NextEventDayUtc);

        // A battle day seen in the game (llsa's 14:00 battle; 2026-12-15 too). Without a Task List row the event is expected
        // every other Tuesday from it. The calendar shows the event only as an unlabelled icon, so EventCalendar can't tell its days.
        private static readonly DateTime KnownEventDay = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        private const int EventPeriodDays = 14;

        /// <summary>
        /// The event day (UTC): the day the map's Task List showed (<paramref name="taskListDay"/>, "Read events"), or every
        /// other Tuesday counted from <see cref="KnownEventDay"/>
        /// </summary>
        internal static bool IsEventDay(DateTime utc, DateTime? taskListDay) =>
            taskListDay?.Date == utc.Date || DaysToFortnightDay(utc) == 0;

        private static int DaysToFortnightDay(DateTime utc)
        {
            int sinceLast = (((utc.Date - KnownEventDay).Days % EventPeriodDays) + EventPeriodDays) % EventPeriodDays;
            return (EventPeriodDays - sinceLast) % EventPeriodDays;
        }

        /// <summary>Next look at the tab: now (null) on an event day not done yet, else the next event day 00:00 UTC</summary>
        internal static DateTime? NextCheckUtc(DateTime nowUtc, bool doneToday, DateTime? taskListDay)
        {
            if (IsEventDay(nowUtc, taskListDay) && !doneToday) return null;
            int days = DaysToFortnightDay(nowUtc);
            var next = nowUtc.Date.AddDays(days == 0 ? EventPeriodDays : days);
            return taskListDay?.Date > nowUtc.Date && taskListDay.Value.Date < next ? taskListDay.Value.Date : next;
        }

        public void ClearSchedule(string accountKey) => DailyGate.Clear(TaskType, accountKey);

        /// <summary>Events > Eternity's Reach: sign up for the slot when not signed up yet, then read the countdown</summary>
        private async Task<string> SignUpAndReadAsync(EternitysReachSettings settings, string character, string accountKey, int instance, LogService logger, CancellationToken ct)
        {
            if (!await OpenTabAsync(instance, logger, ct))
            {
                DailyGate.MarkDone(TaskType, accountKey);
                settings.SetStart(character, null);
                return "no Eternity's Reach tab today";
            }

            string signUp = "";
            var signedUp = await IsSignedUpAsync(instance, logger);
            if (signedUp == null)
            {
                // the tab outside the event day (or after the last slot): nothing to sign up for
                // also the tab after the battle ("All challenges completed for this season"): the Copper Ore rewards wait here
                string claimed = await ClaimRewardsAsync(instance, logger, ct);
                DailyGate.MarkDone(TaskType, accountKey);
                settings.SetStart(character, null);
                return $"no sign-up on the tab today; {claimed}";
            }
            if (signedUp == false)
            {
                var slot = settings.SlotFor(character);
                if (slot == null)
                {
                    DailyGate.MarkDone(TaskType, accountKey);
                    return "not signed up and no slot set for this character";
                }
                signUp = await SignUpAsync(character, slot.Value, instance, logger, ct) + "; ";
            }

            var countdown = await ReadCountdownAsync(instance, logger);
            if (countdown == null)
            {
                await SaveDebugScreenshotAsync(instance, logger, $"no-countdown-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "eternitysreach"));
                return signUp + "no countdown on the tab, trying again next cycle";
            }
            var start = EternitysReachMode.StartFromCountdown(DateTime.UtcNow, countdown.Value);
            settings.SetStart(character, start);
            DailyGate.MarkDone(TaskType, accountKey);
            return $"{signUp}battle at {start:HH:mm} UTC";
        }

        /// <summary>Events screen, then the Eternity's Reach tab (found by its label while paging the strip)</summary>
        private async Task<bool> OpenTabAsync(int instance, LogService logger, CancellationToken ct)
        {
            if (!await OpenEventsScreenAsync(instance, logger, ct)) return false;
            return await OpenEventsTabAsync(TabTemplate, TabThreshold, () => IsOnTabAsync(instance, logger), instance, logger, ct);
        }

        private async Task<bool> IsOnTabAsync(int instance, LogService logger) =>
            (await MatchAsync(TitleTemplate, TitleArea, Threshold, instance, logger)).found;

        /// <summary>Signed up ("Opens In", "Change battle time"), not ("Registration closes in", "Sign up now") or neither (null)</summary>
        private async Task<bool?> IsSignedUpAsync(int instance, LogService logger)
        {
            var screenshot = await TakeScreenshotAsync(instance, logger);
            if (screenshot == null) return null;
            if (MatchScreenshot(screenshot, OpensInTemplate, OpensInArea, Threshold, instance, logger).found
                || MatchScreenshot(screenshot, ChangeTimeTemplate, ChangeTimeArea, Threshold, instance, logger).found) return true;
            return MatchScreenshot(screenshot, SignUpTemplate, ChangeTimeArea, Threshold, instance, logger).found ? false : null;
        }

        /// <summary>The countdown under "Opens In"; null when it isn't shown or unreadable</summary>
        private async Task<TimeSpan?> ReadCountdownAsync(int instance, LogService logger)
        {
            var screenshot = await TakeScreenshotAsync(instance, logger);
            if (screenshot == null || !MatchScreenshot(screenshot, OpensInTemplate, OpensInArea, Threshold, instance, logger).found) return null;
            return ParseCountdown(ReadCountdown(screenshot));
        }

        internal static string ReadCountdown(byte[] screenshot) =>
            MaskedTextOcr.Read(screenshot, CountdownArea, new Scalar(0, 0, 215), new Scalar(180, 50, 255), "0123456789:");

        /// <summary>"00:51:26" → 51 min 26 s; "1d 02:00:00" style is not shown on the event day</summary>
        internal static TimeSpan? ParseCountdown(string text)
        {
            var m = Regex.Match(text, @"(\d{1,2}):(\d{2}):(\d{2})", RegexOptions.None, RegexTimeouts.Default);
            if (!m.Success) return null;
            int h = int.Parse(m.Groups[1].Value), min = int.Parse(m.Groups[2].Value), s = int.Parse(m.Groups[3].Value);
            return min < 60 && s < 60 ? new TimeSpan(h, min, s) : null;
        }

        /// <summary>
        /// Not signed up: the page's button opens the time slot popup; tick the row whose time is <paramref name="slot"/>
        /// and confirm. Rows that ended or closed (registration closes 10 min before) can't be ticked.
        /// </summary>
        private async Task<string> SignUpAsync(string character, TimeSpan slot, int instance, LogService logger, CancellationToken ct)
        {
            await ClickAsync(instance, logger, new Point(ChangeTimeArea.X + ChangeTimeArea.Width / 2, ChangeTimeArea.Y + ChangeTimeArea.Height / 2));
            if (!await WaitForAsync(async () => (await MatchAsync(SlotsTitleTemplate, SlotsTitleArea, Threshold, instance, logger)).found,
                    TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(500), ct))
            {
                await SaveDebugScreenshotAsync(instance, logger, $"no-slots-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "eternitysreach"));
                return "the time slot popup did not open";
            }

            var screenshot = await TakeScreenshotAsync(instance, logger);
            int row = screenshot == null ? -1 : FindSlotRow(screenshot, slot);
            if (row < 0)
            {
                await SaveDebugScreenshotAsync(instance, logger, $"no-slot-row-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "eternitysreach"));
                await ClickAsync(instance, logger, SlotsClosePoint);
                await Task.Delay(1200, ct);
                return $"no {slot:hh\\:mm} slot in the popup";
            }

            await ClickAsync(instance, logger, new Point(CheckboxX, FirstRowY + row * RowStep));
            await Task.Delay(1000, ct);
            await SaveDebugScreenshotAsync(instance, logger, $"signup-{DateTime.Now:HHmmss}.png", Path.Combine("screenshots", "eternitysreach"));
            await ClickAsync(instance, logger, SlotsConfirmPoint);
            await Task.Delay(2000, ct);
            // still open (e.g. a confirm step or nothing changed): close it
            if ((await MatchAsync(SlotsTitleTemplate, SlotsTitleArea, Threshold, instance, logger)).found)
            {
                await ClickAsync(instance, logger, SlotsClosePoint);
                await Task.Delay(1200, ct);
            }
            logger.LogInfo($"[{character}] Eternity's Reach: signed up for {slot:hh\\:mm} UTC");
            return $"signed up for {slot:hh\\:mm} UTC";
        }

        /// <summary>The popup row (0-5) whose time reads <paramref name="slot"/>; -1 when none does</summary>
        internal static int FindSlotRow(byte[] screenshot, TimeSpan slot)
        {
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            for (int row = 0; row < RowCount; row++)
            {
                var area = new Rectangle(SlotTimeX, FirstRowY + row * RowStep - SlotTimeHeight / 2, SlotTimeWidth, SlotTimeHeight);
                // dark brown digits on beige
                string text = MaskedTextOcr.Read(image, area, new Scalar(0, 0, 0), new Scalar(180, 255, 110), "0123456789:");
                if (EternitysReachSettings.ParseSlot(text.Replace(" ", "")) == slot) return row;
            }
            return -1;
        }
    }
}
