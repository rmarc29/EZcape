using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace EZcape.Services
{
    public class TaskFetchResult
    {
        public List<TaskItem> Tasks { get; init; } = new List<TaskItem>();
        /// <summary>Official story chapters; null until tarkov.dev publishes them.</summary>
        public StoryData? Story { get; init; }
    }

    /// <summary>
    /// Fetches task data from the tarkov.dev JSON API (https://json.tarkov.dev).
    /// </summary>
    /// <remarks>
    /// Datasets are served per game mode as /{gameMode}/{dataset}. Text fields (task names,
    /// objective descriptions, trader, map and item names) are translation keys, resolved
    /// with the matching /{gameMode}/{dataset}_en file.
    /// </remarks>
    public static class TarkovApiClient
    {
        private const string BaseUrl = "https://json.tarkov.dev";

        /// <summary>
        /// Returns the full task list for a game mode, with English texts, and the story chapters
        /// when tarkov.dev publishes them. Throws on network, HTTP or format failure.
        /// </summary>
        public static async Task<TaskFetchResult> FetchTasksAsync(GameMode mode, CancellationToken cancellationToken = default)
        {
            string gameMode = mode.ApiPath;

            // Download everything in parallel.
            var tasksTask = GetDataAsync($"{gameMode}/tasks", cancellationToken);
            var taskTextsTask = GetDataAsync($"{gameMode}/tasks_en", cancellationToken);
            var traderTextsTask = GetDataAsync($"{gameMode}/traders_en", cancellationToken);
            var mapTextsTask = GetDataAsync($"{gameMode}/maps_en", cancellationToken);
            var itemTextsTask = GetDataAsync($"{gameMode}/items_en", cancellationToken);
            await Task.WhenAll(tasksTask, taskTextsTask, traderTextsTask, mapTextsTask, itemTextsTask);

            var texts = new Translations(
                await taskTextsTask, await traderTextsTask, await mapTextsTask, await itemTextsTask);

            if ((await tasksTask)["tasks"] is not JObject tasksById)
            {
                throw new InvalidOperationException("tarkov.dev returned tasks in an unexpected format.");
            }

            var tasks = new List<TaskItem>();
            foreach (var property in tasksById.Properties())
            {
                if (property.Value is JObject json)
                {
                    TaskItem? task = ParseTask(json, texts);
                    if (task != null) tasks.Add(task);
                }
            }

            if (tasks.Count == 0)
            {
                throw new InvalidOperationException("tarkov.dev returned no tasks.");
            }

            // Story chapters are prepared by tarkov.dev but not published yet ("story" is missing).
            // When they appear, they are read here and replace the wiki data.
            StoryData? story = null;
            if ((await tasksTask)["story"] is JArray storyChapters && storyChapters.Count > 0)
            {
                story = ParseStory(storyChapters, texts);
            }

            return new TaskFetchResult { Tasks = tasks, Story = story };
        }

        /// <summary>
        /// Reads [{ "id", "name": "&lt;id&gt; name", "taskRequirements", "tasks": [task, ...] }]:
        /// each chapter lists its stages as tasks, in the same format as the regular tasks.
        /// </summary>
        private static StoryData? ParseStory(JArray chapters, Translations texts)
        {
            var data = new StoryData
            {
                FormatVersion = StoryRepository.CacheFormatVersion,
                Source = StorySources.TarkovDev,
                FetchedAtUtc = DateTime.UtcNow,
                SourceUrl = "https://tarkov.dev/"
            };

            foreach (var chapterJson in chapters.OfType<JObject>())
            {
                string? id = chapterJson.Value<string>("id");
                if (string.IsNullOrWhiteSpace(id)) continue;

                var chapter = new StoryChapter
                {
                    Id = id,
                    Name = texts.Task(chapterJson.Value<string>("name")) ?? id
                };
                foreach (var requirement in ParseTaskRequirements(chapterJson["taskRequirements"], texts))
                {
                    chapter.Requirements.Add(new StoryText { Text = $"Complete: {requirement.TaskName}", IsBullet = true });
                }

                var group = new StoryStepGroup();
                foreach (var taskJson in (chapterJson["tasks"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    TaskItem? task = ParseTask(taskJson, texts);
                    if (task == null) continue;
                    chapter.BannerUrl ??= task.TaskImageLink;
                    chapter.WikiUrl ??= task.WikiLink;

                    var step = new StoryStep { Id = task.Id, Text = task.Name };
                    foreach (var objective in (taskJson["objectives"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                    {
                        string? objectiveId = objective.Value<string>("id");
                        string? text = texts.Task(objective.Value<string>("description"));
                        if (string.IsNullOrWhiteSpace(objectiveId) || string.IsNullOrWhiteSpace(text)) continue;
                        step.Children.Add(new StoryStep { Id = objectiveId, Text = text, Optional = objective.Value<bool?>("optional") == true });
                    }
                    group.Steps.Add(step);
                }
                if (group.Steps.Count > 0) chapter.Groups.Add(group);
                data.Chapters.Add(chapter);
            }

            return data.Chapters.Count > 0 ? data : null;
        }

        private static TaskItem? ParseTask(JObject json, Translations texts)
        {
            string? id = json.Value<string>("id");
            if (string.IsNullOrWhiteSpace(id)) return null;

            string? traderId = json.Value<string>("trader");
            string? mapId = json.Value<string>("map");

            return new TaskItem
            {
                Id = id,
                Name = texts.Task(json.Value<string>("name")) ?? json.Value<string>("normalizedName") ?? id,
                TaskImageLink = json.Value<string>("taskImageLink"),
                WikiLink = json.Value<string>("wikiLink"),
                KappaRequired = json.Value<bool?>("kappaRequired") ?? false,
                LightkeeperRequired = json.Value<bool?>("lightkeeperRequired") ?? false,
                MinPlayerLevel = json.Value<int?>("minPlayerLevel") ?? 0,
                TaskRequirements = ParseTaskRequirements(json["taskRequirements"], texts),
                Trader =new Trader { Name = texts.Trader(traderId) ?? traderId ?? "Unknown" },
                Map = string.IsNullOrEmpty(mapId) ? null : new Map { Name = texts.Map(mapId) ?? mapId },
                Objectives = (json["objectives"] as JArray)?
                    .OfType<JObject>()
                    .Select(o => new Objective { Description = texts.Task(o.Value<string>("description")) })
                    .Where(o => !string.IsNullOrWhiteSpace(o.Description))
                    .ToList(),
                RequiredItems = ParseRequiredItems(json["objectives"] as JArray, texts),
                StartRewards = ParseRewards(json["startRewards"], texts),
                FinishRewards = ParseRewards(json["finishRewards"], texts)
            };
        }

        /// <summary>Reads [{ "task": "&lt;id&gt;", "status": ["complete", ...] }].</summary>
        private static List<TaskRequirement> ParseTaskRequirements(JToken? requirements, Translations texts)
        {
            if (requirements is not JArray array) return new List<TaskRequirement>();

            return array
                .OfType<JObject>()
                .Select(r => new
                {
                    TaskId = r.Value<string>("task"),
                    Status = (r["status"] as JArray)?.Values<string>()
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .Select(s => s!.ToLowerInvariant())
                        .ToList() ?? new List<string>()
                })
                .Where(r => !string.IsNullOrEmpty(r.TaskId))
                .Select(r => new TaskRequirement
                {
                    TaskId = r.TaskId!,
                    TaskName = texts.Task($"{r.TaskId} name") ?? r.TaskId!,
                    // No status given: the usual requirement is completion.
                    Status = r.Status.Count > 0 ? r.Status : new List<string> { TaskRequirement.StatusComplete }
                })
                .ToList();
        }

        /// <summary>
        /// Items the player must bring for the task's mandatory objectives.
        /// Quest items (found during the task itself) and items to sell are not included.
        /// A "find" objective followed by a "hand over" of the same items is counted once.
        /// </summary>
        private static List<RequiredItem> ParseRequiredItems(JArray? objectives, Translations texts)
        {
            var result = new List<RequiredItem>();
            if (objectives == null) return result;

            var mandatory = objectives.OfType<JObject>().Where(o => o.Value<bool?>("optional") != true).ToList();

            static string SetKey(IEnumerable<string> ids) => string.Join(",", ids.OrderBy(id => id, StringComparer.Ordinal));
            static List<string> Ids(JToken? token) => token switch
            {
                JArray array => array.Values<string>().Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).Distinct().ToList(),
                JValue value when value.Type == JTokenType.String => new List<string> { value.Value<string>()! },
                _ => new List<string>()
            };

            var handedOver = new HashSet<string>(
                mandatory.Where(o => o.Value<string>("type") == "giveItem").Select(o => SetKey(Ids(o["items"]))),
                StringComparer.Ordinal);

            foreach (var objective in mandatory)
            {
                string? type = objective.Value<string>("type");
                (string kind, List<string> ids) = type switch
                {
                    "giveItem" => (RequiredItem.KindGive, Ids(objective["items"])),
                    "plantItem" => (RequiredItem.KindPlant, Ids(objective["items"])),
                    "findItem" => (RequiredItem.KindFind, Ids(objective["items"])),
                    "useItem" => (RequiredItem.KindUse, Ids(objective["useAny"])),
                    "buildWeapon" => (RequiredItem.KindBuild, Ids(objective["item"])),
                    _ => ("", new List<string>())
                };
                if (ids.Count == 0) continue;
                if (kind == RequiredItem.KindFind && handedOver.Contains(SetKey(ids))) continue;

                result.Add(new RequiredItem
                {
                    Kind = kind,
                    ItemIds = ids,
                    Names = ids.Select(id => texts.Item(id) ?? id).ToList(),
                    ShortNames = ids.Select(id => texts.ItemShort(id) ?? texts.Item(id) ?? id).ToList(),
                    Count = kind == RequiredItem.KindBuild ? 1 : Math.Max(1, objective.Value<int?>("count") ?? 1),
                    FoundInRaid = objective.Value<bool?>("foundInRaid") == true
                });
            }
            return result;
        }

        private static TaskRewards? ParseRewards(JToken? rewards, Translations texts)
        {
            if (rewards?["items"] is not JArray items) return null;

            return new TaskRewards
            {
                Items = items
                    .OfType<JObject>()
                    .Select(r => r.Value<string>("item"))
                    .Where(itemId => !string.IsNullOrEmpty(itemId))
                    .Select(itemId => new RewardItem { Item = new Item { Name = texts.Item(itemId) ?? itemId! } })
                    .ToList()
            };
        }

        /// <summary>GETs /{path} and returns its "data" object.</summary>
        private static async Task<JObject> GetDataAsync(string path, CancellationToken cancellationToken)
        {
            using var response = await AppInfo.Http.GetAsync($"{BaseUrl}/{path}", cancellationToken);
            string content = await response.Content.ReadAsStringAsync(cancellationToken);

            JObject? root = null;
            try { root = JObject.Parse(content); } catch (JsonException) { }

            if (!response.IsSuccessStatusCode)
            {
                string? error = ReadError(root);
                string detail = error != null ? $": {error}" : ".";
                throw new HttpRequestException($"tarkov.dev returned status code {(int)response.StatusCode} for /{path}{detail}");
            }

            if (root?["data"] is not JObject data)
            {
                throw new InvalidOperationException($"tarkov.dev returned an unexpected response for /{path}.");
            }
            return data;
        }

        /// <summary>Reads an error message: { "error": "..." } or { "errors": [ "..." | { "message": "..." } ] }.</summary>
        private static string? ReadError(JObject? root)
        {
            if (root == null) return null;
            if (root["error"]?.Type == JTokenType.String) return root.Value<string>("error");
            if (root["errors"] is JArray errors)
            {
                string joined = string.Join("\n", errors
                    .Select(e => e.Type == JTokenType.String ? e.Value<string>() : e["message"]?.Value<string>())
                    .Where(m => !string.IsNullOrWhiteSpace(m)));
                return joined.Length > 0 ? joined : null;
            }
            return null;
        }

        /// <summary>English texts for the translation keys used in the task data.</summary>
        private sealed class Translations
        {
            private readonly JObject _tasks, _traders, _maps, _items;

            public Translations(JObject tasks, JObject traders, JObject maps, JObject items)
            {
                _tasks = tasks; _traders = traders; _maps = maps; _items = items;
            }

            // Task names ("<id> name") and objective descriptions ("<objectiveId>") are used as-is.
            public string? Task(string? key) => Lookup(_tasks, key);
            public string? Trader(string? traderId) => traderId == null ? null : Lookup(_traders, $"{traderId} Nickname");
            public string? Map(string? mapId) => mapId == null ? null : Lookup(_maps, $"{mapId} Name");
            public string? Item(string? itemId) => itemId == null ? null : Lookup(_items, $"{itemId} Name");
            public string? ItemShort(string? itemId) => itemId == null ? null : Lookup(_items, $"{itemId} ShortName");

            private static string? Lookup(JObject texts, string? key)
            {
                if (string.IsNullOrEmpty(key)) return null;
                string? value = texts.Value<string>(key);
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }
    }
}
