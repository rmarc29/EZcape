using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace EZcape
{
    /// <summary>Where the story chapters come from.</summary>
    public static class StorySources
    {
        /// <summary>Official data from the tarkov.dev API (not published yet).</summary>
        public const string TarkovDev = "tarkov.dev";

        /// <summary>Community data read from the Escape from Tarkov Fandom wiki, until tarkov.dev publishes it.</summary>
        public const string Fandom = "fandom";
    }

    public enum StoryChapterState
    {
        NotStarted,
        InProgress,
        Complete
    }

    /// <summary>All story chapters and endings from one source, as stored in the story cache.</summary>
    public class StoryData
    {
        [JsonProperty("formatVersion")] public int FormatVersion { get; set; }
        [JsonProperty("source")] public string Source { get; set; } = StorySources.Fandom;
        [JsonProperty("fetchedAtUtc")] public DateTime? FetchedAtUtc { get; set; }
        /// <summary>Page to open for more information (e.g. the wiki's story chapter list).</summary>
        [JsonProperty("sourceUrl")] public string? SourceUrl { get; set; }
        [JsonProperty("chapters")] public List<StoryChapter> Chapters { get; set; } = new List<StoryChapter>();
        [JsonProperty("endings")] public List<StoryEnding> Endings { get; set; } = new List<StoryEnding>();
    }

    /// <summary>A story chapter: a long multi-step quest line.</summary>
    public class StoryChapter : ObservableObject
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("name")] public string Name { get; set; } = "";
        /// <summary>The chapter's in-game briefing, in the player's own words.</summary>
        [JsonProperty("description")] public string? Description { get; set; }
        [JsonProperty("wikiUrl")] public string? WikiUrl { get; set; }
        [JsonProperty("bannerUrl")] public string? BannerUrl { get; set; }
        [JsonProperty("iconUrl")] public string? IconUrl { get; set; }
        [JsonProperty("requirements")] public List<StoryText> Requirements { get; set; } = new List<StoryText>();
        [JsonProperty("groups")] public List<StoryStepGroup> Groups { get; set; } = new List<StoryStepGroup>();
        [JsonProperty("decisions")] public List<StoryDecision> Decisions { get; set; } = new List<StoryDecision>();
        [JsonProperty("rewards")] public List<StoryRewardBlock> Rewards { get; set; } = new List<StoryRewardBlock>();
        [JsonProperty("fieldNotes")] public List<StoryNote> FieldNotes { get; set; } = new List<StoryNote>();

        // --- Display state, computed by StoryProgress ---

        [JsonIgnore] public int Number { get; set; }
        [JsonIgnore] public string FileLabel => $"FILE {Number:00}";
        [JsonIgnore] public string NumberText => $"{Number:00}";
        [JsonIgnore] public bool HasIcon => !string.IsNullOrWhiteSpace(IconUrl);

        private int _completedCount;
        [JsonIgnore]
        public int CompletedCount
        {
            get => _completedCount;
            set { SetField(ref _completedCount, value); Raise(nameof(ProgressText)); }
        }

        private int _requiredCount;
        [JsonIgnore]
        public int RequiredCount
        {
            get => _requiredCount;
            set { SetField(ref _requiredCount, value); Raise(nameof(ProgressText)); }
        }

        private double _progressPercent;
        [JsonIgnore]
        public double ProgressPercent
        {
            get => _progressPercent;
            set => SetField(ref _progressPercent, value);
        }

        private StoryChapterState _state;
        [JsonIgnore]
        public StoryChapterState State
        {
            get => _state;
            set
            {
                SetField(ref _state, value);
                Raise(nameof(StateText));
                Raise(nameof(IsComplete));
                Raise(nameof(IsInProgress));
            }
        }

        /// <summary>Shows every step even with the spoiler shield on (this session only).</summary>
        private bool _isDeclassified;
        [JsonIgnore]
        public bool IsDeclassified
        {
            get => _isDeclassified;
            set => SetField(ref _isDeclassified, value);
        }

        [JsonIgnore] public bool IsComplete => State == StoryChapterState.Complete;
        [JsonIgnore] public bool IsInProgress => State == StoryChapterState.InProgress;
        [JsonIgnore] public string StateText => State switch
        {
            StoryChapterState.Complete => "CASE CLOSED",
            StoryChapterState.InProgress => "ACTIVE",
            _ => "UNOPENED"
        };
        [JsonIgnore] public string ProgressText => $"{CompletedCount} / {RequiredCount} steps";
        [JsonIgnore] public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
        [JsonIgnore] public bool HasRequirements => Requirements.Count > 0;
        [JsonIgnore] public bool HasDecisions => Decisions.Count > 0;
        [JsonIgnore] public bool HasRewards => Rewards.Count > 0;
        [JsonIgnore] public bool HasFieldNotes => FieldNotes.Count > 0;
        [JsonIgnore] public bool HasWikiUrl => !string.IsNullOrWhiteSpace(WikiUrl);

        /// <summary>Every step, parents before their children, in reading order.</summary>
        public IEnumerable<StoryStep> AllSteps() =>
            Groups.SelectMany(g => g.Steps).SelectMany(s => new[] { s }.Concat(s.Children));

        private void Raise(string propertyName) => OnPropertyChanged(propertyName);
    }

    /// <summary>A line of text, shown as a bullet or as a paragraph.</summary>
    public class StoryText
    {
        [JsonProperty("text")] public string Text { get; set; } = "";
        [JsonProperty("isBullet")] public bool IsBullet { get; set; }
    }

    /// <summary>
    /// Consecutive steps. Groups after the first usually carry a title: either a stage
    /// ("Once you have the case") or a branch that only applies after a choice ("If you accept...").
    /// </summary>
    public class StoryStepGroup
    {
        [JsonProperty("title")] public string? Title { get; set; }
        /// <summary>Branch that only applies to some players: it counts toward progress once one of its steps is done.</summary>
        [JsonProperty("isConditional")] public bool IsConditional { get; set; }
        [JsonProperty("steps")] public List<StoryStep> Steps { get; set; } = new List<StoryStep>();
        /// <summary>Endings this branch leads to (e.g. "Savior"), when the wiki names them.</summary>
        [JsonProperty("endings")] public List<string> Endings { get; set; } = new List<string>();

        [JsonIgnore] public bool HasEndings => Endings.Count > 0;

        [JsonIgnore] public bool HasTitle => !string.IsNullOrWhiteSpace(Title);
    }

    /// <summary>One objective of a chapter, possibly with sub-objectives.</summary>
    public class StoryStep : ObservableObject
    {
        /// <summary>Stable id used to save progress.</summary>
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("text")] public string Text { get; set; } = "";
        [JsonProperty("optional")] public bool Optional { get; set; }
        [JsonProperty("children")] public List<StoryStep> Children { get; set; } = new List<StoryStep>();

        private bool _isCompleted;
        [JsonIgnore]
        public bool IsCompleted
        {
            get => _isCompleted;
            set => SetField(ref _isCompleted, value);
        }

        /// <summary>False while the spoiler shield hides this step.</summary>
        private bool _isRevealed = true;
        [JsonIgnore]
        public bool IsRevealed
        {
            get => _isRevealed;
            set => SetField(ref _isRevealed, value);
        }

        /// <summary>The next step to do in its group (highlighted).</summary>
        private bool _isCurrent;
        [JsonIgnore]
        public bool IsCurrent
        {
            get => _isCurrent;
            set => SetField(ref _isCurrent, value);
        }

        [JsonIgnore] public bool HasChildren => Children.Count > 0;
    }

    /// <summary>A point of no return: the player picks one option.</summary>
    public class StoryDecision : ObservableObject
    {
        [JsonProperty("title")] public string Title { get; set; } = "";
        [JsonProperty("note")] public string? Note { get; set; }
        [JsonProperty("options")] public List<StoryDecisionOption> Options { get; set; } = new List<StoryDecisionOption>();

        private bool _isRevealed;
        [JsonIgnore]
        public bool IsRevealed
        {
            get => _isRevealed;
            set => SetField(ref _isRevealed, value);
        }

        [JsonIgnore] public bool HasNote => !string.IsNullOrWhiteSpace(Note);
    }

    public class StoryDecisionOption
    {
        [JsonProperty("label")] public string Label { get; set; } = "";
        [JsonProperty("rewards")] public List<string> Rewards { get; set; } = new List<string>();
    }

    /// <summary>Rewards given at a stage of a chapter.</summary>
    public class StoryRewardBlock
    {
        /// <summary>The stage that gives these rewards.</summary>
        [JsonProperty("title")] public string Title { get; set; } = "";
        [JsonProperty("items")] public List<string> Items { get; set; } = new List<string>();
    }

    /// <summary>Guide text for a stage of a chapter.</summary>
    public class StoryNote
    {
        [JsonProperty("title")] public string Title { get; set; } = "";
        [JsonProperty("lines")] public List<StoryText> Lines { get; set; } = new List<StoryText>();
    }

    /// <summary>One of the endings the story chapters lead to.</summary>
    public class StoryEnding : ObservableObject
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        /// <summary>Title of the ending's epilogue, e.g. "Escaped from Tarkov – For Humanity".</summary>
        [JsonProperty("title")] public string? Title { get; set; }
        [JsonProperty("text")] public string? Text { get; set; }
        [JsonProperty("iconUrl")] public string? IconUrl { get; set; }
        [JsonProperty("rewards")] public List<string> Rewards { get; set; } = new List<string>();

        private bool _isRevealed;
        [JsonIgnore]
        public bool IsRevealed
        {
            get => _isRevealed;
            set => SetField(ref _isRevealed, value);
        }

        [JsonIgnore] public bool HasRewards => Rewards.Count > 0;
        [JsonIgnore] public bool HasIcon => !string.IsNullOrWhiteSpace(IconUrl);
        /// <summary>Shown in place of the icon when there is none.</summary>
        [JsonIgnore] public string Initial => Name.Length > 0 ? Name.Substring(0, 1).ToUpperInvariant() : "?";
    }
}
