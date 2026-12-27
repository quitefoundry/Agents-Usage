using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace AgentsPlugin
{
    public sealed class UpdateInfo
    {
        public bool UpdateAvailable { get; set; }
        public string LatestVersion { get; set; }
        public string ReleaseUrl { get; set; }
        public string ExeDownloadUrl { get; set; }
        public string SumsDownloadUrl { get; set; }

        public UpdateInfo()
        {
            LatestVersion = AppInfo.Version;
            ReleaseUrl = AppInfo.ReleasesUrl;
            ExeDownloadUrl = "";
            SumsDownloadUrl = "";
        }
    }

    /// <summary>
    /// Lightweight GitHub Releases update checker and SHA-256 verified 1-click updater
    /// (standalone GitHub builds only; Microsoft Store MSIX installs auto-update via Store).
    /// Zero telemetry: only contacts GitHub's public releases endpoints.
    /// </summary>
    public static class UpdateChecker
    {
        private const string CacheKey = "update_check";
        private const long CheckIntervalMs = 24L * 3600 * 1000;
        private const long MaxSumsBytes = 64 * 1024;
        private const long MaxExeBytes = 25 * 1024 * 1024;
        private static readonly HttpClient Http;
        private static readonly HttpClient DownloadHttp;
        private static bool? _isMsix;
        private static bool _isUpdating;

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
            Http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            var dlHandler = new HttpClientHandler { AllowAutoRedirect = false };
            DownloadHttp = new HttpClient(dlHandler) { Timeout = TimeSpan.FromSeconds(60) };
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

        public static void CleanupOldExecutable()
        {
            try
            {
                string currentExe = Process.GetCurrentProcess().MainModule.FileName;
                string oldExe = currentExe + ".old";
                if (File.Exists(oldExe))
                    File.Delete(oldExe);
            }
            catch { }
        }

        public static bool IsAllowedDownloadUrl(string url)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
                return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;
            string host = uri.Host.ToLowerInvariant();
            if (host == "github.com")
                return uri.AbsolutePath.StartsWith("/" + AppInfo.RepoOwner + "/" + AppInfo.RepoName + "/releases/download/", StringComparison.OrdinalIgnoreCase);
            return host == "objects.githubusercontent.com" || host == "release-assets.githubusercontent.com";
        }

        public static string ParseExpectedSha256(string sumsText, string targetFileName)
        {
            if (string.IsNullOrWhiteSpace(sumsText) || string.IsNullOrWhiteSpace(targetFileName))
                return null;
            foreach (var rawLine in sumsText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (line.Length < 66) continue;
                int sp = line.IndexOfAny(new[] { ' ', '\t' });
                if (sp != 64) continue;
                string hash = line.Substring(0, 64).Trim().ToLowerInvariant();
                string file = line.Substring(sp).Trim().TrimStart('*');
                if (string.Equals(file, targetFileName, StringComparison.OrdinalIgnoreCase))
                {
                    bool allHex = true;
                    foreach (char c in hash)
                    {
                        if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                        {
                            allHex = false;
                            break;
                        }
                    }
                    if (allHex) return hash;
                }
            }
            return null;
        }

        private static string ComputeSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
            {
                byte[] digest = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                foreach (byte b in digest) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static async Task<byte[]> DownloadBytesSafeAsync(string startUrl, long maxBytes)
        {
            Exception lastErr = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    string url = startUrl;
                    for (int hop = 0; hop < 4; hop++)
                    {
                        if (!IsAllowedDownloadUrl(url))
                            throw new InvalidOperationException("Blocked unexpected download URL.");

                        using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            req.Headers.TryAddWithoutValidation("User-Agent", AppInfo.UserAgent);
                            using (var resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                            {
                                int code = (int)resp.StatusCode;
                                if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                                {
                                    var loc = resp.Headers.Location;
                                    if (loc == null) throw new InvalidOperationException("Redirect missing Location header.");
                                    url = loc.IsAbsoluteUri ? loc.AbsoluteUri : new Uri(new Uri(url), loc).AbsoluteUri;
                                    continue;
                                }
                                if (code != 200)
                                    throw new InvalidOperationException("Download failed (HTTP " + code + ").");
                                if (resp.Content.Headers.ContentLength.HasValue && resp.Content.Headers.ContentLength.Value > maxBytes)
                                    throw new InvalidOperationException("Download exceeds maximum allowed size.");

                                using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                using (var ms = new MemoryStream())
                                {
                                    byte[] buf = new byte[16384];
                                    long total = 0;
                                    int read;
                                    while ((read = await src.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
                                    {
                                        total += read;
                                        if (total > maxBytes)
                                            throw new InvalidOperationException("Download exceeded maximum allowed size.");
                                        ms.Write(buf, 0, read);
                                    }
                                    return ms.ToArray();
                                }
                            }
                        }
                    }
                    throw new InvalidOperationException("Too many redirects while downloading update.");
                }
                catch (TaskCanceledException)
                {
                    lastErr = new TimeoutException("Timed out connecting to GitHub Releases. Please try again.");
                }
                catch (HttpRequestException ex)
                {
                    lastErr = ex;
                }
            }
            throw lastErr ?? new InvalidOperationException("Download failed.");
        }

        private static string ExpectedAssetUrl(string version, string fileName)
        {
            string v = (version ?? "").Trim().TrimStart('v', 'V');
            return "https://github.com/" + AppInfo.RepoOwner + "/" + AppInfo.RepoName + "/releases/download/v" + v + "/" + fileName;
        }

        public static async Task InstallUpdateWithPromptAsync(UpdateInfo info, Action<string> onStatus = null)
        {
            if (info == null || !info.UpdateAvailable || IsRunningAsMsix() || _isUpdating) return;
            string releaseUrl = !string.IsNullOrEmpty(info.ReleaseUrl) ? info.ReleaseUrl : AppInfo.ReleasesUrl;
            var confirm = MessageBox.Show(
                "Download and install Agents Usage v" + info.LatestVersion + " now?\n\n" +
                "The new Agents.exe is downloaded from GitHub Releases, verified with SHA256SUMS.txt, swapped in place, and restarted automatically.",
                "Agents Usage — Update Available",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (confirm != MessageBoxResult.Yes) return;

            _isUpdating = true;
            string tempFile = null;
            string currentExe = Process.GetCurrentProcess().MainModule.FileName;
            string oldExe = currentExe + ".old";
            try
            {
                if (onStatus != null) onStatus("· Downloading...");
                string sumsUrl = !string.IsNullOrEmpty(info.SumsDownloadUrl)
                    ? info.SumsDownloadUrl
                    : ExpectedAssetUrl(info.LatestVersion, "SHA256SUMS.txt");
                string exeUrl = !string.IsNullOrEmpty(info.ExeDownloadUrl)
                    ? info.ExeDownloadUrl
                    : ExpectedAssetUrl(info.LatestVersion, "Agents.exe");

                byte[] sumsBytes = await DownloadBytesSafeAsync(sumsUrl, MaxSumsBytes).ConfigureAwait(false);
                string sumsText = Encoding.UTF8.GetString(sumsBytes);
                string expectedHash = ParseExpectedSha256(sumsText, "Agents.exe");
                if (string.IsNullOrEmpty(expectedHash))
                    throw new InvalidOperationException("SHA256SUMS.txt did not contain a checksum for Agents.exe.");

                byte[] exeBytes = await DownloadBytesSafeAsync(exeUrl, MaxExeBytes).ConfigureAwait(false);
                if (onStatus != null) onStatus("· Verifying...");
                string exeDir = Path.GetDirectoryName(currentExe);
                tempFile = Path.Combine(exeDir, "Agents.update.tmp");
                File.WriteAllBytes(tempFile, exeBytes);

                string actualHash = ComputeSha256(tempFile);
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("SHA-256 verification failed. Update aborted for your safety.");

                if (onStatus != null) onStatus("· Restarting...");
                if (File.Exists(oldExe))
                    File.Delete(oldExe);
                File.Move(currentExe, oldExe);
                try
                {
                    File.Move(tempFile, currentExe);
                }
                catch
                {
                    // Roll back so the user is never left without Agents.exe
                    if (!File.Exists(currentExe) && File.Exists(oldExe))
                        File.Move(oldExe, currentExe);
                    throw;
                }

                // Clear cached update banner so the newly launched version starts clean
                AppStorage.SaveCache(CacheKey, new Dictionary<string, object>
                {
                    { "checkedAtMs", Collectors.NowMs() },
                    { "latestTag", "v" + info.LatestVersion },
                    { "releaseUrl", releaseUrl }
                });

                Application.Current.Dispatcher.Invoke(() =>
                {
                    using (Process.Start(new ProcessStartInfo
                    {
                        FileName = currentExe,
                        Arguments = "--open --updated",
                        WorkingDirectory = exeDir,
                        UseShellExecute = true
                    })) { }
                    Application.Current.Shutdown();
                });
            }
            catch (Exception ex)
            {
                try { if (!string.IsNullOrEmpty(tempFile) && File.Exists(tempFile)) File.Delete(tempFile); } catch { }
                if (onStatus != null) onStatus("· Update v" + info.LatestVersion);
                var fallback = MessageBox.Show(
                    "Automatic update could not finish:\n" + ex.Message + "\n\nOpen the GitHub Releases page instead?",
                    "Agents Usage — Update",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (fallback == MessageBoxResult.Yes)
                    Launcher.OpenUrl(releaseUrl);
            }
            finally
            {
                _isUpdating = false;
            }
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
                string exeUrl = JsonHelper.Str(cached, "exeUrl");
                string sumsUrl = JsonHelper.Str(cached, "sumsUrl");
                if (!string.IsNullOrEmpty(tag) && IsNewerVersion(tag, AppInfo.Version))
                {
                    result.UpdateAvailable = true;
                    result.LatestVersion = tag.TrimStart('v', 'V');
                    result.ReleaseUrl = url;
                    result.ExeDownloadUrl = IsAllowedDownloadUrl(exeUrl) ? exeUrl : "";
                    result.SumsDownloadUrl = IsAllowedDownloadUrl(sumsUrl) ? sumsUrl : "";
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

                        string exeUrl = "";
                        string sumsUrl = "";
                        var assets = JsonHelper.Arr(d, "assets");
                        if (assets != null)
                        {
                            foreach (var raw in assets)
                            {
                                var asset = raw as Dictionary<string, object>;
                                if (asset == null) continue;
                                string name = JsonHelper.Str(asset, "name");
                                string dl = JsonHelper.Str(asset, "browser_download_url");
                                if (!IsAllowedDownloadUrl(dl)) continue;
                                if (string.Equals(name, "Agents.exe", StringComparison.OrdinalIgnoreCase)) exeUrl = dl;
                                else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sumsUrl = dl;
                            }
                        }

                        AppStorage.SaveCache(CacheKey, new Dictionary<string, object>
                        {
                            { "checkedAtMs", now },
                            { "latestTag", tag },
                            { "releaseUrl", url },
                            { "exeUrl", exeUrl },
                            { "sumsUrl", sumsUrl }
                        });

                        if (!string.IsNullOrEmpty(tag) && IsNewerVersion(tag, AppInfo.Version))
                        {
                            result.UpdateAvailable = true;
                            result.LatestVersion = tag.TrimStart('v', 'V');
                            result.ReleaseUrl = url;
                            result.ExeDownloadUrl = exeUrl;
                            result.SumsDownloadUrl = sumsUrl;
                        }
                    }
                }
            }
            catch { }
            return result;
        }
    }
}
