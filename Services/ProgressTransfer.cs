using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace EZcape.Services
{
    /// <summary>Content of a progress file read for import.</summary>
    public class ImportedProgress
    {
        public List<string> CompletedTaskIds { get; init; } = new List<string>();
        /// <summary>Mode the file was exported from ("pvp" / "pve"), when known.</summary>
        public GameMode? GameMode { get; init; }
        public DateTime? ExportedAtUtc { get; init; }
        /// <summary>True when the file is a v1.0 tasks.json (or its .bak copy).</summary>
        public bool IsLegacyFile { get; init; }
        /// <summary>Completed main story steps per source, when the file has them (exports from 1.1.0 on).</summary>
        public Dictionary<string, List<string>>? StoryCompletedIds { get; init; }
    }

    /// <summary>
    /// Exports progress to a JSON file, and reads one back with validation.
    /// </summary>
    /// <remarks>
    /// Accepted for import: files written by <see cref="Export"/>, progress.{mode}.json files,
    /// and the v1.0 tasks.json (a list of tasks with "IsCompleted").
    /// </remarks>
    public static class ProgressTransfer
    {
        public const int ExportFormatVersion = 1;
        private const long MaxImportBytes = 20 * 1024 * 1024;
        private const int MaxTaskIdLength = 64;
        private static readonly Regex TaskIdPattern = new Regex("^[A-Za-z0-9_-]+$", RegexOptions.Compiled);
        private const int MaxStepIdLength = 200;
        private const int MaxStepIds = 20000;
        private static readonly Regex StepIdPattern = new Regex("^[A-Za-z0-9/_.-]+$", RegexOptions.Compiled);

        /// <summary>Writes the progress of a mode. Throws on I/O failure.</summary>
        public static void Export(string path, GameMode mode, IEnumerable<string> completedTaskIds,
            Dictionary<string, List<string>>? storyCompletedIds = null)
        {
            var export = new JObject
            {
                ["app"] = "EZcape",
                ["appVersion"] = AppInfo.VersionString,
                ["formatVersion"] = ExportFormatVersion,
                ["gameMode"] = mode.Id,
                ["exportedAtUtc"] = DateTime.UtcNow,
                ["completedTaskIds"] = new JArray(completedTaskIds.OrderBy(id => id, StringComparer.Ordinal))
            };
            if (storyCompletedIds != null && storyCompletedIds.Any(p => p.Value.Count > 0))
            {
                // Optional: older versions ignore it.
                var story = new JObject();
                foreach (var (source, ids) in storyCompletedIds.Where(p => p.Value.Count > 0).OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    story[source] = new JArray(ids.OrderBy(id => id, StringComparer.Ordinal));
                }
                export["storyProgress"] = story;
            }
            File.WriteAllText(path, export.ToString(Formatting.Indented));
        }

        /// <summary>
        /// Reads and validates a progress file. Returns null and an error message (in English,
        /// shown to the user) when the file cannot be used.
        /// </summary>
        public static ImportedProgress? TryRead(string path, out string error)
        {
            error = "";
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) { error = "The file does not exist."; return null; }
                if (info.Length > MaxImportBytes) { error = "The file is too large to be an EZcape progress file."; return null; }

                JToken root;
                try
                {
                    root = JToken.Parse(File.ReadAllText(path));
                }
                catch (JsonException ex)
                {
                    error = $"The file is not valid JSON.\n\n{ex.Message}";
                    return null;
                }

                return root switch
                {
                    JObject obj => ReadProgressObject(obj, out error),
                    JArray array => ReadLegacyTaskList(array, out error),
                    _ => Fail("The file is not an EZcape progress file.", out error)
                };
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                error = $"The file could not be read.\n\n{ex.Message}";
                return null;
            }
        }

        /// <summary>Export files and progress.{mode}.json: { "completedTaskIds": [...], ... }.</summary>
        private static ImportedProgress? ReadProgressObject(JObject obj, out string error)
        {
            if (obj["completedTaskIds"] is not JArray idsArray)
            {
                return Fail("The file has no \"completedTaskIds\" list: it is not an EZcape progress file.", out error);
            }

            int version = obj.Value<int?>("formatVersion") ?? 1;
            if (version > ExportFormatVersion)
            {
                return Fail("This file was made by a newer version of EZcape. Please update EZcape to import it.", out error);
            }

            if (!TryReadIds(idsArray.Select(t => t.Type == JTokenType.String ? t.Value<string>() : null), out var ids, out error))
            {
                return null;
            }

            DateTime? exportedAt = obj["exportedAtUtc"]?.Type == JTokenType.Date ? obj.Value<DateTime>("exportedAtUtc") : null;

            Dictionary<string, List<string>>? story = null;
            if (obj["storyProgress"] is JToken storyToken && storyToken.Type != JTokenType.Null)
            {
                story = ReadStoryProgress(storyToken, out error);
                if (story == null) return null;
            }

            return new ImportedProgress
            {
                CompletedTaskIds = ids,
                GameMode = GameMode.Find(obj.Value<string>("gameMode")),
                ExportedAtUtc = exportedAt,
                StoryCompletedIds = story
            };
        }

        /// <summary>"storyProgress": { "fandom": [step ids], "tarkov.dev": [step ids] }.</summary>
        private static Dictionary<string, List<string>>? ReadStoryProgress(JToken token, out string error)
        {
            error = "";
            if (token is not JObject sources)
            {
                error = "The file's main story progress is not valid.";
                return null;
            }

            var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            int total = 0;
            foreach (var property in sources.Properties())
            {
                // Unknown sources (from a newer version) are skipped rather than refused.
                if (property.Name != StorySources.Fandom && property.Name != StorySources.TarkovDev) continue;
                if (property.Value is not JArray array)
                {
                    error = "The file's main story progress is not valid.";
                    return null;
                }

                var ids = new List<string>();
                foreach (var item in array)
                {
                    string? id = item.Type == JTokenType.String ? item.Value<string>() : null;
                    if (string.IsNullOrWhiteSpace(id) || id.Length > MaxStepIdLength || !StepIdPattern.IsMatch(id) || ++total > MaxStepIds)
                    {
                        error = "The file contains an invalid main story step id.";
                        return null;
                    }
                    ids.Add(id);
                }
                result[property.Name] = ids.Distinct(StringComparer.Ordinal).ToList();
            }
            return result;
        }

        /// <summary>v1.0 tasks.json: [ { "id": "...", "IsCompleted": true, ... }, ... ] (PvP only).</summary>
        private static ImportedProgress? ReadLegacyTaskList(JArray array, out string error)
        {
            var tasks = array.OfType<JObject>().ToList();
            if (tasks.Count == 0 || tasks.Any(t => t["id"] == null))
            {
                return Fail("The file is not an EZcape progress file.", out error);
            }

            var completed = tasks.Where(t => t.Value<bool?>("IsCompleted") == true).Select(t => t.Value<string>("id"));
            if (!TryReadIds(completed, out var ids, out error))
            {
                return null;
            }

            return new ImportedProgress { CompletedTaskIds = ids, GameMode = GameMode.Pvp, IsLegacyFile = true };
        }

        private static bool TryReadIds(IEnumerable<string?> values, out List<string> ids, out string error)
        {
            ids = new List<string>();
            error = "";
            foreach (var value in values)
            {
                if (string.IsNullOrWhiteSpace(value) || value.Length > MaxTaskIdLength || !TaskIdPattern.IsMatch(value))
                {
                    error = "The file contains an invalid task id.";
                    return false;
                }
                ids.Add(value);
            }
            ids = ids.Distinct(StringComparer.Ordinal).ToList();
            return true;
        }

        private static ImportedProgress? Fail(string message, out string error)
        {
            error = message;
            return null;
        }
    }
}
