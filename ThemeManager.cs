// ThemeManager.cs
using System;
using System.Linq;
using System.Windows;

namespace EZcape
{
    public static class ThemeManager
    {
        public static void SetTheme(string themeName)
        {
            // Construct the URI for the theme's ResourceDictionary file.
            // IMPORTANT: Replace "EZcape" with your actual project name if it's different.
            var themeUri = new Uri($"Themes/{themeName}.xaml", UriKind.Relative);

            // Find the color theme dictionary (Light or Dark). Themes/Controls.xaml holds the
            // control styles shared by both themes and must stay in place.
            var existingTheme = Application.Current.Resources.MergedDictionaries
                                  .FirstOrDefault(d => d.Source != null && IsColorTheme(d.Source.OriginalString));

            if (existingTheme != null)
            {
                // If a theme is already loaded, just update its source.
                existingTheme.Source = themeUri;
            }
            else
            {
                // If no theme is loaded, add the new one first so the control styles can use it.
                Application.Current.Resources.MergedDictionaries.Insert(0, new ResourceDictionary() { Source = themeUri });
            }
        }

        private static bool IsColorTheme(string source) =>
            source.EndsWith("Themes/Light.xaml", StringComparison.OrdinalIgnoreCase)
            || source.EndsWith("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase);
    }
}