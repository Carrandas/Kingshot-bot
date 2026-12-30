using Bot.Core.Logging;
using Bot.Core.Services;
using Bot.Core.Utils;
using OpenCvSharp;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Bot.Core.Tasks.Modules
{
    /// <summary>
    /// Our own rally on the War list. Since late December 2026 its row has a green "+" too, which opens an Invite screen instead
    /// of the deploy screen (Asli 2026-12-30). Recognised by the leader's name, or by the troop limit of a row whose "+" opened
    /// that screen: the list moves, so the row's place says nothing, but the limit stays the same while the rally is up.
    /// </summary>
    public abstract partial class RallyTaskBase
    {
        // dark text on a beige card
        private static readonly Scalar RallyDarkLow = new Scalar(0, 0, 0);
        private static readonly Scalar RallyDarkHigh = new Scalar(180, 255, 110);
        // text in any colour: only the card (saturation ~10, brightness ~250) is left out
        private const int ColouredTextMinSaturation = 60;

        // longer than a rally is up (5 min hold + the march)
        private static readonly TimeSpan NotJoinableFor = TimeSpan.FromMinutes(6);
        private static readonly ConcurrentDictionary<(string Character, long Limit), DateTime> NotJoinable = new();

        /// <summary>
        /// The leader read on a War row is this character. OCR garbles the tag's brackets ("KFCIMAS SCHUIL24", "[KFC|Darth Vader"),
        /// so the name must end the read text with at most a tag (+ bracket) of 5 characters before it.
        /// </summary>
        internal static bool IsOwnRally(string leader, string character) => CharacterRoster.EndsWithName(leader, character);

        /// <summary>The row's leader is this character, read as dark text and as text in any colour</summary>
        internal static bool IsOwnRow(Mat image, int plusY, string character) =>
            IsOwnRally(ReadRallyLeader(image, plusY), character) || IsOwnRally(ReadColouredLeader(image, plusY), character);

        /// <summary>The rally leader's name ("[KFC]llsa", dark text) on the row's first line, ~115 px above its "+"</summary>
        internal static string ReadRallyLeader(Mat image, int plusY) => ReadRallyLine(image, plusY - 132, 330, null);

        /// <summary>The row's troop line ("176,610/1,481,610", dark text) under the leader name, ~70 px above its "+"</summary>
        internal static string ReadRallyTroops(Mat image, int plusY) => ReadRallyLine(image, plusY - 92, 300, "0123456789,./");

        /// <summary>One line of a War row's card: dark text at <paramref name="top"/> (screen y), "" when that is above the screen</summary>
        private static string ReadRallyLine(Mat image, int top, int width, string? whitelist) =>
            top < 0 ? "" : MaskedTextOcr.Read(image, new Rectangle(285, top, width, 44), RallyDarkLow, RallyDarkHigh, whitelist);

        private static string ReadColouredLeader(Mat image, int plusY)
        {
            if (plusY < 132) return "";
            using var region = new Mat(image, new Rect(285, plusY - 132, 330, 44).Intersect(new Rect(0, 0, image.Width, image.Height)));
            using var hsv = region.CvtColor(ColorConversionCodes.BGR2HSV);
            using var dark = hsv.InRange(RallyDarkLow, RallyDarkHigh);
            using var coloured = hsv.InRange(new Scalar(0, ColouredTextMinSaturation, 0), new Scalar(180, 255, 255));
            using var text = new Mat();
            Cv2.BitwiseOr(dark, coloured, text);
            return MaskedTextOcr.Recognize(MaskedTextOcr.Engine(2, Tesseract.PageSegMode.SingleLine, null), text).Trim();
        }

        /// <summary>The troop limit in "1.607.234/1816.730" (OCR drops separators); null when it can't be read</summary>
        internal static long? RallyLimit(string troops)
        {
            int slash = troops.LastIndexOf('/');
            if (slash < 0) return null;
            string digits = Regex.Replace(troops[(slash + 1)..], @"\D", "", RegexOptions.None, RegexTimeouts.Default);
            return digits.Length is 6 or 7 ? long.Parse(digits) : null;
        }

        internal static void MarkNotJoinable(string character, long limit, DateTime nowUtc) => NotJoinable[(character, limit)] = nowUtc + NotJoinableFor;

        internal static bool IsNotJoinable(string character, long limit, DateTime nowUtc) =>
            NotJoinable.TryGetValue((character, limit), out var until) && nowUtc < until;

        /// <summary>Leaves out this character's own rally: its "+" invites others, it doesn't join</summary>
        private List<JoinButton> WithoutOwnRally(List<JoinButton> buttons, byte[]? screenshot, string character, LogService logger)
        {
            if (screenshot == null || buttons.Count == 0) return buttons;
            using var image = Cv2.ImDecode(screenshot, ImreadModes.Color);
            return buttons.Where(b =>
            {
                bool own = IsOwnRow(image, b.Center.Y, character)
                    || (RallyLimit(ReadRallyTroops(image, b.Center.Y)) is long limit && IsNotJoinable(character, limit, DateTime.UtcNow));
                if (own) logger.LogInfo($"[{character}] {Name}: skipping our own rally");
                return !own;
            }).ToList();
        }

        /// <summary>
        /// A "+" that opened something else than the deploy screen: its rally is ours (Invite), remembered by its troop limit.
        /// Still on the War list = the tap missed or the rally just left: nothing to remember.
        /// </summary>
        /// <param name="list">The War list just before the tap</param>
        private async Task RememberNotJoinableAsync(string character, byte[]? list, int plusY, int instance, LogService logger)
        {
            if (list == null || await IsOnWarAsync(instance, logger)) return;
            using var image = Cv2.ImDecode(list, ImreadModes.Color);
            long? limit = RallyLimit(ReadRallyTroops(image, plusY));
            if (limit is long l) MarkNotJoinable(character, l, DateTime.UtcNow);
            logger.LogInfo($"[{character}] {Name}: the join button opened another screen (our own rally's Invite?), leaving that rally alone (limit {limit?.ToString("N0") ?? "?"})");
            // beta: how our own row and the Invite screen look
            string stamp = $"{DateTime.Now:HHmmss}";
            string folder = Path.Combine("screenshots", "rallies");
            await SaveDebugScreenshotAsync(instance, logger, $"no-deploy-{stamp}.png", folder);
            try
            {
                Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "logs", folder));
                await File.WriteAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "logs", folder, $"no-deploy-{stamp}-list.png"), list);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning($"{Name}: could not save the War list screenshot: {ex.Message}");
            }
        }
    }
}
