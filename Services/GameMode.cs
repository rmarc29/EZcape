using System;
using System.Collections.Generic;
using System.Linq;

namespace EZcape.Services
{
    /// <summary>
    /// A game mode with its own task data and its own progress.
    /// </summary>
    public sealed class GameMode
    {
        /// <summary>Used in file names and settings: "pvp" or "pve".</summary>
        public string Id { get; }
        /// <summary>Path segment on json.tarkov.dev: "regular" or "pve".</summary>
        public string ApiPath { get; }
        /// <summary>Shown in the UI: "PvP" or "PvE".</summary>
        public string Label { get; }

        private GameMode(string id, string apiPath, string label)
        {
            Id = id; ApiPath = apiPath; Label = label;
        }

        public static readonly GameMode Pvp = new GameMode("pvp", "regular", "PvP");
        public static readonly GameMode Pve = new GameMode("pve", "pve", "PvE");

        public static IReadOnlyList<GameMode> All { get; } = new[] { Pvp, Pve };

        /// <summary>Default for new users and for data from v1.0, which only knew PvP.</summary>
        public static GameMode Default => Pvp;

        /// <summary>Finds a mode by id ("pvp", "pve") or API path ("regular"); unknown values give null.</summary>
        public static GameMode? Find(string? value) =>
            All.FirstOrDefault(m => string.Equals(m.Id, value, StringComparison.OrdinalIgnoreCase)
                                 || string.Equals(m.ApiPath, value, StringComparison.OrdinalIgnoreCase));

        public override string ToString() => Label;
    }
}
