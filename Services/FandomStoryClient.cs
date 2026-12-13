using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace EZcape.Services
{
    /// <summary>
    /// Reads the story chapters and endings from the Escape from Tarkov Fandom wiki
    /// (https://escapefromtarkov.fandom.com), through its MediaWiki API.
    /// </summary>
    /// <remarks>
    /// Used until tarkov.dev publishes the story data. Wiki text is licensed CC BY-SA by its
    /// contributors; the app always names the wiki as the source and links to each page.
    /// Two requests in all: the chapter list, then every page's text in one batch.
    /// </remarks>
    public static class FandomStoryClient
    {
        public const string WikiBaseUrl = "https://escapefromtarkov.fandom.com/wiki/";
        public const string ChapterListPage = "Story chapters";
        private const string EndingsPage = "Endings";
        private const string ApiUrl = "https://escapefromtarkov.fandom.com/api.php";

        public static string PageUrl(string title) => WikiBaseUrl + Uri.EscapeDataString(title.Replace(' ', '_')).Replace("%2F", "/");

        /// <summary>Downloads and parses all chapters. Throws on network or format failure.</summary>
        public static async Task<StoryData> FetchAsync(CancellationToken cancellationToken = default)
        {
            // 1. The chapter list.
            var listPages = await GetPagesAsync(new[] { ChapterListPage }, cancellationToken);
            if (!listPages.TryGetValue(ChapterListPage, out string? listText))
            {
                throw new InvalidOperationException("The wiki did not return the story chapter list.");
            }
            List<(string Page, string Name)> chapterPages = FandomWikitext.ReadChapterList(listText);
            if (chapterPages.Count == 0)
            {
                throw new InvalidOperationException("The wiki's story chapter list is empty or in an unexpected format.");
            }

            // 2. Every chapter page and the endings, in one request.
            var titles = chapterPages.Select(c => c.Page).Append(EndingsPage).ToList();
            var pages = await GetPagesAsync(titles, cancellationToken);

            var data = new StoryData
            {
                FormatVersion = StoryRepository.CacheFormatVersion,
                Source = StorySources.Fandom,
                FetchedAtUtc = DateTime.UtcNow,
                SourceUrl = PageUrl(ChapterListPage)
            };

            // Pictures are not used: the wiki's image server does not serve other applications.
            foreach (var (page, name) in chapterPages)
            {
                if (!pages.TryGetValue(page, out string? text)) continue;
                var (chapter, _, _) = FandomWikitext.ReadChapter(page, name, text);
                chapter.WikiUrl = PageUrl(page);
                data.Chapters.Add(chapter);
            }
            if (data.Chapters.Count == 0)
            {
                throw new InvalidOperationException("No story chapter could be read from the wiki.");
            }

            if (pages.TryGetValue(EndingsPage, out string? endingsText))
            {
                foreach (var (ending, _) in FandomWikitext.ReadEndings(endingsText))
                {
                    data.Endings.Add(ending);
                }
            }
            return data;
        }

        /// <summary>Returns the wikitext of each page, keyed by the title asked for (redirects followed).</summary>
        private static async Task<Dictionary<string, string>> GetPagesAsync(IReadOnlyList<string> titles, CancellationToken cancellationToken)
        {
            string url = $"{ApiUrl}?action=query&prop=revisions&rvprop=content&rvslots=main&redirects=1&format=json&formatversion=2"
                         + "&titles=" + Uri.EscapeDataString(string.Join("|", titles));
            JObject root = await GetJsonAsync(url, cancellationToken);

            // The API may rename a title (normalization, redirect): map the final title back to the one asked for.
            var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var key in new[] { "normalized", "redirects" })
            {
                foreach (var pair in (root["query"]?[key] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    string? from = pair.Value<string>("from"), to = pair.Value<string>("to");
                    if (from != null && to != null) renamed[to] = renamed.TryGetValue(from, out var original) ? original : from;
                }
            }

            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var page in (root["query"]?["pages"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                string? title = page.Value<string>("title");
                string? content = page["revisions"]?[0]?["slots"]?["main"]?.Value<string>("content");
                if (title == null || content == null) continue;
                result[renamed.TryGetValue(title, out var asked) ? asked : title] = content;
            }
            return result;
        }


        private static async Task<JObject> GetJsonAsync(string url, CancellationToken cancellationToken)
        {
            using var response = await AppInfo.Http.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"The Fandom wiki returned status code {(int)response.StatusCode}.");
            }
            string content = await response.Content.ReadAsStringAsync(cancellationToken);
            JObject root;
            try { root = JObject.Parse(content); }
            catch (Newtonsoft.Json.JsonException) { throw new InvalidOperationException("The Fandom wiki returned an unexpected response."); }
            if (root["error"] is JObject error)
            {
                throw new InvalidOperationException($"The Fandom wiki returned an error: {error.Value<string>("info") ?? error.Value<string>("code")}");
            }
            return root;
        }
    }

    /// <summary>
    /// Turns the wikitext of the story pages into story data. The wiki pages follow a common layout:
    /// an infobox (banner, icon), ==Description== with a {{quote}}, ==Requirements==, ==Objectives==
    /// (bullets, sub-bullets, branch headings), then guides with ====Rewards==== and ====Decision: ...==== sections.
    /// </summary>
    public static class FandomWikitext
    {
        private static readonly Regex HeadingRegex = new Regex(@"^(={2,6})\s*(.+?)\s*\1\s*$", RegexOptions.Compiled);
        private static readonly Regex BoldLineRegex = new Regex(@"^'''(.+)'''\s*:?\s*$", RegexOptions.Compiled);
        private static readonly Regex OptionalRegex = new Regex(@"^\(\s*optional\s*\)\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private sealed class Section
        {
            public int Level;
            public string RawTitle = "";
            public string Title = "";
            public readonly List<string> Lines = new List<string>();
        }

        // ------------------------------------------------------------------
        // Pages
        // ------------------------------------------------------------------

        /// <summary>Reads the rows of the "Story chapters" table: [[Page]] or [[Page|Name]].</summary>
        public static List<(string Page, string Name)> ReadChapterList(string wikitext)
        {
            var result = new List<(string, string)>();
            var rowLink = new Regex(@"^\|\s*\[\[(?!File:)([^\]|#]+)(?:\|([^\]]+))?\]\]\s*$");
            foreach (string line in SplitLines(wikitext))
            {
                var match = rowLink.Match(line.Trim());
                if (!match.Success) continue;
                string page = match.Groups[1].Value.Trim();
                string name = match.Groups[2].Success ? match.Groups[2].Value.Trim() : page;
                if (!result.Any(r => r.Item1 == page)) result.Add((page, name));
            }
            return result;
        }

        /// <summary>Returns the chapter, plus its banner and icon file names.</summary>
        public static (StoryChapter Chapter, string? Banner, string? Icon) ReadChapter(string page, string name, string wikitext)
        {
            string chapterId = Slug(page);
            var chapter = new StoryChapter { Id = chapterId, Name = name };
            string? banner = InfoboxValue(wikitext, "image");
            string? icon = InfoboxValue(wikitext, "icon");

            var sections = ReadSections(wikitext);

            // Description: the {{quote}} of the Description section.
            var description = sections.FirstOrDefault(s => s.Level == 2 && s.Title.Equals("Description", StringComparison.OrdinalIgnoreCase));
            if (description != null)
            {
                string? quote = ReadQuote(string.Join("\n", description.Lines));
                if (quote != null) chapter.Description = Clean(quote);
            }

            // Requirements: free text and bullets.
            var requirements = sections.FirstOrDefault(s => s.Level == 2 && s.Title.Equals("Requirements", StringComparison.OrdinalIgnoreCase));
            if (requirements != null) chapter.Requirements = ReadTextLines(requirements.Lines);

            // Objectives: level 2 section and its sub-sections (branches).
            int objectivesIndex = sections.FindIndex(s => s.Level == 2 && s.Title.Equals("Objectives", StringComparison.OrdinalIgnoreCase));
            if (objectivesIndex >= 0)
            {
                var block = new List<Section> { sections[objectivesIndex] };
                for (int i = objectivesIndex + 1; i < sections.Count && sections[i].Level > 2; i++) block.Add(sections[i]);
                chapter.Groups = ReadObjectives(block, chapterId);
            }

            ReadDecisionsAndRewards(sections, chapter);
            chapter.FieldNotes = ReadFieldNotes(sections);
            return (chapter, banner, icon);
        }

        /// <summary>Reads the endings page: one level 2 section per ending, with a quote and rewards.</summary>
        public static List<(StoryEnding Ending, string? Icon)> ReadEndings(string wikitext)
        {
            var result = new List<(StoryEnding, string?)>();
            var sections = ReadSections(wikitext);
            for (int i = 0; i < sections.Count; i++)
            {
                var section = sections[i];
                if (section.Level != 2) continue;
                string body = string.Join("\n", section.Lines);
                string? quote = ReadQuote(body);
                if (quote == null) continue; // e.g. "Image Guide"

                var ending = new StoryEnding { Name = section.Title };
                // The quote starts with its bold title: '''Escaped from Tarkov – For Humanity:''' text
                var titled = Regex.Match(quote.Trim(), @"^'''(.+?)'''\s*(.*)$", RegexOptions.Singleline);
                if (titled.Success)
                {
                    ending.Title = Clean(titled.Groups[1].Value).TrimEnd(':', ' ');
                    ending.Text = Clean(titled.Groups[2].Value);
                }
                else
                {
                    ending.Text = Clean(quote);
                }

                for (int j = i + 1; j < sections.Count && sections[j].Level > 2; j++)
                {
                    if (sections[j].Title.Equals("Rewards", StringComparison.OrdinalIgnoreCase))
                    {
                        ending.Rewards = ReadBullets(sections[j].Lines);
                    }
                }

                var file = Regex.Match(body, @"\[\[File:([^|\]]+)");
                result.Add((ending, file.Success ? file.Groups[1].Value.Trim() : null));
            }
            return result;
        }

        // ------------------------------------------------------------------
        // Sections
        // ------------------------------------------------------------------

        private static List<Section> ReadSections(string wikitext)
        {
            var sections = new List<Section> { new Section { Level = 1 } };
            foreach (string line in SplitLines(wikitext))
            {
                var heading = HeadingRegex.Match(line.Trim());
                if (heading.Success)
                {
                    sections.Add(new Section
                    {
                        Level = heading.Groups[1].Value.Length,
                        RawTitle = heading.Groups[2].Value,
                        Title = Clean(heading.Groups[2].Value)
                    });
                }
                else
                {
                    sections[^1].Lines.Add(line);
                }
            }
            return sections;
        }

        private static List<StoryStepGroup> ReadObjectives(List<Section> block, string chapterId)
        {
            var groups = new List<StoryStepGroup>();
            var usedIds = new Dictionary<string, int>(StringComparer.Ordinal);
            StoryStepGroup current = new StoryStepGroup();
            groups.Add(current);

            void StartGroup(string title, string rawTitle = "")
            {
                current = new StoryStepGroup
                {
                    Title = title,
                    IsConditional = Regex.IsMatch(title, @"^(only\s+)?if\b", RegexOptions.IgnoreCase),
                    // Branch headings show the endings they lead to as icons: [[File:Savior icon.png|...]]
                    Endings = Regex.Matches(rawTitle, @"\[\[File:\s*([^|\]]+?) icon\.png", RegexOptions.IgnoreCase)
                                   .Select(m => m.Groups[1].Value.Trim()).Distinct().ToList()
                };
                groups.Add(current);
            }

            StoryStep MakeStep(string rawText)
            {
                string text = Clean(rawText);
                bool optional = OptionalRegex.IsMatch(text);
                if (optional) text = OptionalRegex.Replace(text, "");
                // Ids come from the text so they survive steps added elsewhere on the page.
                string baseId = $"{chapterId}/{Slug(text)}";
                int seen = usedIds.TryGetValue(baseId, out int count) ? count + 1 : 1;
                usedIds[baseId] = seen;
                return new StoryStep { Id = seen == 1 ? baseId : $"{baseId}-{seen}", Text = text, Optional = optional };
            }

            for (int i = 0; i < block.Count; i++)
            {
                if (i > 0) StartGroup(block[i].Title, block[i].RawTitle);
                foreach (string rawLine in block[i].Lines)
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("**"))
                    {
                        string text = line.TrimStart('*').Trim();
                        var parent = current.Steps.LastOrDefault();
                        if (parent == null || Clean(text).Length == 0) continue;
                        parent.Children.Add(MakeStep(text));
                    }
                    else if (line.StartsWith("*"))
                    {
                        string text = line.TrimStart('*').Trim();
                        if (Clean(text).Length == 0) continue;
                        current.Steps.Add(MakeStep(text));
                    }
                    else if (BoldLineRegex.Match(line) is { Success: true } bold)
                    {
                        string title = Clean(bold.Groups[1].Value);
                        if (title.Length > 0) StartGroup(title);
                    }
                }
            }

            return groups.Where(g => g.Steps.Count > 0).ToList();
        }

        private static void ReadDecisionsAndRewards(List<Section> sections, StoryChapter chapter)
        {
            for (int i = 0; i < sections.Count; i++)
            {
                var section = sections[i];

                if (section.Title.StartsWith("Decision:", StringComparison.OrdinalIgnoreCase))
                {
                    // The decision is the nearest heading above the options.
                    int parentIndex = FindParent(sections, i);
                    string title = parentIndex >= 0 ? sections[parentIndex].Title : "Decision";
                    var decision = chapter.Decisions.FirstOrDefault(d => d.Title == title);
                    if (decision == null)
                    {
                        decision = new StoryDecision { Title = title };
                        if (parentIndex >= 0)
                        {
                            decision.Note = ReadTextLines(sections[parentIndex].Lines).FirstOrDefault(t => !t.IsBullet)?.Text;
                        }
                        chapter.Decisions.Add(decision);
                    }

                    var option = new StoryDecisionOption { Label = section.Title.Substring("Decision:".Length).Trim() };
                    option.Rewards.AddRange(ReadBullets(section.Lines));
                    for (int j = i + 1; j < sections.Count && sections[j].Level > section.Level; j++)
                    {
                        if (sections[j].Title.Equals("Rewards", StringComparison.OrdinalIgnoreCase))
                        {
                            option.Rewards.AddRange(ReadBullets(sections[j].Lines));
                        }
                    }
                    decision.Options.Add(option);
                }
                else if (section.Title.Equals("Rewards", StringComparison.OrdinalIgnoreCase))
                {
                    int parentIndex = FindParent(sections, i);
                    // Rewards of a decision option are read with the option.
                    if (parentIndex >= 0 && sections[parentIndex].Title.StartsWith("Decision:", StringComparison.OrdinalIgnoreCase)) continue;

                    var items = ReadBullets(section.Lines);
                    if (items.Count == 0) continue;
                    chapter.Rewards.Add(new StoryRewardBlock
                    {
                        Title = parentIndex >= 0 ? sections[parentIndex].Title : chapter.Name,
                        Items = items
                    });
                }
            }
        }

        /// <summary>The text of the guide sections, one note per stage.</summary>
        private static List<StoryNote> ReadFieldNotes(List<Section> sections)
        {
            var notes = new List<StoryNote>();
            bool inGuide = false;
            StoryNote? note = null;
            foreach (var section in sections)
            {
                if (section.Level <= 2)
                {
                    inGuide = section.Level == 2
                              && section.Title.Contains("Guide", StringComparison.OrdinalIgnoreCase)
                              && !section.Title.Contains("Image", StringComparison.OrdinalIgnoreCase);
                    note = null;
                    if (inGuide)
                    {
                        // Text right under the guide heading (before any stage).
                        var intro = ReadTextLines(section.Lines);
                        if (intro.Count > 0) notes.Add(note = new StoryNote { Title = section.Title, Lines = intro });
                    }
                    continue;
                }
                if (!inGuide) continue;

                // Rewards and decisions are shown in their own panels.
                if (section.Title.Equals("Rewards", StringComparison.OrdinalIgnoreCase)
                    || section.Title.StartsWith("Decision:", StringComparison.OrdinalIgnoreCase)) continue;

                var lines = ReadTextLines(section.Lines);
                if (section.Level == 3 || note == null)
                {
                    note = new StoryNote { Title = section.Title };
                    notes.Add(note);
                }
                else
                {
                    note.Lines.Add(new StoryText { Text = "▸ " + section.Title });
                }
                note.Lines.AddRange(lines);
            }
            return notes.Where(n => n.Lines.Count > 0).ToList();
        }

        private static int FindParent(List<Section> sections, int index)
        {
            for (int i = index - 1; i >= 0; i--)
            {
                if (sections[i].Level < sections[index].Level && sections[i].Level >= 2) return i;
            }
            return -1;
        }

        // ------------------------------------------------------------------
        // Lines
        // ------------------------------------------------------------------

        /// <summary>Paragraphs and bullets, with galleries, images and layout markup left out. Tables become lines.</summary>
        private static List<StoryText> ReadTextLines(List<string> lines)
        {
            var result = new List<StoryText>();
            bool inGallery = false;
            var table = new List<string>();
            bool inTable = false;

            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;

                if (inTable)
                {
                    if (line.StartsWith("|}")) { inTable = false; result.AddRange(ReadTable(table)); table.Clear(); }
                    else table.Add(line);
                    continue;
                }
                if (line.StartsWith("{|")) { inTable = true; continue; }

                if (line.Contains("<gallery", StringComparison.OrdinalIgnoreCase)) inGallery = true;
                if (inGallery)
                {
                    if (line.Contains("</gallery>", StringComparison.OrdinalIgnoreCase)) inGallery = false;
                    continue;
                }
                if (line.StartsWith("[[File:", StringComparison.OrdinalIgnoreCase) && line.EndsWith("]]")) continue;
                if (line.StartsWith("{{") && line.EndsWith("}}") && !line.StartsWith("{{quote", StringComparison.OrdinalIgnoreCase)) continue;
                if (line.StartsWith(":[[File:", StringComparison.OrdinalIgnoreCase)) continue;

                bool isBullet = line.StartsWith("*") || line.StartsWith("#");
                string text = Clean(line.TrimStart('*', '#', ':', ' '));
                if (text.Length == 0) continue;
                if (line.StartsWith("**")) text = "– " + text;
                result.Add(new StoryText { Text = text, IsBullet = isBullet });
            }
            return result;
        }

        /// <summary>Bullets of a section; sub-bullets are prefixed with a dash.</summary>
        private static List<string> ReadBullets(List<string> lines) =>
            lines.Select(l => l.Trim())
                 .Where(l => l.StartsWith("*"))
                 .Select(l => (l.StartsWith("**") ? "– " : "") + Clean(l.TrimStart('*', ' ')))
                 .Where(t => t.Trim('–', ' ').Length > 0)
                 .ToList();

        /// <summary>
        /// Turns a wikitable into lines such as "Item name: Roubles · Amount: 250,000".
        /// A header row spanning the table (e.g. "Related Quest Items") becomes a heading line.
        /// </summary>
        private static List<StoryText> ReadTable(List<string> lines)
        {
            var rows = new List<List<(bool Header, string Text, int Span)>>();
            var row = new List<(bool, string, int)>();
            foreach (string line in lines)
            {
                if (line.StartsWith("|-")) { if (row.Count > 0) rows.Add(row); row = new List<(bool, string, int)>(); continue; }
                if (line.StartsWith("|+")) continue;
                bool header = line.StartsWith("!");
                if (!header && !line.StartsWith("|")) { if (row.Count > 0) row[^1] = (row[^1].Item1, row[^1].Item2 + " " + Clean(line), row[^1].Item3); continue; }
                foreach (string cell in Regex.Split(line.Substring(1), header ? @"!!|\|\|" : @"\|\|"))
                {
                    var (text, span) = ReadCell(cell);
                    row.Add((header, text, span));
                }
            }
            if (row.Count > 0) rows.Add(row);

            var result = new List<StoryText>();
            List<string>? columns = null;
            foreach (var r in rows)
            {
                if (r.All(c => c.Header))
                {
                    if (r.Count == 1 && r[0].Span > 1)
                    {
                        // Title row, or "OR" between alternatives.
                        string title = r[0].Text;
                        if (title.Length > 0) result.Add(new StoryText { Text = title.Equals("OR", StringComparison.OrdinalIgnoreCase) ? "or" : title + ":" });
                    }
                    else
                    {
                        columns = r.Select(c => c.Text).ToList();
                    }
                    continue;
                }

                var parts = new List<string>();
                for (int i = 0; i < r.Count; i++)
                {
                    string value = r[i].Text;
                    if (value.Length == 0) continue;
                    string? column = columns != null && i < columns.Count ? columns[i] : null;
                    if (column != null && column.Equals("Icon", StringComparison.OrdinalIgnoreCase)) continue;
                    parts.Add(column is { Length: > 0 } ? $"{column}: {value}" : value);
                }
                if (parts.Count > 0) result.Add(new StoryText { Text = string.Join(" · ", parts), IsBullet = true });
            }
            return result;
        }

        private static (string Text, int Span) ReadCell(string cell)
        {
            // A cell may start with attributes: style="..." | text  (the pipe is outside any [[link]]).
            int depth = 0, split = -1;
            for (int i = 0; i < cell.Length; i++)
            {
                if (i + 1 < cell.Length && cell[i] == '[' && cell[i + 1] == '[') { depth++; i++; }
                else if (i + 1 < cell.Length && cell[i] == ']' && cell[i + 1] == ']') { depth--; i++; }
                else if (cell[i] == '|' && depth == 0) { split = i; break; }
            }
            string attributes = split >= 0 ? cell.Substring(0, split) : "";
            string text = split >= 0 ? cell.Substring(split + 1) : cell;
            if (split >= 0 && !attributes.Contains('=')) text = cell; // not attributes after all
            var span = Regex.Match(attributes, @"colspan\s*=\s*""?(\d+)", RegexOptions.IgnoreCase);
            return (Clean(text.Replace("<br/>+<br/>", " + ").Replace("<br />+<br />", " + ")), span.Success ? int.Parse(span.Groups[1].Value) : 1);
        }

        // ------------------------------------------------------------------
        // Markup
        // ------------------------------------------------------------------

        private static string? InfoboxValue(string wikitext, string field)
        {
            var match = Regex.Match(wikitext, @"^\|\s*" + Regex.Escape(field) + @"\s*=\s*(.*?)\s*$", RegexOptions.Multiline);
            if (!match.Success) return null;
            string value = match.Groups[1].Value.Trim();
            value = Regex.Replace(value, @"^\[\[(?:File:)?|\]\]$", "", RegexOptions.IgnoreCase).Split('|')[0].Trim();
            return value.Length > 0 ? value : null;
        }

        /// <summary>The first parameter of the first {{quote|...}}.</summary>
        private static string? ReadQuote(string text)
        {
            int start = text.IndexOf("{{quote", StringComparison.OrdinalIgnoreCase);
            if (start < 0) return null;
            int end = FindClosing(text, start, "{{", "}}");
            if (end < 0) return null;
            string inner = text.Substring(start + 2, end - start - 2); // quote|...
            int pipe = inner.IndexOf('|');
            if (pipe < 0) return null;
            string body = inner.Substring(pipe + 1);

            // Only the first parameter (the quote itself); later ones name the speaker.
            int depthLink = 0, depthTemplate = 0;
            for (int i = 0; i < body.Length - 1; i++)
            {
                if (body[i] == '[' && body[i + 1] == '[') { depthLink++; i++; }
                else if (body[i] == ']' && body[i + 1] == ']') { depthLink--; i++; }
                else if (body[i] == '{' && body[i + 1] == '{') { depthTemplate++; i++; }
                else if (body[i] == '}' && body[i + 1] == '}') { depthTemplate--; i++; }
                else if (body[i] == '|' && depthLink == 0 && depthTemplate == 0) { body = body.Substring(0, i); break; }
            }
            if (body.StartsWith("1=")) body = body.Substring(2);
            return body;
        }

        /// <summary>Index of the closing marker matching the opening marker at <paramref name="start"/>, or -1.</summary>
        private static int FindClosing(string text, int start, string open, string close)
        {
            int depth = 0;
            for (int i = start; i < text.Length - 1; i++)
            {
                if (string.CompareOrdinal(text, i, open, 0, open.Length) == 0) { depth++; i += open.Length - 1; }
                else if (string.CompareOrdinal(text, i, close, 0, close.Length) == 0)
                {
                    depth--;
                    if (depth == 0) return i;
                    i += close.Length - 1;
                }
            }
            return -1;
        }

        /// <summary>Removes every [[File:...]] link and {{template}}, nested ones included.</summary>
        private static string RemoveNested(string text, string startMarker, string open, string close)
        {
            int start;
            while ((start = text.IndexOf(startMarker, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                int end = FindClosing(text, start, open, close);
                text = end < 0 ? text.Substring(0, start) : text.Remove(start, end + close.Length - start);
            }
            return text;
        }

        /// <summary>Plain text from a piece of wikitext.</summary>
        public static string Clean(string text)
        {
            text = RemoveNested(text, "[[File:", "[[", "]]");
            text = RemoveNested(text, "[[Image:", "[[", "]]");
            text = RemoveNested(text, "{{", "{{", "}}");
            text = Regex.Replace(text, @"<ref[^>]*/>|<ref[^>]*>.*?</ref>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<br\s*/?>", " ", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<[^>]+>", "");
            // [[Page|Text]] -> Text ; [[Page]] -> Page ; [[Page#Part]] -> Page
            text = Regex.Replace(text, @"\[\[[^\]|]*\|([^\]]*)\]\]", "$1");
            text = Regex.Replace(text, @"\[\[([^\]]*)\]\]", m =>
            {
                string target = m.Groups[1].Value;
                int hash = target.IndexOf('#');
                return hash > 0 ? target.Substring(0, hash) : hash == 0 ? target.Substring(1) : target;
            });
            // [http://url text] -> text
            text = Regex.Replace(text, @"\[(?:https?:)?//\S+\s+([^\]]+)\]", "$1");
            text = text.Replace("'''", "").Replace("''", "");
            text = WebUtility.HtmlDecode(text);
            return Regex.Replace(text, @"\s+", " ").Trim();
        }

        /// <summary>Lower-case id made of letters, digits and dashes.</summary>
        public static string Slug(string text)
        {
            var builder = new StringBuilder();
            foreach (char c in text.Normalize(NormalizationForm.FormD))
            {
                if (char.IsLetterOrDigit(c) && c < 128) builder.Append(char.ToLowerInvariant(c));
                else if (builder.Length > 0 && builder[^1] != '-') builder.Append('-');
            }
            string slug = builder.ToString().Trim('-');
            return slug.Length > 80 ? slug.Substring(0, 80).Trim('-') : slug;
        }

        private static IEnumerable<string> SplitLines(string text) => text.Replace("\r\n", "\n").Split('\n');
    }
}
