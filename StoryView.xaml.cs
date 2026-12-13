using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using EZcape.Services;

namespace EZcape
{
    /// <summary>
    /// The "Main story" tab: chapters shown as case files, each opening on a dossier
    /// with its briefing, an objectives timeline, decisions, rewards and guide notes.
    /// </summary>
    public partial class StoryView : UserControl
    {
        private static readonly SolidColorBrush NeutralChipBrush = Freeze(Color.FromRgb(0x5A, 0x66, 0x60));
        private static readonly SolidColorBrush NeutralChipTextBrush = Freeze(Color.FromRgb(0xAE, 0xB8, 0xB2));
        private static readonly SolidColorBrush ActiveChipBrush = Freeze(Color.FromRgb(0xE8, 0xA3, 0x3D));
        private static readonly SolidColorBrush ClosedChipBrush = Freeze(Color.FromRgb(0x7F, 0xBF, 0x8A));

        private StoryData? _data;
        private StoryRepository? _repository;
        private StoryChapter? _openChapter;
        private bool _spoilerShield = true;
        private bool _transitioning;
        private bool _syncing; // True while code (not the player) changes step states

        /// <summary>Parent of each sub-objective, to keep parents and children in step.</summary>
        private readonly Dictionary<StoryStep, StoryStep> _parents = new Dictionary<StoryStep, StoryStep>();

        /// <summary>Chapters whose briefing was already typed out this session.</summary>
        private readonly HashSet<string> _briefed = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Raised after the player ticks or unticks a step (progress already saved).</summary>
        public event EventHandler? ProgressChanged;

        /// <summary>Raised by the "Try again" button of the error state.</summary>
        public event EventHandler? RefreshRequested;

        public StoryView()
        {
            InitializeComponent();
        }

        public StoryData? Data => _data;

        public bool IsDossierOpen => _openChapter != null;

        /// <summary>Hides the steps the player has not reached yet.</summary>
        public bool SpoilerShield
        {
            get => _spoilerShield;
            set
            {
                if (_spoilerShield == value) return;
                _spoilerShield = value;
                if (_data == null) return;
                StoryProgress.Update(_data, _spoilerShield);
                UpdateDossierChrome();
            }
        }

        // ------------------------------------------------------------------
        // Data and states
        // ------------------------------------------------------------------

        /// <summary>Shows the chapters of a source, with the player's progress applied.</summary>
        public void SetData(StoryData data, StoryRepository repository, bool spoilerShield)
        {
            string? openId = _openChapter?.Id;
            _data = data;
            _repository = repository;
            _spoilerShield = spoilerShield;

            _parents.Clear();
            foreach (var step in data.Chapters.SelectMany(c => c.Groups).SelectMany(g => g.Steps))
            {
                foreach (var child in step.Children) _parents[child] = step;
            }

            _syncing = true;
            try { repository.ApplyProgress(data); } finally { _syncing = false; }
            StoryProgress.Update(data, spoilerShield);

            ChapterList.ItemsSource = data.Chapters;
            EndingList.ItemsSource = data.Endings;
            EndingsSection.Visibility = data.Endings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateSourceNotice();
            UpdateSummary();
            StopSpinner();
            StatusPanel.Visibility = Visibility.Collapsed;

            // After a refresh, stay on the chapter that was open.
            var reopen = openId == null ? null : data.Chapters.FirstOrDefault(c => c.Id == openId);
            if (reopen != null)
            {
                ShowChapter(reopen, animate: false);
            }
            else
            {
                _openChapter = null;
                DossierView.Visibility = Visibility.Collapsed;
                DossierView.DataContext = null;
                CaseFilesView.Visibility = Visibility.Visible;
            }
        }

        /// <summary>Recomputes progress after the stored progress changed (import, reset, mode switch).</summary>
        public void ReloadProgress()
        {
            if (_data == null || _repository == null) return;
            _syncing = true;
            try { _repository.ApplyProgress(_data); } finally { _syncing = false; }
            StoryProgress.Update(_data, _spoilerShield);
            UpdateSummary();
            UpdateDossierChrome();
        }

