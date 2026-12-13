using System;
using System.Collections.Generic;
using System.Linq;

namespace EZcape.Services
{
    /// <summary>
    /// Works out which tasks are unlocked, from the player level and the completed tasks.
    /// </summary>
    /// <remarks>
    /// Each task requirement lists the statuses the other task may be in:
    /// <list type="bullet">
    /// <item>"complete": the other task must be completed;</item>
    /// <item>"active": starting the other task is enough. EZcape only tracks completion, so this
    /// counts as met when the other task is completed or is itself unlocked;</item>
    /// <item>"failed" only: alternative branch that cannot be tracked, never blocks.</item>
    /// </list>
    /// </remarks>
    public static class TaskAvailability
    {
        /// <summary>
        /// Updates IsLocked, LockReason and each requirement's IsMet / StateText.
        /// A null <paramref name="playerLevel"/> means "unknown": levels are then not checked.
        /// </summary>
        public static void Update(IReadOnlyCollection<TaskItem> tasks, int? playerLevel)
        {
            var byId = new Dictionary<string, TaskItem>(StringComparer.Ordinal);
            foreach (var task in tasks) byId[task.Id] = task;

            var unlocked = new Dictionary<TaskItem, bool>();
            var visiting = new HashSet<TaskItem>();

            bool IsUnlocked(TaskItem task)
            {
                if (unlocked.TryGetValue(task, out bool known)) return known;
                // Guard against cycles in the data: treat a task already being evaluated as unlocked.
                if (!visiting.Add(task)) return true;

                bool result = IsLevelMet(task, playerLevel)
                              && task.TaskRequirements.All(r => IsRequirementMet(r, byId, IsUnlocked));

                visiting.Remove(task);
                unlocked[task] = result;
                return result;
            }

            foreach (var task in tasks)
            {
                bool isUnlocked = IsUnlocked(task);

                foreach (var requirement in task.TaskRequirements)
                {
                    requirement.IsMet = IsRequirementMet(requirement, byId, IsUnlocked);
                    requirement.StateText = DescribeRequirement(requirement, byId);
                }

                task.IsLocked = !task.IsCompleted && !isUnlocked;
                task.LockReason = task.IsLocked ? BuildLockReason(task, playerLevel, byId, IsUnlocked) : "";
            }
        }

        private static bool IsLevelMet(TaskItem task, int? playerLevel) =>
            playerLevel is not int level || level >= task.MinPlayerLevel;

        private static bool IsRequirementMet(TaskRequirement requirement, Dictionary<string, TaskItem> byId, Func<TaskItem, bool> isUnlocked)
        {
            // A prerequisite missing from the data can never be completed: do not block on it.
            if (!byId.TryGetValue(requirement.TaskId, out var other)) return true;

            bool acceptsComplete = requirement.Status.Contains(TaskRequirement.StatusComplete);
            bool acceptsActive = requirement.Status.Contains(TaskRequirement.StatusActive);
            if (!acceptsComplete && !acceptsActive) return true; // "failed" only: not tracked.

            if (other.IsCompleted) return true;
            return acceptsActive && isUnlocked(other);
        }

        private static string DescribeRequirement(TaskRequirement requirement, Dictionary<string, TaskItem> byId)
        {
            bool acceptsComplete = requirement.Status.Contains(TaskRequirement.StatusComplete);
            bool acceptsActive = requirement.Status.Contains(TaskRequirement.StatusActive);
            bool acceptsFailed = requirement.Status.Contains(TaskRequirement.StatusFailed);

            if (!acceptsComplete && !acceptsActive)
            {
                return acceptsFailed ? "unlocks if this task is failed (not tracked)" : "not tracked";
            }
            if (!byId.TryGetValue(requirement.TaskId, out var other)) return "no longer in the task list";
            if (other.IsCompleted) return "completed";
            if (acceptsActive) return requirement.IsMet ? "can be started" : "must be started";
            return "must be completed";
        }

        private static string BuildLockReason(TaskItem task, int? playerLevel, Dictionary<string, TaskItem> byId, Func<TaskItem, bool> isUnlocked)
        {
            var parts = new List<string>();

            if (!IsLevelMet(task, playerLevel))
            {
                parts.Add($"Level {task.MinPlayerLevel} required");
            }

            var unmet = task.TaskRequirements.Where(r => !IsRequirementMet(r, byId, isUnlocked)).ToList();

            var toComplete = unmet.Where(r => !r.Status.Contains(TaskRequirement.StatusActive)).Select(r => r.TaskName).ToList();
            if (toComplete.Count > 0) parts.Add("Complete first: " + string.Join(", ", toComplete));

            var toStart = unmet.Where(r => r.Status.Contains(TaskRequirement.StatusActive)).Select(r => r.TaskName).ToList();
            if (toStart.Count > 0) parts.Add("Unlock first: " + string.Join(", ", toStart));

            return string.Join(" · ", parts);
        }
    }
}
