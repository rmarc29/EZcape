using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;

namespace EZcape.Services
{
    /// <summary>
    /// Application-wide constants and shared resources.
    /// </summary>
    public static class AppInfo
    {
        public const string RepositoryUrl = "https://github.com/rmarc29/EZcape";

        public static Version Version { get; } =
            Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0, 0);

        public static string VersionString => $"{Version.Major}.{Version.Minor}.{Math.Max(Version.Build, 0)}";

        public static string UserAgent => $"EZcape/{VersionString} (+{RepositoryUrl})";

        /// <summary>%APPDATA%\EZcape, created on first access.</summary>
        public static string DataFolder { get; } = CreateDataFolder();

        /// <summary>Single HttpClient for the whole app (avoids socket exhaustion).</summary>
        public static HttpClient Http { get; } = CreateHttpClient();

        private static string CreateDataFolder()
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EZcape");
            Directory.CreateDirectory(folder);
            return folder;
        }

        private static HttpClient CreateHttpClient()
        {
            var handler = new HttpClientHandler
            {
                // json.tarkov.dev serves large files; gzip/brotli cuts them by about 10x.
                AutomaticDecompression = DecompressionMethods.All
            };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            return client;
        }
    }
}
