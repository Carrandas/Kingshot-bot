using Bot.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Bot.Core.Services
{
    /// <summary>
    /// Keeps <see cref="AccountSettings.Characters"/> in line with the rows found on the Characters screen.
    /// Names come from OCR, so they are compared loosely: the alliance tag is ignored (it changes when a character
    /// switches alliance) and I/l/1/| count as the same letter ("Ilsa" reads as "llsa" or "IIsa").
    /// </summary>
    public static class CharacterRoster
    {
        /// <summary>Runs roster changes on the UI thread: the GUI binds to the Characters collection. Inline by default.</summary>
        public static Action<Action> Dispatch { get; set; } = action => action();

        /// <summary>Raised after a scan changed an account's character list, so the GUI can save the config.</summary>
        public static event Action<AccountSettings>? Changed;

        private static readonly Regex AllianceTag = new Regex(@"^\s*[\[\(\{].{1,6}?[\]\)\}]\s*", RegexOptions.None, Bot.Core.Utils.RegexTimeouts.Default);

        /// <summary>Comparison key for an OCR'd name: no alliance tag, lower case, I/l/1/| folded to 'l', O/0 folded to 'o', letters and digits only.</summary>
        public static string NormalizeKey(string name)
        {
            var withoutTag = AllianceTag.Replace(name ?? string.Empty, string.Empty);
            var sb = new StringBuilder(withoutTag.Length);
            foreach (var c in withoutTag.ToLowerInvariant())
            {
                if (c == 'i' || c == '1' || c == '|' || c == '!') sb.Append('l');
                else if (c == '0') sb.Append('o');
                else if (char.IsLetterOrDigit(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static readonly Regex BracketTag = new Regex(@"^\s*\[(\w{1,6})\]", RegexOptions.None, Bot.Core.Utils.RegexTimeouts.Default);

        /// <summary>The alliance tag in a character's name: "[KFC]llsa" gives "KFC"; null without a tag</summary>
        public static string? AllianceTagOf(string? characterName)
        {
            var m = BracketTag.Match(characterName ?? "");
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>
        /// An OCR'd name starts with <paramref name="tag"/>. OCR garbles the brackets ("KFCIMAS", "[KFC|Darth"),
        /// so only the letters after any leading symbols count.
        /// </summary>
        public static bool HasAllianceTag(string? name, string tag)
        {
            string text = name ?? "";
            string trimmed = text.Substring(text.TakeWhile(c => !char.IsLetterOrDigit(c)).Count());
            return tag.Length > 0 && trimmed.StartsWith(tag, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// An OCR'd line ends with this character's name, behind at most a tag (+ bracket) of <paramref name="maxPrefix"/>
        /// characters: "KFCIMAS SCHUIL24" and "[KFC|Darth Vader" read as tag + name where the brackets are garbled.
        /// </summary>
        public static bool EndsWithName(string? read, string character, int maxPrefix = 5)
        {
            string name = NormalizeKey(character);
            string key = NormalizeKey((read ?? "").Replace("[", "").Replace("]", ""));
            return name.Length > 0 && key.EndsWith(name, StringComparison.Ordinal) && key.Length - name.Length <= maxPrefix;
        }

        /// <summary>True when two OCR'd names are the same character: equal keys, or one character off for names of 5+ characters.</summary>
        public static bool SameName(string a, string b)
        {
            var ka = NormalizeKey(a);
            var kb = NormalizeKey(b);
            if (ka.Length == 0 || kb.Length == 0) return false;
            if (ka == kb) return true;
            if (Math.Min(ka.Length, kb.Length) >= 3 && IsOneDropped(ka, kb)) return true;
            return Math.Min(ka.Length, kb.Length) >= 5 && Levenshtein(ka, kb) <= 1;
        }

        /// <summary>
        /// One name is the other with one character left out: OCR drops a thin letter next to the tag
        /// ("[SKY]Asli" read as "[SKY]Asi", "[SKY]Ilsa" as "[SKY]lsa"). A swapped letter ("Asli"/"Asla") is no match.
        /// </summary>
        private static bool IsOneDropped(string a, string b)
        {
            var (longer, shorter) = a.Length > b.Length ? (a, b) : (b, a);
            if (longer.Length != shorter.Length + 1) return false;
            int i = 0;
            while (i < shorter.Length && shorter[i] == longer[i]) i++;
            return string.CompareOrdinal(shorter, i, longer, i + 1, shorter.Length - i) == 0;
        }

        public static CharacterEntry? Find(AccountSettings account, string name, int? kingdom)
        {
            return account.Characters.FirstOrDefault(c =>
                SameName(c.Name, name) && (!c.Kingdom.HasValue || !kingdom.HasValue || c.Kingdom == kingdom));
        }

        /// <summary>Characters not in the list yet are enabled: a character only stops being run once it is unticked in the settings.</summary>
        public static bool IsEnabled(AccountSettings account, string name, int? kingdom)
        {
            return Find(account, name, kingdom)?.Enabled ?? true;
        }

        /// <summary>
        /// Adds characters that are not in the list yet and refreshes the name/kingdom of known ones (the alliance tag can change).
        /// Never touches Enabled: that is the user's choice.
        /// </summary>
        public static void Merge(AccountSettings account, IEnumerable<(string Name, int? Kingdom)> scanned)
        {
            var rows = scanned.Where(r => NormalizeKey(r.Name).Length > 0).ToList();
            if (rows.Count == 0) return;

            Dispatch(() =>
            {
                bool changed = false;
                var matched = new HashSet<CharacterEntry>();
                foreach (var (name, kingdom) in rows)
                {
                    var existing = Find(account, name, kingdom);
                    if (existing == null)
                    {
                        var added = new CharacterEntry { Name = name, Kingdom = kingdom, Enabled = true };
                        account.Characters.Add(added);
                        matched.Add(added);
                        changed = true;
                        continue;
                    }
                    matched.Add(existing);
                    // Only a real change (e.g. a new alliance tag), not an OCR variant of the same name such as "llsa" for "Ilsa"
                    if (NormalizeKey(existing.Name) != NormalizeKey(name) || !TagOf(existing.Name).Equals(TagOf(name), StringComparison.OrdinalIgnoreCase))
                    {
                        existing.Name = name;
                        changed = true;
                    }
                    if (kingdom.HasValue && existing.Kingdom != kingdom) { existing.Kingdom = kingdom; changed = true; }
                }
                changed |= RemoveDuplicates(account, matched);
                if (changed) Changed?.Invoke(account);
            });
        }

        /// <summary>
        /// Drops entries no scanned row matched while one that did has the same name: OCR variants added by an
        /// earlier scan ("[SKY]Asi" next to "[KFC]Asli"). The kept entry takes over a tick and an account ID it lacks.
        /// Characters the scan did not see at all stay (a row can fail to read).
        /// </summary>
        private static bool RemoveDuplicates(AccountSettings account, HashSet<CharacterEntry> matched)
        {
            bool removed = false;
            foreach (var entry in account.Characters.Where(c => !matched.Contains(c)).ToList())
            {
                var keeper = matched.FirstOrDefault(m => SameName(m.Name, entry.Name)
                    && (!m.Kingdom.HasValue || !entry.Kingdom.HasValue || m.Kingdom == entry.Kingdom));
                if (keeper == null) continue;
                keeper.Enabled |= entry.Enabled;
                keeper.AccountId ??= entry.AccountId;
                keeper.BuyJourneySupplies |= entry.BuyJourneySupplies;
                account.Characters.Remove(entry);
                removed = true;
            }
            return removed;
        }

        // Character active in the game on each instance, as Change Account last saw it
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, (string Name, int? Kingdom)> _active = new();

        public static void SetActive(int instanceNumber, string name, int? kingdom) => _active[instanceNumber] = (name, kingdom);

        public static string? GetActiveName(int instanceNumber) => _active.TryGetValue(instanceNumber, out var a) ? a.Name : null;

        /// <summary>The roster entry of the character active on this account's instance, or null (none known)</summary>
        public static CharacterEntry? ActiveEntry(AccountSettings account) =>
            _active.TryGetValue(account.InstanceNumber, out var active) ? Find(account, active.Name, active.Kingdom) : null;

        /// <summary>The game account ID linked to this character by an earlier Account Detection, or null</summary>
        public static string? KnownAccountId(AccountSettings account, string name, int? kingdom) =>
            Find(account, name, kingdom)?.AccountId is { } id && IsRealId(id) ? id : null;

        /// <summary>The real account ID linked to the character active on this instance, or null (none known, or no active character)</summary>
        public static string? ActiveKnownAccountId(AccountSettings account) =>
            _active.TryGetValue(account.InstanceNumber, out var active) && KnownAccountId(account, active.Name, active.Kingdom) is { } id ? id : null;

        /// <summary>The ID Account Detection makes up when the OCR fails (<c>inst0_Name_fallback</c>)</summary>
        public static bool IsFallbackId(string? accountId) => accountId?.EndsWith("_fallback", StringComparison.Ordinal) == true;

        /// <summary>
        /// A game account ID as the profile page shows it: digits only ("1104083889", "34431520"). From 2026-12-21 to 12-26
        /// the page had moved and the troop power ("4546MQ") was taken for the ID, a new one every time the power changed.
        /// </summary>
        public static bool IsRealId(string? accountId) =>
            accountId is { Length: >= 7 and <= 12 } && accountId.All(char.IsAsciiDigit);

        /// <summary>
        /// Account Detection found the game account ID: store it on the active character, so the dashboard can find
        /// that character's gates and run history.
        /// </summary>
        public static void LinkAccountId(AccountSettings account, string accountId)
        {
            // A fallback ID (OCR failed) must never replace the real ID: the dashboard would lose the character's history
            if (!IsRealId(accountId) || !_active.TryGetValue(account.InstanceNumber, out var active)) return;
            Dispatch(() =>
            {
                var entry = Find(account, active.Name, active.Kingdom);
                if (entry == null || entry.AccountId == accountId) return;
                entry.AccountId = accountId;
                Changed?.Invoke(account);
            });
        }

        private static string TagOf(string name) => AllianceTag.Match(name ?? string.Empty).Value.Trim();

        private static int Levenshtein(string a, string b)
        {
            var prev = new int[b.Length + 1];
            var cur = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prev[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                cur[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                }
                (prev, cur) = (cur, prev);
            }
            return prev[b.Length];
        }
    }
}
