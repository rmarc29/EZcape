using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace EZcape.Services
{
    /// <summary>Story progress, as stored in story_progress.{mode}.json.</summary>
    public class StoryProgressData
    {
        [JsonProperty("formatVersion")] public int FormatVersion { get; set; }

        /// <summary>
        /// Completed step ids per source ("fandom", "tarkov.dev"). Ids differ between sources,
        /// so each source keeps its own list: switching source never erases anything.
        /// </summary>
        [JsonProperty("completedStepIds")]
        public Dictionary<string, List<string>> CompletedStepIds { get; set; } = new Dictionary<string, List<string>>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Stores the story data cache (cache_story.fandom.json, shared by both modes) and the
    /// player's story progress (story_progress.{mode}.json). Official tarkov.dev story data,
    /// once published, arrives with the task list and is kept in the task cache instead.
    /// </summary>
    public class StoryRepository
    {
        public const int CacheFormatVersion = 2;
        public const int ProgressFormatVersion = 1;
        /// <summary>The wiki changes slowly: one download a week is plenty, and spares the wiki.</summary>
        public static readonly TimeSpan FandomCacheMaxAge = TimeSpan.FromDays(7);

        private readonly string _fandomCachePath;
        private readonly string _progressPath;
        private StoryProgressData _progress = new StoryProgressData { FormatVersion = ProgressFormatVersion };

        public GameMode Mode { get; }

        /// <summary>Wiki data, from the cache or the last download.</summary>
        public StoryData? FandomData { get; private set; }

        public StoryRepository(string dataFolder, GameMode mode)
        {
            Mode = mode;
            _fandomCachePath = Path.Combine(dataFolder, "cache_story.fandom.json");
            _progressPath = Path.Combine(dataFolder, $"story_progress.{mode.Id}.json");
        }

        public bool IsFandomCacheStale
        {
            get
            {
                if (FandomData == null || FandomData.Chapters.Count == 0) return true;
                if (FandomData.FormatVersion != CacheFormatVersion) return true;
                if (FandomData.FetchedAtUtc is not DateTime fetched) return true;
                TimeSpan age = DateTime.UtcNow - fetched;
                return age < TimeSpan.Zero || age > FandomCacheMaxAge;
            }
        }

        // ------------------------------------------------------------------
        // Wiki cache
        // ------------------------------------------------------------------

        public StoryData? LoadFandomCache()
        {
            FandomData = null;
            if (!File.Exists(_fandomCachePath)) return null;
            try
            {
                var data = JsonConvert.DeserializeObject<StoryData>(File.ReadAllText(_fandomCachePath));
                if (data != null && data.Chapters.Count > 0) FandomData = data;
            }
            catch (Exception ex)
            {
                // Disposable: it is downloaded again.
                Debug.WriteLine($"Failed to read {_fandomCachePath}: {ex.Message}");
            }
            return FandomData;
        }

        public void SaveFandomData(StoryData data)
        {
            FandomData = data;
            try
            {
                WriteAllTextAtomic(_fandomCachePath, JsonConvert.SerializeObject(data, Formatting.None));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to write {_fandomCachePath}: {ex.Message}");
            }
        }

        // ------------------------------------------------------------------
        // Progress
        // ------------------------------------------------------------------

        /// <summary>Loads story_progress.{mode}.json. An unreadable file is set aside and a warning is returned.</summary>
        public string? LoadProgress()
        {
            _progress = new StoryProgressData { FormatVersion = ProgressFormatVersion };
            if (!File.Exists(_progressPath)) return null;
            try
            {
                var data = JsonConvert.DeserializeObject<StoryProgressData>(File.ReadAllText(_progressPath))
                           ?? throw new InvalidDataException("The story progress file is empty.");
                data.CompletedStepIds ??= new Dictionary<string, List<string>>(StringComparer.Ordinal);
                _progress = data;
                return null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to read {_progressPath}: {ex}");
                string corruptPath = Path.Combine(Path.GetDirectoryName(_progressPath)!,
                    $"story_progress.{Mode.Id}.corrupt.{DateTime.Now:yyyyMMdd-HHmmss}.json");
                try { File.Move(_progressPath, corruptPath); } catch (Exception moveEx) { Debug.WriteLine(moveEx.Message); }
                return $"Your story progress file could not be read and was set aside as:\n{corruptPath}\n\nError: {ex.Message}";
            }
        }

        /// <summary>Writes story_progress.{mode}.json. Throws on I/O failure.</summary>
        public void SaveProgress()
        {
            _progress.FormatVersion = ProgressFormatVersion;
            WriteAllTextAtomic(_progressPath, JsonConvert.SerializeObject(_progress, Formatting.Indented));
        }

        private List<string> IdsFor(string source)
        {
            if (!_progress.CompletedStepIds.TryGetValue(source, out var ids) || ids == null)
            {
                ids = new List<string>();
                _progress.CompletedStepIds[source] = ids;
            }
            return ids;
        }

        public void SetCompleted(string source, string stepId, bool completed)
        {
            var ids = IdsFor(source);
            ids.Remove(stepId);
            if (completed) ids.Add(stepId);
        }

        public bool IsCompleted(string source, string stepId) => IdsFor(source).Contains(stepId);

        public int CompletedCount(string source) => IdsFor(source).Count;

        /// <summary>Clears the progress of one source. Call SaveProgress afterwards.</summary>
        public void ClearProgress(string source) => IdsFor(source).Clear();

        /// <summary>All completed ids, per source (for export).</summary>
        public Dictionary<string, List<string>> GetAllCompletedIds() =>
            _progress.CompletedStepIds.ToDictionary(p => p.Key, p => p.Value.OrderBy(id => id, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

        /// <summary>Copies the story progress file aside before an import. Returns the copy's path, or null when there is no file.</summary>
        public string? BackupProgressFile()
        {
            if (!File.Exists(_progressPath)) return null;
            string backupPath = Path.Combine(Path.GetDirectoryName(_progressPath)!, $"story_progress.{Mode.Id}.before-import.json");
            File.Copy(_progressPath, backupPath, overwrite: true);
            return backupPath;
        }

        /// <summary>Replaces all story progress (used by import). Call SaveProgress afterwards.</summary>
        public void ReplaceProgress(Dictionary<string, List<string>> completedIds)
        {
            _progress.CompletedStepIds = completedIds.ToDictionary(p => p.Key, p => p.Value.Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        }

        /// <summary>Sets IsCompleted on every step from the stored progress.</summary>
        public void ApplyProgress(StoryData data)
        {
            var ids = new HashSet<string>(IdsFor(data.Source), StringComparer.Ordinal);
            foreach (var step in data.Chapters.SelectMany(c => c.AllSteps()))
            {
                step.IsCompleted = ids.Contains(step.Id);
            }
        }

        private static void WriteAllTextAtomic(string path, string content)
        {
            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, content);
            File.Move(tempPath, path, overwrite: true);
        }
    }

    /// <summary>Progress counts, chapter states and spoiler masking.</summary>
    public static class StoryProgress
    {
        /// <summary>
        /// Recomputes counts and states of every chapter.
        /// Required steps are the non-optional ones; a branch ("If you...") only counts once
        /// one of its steps is done, since a player only follows some branches.
        /// </summary>
        public static void Update(StoryData data, bool spoilerShield)
        {
            for (int i = 0; i < data.Chapters.Count; i++)
            {
                var chapter = data.Chapters[i];
                chapter.Number = i + 1;

                var counted = chapter.Groups
                    .Where(g => !g.IsConditional || g.Steps.SelectMany(Flatten).Any(s => s.IsCompleted))
                    .SelectMany(g => g.Steps.SelectMany(Flatten))
                    .Where(s => !s.Optional)
                    .ToList();
                chapter.RequiredCount = counted.Count;
                chapter.CompletedCount = counted.Count(s => s.IsCompleted);
                chapter.ProgressPercent = chapter.RequiredCount > 0 ? 100.0 * chapter.CompletedCount / chapter.RequiredCount : 0;

                bool anyDone = chapter.AllSteps().Any(s => s.IsCompleted);
                chapter.State = chapter.RequiredCount > 0 && chapter.CompletedCount == chapter.RequiredCount
                    ? StoryChapterState.Complete
                    : anyDone ? StoryChapterState.InProgress : StoryChapterState.NotStarted;

                UpdateReveal(chapter, spoilerShield);
            }
        }

        /// <summary>
        /// With the shield on, each group shows its steps up to the next one to do; the rest is redacted.
        /// Completed steps always show. A declassified chapter shows everything.
        /// </summary>
        private static void UpdateReveal(StoryChapter chapter, bool spoilerShield)
        {
            bool showAll = !spoilerShield || chapter.IsDeclassified || chapter.State == StoryChapterState.Complete;
            foreach (var group in chapter.Groups)
            {
                // An untouched branch has no "next step": the player may never take it.
                bool followed = !group.IsConditional || group.Steps.SelectMany(Flatten).Any(s => s.IsCompleted);
                bool currentFound = false;
                foreach (var step in group.Steps)
                {
                    bool isCurrent = !currentFound && !step.IsCompleted && !step.Optional;
                    bool revealed = showAll || step.IsCompleted || !currentFound;
                    if (isCurrent) currentFound = true;

                    step.IsCurrent = isCurrent && followed && chapter.State != StoryChapterState.Complete;
                    step.IsRevealed = revealed;
                    foreach (var child in step.Children)
                    {
                        child.IsCurrent = false;
                        child.IsRevealed = revealed || child.IsCompleted;
                    }
                }
            }
        }

        private static IEnumerable<StoryStep> Flatten(StoryStep step) => new[] { step }.Concat(step.Children);
    }
}
