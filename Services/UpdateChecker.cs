using System;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace EZcape.Services
{
    public class ReleaseInfo
    {
        public Version Version { get; init; } = new Version(0, 0);
        public string TagName { get; init; } = "";
        public string Notes { get; init; } = "";
        public string HtmlUrl { get; init; } = "";
    }

    /// <summary>
    /// Checks the latest GitHub release of EZcape.
    /// </summary>
    public static class UpdateChecker
    {
        private const string LatestReleaseApiUrl = "https://api.github.com/repos/rmarc29/EZcape/releases/latest";
        private const string ReleasesPageUrl = AppInfo.RepositoryUrl + "/releases/latest";

        /// <summary>
        /// Returns the latest release if it is newer than the running version, otherwise null.
        /// Network and parsing errors are logged and also give null.
        /// </summary>
        public static async Task<ReleaseInfo?> GetNewerReleaseAsync()
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
                // GitHub rejects requests without a User-Agent; the shared client already sets one.
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

                using var response = await AppInfo.Http.SendAsync(request);
                if (!response.IsSuccessStatusCode)
                {
                    Debug.WriteLine($"Update check: GitHub returned {(int)response.StatusCode}.");
                    return null;
                }

                var release = JObject.Parse(await response.Content.ReadAsStringAsync());
                if (release.Value<bool?>("draft") == true || release.Value<bool?>("prerelease") == true)
                {
                    return null;
                }

                string tagName = release.Value<string>("tag_name") ?? "";
                Version? latest = ParseTag(tagName);
                if (latest == null)
                {
                    Debug.WriteLine($"Update check: unrecognised tag '{tagName}'.");
                    return null;
                }

                Version current = Normalize(AppInfo.Version);
                if (latest <= current)
                {
                    Debug.WriteLine($"Update check: up to date ({current}, latest {latest}).");
                    return null;
                }

                string htmlUrl = release.Value<string>("html_url") ?? "";
                if (!htmlUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
                {
                    htmlUrl = ReleasesPageUrl;
                }

                return new ReleaseInfo
                {
                    Version = latest,
                    TagName = tagName,
                    Notes = (release.Value<string>("body") ?? "").Trim(),
                    HtmlUrl = htmlUrl
                };
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Update check failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>"v1.1.0", "1.1.0" or "v1.1.0-beta" give 1.1.0.0; anything else gives null.</summary>
        public static Version? ParseTag(string tag)
        {
            string text = tag.Trim().TrimStart('v', 'V');
            int suffix = text.IndexOfAny(new[] { '-', '+', ' ' });
            if (suffix >= 0) text = text.Substring(0, suffix);
            return Version.TryParse(text, out var version) ? Normalize(version) : null;
        }

        /// <summary>Fills missing parts with 0 so that 1.1.0 and 1.1.0.0 compare as equal.</summary>
        private static Version Normalize(Version v) =>
            new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }
}
