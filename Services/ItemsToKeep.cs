using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EZcape.Services
{
    /// <summary>One row of the "Items to keep" tab.</summary>
    public class ItemNeed
    {
        public string Name { get; init; } = "";
        /// <summary>Second line: short name, list of accepted items, or "weapon build".</summary>
        public string Detail { get; init; } = "";
        public string ToolTipText { get; init; } = "";
        public int TotalCount { get; set; }
        public bool FoundInRaid { get; init; }
        public List<(string TaskName, int Count)> Tasks { get; } = new List<(string, int)>();

        /// <summary>Every item name (for search), lower case.</summary>
        public string SearchText { get; init; } = "";

        public string QuantityText => "x" + TotalCount.ToString("N0", CultureInfo.InvariantCulture);
        public int TaskCount => Tasks.Select(t => t.TaskName).Distinct().Count();
        public string TasksText => string.Join(", ", Tasks.Select(t => $"{t.TaskName} (x{t.Count.ToString("N0", CultureInfo.InvariantCulture)})"));
    }

    /// <summary>
    /// Adds up, over the tasks not yet completed, the items to bring.
    /// Rows are grouped by item (or by set of accepted items) and by found-in-raid requirement,
    /// so "Salewa x3 (FIR)" and "Salewa x2" stay separate needs.
    /// </summary>
    public static class ItemsToKeep
    {
        private const int MaxToolTipLines = 40;
        private const int MaxDetailNames = 4;

        public static List<ItemNeed> Build(IEnumerable<TaskItem> tasks)
        {
            var needs = new Dictionary<string, ItemNeed>(StringComparer.Ordinal);

            foreach (var task in tasks.Where(t => !t.IsCompleted))
            {
                foreach (var required in task.RequiredItems)
                {
                    if (required.ItemIds.Count == 0) continue;

                    bool isBuild = required.Kind == RequiredItem.KindBuild;
                    string key = (isBuild ? "build:" : "")
                                 + string.Join(",", required.ItemIds.OrderBy(id => id, StringComparer.Ordinal))
                                 + (required.FoundInRaid ? "|fir" : "");

                    if (!needs.TryGetValue(key, out var need))
                    {
                        need = CreateNeed(required, isBuild);
                        needs[key] = need;
                    }

                    need.TotalCount += required.Count;
                    need.Tasks.Add((task.Name, required.Count));
                }
            }

            return needs.Values.ToList();
        }

        private static ItemNeed CreateNeed(RequiredItem required, bool isBuild)
        {
            var names = required.Names;
            var shortNames = required.ShortNames.Count == names.Count ? required.ShortNames : names;
            string searchText = string.Join("\n", names.Concat(shortNames)).ToLowerInvariant();

            if (names.Count == 1)
            {
                string detail = isBuild ? "Weapon build" : shortNames[0] != names[0] ? shortNames[0] : "";
                return new ItemNeed
                {
                    Name = names[0],
                    Detail = detail,
                    ToolTipText = isBuild ? $"Build: {names[0]}" : names[0],
                    FoundInRaid = required.FoundInRaid,
                    SearchText = searchText
                };
            }

            // Several accepted items: any one of them will do.
            string list = string.Join(", ", shortNames.Take(MaxDetailNames));
            if (shortNames.Count > MaxDetailNames) list += ", ...";

            var tooltipLines = names.Take(MaxToolTipLines).ToList();
            if (names.Count > MaxToolTipLines) tooltipLines.Add($"and {names.Count - MaxToolTipLines} more");

            return new ItemNeed
            {
                Name = $"Any of {names.Count} items",
                Detail = list,
                ToolTipText = "Any of:\n" + string.Join("\n", tooltipLines),
                FoundInRaid = required.FoundInRaid,
                SearchText = searchText
            };
        }
    }
}
