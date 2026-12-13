using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows; // For Window, MessageBox, WindowState, RoutedEventArgs, SystemParameters
using System.Windows.Controls; // For Controls like Button, CheckBox, ComboBox, ListView, TextBlock, TextBox, ToggleButton
using System.Windows.Input; // For KeyEventArgs, Cursors
using System.Windows.Media; // For Geometry
using System.Windows.Media.Animation; // For the loading spinner
using Shape = System.Windows.Shapes.Shape; // For the data age dot
using System.Windows.Threading; // For DispatcherTimer
using EZcape.Services;

namespace EZcape
{
    public partial class MainWindow : Window
    {
        private const string AllTradersLabel = "All Traders";
        private const string AllMapsLabel = "All Maps";

        private readonly SettingsStore _settings;

        // Current game mode and its data (cache + progress). Replaced when the mode changes.
        private GameMode _gameMode;
        private TaskRepository _repository;

        // Full task list, and the subset currently shown. The task grid is bound once to
        // _displayedTasks, which is updated in place so the scroll position is kept.
        private List<TaskItem>? _allTasks;
        private readonly ObservableCollection<TaskItem> _displayedTasks = new ObservableCollection<TaskItem>();

        private readonly DispatcherTimer _dataAgeTimer;
        private bool _isRefreshing;
        private bool _suppressFilterEvents;

        // Main story: progress of the current mode, and the chapters shown (official or wiki data).
        private StoryRepository _storyRepository;
        private StoryData? _storyData;
        private StoryRepository? _storyDataRepository; // Repository whose progress _storyData shows
        private bool _isRefreshingStory;
        private DateTime _lastAutoRefreshAttemptUtc = DateTime.MinValue;

        public MainWindow()
        {
            InitializeComponent();

            _settings = new SettingsStore(AppInfo.DataFolder);
            _settings.Load();
            _gameMode = GameMode.Find(_settings.Settings.GameMode) ?? GameMode.Default;
            _repository = new TaskRepository(AppInfo.DataFolder, _gameMode);
            _storyRepository = new StoryRepository(AppInfo.DataFolder, _gameMode);

            TaskGrid.ItemsSource = _displayedTasks;
            StorySpoilerShieldCheckBox.IsChecked = _settings.Settings.StorySpoilerShield;
            StoryTab.Tag = !_settings.Settings.StoryTabSeen;
            StoryPanel.ProgressChanged += (_, _) => UpdateStoryProgress();
            StoryPanel.RefreshRequested += async (_, _) => await RefreshStoryAsync(force: true);
            VersionTextBlock.Text = $"// TASK TRACKER v{AppInfo.VersionString}";

            _dataAgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _dataAgeTimer.Tick += DataAgeTimer_Tick;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            LoadTheme();
            ShowGameMode();
            ShowPlayerLevel();
            UpdateProgress();
            await LoadGameModeDataAsync();
            _dataAgeTimer.Start();
        }

        // ------------------------------------------------------------------
        // Data loading
        // ------------------------------------------------------------------

