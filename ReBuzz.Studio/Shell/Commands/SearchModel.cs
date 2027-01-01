// Fork (docs/specs/ux-overhaul.md): the data model and fast matcher for the "search everything" box.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ReBuzz.Studio.Shell.Commands
{
    internal sealed class SearchItem
    {
        public string Title { get; init; }
        public string Detail { get; init; }
        public string Keys { get; init; }
        public string Kind { get; init; }
        public string Extra { get; init; }
        public Func<bool> CanRun { get; init; }
        public Func<bool> IsChecked { get; init; }
        public Action Run { get; init; }

        string foldedTitle;
        string foldedDetail;
        string foldedExtra;

        internal string FoldedTitle => foldedTitle;
        internal string FoldedDetail => foldedDetail;
        internal string FoldedExtra => foldedExtra;

        internal void EnsureFolded()
        {
            if (foldedTitle != null) return;
            foldedDetail = SearchModel.Fold(Detail);
            foldedExtra = SearchModel.Fold(Extra);
            foldedTitle = SearchModel.Fold(Title);
        }
    }

    internal static class SearchModel
    {
        static readonly Dictionary<string, string> HelpByText = BuildHelpByText();

        static Dictionary<string, string> BuildHelpByText()
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var c in StudioKeymap.Commands)
            {
                if (!string.IsNullOrEmpty(c.Text) && !string.IsNullOrEmpty(c.Help) && !map.ContainsKey(c.Text))
                    map[c.Text] = c.Help;
            }
            return map;
        }

        static string StripAccessKey(string text) =>
            string.IsNullOrEmpty(text) ? "" : text.Replace("__", "\0").Replace("_", "").Replace("\0", "_");

        /// <summary>Walks menu trees into searchable commands, skipping separators, Services and empty submenus.</summary>
        public static IReadOnlyList<SearchItem> FromMenus(IEnumerable<MenuEntry> top)
        {
            if (top == null) return Array.Empty<SearchItem>();
            var items = new List<SearchItem>();
            var seen = new HashSet<(string FirstMenu, string Title)>();

            void Walk(IEnumerable<MenuEntry> entries, string firstMenu, string detail)
            {
                if (entries == null) return;
                foreach (var entry in entries)
                {
                    if (entry == null || entry.IsSeparator || entry.IsServices) continue;
                    string title = StripAccessKey(entry.DisplayHeader);
                    if (entry.Items != null)
                    {
                        var children = entry.Items();
                        if (children == null) continue;
                        string nextFirst = firstMenu ?? title;
                        string nextDetail = firstMenu == null ? title + " menu" : detail + ", " + title;
                        Walk(children, nextFirst, nextDetail);
                    }
                    else
                    {
                        string menuKey = firstMenu ?? "";
                        if (!seen.Add((menuKey, title))) continue;
                        string extra = "";
                        if (!HelpByText.TryGetValue(title, out extra) && (entry.Text == null || !HelpByText.TryGetValue(entry.Text, out extra)))
                            extra = "";
                        items.Add(new SearchItem
                        {
                            Title = title,
                            Detail = detail ?? "",
                            Keys = entry.Gesture != null ? KeyText.Of(entry.Gesture, KeyText.IsMac) : "",
                            Kind = "Command",
                            Extra = extra,
                            CanRun = entry.CanRun,
                            IsChecked = entry.IsChecked,
                            Run = entry.Run,
                        });
                    }
                }
            }

            Walk(top, null, null);
            return items;
        }

        /// <summary>Finds and ranks up to <paramref name="max"/> matching items (case- and accent-insensitive).</summary>
        public static IReadOnlyList<SearchItem> Find(IReadOnlyList<SearchItem> all, string query, int max = 40)
        {
            if (all == null || all.Count == 0 || max <= 0) return Array.Empty<SearchItem>();

            string folded = Fold(query);
            string[] words = folded.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                var initial = new List<SearchItem>(Math.Min(max, all.Count));
                for (int i = 0; i < all.Count && initial.Count < max; i++)
                {
                    var item = all[i];
                    if (item.Kind == "Command" || item.Kind == "Track")
                        initial.Add(item);
                }
                return initial;
            }

            string normalizedQuery = words.Length == 1 ? words[0] : string.Join(" ", words);
            var matches = new List<(long Key, SearchItem Item)>();

            for (int i = 0; i < all.Count; i++)
            {
                var item = all[i];
                item.EnsureFolded();
                string t = item.FoldedTitle;
                string d = item.FoldedDetail;
                string e = item.FoldedExtra;

                bool allInTitle = true;
                bool allStartTitleWord = true;
                bool allInTitleOrDetail = true;
                bool matched = true;

                for (int w = 0; w < words.Length; w++)
                {
                    string word = words[w];
                    int idx = t.IndexOf(word, StringComparison.Ordinal);
                    if (idx >= 0)
                    {
                        if (allStartTitleWord && !StartsWordFrom(t, word, idx))
                            allStartTitleWord = false;
                    }
                    else
                    {
                        allInTitle = false;
                        allStartTitleWord = false;
                        if (d.IndexOf(word, StringComparison.Ordinal) < 0)
                        {
                            allInTitleOrDetail = false;
                            if (e.IndexOf(word, StringComparison.Ordinal) < 0)
                            {
                                matched = false;
                                break;
                            }
                        }
                    }
                }

                if (!matched) continue;

                int rank;
                if (t.Equals(normalizedQuery, StringComparison.Ordinal)) rank = 0;
                else if (t.StartsWith(normalizedQuery, StringComparison.Ordinal)) rank = 1;
                else if (allStartTitleWord) rank = 2;
                else if (allInTitle) rank = 3;
                else if (allInTitleOrDetail) rank = 4;
                else rank = 5;

                int kindOrder = KindOrder(item.Kind);
                long key = ((long)rank << 40) | ((long)kindOrder << 32) | (uint)i;
                matches.Add((key, item));
            }

            if (matches.Count == 0) return Array.Empty<SearchItem>();

            matches.Sort((a, b) => a.Key.CompareTo(b.Key));
            int count = Math.Min(max, matches.Count);
            var result = new SearchItem[count];
            for (int i = 0; i < count; i++) result[i] = matches[i].Item;
            return result;
        }

        static bool StartsWordFrom(string text, string word, int idx)
        {
            while (idx >= 0)
            {
                if (idx == 0 || !char.IsLetterOrDigit(text[idx - 1])) return true;
                idx = text.IndexOf(word, idx + 1, StringComparison.Ordinal);
            }
            return false;
        }

        static int KindOrder(string kind) => kind switch
        {
            "Command" => 0,
            "Track" => 1,
            "Add" => 2,
            "Settings" => 3,
            "Control" => 4,
            _ => 5,
        };

        /// <summary>Lowercases and strips diacritics for case- and accent-insensitive matching.</summary>
        internal static string Fold(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";

            bool needsUpper = false;
            bool hasNonAscii = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= 128)
                {
                    hasNonAscii = true;
                    break;
                }
                if (c >= 'A' && c <= 'Z') needsUpper = true;
            }

            if (!hasNonAscii)
            {
                if (!needsUpper) return text;
                return string.Create(text.Length, text, (span, src) =>
                {
                    for (int i = 0; i < src.Length; i++)
                    {
                        char c = src[i];
                        span[i] = c >= 'A' && c <= 'Z' ? (char)(c + 32) : c;
                    }
                });
            }

            string decomposed = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            for (int i = 0; i < decomposed.Length; i++)
            {
                char c = decomposed[i];
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }
    }
}
