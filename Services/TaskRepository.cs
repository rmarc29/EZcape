using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace EZcape.Services
{
    /// <summary>Task list downloaded from the API, as stored in cache_tasks.{mode}.json.</summary>
    public class TaskCache
    {
        [JsonProperty("formatVersion")] public int FormatVersion { get; set; }
        /// <summary>UTC time of the download; null when unknown (e.g. imported from v1.0).</summary>
        [JsonProperty("fetchedAtUtc")] public DateTime? FetchedAtUtc { get; set; }
        [JsonProperty("tasks")] public List<TaskItem> Tasks { get; set; } = new List<TaskItem>();
        /// <summary>Official story chapters from tarkov.dev; null until they are published.</summary>
        [JsonProperty("story", NullValueHandling = NullValueHandling.Ignore)] public StoryData? Story { get; set; }
    }

    /// <summary>Player progress, as stored in progress.{mode}.json.</summary>
    public class ProgressData
    {
        [JsonProperty("formatVersion")] public int FormatVersion { get; set; }
        [JsonProperty("completedTaskIds")] public List<string> CompletedTaskIds { get; set; } = new List<string>();
    }

    public class MigrationResult
    {
        public bool Succeeded { get; init; }
        public int ImportedCompletedCount { get; init; }
        public string? Error { get; init; }
    }

    public class MergeResult
    {
        public int AddedCount { get; init; }
        public int RemovedCount { get; init; }
    }

    /// <summary>
    /// Stores the task cache and the player's progress on disk, separately.
    /// The cache can be thrown away and re-downloaded at any time; progress never is.
    /// </summary>
    public class TaskRepository
    {
        // 1: retired GraphQL API. 2: json.tarkov.dev. 3: adds minPlayerLevel and taskRequirements.
        // 4: adds requiredItems.
        public const int CacheFormatVersion = 4;
        public const int ProgressFormatVersion = 1;
        public static readonly TimeSpan CacheMaxAge = TimeSpan.FromHours(24);

        private readonly string _dataFolder;
        private readonly string _cachePath;
        private readonly string _progressPath;
        private readonly string _legacyTasksPath;
        private readonly string _legacyBackupPath;

        private readonly HashSet<string> _completedIds = new HashSet<string>(StringComparer.Ordinal);

        public GameMode Mode { get; }

        public TaskCache? Cache { get; private set; }

        /// <summary>Number of completed task ids stored, including tasks no longer in the list.</summary>
        public int CompletedCount => _completedIds.Count;

        public bool IsCompleted(string taskId) => _completedIds.Contains(taskId);

        /// <summary>
        /// Each game mode has its own files: cache_tasks.{mode}.json and progress.{mode}.json.
        /// </summary>
        public TaskRepository(string dataFolder, GameMode mode)
        {
            Mode = mode;
            _dataFolder = dataFolder;
            _cachePath = Path.Combine(dataFolder, $"cache_tasks.{mode.Id}.json");
            _progressPath = Path.Combine(dataFolder, $"progress.{mode.Id}.json");
            _legacyTasksPath = Path.Combine(dataFolder, "tasks.json");
            _legacyBackupPath = Path.Combine(dataFolder, "tasks.v1.bak.json");

            if (mode == GameMode.Pvp) RenameSingleModeFiles();
        }

        /// <summary>
        /// Early 1.1.0 builds had a single mode (PvP data) and used progress.json and cache_tasks.json.
        /// Progress is moved to progress.pvp.json; the old cache is simply dropped.
        /// </summary>
        private void RenameSingleModeFiles()
        {
            try
            {
                string oldProgress = Path.Combine(_dataFolder, "progress.json");
                if (File.Exists(oldProgress) && !File.Exists(_progressPath))
                {
                    File.Move(oldProgress, _progressPath);
                }

                string oldCache = Path.Combine(_dataFolder, "cache_tasks.json");
                if (File.Exists(oldCache)) File.Delete(oldCache);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to rename single-mode files: {ex.Message}");
            }
        }

        /// <summary>True when there is no usable cache, or it is older than <see cref="CacheMaxAge"/>.</summary>
        public bool IsCacheStale
        {
            get
            {
                if (Cache == null || Cache.Tasks.Count == 0) return true;
                if (Cache.FormatVersion != CacheFormatVersion) return true;
                if (Cache.FetchedAtUtc is not DateTime fetched) return true;
                TimeSpan age = DateTime.UtcNow - fetched;
                return age < TimeSpan.Zero || age > CacheMaxAge;
            }
        }

        // ------------------------------------------------------------------
        // Migration from v1.0.x (tasks.json holding the full list + IsCompleted)
        // ------------------------------------------------------------------

        /// <summary>
        /// If a v1.0 tasks.json exists and progress.pvp.json does not, imports completed task ids
        /// into progress.pvp.json (v1.0 only knew PvP), seeds the cache with the old task list,
        /// then renames tasks.json to tasks.v1.bak.json. Returns null when there is nothing to migrate.
        /// </summary>
        public MigrationResult? MigrateFromV1IfNeeded()
        {
            if (Mode != GameMode.Pvp) return null;
            if (File.Exists(_progressPath) || !File.Exists(_legacyTasksPath)) return null;

            try
            {
                string json = File.ReadAllText(_legacyTasksPath);
                var array = JArray.Parse(json);

                var completedIds = array
                    .OfType<JObject>()
                    .Where(o => o.Value<bool?>("IsCompleted") == true)
                    .Select(o => o.Value<string>("id"))
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(id => id!)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                // Keep the old task list as a cache so the app still works offline.
                // Its age is unknown, so it will be refreshed as soon as the API is reachable.
                if (!File.Exists(_cachePath))
                {
                    var oldTasks = array.ToObject<List<TaskItem>>() ?? new List<TaskItem>();
                    oldTasks = oldTasks.Where(t => !string.IsNullOrWhiteSpace(t.Id)).ToList();
                    if (oldTasks.Count > 0)
                    {
                        WriteCacheFile(new TaskCache
                        {
                            FormatVersion = CacheFormatVersion,
                            FetchedAtUtc = null,
                            Tasks = oldTasks
                        });
                    }
                }

                _completedIds.Clear();
                _completedIds.UnionWith(completedIds);
                SaveProgress();

                File.Move(_legacyTasksPath, GetFreeBackupPath());

                return new MigrationResult { Succeeded = true, ImportedCompletedCount = completedIds.Count };
            }
            catch (Exception ex)
            {
                // tasks.json is left untouched so nothing is lost; the import will be retried next launch.
                Debug.WriteLine($"Migration from v1 failed: {ex}");
                return new MigrationResult { Succeeded = false, Error = ex.Message };
            }
        }

        private string GetFreeBackupPath()
        {
            if (!File.Exists(_legacyBackupPath)) return _legacyBackupPath;
            string folder = Path.GetDirectoryName(_legacyBackupPath)!;
            return Path.Combine(folder, $"tasks.v1.bak.{DateTime.Now:yyyyMMdd-HHmmss}.json");
        }

        // ------------------------------------------------------------------
        // Progress
        // ------------------------------------------------------------------

        /// <summary>
        /// Loads progress.{mode}.json. If the file is unreadable, it is set aside (never overwritten)
        /// and a warning message is returned; otherwise returns null.
        /// </summary>
        public string? LoadProgress()
        {
            _completedIds.Clear();
            if (!File.Exists(_progressPath)) return null;

            try
            {
                var data = JsonConvert.DeserializeObject<ProgressData>(File.ReadAllText(_progressPath))
                           ?? throw new InvalidDataException("The progress file is empty.");
                _completedIds.UnionWith(data.CompletedTaskIds.Where(id => !string.IsNullOrWhiteSpace(id)));
                return null;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to read {_progressPath}: {ex}");
                string folder = Path.GetDirectoryName(_progressPath)!;
                string corruptPath = Path.Combine(folder, $"progress.{Mode.Id}.corrupt.{DateTime.Now:yyyyMMdd-HHmmss}.json");
                try { File.Move(_progressPath, corruptPath); } catch (Exception moveEx) { Debug.WriteLine(moveEx.Message); }
                return $"Your progress file could not be read and was set aside as:\n{corruptPath}\n\nError: {ex.Message}";
            }
        }

        /// <summary>Writes progress.{mode}.json. Throws on I/O failure.</summary>
        public void SaveProgress()
        {
            var data = new ProgressData
            {
                FormatVersion = ProgressFormatVersion,
                CompletedTaskIds = _completedIds.OrderBy(id => id, StringComparer.Ordinal).ToList()
            };
            WriteAllTextAtomic(_progressPath, JsonConvert.SerializeObject(data, Formatting.Indented));
        }

        public void SetCompleted(string taskId, bool completed)
        {
            if (completed) _completedIds.Add(taskId);
            else _completedIds.Remove(taskId);
        }

        public void ClearProgress() => _completedIds.Clear();

        public IReadOnlyCollection<string> GetCompletedIds() =>
            _completedIds.OrderBy(id => id, StringComparer.Ordinal).ToList();

        /// <summary>Replaces all progress of this mode (used by import). Call SaveProgress afterwards.</summary>
        public void ReplaceProgress(IEnumerable<string> completedIds)
        {
            _completedIds.Clear();
            _completedIds.UnionWith(completedIds);
        }

        /// <summary>
        /// Copies the current progress file to progress.{mode}.before-import.json.
        /// Returns the backup path, or null when there was nothing to back up.
        /// </summary>
        public string? BackupProgressFile()
        {
            if (!File.Exists(_progressPath)) return null;
            string backupPath = Path.Combine(_dataFolder, $"progress.{Mode.Id}.before-import.json");
            File.Copy(_progressPath, backupPath, overwrite: true);
            return backupPath;
        }

        /// <summary>Sets IsCompleted on each task from the stored progress.</summary>
        public void ApplyProgress(IEnumerable<TaskItem> tasks)
        {
            foreach (var task in tasks)
            {
                task.IsCompleted = _completedIds.Contains(task.Id);
            }
        }

        // ------------------------------------------------------------------
        // Task cache
        // ------------------------------------------------------------------

        /// <summary>Loads cache_tasks.{mode}.json into <see cref="Cache"/>. A missing or unreadable cache gives null.</summary>
        public TaskCache? LoadCache()
        {
            Cache = null;
            if (!File.Exists(_cachePath)) return null;

            try
            {
                var cache = JsonConvert.DeserializeObject<TaskCache>(File.ReadAllText(_cachePath));
                if (cache != null)
                {
                    cache.Tasks = cache.Tasks.Where(t => !string.IsNullOrWhiteSpace(t.Id)).ToList();
                    // Older caches have no requirements; a null in the file must not break the UI.
                    foreach (var task in cache.Tasks)
                    {
                        task.TaskRequirements ??= new List<TaskRequirement>();
                        task.RequiredItems ??= new List<RequiredItem>();
                    }
                    ApplyProgress(cache.Tasks);
                    Cache = cache;
                }
            }
            catch (Exception ex)
            {
                // The cache is disposable: it will simply be downloaded again.
                Debug.WriteLine($"Failed to read {_cachePath}: {ex.Message}");
            }
            return Cache;
        }

        /// <summary>
        /// Replaces the cached task list with a fresh one from the API, merging by task id:
        /// new tasks appear, tasks gone from the API disappear, completed ticks are kept.
        /// Ids of removed tasks stay in progress.{mode}.json, so a task that comes back keeps its tick.
        /// </summary>
        public MergeResult UpdateTasks(List<TaskItem> freshTasks, StoryData? story = null)
        {
            var previousIds = new HashSet<string>(Cache?.Tasks.Select(t => t.Id) ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var freshIds = new HashSet<string>(freshTasks.Select(t => t.Id), StringComparer.Ordinal);

            ApplyProgress(freshTasks);

            var newCache = new TaskCache
            {
                FormatVersion = CacheFormatVersion,
                FetchedAtUtc = DateTime.UtcNow,
                Tasks = freshTasks,
                Story = story
            };

            try
            {
                WriteCacheFile(newCache);
            }
            catch (Exception ex)
            {
                // Not fatal: data is still shown, it will just be downloaded again next time.
                Debug.WriteLine($"Failed to write {_cachePath}: {ex.Message}");
            }

            bool hadPrevious = previousIds.Count > 0;
            Cache = newCache;

            return new MergeResult
            {
                AddedCount = hadPrevious ? freshIds.Count(id => !previousIds.Contains(id)) : 0,
                RemovedCount = hadPrevious ? previousIds.Count(id => !freshIds.Contains(id)) : 0
            };
        }

        private void WriteCacheFile(TaskCache cache)
        {
            WriteAllTextAtomic(_cachePath, JsonConvert.SerializeObject(cache, Formatting.None));
        }

        /// <summary>Writes to a temporary file first, so a crash never leaves a half-written file.</summary>
        private static void WriteAllTextAtomic(string path, string content)
        {
            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, content);
            File.Move(tempPath, path, overwrite: true);
        }
    }
}