        /// <summary>
        /// Loads progress and cached tasks of the current mode, then refreshes them if the cache is stale.
        /// </summary>
        private async Task LoadGameModeDataAsync(string? statusNote = null)
        {
            MigrationResult? migration = _repository.MigrateFromV1IfNeeded();

            string? progressWarning = _repository.LoadProgress();
            if (progressWarning != null)
            {
                MessageBox.Show(this, progressWarning, "Progress File Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            if (migration is { Succeeded: false })
            {
                MessageBox.Show(this,
                    "Your progress from the previous version of EZcape could not be imported. " +
                    "The old file (tasks.json) has been left untouched in %APPDATA%\\EZcape.\n\n" +
                    $"Error: {migration.Error}",
                    "Import Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            string? migrationNote = migration is { Succeeded: true }
                ? $"Imported {migration.ImportedCompletedCount} completed tasks from your previous version (PvP)."
                : null;
            string? note = JoinStatus(statusNote, migrationNote);

            TaskCache? cache = _repository.LoadCache();
            if (cache != null && cache.Tasks.Count > 0)
            {
                ShowTasks(cache.Tasks);
                SetStatus(note);
            }
            else
            {
                ClearTasks();
            }
            UpdateDataAgeText();

            // The story does not wait for the task list.
            LoadStoryProgress();
            ShowStory();
            _ = RefreshStoryAsync(force: false);

            if (_repository.IsCacheStale)
            {
                await RefreshTasksAsync(note);
            }
        }

        /// <summary>Empties the lists, e.g. after switching to a mode with no saved data yet.</summary>
        private void ClearTasks()
        {
            _allTasks = null;
            _displayedTasks.Clear();
            ShowDetails(null);
            _itemNeeds = new List<ItemNeed>();
            ItemGrid.ItemsSource = null;
            ItemsSummaryTextBlock.Text = "";
            ItemsEmptyText.Visibility = Visibility.Collapsed;
            TasksEmptyText.Visibility = Visibility.Collapsed;
            TasksTab.Header = "TASKS";
            ItemsTab.Header = "ITEMS TO KEEP";
            UpdateProgress();
        }

        /// <summary>
        /// Downloads the task list and merges it with the cache and progress.
        /// On failure, whatever is already displayed (the cache) stays usable.
        /// </summary>
        private async Task RefreshTasksAsync(string? statusPrefix = null)
        {
            if (_isRefreshing) return;
            _isRefreshing = true;

            // The mode cannot change during a refresh (its buttons are disabled), but the data
            // is only applied if it still belongs to the repository that asked for it.
            TaskRepository repository = _repository;

            bool hasData = _allTasks != null && _allTasks.Count > 0;
            RefreshTasksButton.IsEnabled = false;
            RefreshTasksText.Text = "Refreshing...";
            SetModeControlsEnabled(false);
            StatusTextBlock.Text = $"Fetching {_gameMode.Label} tasks from tarkov.dev...";
            if (!hasData)
            {
                // Nothing to show yet: block the list with the loading overlay.
                ShowLoadingOverlay(true);
                this.Cursor = Cursors.Wait;
            }

            try
            {
                TaskFetchResult result = await TarkovApiClient.FetchTasksAsync(repository.Mode);
                List<TaskItem> freshTasks = result.Tasks;
                MergeResult merge = repository.UpdateTasks(freshTasks, result.Story);
                if (!ReferenceEquals(repository, _repository)) return;
                ShowTasks(freshTasks);
                ShowStory(); // Official story chapters come with the task list, once tarkov.dev publishes them.

                string message = $"Task data updated ({freshTasks.Count} tasks";
                if (merge.AddedCount > 0) message += $", {merge.AddedCount} new";
                if (merge.RemovedCount > 0) message += $", {merge.RemovedCount} removed";
                message += ").";
                SetStatus(JoinStatus(statusPrefix, message));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Task refresh failed: {ex}");
                if (hasData)
                {
                    SetStatus(JoinStatus(statusPrefix, "Could not reach tarkov.dev, showing saved data."));
                }
                else
                {
                    StatusTextBlock.Text = "Could not load tasks. Check your connection, then click \"Refresh tasks\".";
                    MessageBox.Show(this,
                        $"Could not download the task list from tarkov.dev.\n\nError: {ex.Message}",
                        "Connection Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            finally
            {
                ShowLoadingOverlay(false);
                this.Cursor = Cursors.Arrow;
                RefreshTasksText.Text = "Refresh tasks";
                RefreshTasksButton.IsEnabled = true;
                SetModeControlsEnabled(true);
                _isRefreshing = false;
                UpdateDataAgeText();
            }
        }

        private void ShowTasks(List<TaskItem> tasks)
        {
            _allTasks = tasks;
            PopulateFilterComboBoxes();
            UpdateAvailability();
            UpdateProgress();
            ApplyFilters();

            // A refresh creates new task objects: keep the details panel on the same task.
            if (_detailTask != null)
            {
                TaskItem? sameTask = tasks.FirstOrDefault(t => t.Id == _detailTask.Id);
                ShowDetails(sameTask);
                if (sameTask != null && _displayedTasks.Contains(sameTask)) TaskGrid.SelectedItem = sameTask;
            }
        }

        private void ShowLoadingOverlay(bool show)
        {
            LoadingOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

            // The spinner only runs while it can be seen.
            var spin = show
                ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever }
                : null;
            SpinnerRotation.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, spin);
        }

        /// <summary>
        /// Recomputes locks after a change of level, completion or task list,
        /// and the "Items to keep" totals that depend on them.
        /// </summary>
        private void UpdateAvailability()
        {
            if (_allTasks == null) return;
            TaskAvailability.Update(_allTasks, _settings.GetPlayerLevel(_gameMode.Id));
            UpdateItemsToKeep();
        }

        // ------------------------------------------------------------------
        // Items to keep
        // ------------------------------------------------------------------

        private List<ItemNeed> _itemNeeds = new List<ItemNeed>();

        private void UpdateItemsToKeep()
        {
            if (_allTasks == null) return;

            bool availableOnly = ItemsAvailableOnlyCheckBox.IsChecked == true;
            var tasks = availableOnly ? _allTasks.Where(t => !t.IsLocked) : _allTasks;
            _itemNeeds = ItemsToKeep.Build(tasks);
            ApplyItemsFilter();
        }

        private void ApplyItemsFilter()
        {
            string search = ItemsSearchTextBox.Text.Trim();
            bool firOnly = ItemsFirOnlyCheckBox.IsChecked == true;

            IEnumerable<ItemNeed> rows = _itemNeeds;
            if (search.Length > 0)
            {
                rows = rows.Where(n =>
                    n.SearchText.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || n.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || n.Tasks.Any(t => t.TaskName.Contains(search, StringComparison.OrdinalIgnoreCase)));
            }
            if (firOnly)
            {
                rows = rows.Where(n => n.FoundInRaid);
            }

            rows = ItemsSortComboBox.SelectedIndex switch
            {
                1 => rows.OrderByDescending(n => n.TotalCount).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase),
                2 => rows.OrderByDescending(n => n.TaskCount).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase),
                _ => rows.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(n => n.FoundInRaid)
            };

            var list = rows.ToList();
            ItemGrid.ItemsSource = list;
            ItemsTab.Header = $"ITEMS TO KEEP · {_itemNeeds.Count}";
            ItemsEmptyText.Text = _itemNeeds.Count == 0 ? "No item to keep." : "No item matches these filters.";
            ItemsEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            int taskCount = list.SelectMany(n => n.Tasks.Select(t => t.TaskName)).Distinct().Count();
            ItemsSummaryTextBlock.Text = list.Count == _itemNeeds.Count
                ? $"{list.Count} items needed by {taskCount} tasks you have not completed yet"
                : $"Showing {list.Count} of {_itemNeeds.Count} items, needed by {taskCount} tasks";
        }

        private void ItemsFilter_Changed(object sender, RoutedEventArgs e)
        {
            // Also raised while the window is being built, before the data is there.
            if (_allTasks == null) return;

            if (ReferenceEquals(sender, ItemsAvailableOnlyCheckBox)) UpdateItemsToKeep();
            else ApplyItemsFilter();
        }

        private async void RefreshTasksButton_Click(object sender, RoutedEventArgs e)
        {
            await RefreshTasksAsync();
        }

        private async void DataAgeTimer_Tick(object? sender, EventArgs e)
        {
            UpdateDataAgeText();

            // If the app stays open past the cache lifetime, refresh quietly (at most once an hour).
            if (!_isRefreshing && _repository.IsCacheStale
                && DateTime.UtcNow - _lastAutoRefreshAttemptUtc > TimeSpan.FromHours(1))
            {
                _lastAutoRefreshAttemptUtc = DateTime.UtcNow;
                await RefreshTasksAsync();
            }
        }

        private void UpdateDataAgeText()
        {
            DateTime? fetched = _repository.Cache?.FetchedAtUtc;
            // Green dot: data is fresh. Amber dot: old, missing or of unknown age.
            DataAgeDot.SetResourceReference(Shape.FillProperty,
                fetched is DateTime && !_repository.IsCacheStale ? "AvailableBrush" : "LockedForegroundBrush");

            if (_repository.Cache == null)
            {
                DataAgeTextBlock.Text = "Data: none";
                DataAgeTextBlock.ToolTip = "No task data has been downloaded yet.";
                return;
            }
            if (fetched is not DateTime fetchedUtc)
            {
                DataAgeTextBlock.Text = "Data: age unknown";
                DataAgeTextBlock.ToolTip = "Task data imported from a previous version. Click \"Refresh tasks\" to update it.";
                return;
            }

            DataAgeTextBlock.Text = $"Data: {FormatAge(DateTime.UtcNow - fetchedUtc)}";
            DataAgeTextBlock.ToolTip =
                $"Task data downloaded on {fetchedUtc.ToLocalTime():g}.\nIt is refreshed automatically when older than {TaskRepository.CacheMaxAge.TotalHours:F0} h.";
        }

        private static string FormatAge(TimeSpan age)
        {
            if (age < TimeSpan.FromMinutes(1)) return "just now";
            if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
            if (age < TimeSpan.FromHours(48)) return $"{(int)age.TotalHours} h ago";
            return $"{(int)age.TotalDays} days ago";
        }

        // ------------------------------------------------------------------
        // Theme
        // ------------------------------------------------------------------

        private void LoadTheme()
        {
            string themeName = _settings.Settings.Theme;
            ThemeManager.SetTheme(themeName);
            ThemeToggleButton.IsChecked = themeName == AppSettings.DarkTheme;
        }

        // Checked/Unchecked rather than Click: Click is not raised when a screen reader toggles the button.
        private void ThemeToggleButton_Toggled(object sender, RoutedEventArgs e)
        {
            string themeName = ThemeToggleButton.IsChecked == true ? AppSettings.DarkTheme : AppSettings.LightTheme;
            if (themeName == _settings.Settings.Theme) return; // Set from code (LoadTheme)
            ThemeManager.SetTheme(themeName);
            _settings.Settings.Theme = themeName;
            _settings.Save();
        }

        // ------------------------------------------------------------------
        // Player level
        // ------------------------------------------------------------------

        private bool _suppressLevelEvents;

        private void ShowPlayerLevel()
        {
            _suppressLevelEvents = true;
            PlayerLevelTextBox.Text = _settings.GetPlayerLevel(_gameMode.Id)?.ToString() ?? "";
            _suppressLevelEvents = false;
        }

        private void SetPlayerLevel(int? level)
        {
            if (_settings.GetPlayerLevel(_gameMode.Id) == level) return;
            _settings.SetPlayerLevel(_gameMode.Id, level);
            _settings.Save();
            UpdateAvailability();
            ApplyFilters();
        }

        private void PlayerLevelTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressLevelEvents) return;

            string text = PlayerLevelTextBox.Text.Trim();
            if (text.Length == 0)
            {
                SetPlayerLevel(null);
            }
            else if (int.TryParse(text, out int level)
                     && level >= SettingsStore.MinPlayerLevel && level <= SettingsStore.MaxPlayerLevel)
            {
                SetPlayerLevel(level);
            }
            // Out-of-range values are corrected when the box loses focus.
        }

        private void PlayerLevelTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            string text = PlayerLevelTextBox.Text.Trim();
            if (text.Length > 0 && int.TryParse(text, out int level))
            {
                SetPlayerLevel(Math.Clamp(level, SettingsStore.MinPlayerLevel, SettingsStore.MaxPlayerLevel));
            }
            ShowPlayerLevel();
        }

