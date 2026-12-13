using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json;

namespace EZcape.Services
{
    /// <summary>User preferences, as stored in settings.json.</summary>
    public class AppSettings
    {
        public const int CurrentFormatVersion = 1;
        public const string LightTheme = "Light";
        public const string DarkTheme = "Dark";

        [JsonProperty("formatVersion")] public int FormatVersion { get; set; } = CurrentFormatVersion;
        [JsonProperty("theme")] public string Theme { get; set; } = LightTheme;

        /// <summary>Selected game mode: "pvp" or "pve".</summary>
        [JsonProperty("gameMode")] public string GameMode { get; set; } = Services.GameMode.Default.Id;

        /// <summary>Player level per game mode ("pvp", "pve"). Missing means not entered yet.</summary>
        [JsonProperty("playerLevels")]
        public Dictionary<string, int> PlayerLevels { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>Hides story steps the player has not reached yet.</summary>
        [JsonProperty("storySpoilerShield")] public bool StorySpoilerShield { get; set; } = true;

        /// <summary>The "Main story" tab was opened at least once (its "NEW" badge is then hidden).</summary>
        [JsonProperty("storyTabSeen")] public bool StoryTabSeen { get; set; }
    }

    /// <summary>
    /// Loads and saves settings.json. On first run, the v1.0 theme.txt is imported
    /// and renamed to theme.v1.bak.txt.
    /// </summary>
    public class SettingsStore
    {
        public const int MinPlayerLevel = 1;
        public const int MaxPlayerLevel = 79;

        private readonly string _settingsPath;
        private readonly string _legacyThemePath;
        private readonly string _legacyThemeBackupPath;

        public AppSettings Settings { get; private set; } = new AppSettings();

        public SettingsStore(string dataFolder)
        {
            _settingsPath = Path.Combine(dataFolder, "settings.json");
            _legacyThemePath = Path.Combine(dataFolder, "theme.txt");
            _legacyThemeBackupPath = Path.Combine(dataFolder, "theme.v1.bak.txt");
        }

        public void Load()
        {
            if (File.Exists(_settingsPath))
            {
                try
                {
                    Settings = JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(_settingsPath)) ?? new AppSettings();
                }
                catch (Exception ex)
                {
                    // Preferences only: fall back to defaults rather than blocking startup.
                    Debug.WriteLine($"Failed to read settings.json: {ex.Message}");
                    Settings = new AppSettings();
                }
            }
            else
            {
                Settings = new AppSettings();
                MigrateLegacyTheme();
            }

            Normalize();
        }

        public void Save()
        {
            try
            {
                string tempPath = _settingsPath + ".tmp";
                File.WriteAllText(tempPath, JsonConvert.SerializeObject(Settings, Formatting.Indented));
                File.Move(tempPath, _settingsPath, overwrite: true);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to save settings.json: {ex.Message}");
            }
        }

        public int? GetPlayerLevel(string gameMode) =>
            Settings.PlayerLevels.TryGetValue(gameMode, out int level) ? level : null;

        /// <summary>Stores the level (clamped to a valid range), or forgets it when null.</summary>
        public void SetPlayerLevel(string gameMode, int? level)
        {
            if (level is int value)
            {
                Settings.PlayerLevels[gameMode] = Math.Clamp(value, MinPlayerLevel, MaxPlayerLevel);
            }
            else
            {
                Settings.PlayerLevels.Remove(gameMode);
            }
        }

        private void MigrateLegacyTheme()
        {
            if (!File.Exists(_legacyThemePath)) return;

            try
            {
                string theme = File.ReadAllText(_legacyThemePath).Trim();
                Settings.Theme = theme == AppSettings.DarkTheme ? AppSettings.DarkTheme : AppSettings.LightTheme;
                Save();
                if (File.Exists(_settingsPath))
                {
                    File.Move(_legacyThemePath, _legacyThemeBackupPath, overwrite: true);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to import theme.txt: {ex.Message}");
            }
        }

        private void Normalize()
        {
            if (Settings.Theme != AppSettings.DarkTheme) Settings.Theme = AppSettings.LightTheme;
            Settings.GameMode = (Services.GameMode.Find(Settings.GameMode) ?? Services.GameMode.Default).Id;
            Settings.PlayerLevels ??= new Dictionary<string, int>(StringComparer.Ordinal);

            // Early 1.1.0 builds keyed the PvP level by its API name.
            if (Settings.PlayerLevels.Remove("regular", out int pvpLevel) && !Settings.PlayerLevels.ContainsKey(Services.GameMode.Pvp.Id))
            {
                Settings.PlayerLevels[Services.GameMode.Pvp.Id] = pvpLevel;
            }
            foreach (var key in new List<string>(Settings.PlayerLevels.Keys))
            {
                Settings.PlayerLevels[key] = Math.Clamp(Settings.PlayerLevels[key], MinPlayerLevel, MaxPlayerLevel);
            }
        }
    }
}