        public void ShowLoading(string text)
        {
            if (_data != null) return; // Keep showing the chapters during a background refresh.
            CaseFilesView.Visibility = Visibility.Collapsed;
            DossierView.Visibility = Visibility.Collapsed;
            StatusPanel.Visibility = Visibility.Visible;
            StatusSpinner.Visibility = Visibility.Visible;
            RetryButton.Visibility = Visibility.Collapsed;
            StatusTitle.Text = "DECRYPTING INTEL";
            StatusText.Text = text;
            StartSpinner();
        }

        public void ShowError(string message)
        {
            if (_data != null) return;
            CaseFilesView.Visibility = Visibility.Collapsed;
            DossierView.Visibility = Visibility.Collapsed;
            SourceNotice.Visibility = Visibility.Collapsed;
            StatusPanel.Visibility = Visibility.Visible;
            StatusSpinner.Visibility = Visibility.Collapsed;
            RetryButton.Visibility = Visibility.Visible;
            StatusTitle.Text = "TRANSMISSION LOST";
            StatusText.Text = message;
            StopSpinner();
        }

        private void StartSpinner()
        {
            var spin = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever };
            StatusSpinnerRotation.BeginAnimation(RotateTransform.AngleProperty, spin);
        }

        private void StopSpinner() => StatusSpinnerRotation.BeginAnimation(RotateTransform.AngleProperty, null);

        private void UpdateSourceNotice()
        {
            if (_data == null) return;
            SourceNotice.Visibility = Visibility.Visible;
            string modeNote = "Story progress is saved separately for PvP and PvE.";
            if (_data.Source == StorySources.TarkovDev)
            {
                SourceTitle.Text = "OFFICIAL DATA · TARKOV.DEV";
                SourceText.Text = $"Story chapters from tarkov.dev, updated with the task list. {modeNote}";
                SourceLinkText.Text = "Open tarkov.dev";
                SourceNotice.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
                SourceNotice.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
                SourceDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AvailableBrush");
            }
            else
            {
                string date = _data.FetchedAtUtc is DateTime fetched ? $" Wiki data from {fetched.ToLocalTime():d MMM yyyy}." : "";
                SourceTitle.Text = "UNOFFICIAL INTEL · FANDOM WIKI";
                SourceText.Text =
                    "tarkov.dev does not publish the main story yet. EZcape will use it as soon as it does " +
                    "(story progress will then start over, as the two sources do not name steps the same way). " +
                    "Until then, this tab is built from the Escape from Tarkov Fandom wiki: community content under CC BY-SA, " +
                    $"which may be incomplete or differ from the game.{date} {modeNote}";
                SourceLinkText.Text = "Open the wiki";
                SourceNotice.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
                SourceNotice.SetResourceReference(Border.BorderBrushProperty, "LockedBorderBrush");
                SourceDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
            }
        }

        private void UpdateSummary()
        {
            if (_data == null) return;
            int closed = _data.Chapters.Count(c => c.IsComplete);
            int active = _data.Chapters.Count(c => c.IsInProgress);
            CaseFilesSummary.Text = $"{closed} of {_data.Chapters.Count} closed · {active} active";
        }

        // ------------------------------------------------------------------
        // Motion
        // ------------------------------------------------------------------