        private void PlayerLevelTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !e.Text.All(char.IsDigit);
        }

        private void PlayerLevelTextBox_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (!(e.DataObject.GetData(typeof(string)) is string pasted) || !pasted.Trim().All(char.IsDigit))
            {
                e.CancelCommand();
            }
        }

        private void PlayerLevelTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Up/Down arrows step the level; Enter confirms.
            int current = _settings.GetPlayerLevel(_gameMode.Id) ?? 0;
            int? next = e.Key switch
            {
                Key.Up => Math.Min(current + 1, SettingsStore.MaxPlayerLevel),
                Key.Down => Math.Max(current - 1, SettingsStore.MinPlayerLevel),
                _ => null
            };

            if (next is int level)
            {
                SetPlayerLevel(level);
                ShowPlayerLevel();
                PlayerLevelTextBox.CaretIndex = PlayerLevelTextBox.Text.Length;
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                PlayerLevelTextBox_LostFocus(sender, e);
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------------
        // Game mode (PvP / PvE)
        // ------------------------------------------------------------------

        private bool _suppressModeEvents;

        private void ShowGameMode()
        {
            _suppressModeEvents = true;
            PvpModeButton.IsChecked = _gameMode == GameMode.Pvp;
            PveModeButton.IsChecked = _gameMode == GameMode.Pve;
            _suppressModeEvents = false;
        }

        private void SetModeControlsEnabled(bool enabled)
        {
            PvpModeButton.IsEnabled = enabled;
            PveModeButton.IsEnabled = enabled;
            ImportButton.IsEnabled = enabled;
        }

        private async void GameModeButton_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppressModeEvents) return;

            GameMode mode = ReferenceEquals(sender, PveModeButton) ? GameMode.Pve : GameMode.Pvp;
            await SwitchGameModeAsync(mode);
        }

        /// <summary>Shows the tasks and progress of another mode. Each mode keeps its own files.</summary>
        private async Task SwitchGameModeAsync(GameMode mode)
        {
            if (mode == _gameMode) return;
            if (_isRefreshing)
            {
                ShowGameMode(); // Buttons are disabled during a refresh; this is only a safety net.
                return;
            }

            _gameMode = mode;
            _settings.Settings.GameMode = mode.Id;
            _settings.Save();

            _repository = new TaskRepository(AppInfo.DataFolder, mode);
            _storyRepository = new StoryRepository(AppInfo.DataFolder, mode);
            ShowPlayerLevel();
            await LoadGameModeDataAsync($"Switched to {mode.Label}.");
        }

        // ------------------------------------------------------------------
        // Export / import
        // ------------------------------------------------------------------

        private void ExportButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = $"Export {_gameMode.Label} progress",
                Filter = "EZcape progress (*.json)|*.json|All files (*.*)|*.*",
                DefaultExt = ".json",
                FileName = $"EZcape-progress-{_gameMode.Id}-{DateTime.Now:yyyy-MM-dd}.json"
            };
            if (dialog.ShowDialog(this) != true) return;

            try
            {
                var storyIds = _storyRepository.GetAllCompletedIds();
                ProgressTransfer.Export(dialog.FileName, _gameMode, _repository.GetCompletedIds(), storyIds);
                int storySteps = storyIds.Values.Sum(ids => ids.Count);
                string storyNote = storySteps > 0 ? $" and {storySteps} main story steps" : "";
                StatusTextBlock.Text = $"Exported {_repository.CompletedCount} completed {_gameMode.Label} tasks{storyNote} to {Path.GetFileName(dialog.FileName)}.";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"The progress could not be exported.\n\nError: {ex.Message}", "Export Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ImportButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"Import {_gameMode.Label} progress",
                Filter = "EZcape progress (*.json)|*.json|All files (*.*)|*.*",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true) return;

            ImportedProgress? imported = ProgressTransfer.TryRead(dialog.FileName, out string error);
            if (imported == null)
            {
                MessageBox.Show(this, $"This file cannot be imported.\n\n{error}", "Import Error",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Tell the user exactly what will be replaced before doing it.
            var knownIds = new HashSet<string>(_allTasks?.Select(t => t.Id) ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            int importedCount = imported.CompletedTaskIds.Count;
            int unknownCount = knownIds.Count > 0 ? imported.CompletedTaskIds.Count(id => !knownIds.Contains(id)) : 0;

            if (knownIds.Count > 0 && importedCount > 0 && unknownCount == importedCount)
            {
                MessageBox.Show(this,
                    $"None of the {importedCount} completed tasks in this file match the current {_gameMode.Label} task list. Nothing was imported.",
                    "Import Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string message = $"Import {importedCount} completed tasks into your {_gameMode.Label} progress?\n\n" +
                             $"This replaces your current {_gameMode.Label} progress ({_repository.CompletedCount} completed tasks).";
            if (imported.GameMode != null && imported.GameMode != _gameMode)
            {
                message += $"\n\nWarning: this file was exported from {imported.GameMode.Label}, not {_gameMode.Label}.";
            }
            if (imported.IsLegacyFile)
            {
                message += "\n\nThis file comes from EZcape 1.0.";
            }
            if (imported.ExportedAtUtc is DateTime exportedAt)
            {
                message += $"\n\nExported on {exportedAt.ToLocalTime():g}.";
            }
            if (unknownCount > 0)
            {
                message += $"\n\n{unknownCount} of these tasks are not in the current task list. They will be kept but not shown.";
            }
            int importedStorySteps = imported.StoryCompletedIds?.Values.Sum(ids => ids.Count) ?? 0;
            if (imported.StoryCompletedIds != null)
            {
                message += $"\n\nThe file also holds main story progress ({importedStorySteps} steps): it replaces your current {_gameMode.Label} main story progress.";
            }

            if (MessageBox.Show(this, message, "Confirm Import", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                string? backupPath = _repository.BackupProgressFile();
                _repository.ReplaceProgress(imported.CompletedTaskIds);
                _repository.SaveProgress();

                if (imported.StoryCompletedIds != null)
                {
                    // Sources missing from the file keep their progress.
                    _storyRepository.BackupProgressFile();
                    var storyIds = _storyRepository.GetAllCompletedIds();
                    foreach (var (source, ids) in imported.StoryCompletedIds) storyIds[source] = ids;
                    _storyRepository.ReplaceProgress(storyIds);
                    _storyRepository.SaveProgress();
                    StoryPanel.ReloadProgress();
                    UpdateStoryProgress();
                }

                if (_allTasks != null) _repository.ApplyProgress(_allTasks);
                UpdateAvailability();
                UpdateProgress();
                ApplyFilters();

                string backupNote = backupPath != null ? $" Previous progress saved as {Path.GetFileName(backupPath)}." : "";
                SetStatus($"Imported {importedCount} completed {_gameMode.Label} tasks.{backupNote}");
            }
            catch (Exception ex)
            {
                // Reload what is on disk so the screen matches the saved state.
                _repository.LoadProgress();
                _storyRepository.LoadProgress();
                StoryPanel.ReloadProgress();
                UpdateStoryProgress();
                if (_allTasks != null) _repository.ApplyProgress(_allTasks);
                UpdateAvailability();
                UpdateProgress();
                ApplyFilters();

                MessageBox.Show(this, $"The progress could not be imported.\n\nError: {ex.Message}", "Import Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ------------------------------------------------------------------
        // Progress
        // ------------------------------------------------------------------

        private void UpdateProgress()
        {
            IReadOnlyList<TaskItem> tasks = _allTasks ?? new List<TaskItem>();

            // Overall
            int totalCount = tasks.Count;
            int completedCount = tasks.Count(t => t.IsCompleted);
            double overallPercentage = Percent(completedCount, totalCount);
            ProgressPercentageRun.Text = overallPercentage.ToString("F0");
            CompletionProgressBar.Value = overallPercentage;
            ProgressTextBlock.Text = $"{completedCount} of {totalCount} tasks";

            // Kappa
            int totalKappa = tasks.Count(t => t.KappaRequired);
            int completedKappa = tasks.Count(t => t.KappaRequired && t.IsCompleted);
            KappaProgressTextBlock.Text = $"{completedKappa}/{totalKappa}";
            KappaCompletionProgressBar.Value = Percent(completedKappa, totalKappa);

            // Lightkeeper
            int totalLightkeeper = tasks.Count(t => t.LightkeeperRequired);
            int completedLightkeeper = tasks.Count(t => t.LightkeeperRequired && t.IsCompleted);
            LightkeeperProgressTextBlock.Text = $"{completedLightkeeper}/{totalLightkeeper}";
            LightkeeperCompletionProgressBar.Value = Percent(completedLightkeeper, totalLightkeeper);
        }

        private static double Percent(int part, int total) => total > 0 ? (double)part / total * 100 : 0;

        private bool TrySaveProgress()
        {
            try
            {
                _repository.SaveProgress();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to save progress.\n\nError: {ex.Message}", "Save Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        /// <summary>
        /// A task was ticked or unticked (mouse, keyboard or screen reader). Checked/Unchecked are
        /// used rather than Click, which UI Automation does not raise.
        /// </summary>
        private void TaskCheckBox_Toggled(object sender, RoutedEventArgs e)
        {
            if (sender is not CheckBox checkBox || checkBox.DataContext is not TaskItem task) return;

            // Also raised when the box follows a change made by code (progress loaded, the other
            // box of the same task...): nothing to do when the saved progress already agrees.
            bool done = checkBox.IsChecked == true;
            task.IsCompleted = done;
            if (_repository.IsCompleted(task.Id) == done) return;

            _repository.SetCompleted(task.Id, done);
            TrySaveProgress();
            UpdateAvailability();
            UpdateProgress();

            // Cells are added or removed in place (e.g. tasks unlocked by this one), so the
            // scroll position is kept. The details panel stays on its task even if it is filtered out.
            ApplyFilters();
        }

        private void ResetProgressButton_Click(object sender, RoutedEventArgs e)
        {
            if (IsStoryTabSelected)
            {
                ResetStoryProgress();
                return;
            }

            MessageBoxResult result = MessageBox.Show(
                $"Are you sure you want to reset all {_gameMode.Label} task progress? This action cannot be undone.\n\n" +
                "Tip: use \"Export\" first to keep a copy.",
                "Confirm Reset",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Yes)
            {
                _repository.ClearProgress();
                if (_allTasks != null)
                {
                    _repository.ApplyProgress(_allTasks);
                }

                TrySaveProgress();
                UpdateAvailability();
                UpdateProgress();
                ApplyFilters();

                StatusTextBlock.Text = $"All {_gameMode.Label} task progress has been reset.";
            }
        }

        // ------------------------------------------------------------------
        // Filters
        // ------------------------------------------------------------------

        private void PopulateFilterComboBoxes()
        {
            if (_allTasks == null) return;

            // Keep the current selections when the task list is refreshed.
            string? selectedTrader = TraderFilterComboBox.SelectedIndex > 0 ? TraderFilterComboBox.SelectedItem as string : null;
            string? selectedMap = MapFilterComboBox.SelectedIndex > 0 ? MapFilterComboBox.SelectedItem as string : null;

            _suppressFilterEvents = true;
            try
            {
                var traders = _allTasks.Select(t => t.Trader.Name).Distinct().OrderBy(name => name).ToList();
                traders.Insert(0, AllTradersLabel);
                TraderFilterComboBox.ItemsSource = traders;
                TraderFilterComboBox.SelectedIndex = selectedTrader != null ? Math.Max(0, traders.IndexOf(selectedTrader)) : 0;

                var maps = _allTasks.Where(t => t.Map != null).Select(t => t.Map!.Name).Distinct().OrderBy(name => name).ToList();
                maps.Insert(0, AllMapsLabel);
                MapFilterComboBox.ItemsSource = maps;
                MapFilterComboBox.SelectedIndex = selectedMap != null ? Math.Max(0, maps.IndexOf(selectedMap)) : 0;
            }
            finally
            {
                _suppressFilterEvents = false;
            }
        }

        /// <summary>Returns a predicate matching the current filter controls.</summary>
        private Func<TaskItem, bool> BuildFilter()
        {
            string nameFilter = TaskNameFilterTextBox.Text;
            string? traderFilter = TraderFilterComboBox.SelectedIndex > 0 ? TraderFilterComboBox.SelectedItem?.ToString() : null;
            string? mapFilter = MapFilterComboBox.SelectedIndex > 0 ? MapFilterComboBox.SelectedItem?.ToString() : null;
            bool kappaOnly = KappaFilterCheckBox.IsChecked == true;
            bool lightkeeperOnly = LightkeeperFilterCheckBox.IsChecked == true;
            bool showCompleted = ShowCompletedCheckBox.IsChecked == true;
            bool availableOnly = AvailableNowCheckBox.IsChecked == true;

            return t =>
                (string.IsNullOrWhiteSpace(nameFilter) || t.Name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                && (traderFilter == null || t.Trader.Name == traderFilter)
                && (mapFilter == null || (t.Map != null && t.Map.Name == mapFilter))
                && (!kappaOnly || t.KappaRequired)
                && (!lightkeeperOnly || t.LightkeeperRequired)
                && (showCompleted || !t.IsCompleted)
                && (!availableOnly || (!t.IsCompleted && !t.IsLocked));
        }

        private void ApplyFilters()
        {
            if (_allTasks == null) return;

            var filter = BuildFilter();
            SyncDisplayedTasks(_allTasks.Where(filter).ToList());
            TasksTab.Header = $"TASKS · {_allTasks.Count}";
            TasksEmptyText.Visibility = _displayedTasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SetStatus();
        }

        /// <summary>
        /// Makes _displayedTasks equal to <paramref name="desired"/> with minimal changes,
        /// so rows that stay visible keep their containers (and the scroll position holds).
        /// Both lists follow the order of _allTasks.
        /// </summary>
        private void SyncDisplayedTasks(List<TaskItem> desired)
        {
            var desiredSet = new HashSet<TaskItem>(desired);
            for (int i = _displayedTasks.Count - 1; i >= 0; i--)
            {
                if (!desiredSet.Contains(_displayedTasks[i]))
                {
                    _displayedTasks.RemoveAt(i);
                }
            }

            // _displayedTasks is now an ordered subsequence of desired: insert what is missing.
            for (int i = 0; i < desired.Count; i++)
            {
                if (i >= _displayedTasks.Count || !ReferenceEquals(_displayedTasks[i], desired[i]))
                {
                    _displayedTasks.Insert(i, desired[i]);
                }
            }
        }

        private void SetStatus(string? prefix = null)
        {
            string counts = _allTasks == null
                ? ""
                : $"Showing {_displayedTasks.Count} of {_allTasks.Count}";
            StatusTextBlock.Text = JoinStatus(prefix, counts);
        }

        private static string JoinStatus(string? first, string? second) =>
            string.Join(" ", new[] { first, second }.Where(s => !string.IsNullOrWhiteSpace(s)));

        private void Filter_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressFilterEvents) return;
            ApplyFilters();
        }

        private void TaskNameFilter_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilters();

        // ------------------------------------------------------------------
        // Task details panel
        // ------------------------------------------------------------------

        private TaskItem? _detailTask;

        private void ShowDetails(TaskItem? task)
        {
            _detailTask = task;
            DetailPanel.DataContext = task;
            DetailPanel.Visibility = task != null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void TaskGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Selection is also cleared when the selected cell is filtered out (e.g. just completed):
            // the panel then stays open on that task.
            if (TaskGrid.SelectedItem is TaskItem task) ShowDetails(task);
        }

        private void CloseDetailsButton_Click(object sender, RoutedEventArgs e) => CloseDetails();

        private void CloseDetails()
        {
            TaskGrid.SelectedItem = null;
            ShowDetails(null);
        }

        private void WikiButton_Click(object sender, RoutedEventArgs e)
        {
            // Only open web links coming from the task data.
            if (_detailTask?.WikiLink is string link
                && Uri.TryCreate(link, UriKind.Absolute, out Uri? uri)
                && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && IsStoryTabSelected)
            {
                // Esc leaves a chapter's dossier.
                if (StoryPanel.HandleEscape()) e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && DetailPanel.Visibility == Visibility.Visible
                && !(Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }))
            {
                CloseDetails();
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------------
        // Main story
        // ------------------------------------------------------------------

        /// <summary>Loads the story progress of the current mode, and the wiki cache.</summary>
        private void LoadStoryProgress()
        {
            string? warning = _storyRepository.LoadProgress();
            if (warning != null)
            {
                MessageBox.Show(this, warning, "Story Progress File Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            _storyRepository.LoadFandomCache();
        }

        /// <summary>
        /// Shows the official chapters from tarkov.dev when the task data has them,
        /// otherwise the chapters read from the Fandom wiki.
        /// </summary>
        private void ShowStory()
        {
            StoryData? official = _repository.Cache?.Story;
            StoryData? data = official is { Chapters.Count: > 0 } ? official : _storyRepository.FandomData;

            if (data != null && (!ReferenceEquals(data, _storyData) || !ReferenceEquals(_storyRepository, _storyDataRepository)))
            {
                StoryPanel.SetData(data, _storyRepository, StorySpoilerShieldCheckBox.IsChecked == true);
                _storyDataRepository = _storyRepository;
            }
            _storyData = data;
            if (data == null && _isRefreshingStory)
            {
                StoryPanel.ShowLoading("Reading the story chapters from the Escape from Tarkov Fandom wiki...");
            }
            UpdateStoryProgress();
            UpdateStorySourceText();
        }

        /// <summary>
        /// Downloads the story chapters from the wiki: when the saved copy is older than a week,
        /// or on request. Not needed once tarkov.dev publishes them with the task list.
        /// </summary>
        private async Task RefreshStoryAsync(bool force)
        {
            if (_isRefreshingStory) return;
            bool official = _repository.Cache?.Story is { Chapters.Count: > 0 };
            if (official)
            {
                if (force) await RefreshTasksAsync();
                return;
            }
            if (!force && !_storyRepository.IsFandomCacheStale) return;

            _isRefreshingStory = true;
            RefreshStoryButton.IsEnabled = false;
            RefreshStoryText.Text = "Refreshing...";
            if (_storyData == null) StoryPanel.ShowLoading("Reading the story chapters from the Escape from Tarkov Fandom wiki...");

            try
            {
                StoryData data = await FandomStoryClient.FetchAsync();
                // The wiki cache is shared by both modes: whichever repository is current saves it.
                _storyRepository.SaveFandomData(data);
                ShowStory();
                if (force || IsStoryTabSelected) StoryPanel.PlayEntrance();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Story refresh failed: {ex}");
                if (_storyData == null)
                {
                    StoryPanel.ShowError($"Could not reach the Escape from Tarkov Fandom wiki. Check your connection, then try again.\n\nError: {ex.Message}");
                }
                else if (force)
                {
                    MessageBox.Show(this, $"Could not reach the Fandom wiki. The saved story data is still shown.\n\nError: {ex.Message}",
                        "Connection Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            finally
            {
                _isRefreshingStory = false;
                RefreshStoryButton.IsEnabled = true;
                RefreshStoryText.Text = "Refresh story intel";
                UpdateStorySourceText();
            }
        }

        private void UpdateStoryProgress()
        {
            var chapters = _storyData?.Chapters;
            if (chapters == null || chapters.Count == 0)
            {
                StoryProgressTextBlock.Text = "—";
                StoryCompletionProgressBar.Value = 0;
                StoryTab.Header = "MAIN STORY";
                return;
            }

            int closed = chapters.Count(c => c.IsComplete);
            StoryProgressTextBlock.Text = $"{closed}/{chapters.Count}";
            StoryCompletionProgressBar.Value = chapters.Average(c => c.ProgressPercent);
            StoryTab.Header = $"MAIN STORY · {closed}/{chapters.Count}";
        }

        private void UpdateStorySourceText()
        {
            if (_storyData == null)
            {
                StorySourceTextBlock.Text = _isRefreshingStory ? "Downloading..." : "No story data yet";
                StorySourceAgeTextBlock.Text = "";
                return;
            }

            bool official = _storyData.Source == StorySources.TarkovDev;
            StorySourceTextBlock.Text = official ? "tarkov.dev (official data)" : "Fandom wiki (unofficial, waiting for tarkov.dev)";
            StorySourceAgeTextBlock.Text = _storyData.FetchedAtUtc is DateTime fetched
                ? $"Downloaded {FormatAge(DateTime.UtcNow - fetched)}"
                : "";
            RefreshStoryButton.ToolTip = official
                ? "Story chapters come with the task list: this refreshes the tasks"
                : "Download the story chapters again from the Fandom wiki (done automatically once a week)";
        }

        private void ResetStoryProgress()
        {
            if (_storyData == null) return;
            MessageBoxResult result = MessageBox.Show(this,
                $"Are you sure you want to reset all {_gameMode.Label} main story progress? This action cannot be undone.\n\n" +
                "Tip: use \"Export\" first to keep a copy.",
                "Confirm Reset", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;

            _storyRepository.ClearProgress(_storyData.Source);
            try
            {
                _storyRepository.SaveProgress();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to save progress.\n\nError: {ex.Message}", "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            StoryPanel.ReloadProgress();
            UpdateStoryProgress();
        }

        private void StorySpoilerShieldCheckBox_Toggled(object sender, RoutedEventArgs e)
        {
            bool shield = StorySpoilerShieldCheckBox.IsChecked == true;
            if (shield == _settings.Settings.StorySpoilerShield) return; // Set from code at startup
            _settings.Settings.StorySpoilerShield = shield;
            _settings.Save();
            StoryPanel.SpoilerShield = shield;
        }

        private async void RefreshStoryButton_Click(object sender, RoutedEventArgs e)
        {
            await RefreshStoryAsync(force: true);
        }

        private void StoryProgressCell_Click(object sender, RoutedEventArgs e)
        {
            MainTabControl.SelectedItem = StoryTab;
        }

        // ------------------------------------------------------------------
        // Tabs
        // ------------------------------------------------------------------

        private void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // SelectionChanged also bubbles up from the lists and combo boxes inside the tabs.
            if (!ReferenceEquals(e.OriginalSource, MainTabControl)) return;

            bool itemsTab = ReferenceEquals(MainTabControl.SelectedItem, ItemsTab);
            bool storyTab = IsStoryTabSelected;
            bool tasksTab = !itemsTab && !storyTab;
            TaskFiltersPanel.Visibility = tasksTab ? Visibility.Visible : Visibility.Collapsed;
            ItemFiltersPanel.Visibility = itemsTab ? Visibility.Visible : Visibility.Collapsed;
            StoryFiltersPanel.Visibility = storyTab ? Visibility.Visible : Visibility.Collapsed;
            StatusTextBlock.Visibility = tasksTab ? Visibility.Visible : Visibility.Collapsed;
            ItemsSummaryTextBlock.Visibility = itemsTab ? Visibility.Visible : Visibility.Collapsed;
            ResetProgressButton.Content = storyTab ? "Reset story progress" : "Reset progress";
            ResetProgressButton.ToolTip = storyTab
                ? "Clear every completed main story step of the current mode"
                : "Clear every completed task of the current mode";

            if (!tasksTab) ShowDetails(null);
            else if (TaskGrid.SelectedItem is TaskItem task) ShowDetails(task);

            if (storyTab)
            {
                if (!_settings.Settings.StoryTabSeen)
                {
                    _settings.Settings.StoryTabSeen = true;
                    _settings.Save();
                    StoryTab.Tag = false;
                }
                StoryPanel.PlayEntrance();
            }
        }

        private bool IsStoryTabSelected => ReferenceEquals(MainTabControl.SelectedItem, StoryTab);

        // ------------------------------------------------------------------
        // Custom title bar (dragging, snapping and resizing come from WindowChrome)
        // ------------------------------------------------------------------

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            bool maximized = WindowState == WindowState.Maximized;

            // A maximized borderless window overhangs the screen by its resize frame: pad it back in.
            Thickness frame = SystemParameters.WindowResizeBorderThickness;
            RootBorder.Margin = maximized ? new Thickness(frame.Left + 4, frame.Top + 4, frame.Right + 4, frame.Bottom + 4) : new Thickness(0);
            RootBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);

            MaximizeIcon.Data = Geometry.Parse(maximized
                ? "M2.5,0.5 H9.5 V7.5 M0.5,2.5 H7.5 V9.5 H0.5 Z"
                : "M0.5,0.5 H9.5 V9.5 H0.5 Z");
            MaximizeRestoreButton.ToolTip = maximized ? "Restore" : "Maximize";
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            SystemCommands.MinimizeWindow(this);
        }

        private void MaximizeRestoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            SystemCommands.CloseWindow(this);
        }
    }
}
