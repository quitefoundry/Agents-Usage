using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace AgentsPlugin
{
    public sealed class UpdateInfo
    {
        public bool UpdateAvailable { get; set; }
        public string LatestVersion { get; set; }
        public string ReleaseUrl { get; set; }

        public UpdateInfo()
        {
            LatestVersion = AppInfo.Version;
            ReleaseUrl = AppInfo.ReleasesUrl;
        }
    }

    /// <summary>
    /// Lightweight GitHub Releases update checker (checks at most once per 24h unless forced).
    /// Zero telemetry: only sends a standard GET to GitHub's public latest-release endpoint.
    /// </summary>
    public static class UpdateChecker
    {
        private const string CacheKey = "update_check";
        private const long CheckIntervalMs = 24L * 3600 * 1000;
        private static readonly HttpClient Http;
        private static bool? _isMsix;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder packageFullName);

        public static bool IsRunningAsMsix()
        {
            if (_isMsix.HasValue) return _isMsix.Value;
            try
            {
                int len = 0;
                int rc = GetCurrentPackageFullName(ref len, null);
                // 15700 = APPMODEL_ERROR_NO_PACKAGE; 122 = ERROR_INSUFFICIENT_BUFFER (meaning we ARE packaged)
                _isMsix = (rc == 0 || rc == 122);
            }
            catch
            {
                _isMsix = false;
            }
            return _isMsix.Value;
        }

        static UpdateChecker()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072;
            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            Http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        }

        public static bool IsNewerVersion(string latestTag, string currentVersion)
        {
            Version latest, current;
            string lClean = (latestTag ?? "").Trim().TrimStart('v', 'V');
            string cClean = (currentVersion ?? "").Trim().TrimStart('v', 'V');
            int dashL = lClean.IndexOf('-');
            if (dashL > 0) lClean = lClean.Substring(0, dashL);
            int dashC = cClean.IndexOf('-');
            if (dashC > 0) cClean = cClean.Substring(0, dashC);
            if (!Version.TryParse(lClean, out latest) || !Version.TryParse(cClean, out current))
                return false;
            return latest > current;
        }

        public static async Task<UpdateInfo> CheckAsync(bool force = false)
        {
            var result = new UpdateInfo();
            // Store (MSIX) builds are updated automatically by the Microsoft Store.
            if (IsRunningAsMsix()) return result;
            var cached = AppStorage.LoadCache(CacheKey);
            long now = Collectors.NowMs();
            if (!force && cached != null && (now - JsonHelper.Long(cached, "checkedAtMs")) < CheckIntervalMs)
            {
                string tag = JsonHelper.Str(cached, "latestTag");
                string url = JsonHelper.Str(cached, "releaseUrl", AppInfo.ReleasesUrl);
                if (!string.IsNullOrEmpty(tag) && IsNewerVersion(tag, AppInfo.Version))
                {
                    result.UpdateAvailable = true;
                    result.LatestVersion = tag.TrimStart('v', 'V');
                    result.ReleaseUrl = url;
                }
                return result;
            }

            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, AppInfo.LatestReleaseApiUrl))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", AppInfo.UserAgent);
                    req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                    using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                    {
                        if ((int)resp.StatusCode != 200)
                            return result;
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var d = JsonHelper.ParseDict(body);
                        string tag = JsonHelper.Str(d, "tag_name");
                        string url = JsonHelper.Str(d, "html_url", AppInfo.ReleasesUrl);
                        if (!url.StartsWith("https://github.com/" + AppInfo.RepoOwner + "/", StringComparison.OrdinalIgnoreCase))
                            url = AppInfo.ReleasesUrl;

                        AppStorage.SaveCache(CacheKey, new Dictionary<string, object>
                        {
                            { "checkedAtMs", now },
                            { "latestTag", tag },
                            { "releaseUrl", url }
                        });

                        if (!string.IsNullOrEmpty(tag) && IsNewerVersion(tag, AppInfo.Version))
                        {
                            result.UpdateAvailable = true;
                            result.LatestVersion = tag.TrimStart('v', 'V');
                            result.ReleaseUrl = url;
                        }
                    }
                }
            }
            catch { }
            return result;
        }
    }
}
