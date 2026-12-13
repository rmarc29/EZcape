using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;

namespace EZcape
{
    /// <summary>Base class for model objects whose UI state changes at runtime.</summary>
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        /// <summary>Notifies a change of a computed property.</summary>
        protected void OnPropertyChanged(string propertyName) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    // --- Task model (built by TarkovApiClient, stored in cache_tasks.json) ---
    public class TaskItem : ObservableObject
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("taskImageLink")] public string? TaskImageLink { get; set; }
        [JsonProperty("kappaRequired")] public bool KappaRequired { get; set; }
        [JsonProperty("lightkeeperRequired")] public bool LightkeeperRequired { get; set; }
        [JsonProperty("wikiLink")] public string? WikiLink { get; set; }
        [JsonProperty("minPlayerLevel")] public int MinPlayerLevel { get; set; }
        [JsonProperty("trader")] public Trader Trader { get; set; } = new Trader();
        [JsonProperty("map")] public Map? Map { get; set; }
        [JsonProperty("taskRequirements")] public List<TaskRequirement> TaskRequirements { get; set; } = new List<TaskRequirement>();
        [JsonProperty("objectives")] public List<Objective>? Objectives { get; set; }
        [JsonProperty("requiredItems")] public List<RequiredItem> RequiredItems { get; set; } = new List<RequiredItem>();
        [JsonProperty("startRewards")] public TaskRewards? StartRewards { get; set; }
        [JsonProperty("finishRewards")] public TaskRewards? FinishRewards { get; set; }

        // Progress is stored in progress.json, not in the task cache.
        private bool _isCompleted;
        [JsonIgnore]
        public bool IsCompleted
        {
            get => _isCompleted;
            set => SetField(ref _isCompleted, value);
        }

        // Computed by TaskAvailability: not completed and not yet unlocked.
        private bool _isLocked;
        [JsonIgnore]
        public bool IsLocked
        {
            get => _isLocked;
            set => SetField(ref _isLocked, value);
        }

        // Computed by TaskAvailability, e.g. "Level 26 required · Complete first: Debut".
        private string _lockReason = "";
        [JsonIgnore]
        public string LockReason
        {
            get => _lockReason;
            set => SetField(ref _lockReason, value);
        }

        [JsonIgnore] public bool HasMinPlayerLevel => MinPlayerLevel > 1;
        [JsonIgnore] public bool HasTaskRequirements => TaskRequirements.Count > 0;
        [JsonIgnore] public bool HasRequirements => HasMinPlayerLevel || HasTaskRequirements;
        [JsonIgnore] public bool HasObjectives => Objectives is { Count: > 0 };
        [JsonIgnore] public bool HasRequiredItems => RequiredItems.Count > 0;
        [JsonIgnore] public bool HasStartRewards => StartRewards?.Items is { Count: > 0 };
        [JsonIgnore] public bool HasFinishRewards => FinishRewards?.Items is { Count: > 0 };
        [JsonIgnore] public bool HasWikiLink => !string.IsNullOrWhiteSpace(WikiLink);
        [JsonIgnore] public string MapName => Map?.Name ?? "Any location";
    }

    /// <summary>
    /// Another task that must be in one of <see cref="Status"/> ("complete", "active", "failed")
    /// before this task unlocks.
    /// </summary>
    public class TaskRequirement : ObservableObject
    {
        public const string StatusComplete = "complete";
        public const string StatusActive = "active";
        public const string StatusFailed = "failed";

        [JsonProperty("taskId")] public string TaskId { get; set; } = "";
        [JsonProperty("taskName")] public string TaskName { get; set; } = "";
        [JsonProperty("status")] public List<string> Status { get; set; } = new List<string>();

        // Computed by TaskAvailability.
        private bool _isMet;
        [JsonIgnore]
        public bool IsMet
        {
            get => _isMet;
            set => SetField(ref _isMet, value);
        }

        // Computed by TaskAvailability, e.g. "completed" or "must be completed".
        private string _stateText = "";
        [JsonIgnore]
        public string StateText
        {
            get => _stateText;
            set => SetField(ref _stateText, value);
        }
    }

    /// <summary>
    /// Items an objective asks the player to bring: hand over, plant, use, find, or build.
    /// With several <see cref="ItemIds"/>, any one of them is accepted.
    /// </summary>
    public class RequiredItem
    {
        public const string KindGive = "give";
        public const string KindPlant = "plant";
        public const string KindFind = "find";
        public const string KindUse = "use";
        public const string KindBuild = "build";

        [JsonProperty("kind")] public string Kind { get; set; } = KindGive;
        [JsonProperty("itemIds")] public List<string> ItemIds { get; set; } = new List<string>();
        [JsonProperty("names")] public List<string> Names { get; set; } = new List<string>();
        [JsonProperty("shortNames")] public List<string> ShortNames { get; set; } = new List<string>();
        [JsonProperty("count")] public int Count { get; set; } = 1;
        [JsonProperty("foundInRaid")] public bool FoundInRaid { get; set; }

        // Display helpers for the task details panel.
        [JsonIgnore]
        public string ActionText => Kind switch
        {
            KindGive => "Hand over",
            KindPlant => "Plant",
            KindFind => "Find",
            KindUse => "Use",
            KindBuild => "Build",
            _ => ""
        };

        [JsonIgnore]
        public string ItemText => Names.Count switch
        {
            0 => "",
            1 => Names[0],
            _ => $"Any of {Names.Count} items"
        };

        [JsonIgnore] public string QuantityText => "x" + Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        [JsonIgnore] public string ToolTipText => string.Join("\n", Names);
    }

    public class Trader
    {
        [JsonProperty("name")] public string Name { get; set; } = "";

        /// <summary>Short label shown on task cells, e.g. "PRA" for Prapor.</summary>
        [JsonIgnore] public string Code => (Name.Length > 3 ? Name.Substring(0, 3) : Name).ToUpperInvariant();
    }
    public class Map { [JsonProperty("name")] public string Name { get; set; } = ""; }
    public class Objective { [JsonProperty("description")] public string? Description { get; set; } }
    public class TaskRewards { [JsonProperty("items")] public List<RewardItem>? Items { get; set; } }
    public class RewardItem { [JsonProperty("item")] public Item Item { get; set; } = new Item(); }
    public class Item { [JsonProperty("name")] public string Name { get; set; } = ""; }
}