        /// <summary>Deals the case files in, one after the other.</summary>
        public void PlayEntrance()
        {
            if (_data == null || _openChapter != null || !Motion.Enabled) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                for (int i = 0; i < _data.Chapters.Count; i++)
                {
                    if (ChapterList.ItemContainerGenerator.ContainerFromIndex(i) is UIElement card)
                    {
                        Motion.SlideIn(card, 0, 26, 380, 40 + i * 45);
                    }
                }
                int offset = _data.Chapters.Count * 45;
                for (int i = 0; i < _data.Endings.Count; i++)
                {
                    if (EndingList.ItemContainerGenerator.ContainerFromIndex(i) is UIElement card)
                    {
                        Motion.SlideIn(card, 0, 20, 360, 120 + offset + i * 60);
                    }
                }
            }));
        }

        private void ShowChapter(StoryChapter chapter, bool animate, int direction = 0)
        {
            _openChapter = chapter;
            DossierView.DataContext = chapter;
            Motion.SetDecodeText(HeroTitle, null);
            Motion.SetDecodeText(HeroTitle, chapter.Name);

            Motion.SetTypewriterText(BriefingText, null);
            if (animate && _briefed.Add(chapter.Id))
            {
                Motion.SetTypewriterText(BriefingText, chapter.Description);
            }
            else
            {
                BriefingText.Text = chapter.Description ?? "";
            }

            AttributionText.Text = _data?.Source == StorySources.Fandom
                ? $"Source: \"{chapter.Name}\" on the Escape from Tarkov Fandom wiki, community content under CC BY-SA. Unofficial: check the game when in doubt."
                : "Source: tarkov.dev.";

            CaseClosedStamp.Visibility = chapter.IsComplete ? Visibility.Visible : Visibility.Collapsed;
            UpdateDossierChrome();
            DossierScroll.ScrollToTop();
            Motion.Drift(HeroImage);

            if (!animate)
            {
                CaseFilesView.Visibility = Visibility.Collapsed;
                DossierView.Visibility = Visibility.Visible;
                return;
            }

            if (direction != 0)
            {
                // Previous / next file: the page slides in from the side it comes from.
                Motion.SlideIn(DossierContent, direction * 70, 0, 340);
                Motion.SlideIn(HeroNumber, direction * 160, 0, 700, 60);
                return;
            }

            _transitioning = true;
            Motion.SlideOut(CaseFilesView, -40, 0, 200, () =>
            {
                Motion.SlideIn(DossierView, 60, 0, 360);
                // Sections follow one another, like papers laid on a desk.
                Motion.SlideIn(Hero, 0, 18, 380, 60);
                Motion.SlideIn(HeroNumber, 160, 0, 900, 140);
                if (chapter.HasDescription) Motion.SlideIn(BriefingCard, 0, 18, 380, 140);
                Motion.SlideIn(ObjectivesCard, 0, 22, 400, 220);
                Motion.SlideIn(SideColumn, 30, 0, 400, 300);
                if (chapter.HasFieldNotes) Motion.SlideIn(NotesCard, 0, 18, 380, 380);
                _transitioning = false;
            });
        }

        /// <summary>Back to the case files.</summary>
        public void CloseDossier()
        {
            if (_openChapter == null || _transitioning) return;
            var closing = _openChapter;
            _openChapter = null;
            _transitioning = true;
            Motion.StopDrift(HeroImage);
            Motion.SlideOut(DossierView, 60, 0, 200, () =>
            {
                Motion.SlideIn(CaseFilesView, -40, 0, 340);
                _transitioning = false;
                // Put the keyboard back on the file that was open.
                int index = _data?.Chapters.IndexOf(closing) ?? -1;
                if (index >= 0 && ChapterList.ItemContainerGenerator.ContainerFromIndex(index) is ContentPresenter presenter
                    && VisualTreeHelper.GetChildrenCount(presenter) > 0 && VisualTreeHelper.GetChild(presenter, 0) is Button button)
                {
                    button.Focus();
                }
            });
        }

        /// <summary>Esc closes the dossier. Returns true when it did.</summary>
        public bool HandleEscape()
        {
            if (_openChapter == null) return false;
            CloseDossier();
            return true;
        }

        /// <summary>State chip, stamp and "Declassify" button of the open dossier.</summary>
        private void UpdateDossierChrome()
        {
            var chapter = _openChapter;
            if (chapter == null) return;

            var (border, text) = chapter.State switch
            {
                StoryChapterState.Complete => (ClosedChipBrush, ClosedChipBrush),
                StoryChapterState.InProgress => (ActiveChipBrush, ActiveChipBrush),
                _ => (NeutralChipBrush, NeutralChipTextBrush)
            };
            HeroStateChip.BorderBrush = border;
            HeroStateText.Foreground = text;

            bool shielded = _spoilerShield && !chapter.IsDeclassified && !chapter.IsComplete;
            DeclassifyButton.Visibility = shielded ? Visibility.Visible : Visibility.Collapsed;
            ShieldHint.Visibility = shielded ? Visibility.Visible : Visibility.Collapsed;
        }

        // ------------------------------------------------------------------
        // Events
        // ------------------------------------------------------------------

        private void Chapter_Click(object sender, RoutedEventArgs e)
        {
            if (_transitioning) return;
            if ((sender as FrameworkElement)?.DataContext is StoryChapter chapter) ShowChapter(chapter, animate: true);
        }

        private void Back_Click(object sender, RoutedEventArgs e) => CloseDossier();

        private void PreviousChapter_Click(object sender, RoutedEventArgs e) => StepChapter(-1);

        private void NextChapter_Click(object sender, RoutedEventArgs e) => StepChapter(1);

        private void StepChapter(int delta)
        {
            if (_data == null || _openChapter == null || _data.Chapters.Count == 0) return;
            int count = _data.Chapters.Count;
            int index = (_data.Chapters.IndexOf(_openChapter) + delta + count) % count;
            ShowChapter(_data.Chapters[index], animate: true, direction: delta);
        }

        /// <summary>
        /// A step was ticked or unticked by the player (mouse, keyboard or screen reader).
        /// Checked/Unchecked are used rather than Click, which UI Automation does not raise.
        /// </summary>
        private void Step_Toggled(object sender, RoutedEventArgs e)
        {
            if (_syncing) return;
            if (sender is not CheckBox checkBox || checkBox.DataContext is not StoryStep step) return;
            if (_data == null || _repository == null) return;

            // The binding may set the box while a row is being built: nothing changed then.
            bool done = checkBox.IsChecked == true;
            step.IsCompleted = done;
            if (_repository.IsCompleted(_data.Source, step.Id) == done) return;

            var chapter = _openChapter;
            bool wasComplete = chapter?.IsComplete ?? false;

            // A step and its sub-objectives go together.
            _syncing = true;
            StoryStep? parent;
            try
            {
                foreach (var child in step.Children) child.IsCompleted = done;
                if (_parents.TryGetValue(step, out parent))
                {
                    if (!done) parent.IsCompleted = false;
                    else if (parent.Children.Where(c => !c.Optional).All(c => c.IsCompleted)) parent.IsCompleted = true;
                }
            }
            finally
            {
                _syncing = false;
            }

            foreach (var changed in new[] { step }.Concat(step.Children).Concat(parent != null ? new[] { parent } : Array.Empty<StoryStep>()))
            {
                _repository.SetCompleted(_data.Source, changed.Id, changed.IsCompleted);
            }

            try
            {
                _repository.SaveProgress();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to save story progress: {ex}");
                MessageBox.Show(Window.GetWindow(this), $"Your story progress could not be saved:\n{ex.Message}", "EZcape",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            StoryProgress.Update(_data, _spoilerShield);
            UpdateSummary();
            UpdateDossierChrome();

            if (checkBox.Template.FindName("Node", checkBox) is UIElement node) Motion.Pulse(node);
            if (chapter != null)
            {
                if (chapter.IsComplete && !wasComplete) Motion.Stamp(CaseClosedStamp, 120);
                else if (!chapter.IsComplete) CaseClosedStamp.Visibility = Visibility.Collapsed;
            }

            ProgressChanged?.Invoke(this, EventArgs.Empty);
        }

        private void Declassify_Click(object sender, RoutedEventArgs e)
        {
            if (_openChapter == null || _data == null) return;
            _openChapter.IsDeclassified = true;
            StoryProgress.Update(_data, _spoilerShield);
            UpdateDossierChrome();
        }

        private void RevealDecision_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is StoryDecision decision) decision.IsRevealed = true;
        }

        private void RevealEnding_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is StoryEnding ending) ending.IsRevealed = true;
        }

        private void SourceLink_Click(object sender, RoutedEventArgs e)
        {
            string? url = _data?.Source == StorySources.TarkovDev ? "https://tarkov.dev/" : _data?.SourceUrl;
            OpenUrl(url ?? FandomStoryClient.PageUrl(FandomStoryClient.ChapterListPage));
        }

        private void ChapterWiki_Click(object sender, RoutedEventArgs e) => OpenUrl(_openChapter?.WikiUrl);

        private void Retry_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(this, EventArgs.Empty);

        private void OpenUrl(string? url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(Window.GetWindow(this), $"Could not open the link:\n{ex.Message}", "EZcape", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static SolidColorBrush Freeze(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
