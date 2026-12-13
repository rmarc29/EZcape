using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using EZcape.Services;

namespace EZcape
{
    public partial class App : Application
    {
        private const int MaxNotesLength = 1500;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // Runs in the background so it never delays startup.
            _ = CheckForUpdatesAsync();
        }

        private async Task CheckForUpdatesAsync()
        {
            ReleaseInfo? release = await UpdateChecker.GetNewerReleaseAsync();
            if (release == null) return;

            // The continuation runs on the UI thread.
            string notes = release.Notes;
            if (notes.Length > MaxNotesLength)
            {
                notes = notes.Substring(0, MaxNotesLength).TrimEnd() + "\n[...]";
            }

            string message =
                $"A new version of EZcape ({release.TagName}) is available! Your current version is {AppInfo.VersionString}.";
            if (!string.IsNullOrWhiteSpace(notes))
            {
                message += $"\n\nWhat's new:\n{notes}";
            }
            message += "\n\nWould you like to open the download page?";

            MessageBoxResult result = MainWindow is { IsVisible: true } owner
                ? MessageBox.Show(owner, message, "Update Available!", MessageBoxButton.YesNo, MessageBoxImage.Information)
                : MessageBox.Show(message, "Update Available!", MessageBoxButton.YesNo, MessageBoxImage.Information);

            if (result == MessageBoxResult.Yes)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(release.HtmlUrl) { UseShellExecute = true });
                }
                catch (System.Exception ex)
                {
                    Debug.WriteLine($"Could not open the release page: {ex.Message}");
                }
            }
        }
    }
}
