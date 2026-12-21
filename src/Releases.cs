using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ForeverUpdater
{
    sealed class Release
    {
        internal string Version, Page, Download, Hash, HashAlgorithm, Provider;
        internal string Status, LiveIssue;
        internal int FileId, ProjectId;
        internal AddonSource Discovered;
        internal List<SearchHit> Candidates;
        internal bool Newer, NeedsReview, FromCatalog;
        internal bool CanInstall { get { return Newer && !NeedsReview && Download != null; } }
        internal bool HasVerifiedVersion
        {
            get { return !String.IsNullOrEmpty(Hash) && AddonVersion.Parse(Version) != null; }
        }
    }

    // Carries the provider status code so downloads can retry another CurseForge
    // CDN mirror when one host gates or loses a file.
    sealed class ProviderException : HttpRequestException
    {
        internal readonly int StatusCode;
        internal ProviderException(int status) : base("Provider returned HTTP " + status + ".")
        { StatusCode = status; }
    }

    sealed class ReleaseClient : IDisposable
    {
        const int MaximumJson = 8 * 1024 * 1024;
        // Base pause between live-feed retries; PrototypeTests lowers it to 0.
        internal static int FeedRetryDelayMs = 2000;
        // 512 MB: OpenMap 0.8.18 Forever is already 226 MB compressed and growing fast;
    // Installer.MaxExpanded (2 GB) remains the outer bound on what a zip may expand to.
    internal const long MaximumZip = 512L * 1024 * 1024;
        static readonly string[] Mirrors = { "edge.forgecdn.net", "media.forgecdn.net", "mediafilez.forgecdn.net" };
        readonly HttpClient http;
        readonly string curseKey;
        readonly Catalog catalog;

        internal ReleaseClient(string key, HttpMessageHandler handler = null, Catalog catalog = null)
        {
            http = new HttpClient(handler ?? new HttpClientHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            });
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ForeverAddonUpdater/" + Program.Version);
            http.Timeout = TimeSpan.FromSeconds(20);
            curseKey = (key ?? "").Trim();
            this.catalog = catalog;
        }

        public void Dispose() { http.Dispose(); }

        internal async Task<List<SearchHit>> Search(string term, bool slug, CancellationToken token)
        {
            if (curseKey.Length > 0)
            {
                try
                {
                    return CurseForgeSearch.ParseHits(await Json(CurseForgeSearch.Query(term, slug, true), token)
                        .ConfigureAwait(false));
                }
                catch (Exception error) { NetworkFailure(error, token); }
            }
            return CurseForgeSearch.ParseHits(await Json(CurseForgeSearch.Query(term, slug, false), token)
                .ConfigureAwait(false));
        }

        internal async Task<Release> Check(InstalledAddon addon, CancellationToken token)
        {
            var source = addon.Source;
            if (!addon.Forever)
                return new Release { Page = source.ReleasePage, Status = "Forever compatibility unverified" };

            if (catalog != null) source = catalog.Identify(addon);
            List<SearchHit> candidates = null;
            if (source.ProjectId <= 0 && source.Repository == null)
            {
                try
                {
                    var term = source.Slug ?? source.Name;
                    if (term.Length > 128) term = source.Folder;
                    candidates = await Search(term, source.Slug != null, token).ConfigureAwait(false);
                    if (candidates.Count == 0 && !String.Equals(term, source.Folder, StringComparison.OrdinalIgnoreCase))
                        candidates = await Search(source.Folder, false, token).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    return new Release { Page = source.ReleasePage, Status = "Search failed – " + NetworkFailure(error, token) };
                }
                var match = CurseForgeSearch.Identify(addon, candidates);
                if (match == null)
                    return new Release { Page = source.ReleasePage, Candidates = candidates, Status = candidates.Count == 0
                        ? "No matches – Find on CurseForge" : "Choose a match – Find on CurseForge" };
                source = new AddonSource(source.Folder, source.Name, match.Slug, match.ProjectId);
            }
            Release result = null;
            string failure = null;
            if (curseKey.Length != 0 && source.ProjectId > 0)
            {
                try { result = await CurseRelease(source, token).ConfigureAwait(false); }
                catch (Exception error) { failure = NetworkFailure(error, token); }
            }
            var liveQueried = false;
            string feedIssue = null;
            if (source.ProjectId > 0 && (result == null || result.Download == null))
            {
                // The keyless api.curse.tools community proxy mirrors the official
                // file metadata, so live Forever releases are found without a key.
                // Anonymous clients are rate limited, so throttling and server
                // failures are retried with growing patience; a parallel scan
                // then keeps a burst from reporting phantom feed failures.
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        var live = await CurseToolsRelease(source, token).ConfigureAwait(false);
                        liveQueried = true;
                        feedIssue = live == null ? "No stable Forever file" :
                            live.Download == null ? "No download link" : null;
                        if (live != null && (result == null || (live.Download != null && (result.Version == null ||
                            AddonVersion.Compare(live.Version, result.Version).GetValueOrDefault(-1) >= 0))))
                            result = live;
                        break;
                    }
                    catch (Exception error)
                    {
                        failure = NetworkFailure(error, token);
                        feedIssue = failure;
                        // Only retry throttling/server-side failures; client errors
                        // fall through to the pinned catalog immediately.
                        var rate = error as ProviderException;
                        if (attempt >= 2 || rate == null ||
                            (rate.StatusCode != 429 && rate.StatusCode < 500)) break;
                    }
                    await Task.Delay(TimeSpan.FromMilliseconds(FeedRetryDelayMs * (attempt + 1)),
                        token).ConfigureAwait(false);
                }
            }
            if ((result == null || result.Download == null) && catalog != null)
            {
                CatalogEntry entry;
                if (catalog.TryGet(source, out entry))
                {
                    var listed = new Release
                    {
                        Version = entry.Version, FileId = entry.FileId, FromCatalog = true, LiveIssue = feedIssue,
                        Page = entry.FileId > 0
                            ? "https://www.curseforge.com/wow/addons/" + entry.Slug + "/files/" + entry.FileId
                            : source.ReleasePage,
                        Download = entry.DownloadUrl, Hash = entry.Sha1, Provider = "CurseForge",
                        HashAlgorithm = entry.Sha1 == null ? null : "SHA1"
                    };
                    if (result == null || (listed.Download != null && (result.Version == null ||
                        AddonVersion.Compare(listed.Version, result.Version).GetValueOrDefault(-1) >= 0)))
                        result = listed;
                }
            }
            // Authors can publish a newer package on GitHub before CurseForge.
            if (source.Repository != null)
            {
                try
                {
                    var github = await GitHubRelease(source, token).ConfigureAwait(false);
                    if (result == null || (github.Download != null && (result.Version == null ||
                        AddonVersion.Compare(github.Version, result.Version) >= 0 ||
                        (AddonVersion.Parse(result.Version) == null && AddonVersion.Parse(github.Version) != null))))
                        result = github;
                }
                catch (Exception error)
                {
                    failure = NetworkFailure(error, token);
                    if (result != null && result.FromCatalog) result.LiveIssue += " / GitHub " + failure;
                }
            }
            if (result == null)
                return new Release
                {
                    Page = source.ReleasePage, Candidates = candidates,
                    Status = (source.ProjectId > 0
                        ? (liveQueried
                            ? "No Forever-tagged CurseForge file listed - manual download from the release page"
                            : "No CurseForge feed response - manual download from the release page")
                        : "Source unavailable") + (failure == null ? "" : " (" + failure + ")")
                };

            result.Candidates = candidates;
            if (source != addon.Source) result.Discovered = source;
            var order = result.FileId > 0 && result.FileId == addon.FileId
                ? 0 : AddonVersion.Compare(result.Version, addon.Version);
            result.Newer = order > 0;
            result.NeedsReview = result.Download != null && result.Status == null &&
                ((AddonVersion.Unknown(addon.Version) && result.HasVerifiedVersion) ||
                 (result.Newer && (addon.VersionFromChangelog || (result.Discovered != null && addon.Source.Slug == null))));
            if (result.NeedsReview)
                result.Status = AddonVersion.Unknown(addon.Version)
                    ? "Unknown version – review install" : addon.VersionFromChangelog
                    ? "Changelog version – review update" : "New match – review update";
            if (result.FromCatalog && order == 0)
                result.Status = "Matches catalog" + (String.IsNullOrEmpty(result.LiveIssue) ? "" : " – " + result.LiveIssue);
            if (result.Status == null)
                result.Status = !order.HasValue ? "Compare versions manually" :
                    order == 0 ? "Current on " + result.Provider : order < 0 ? "Local version is newer" :
                    result.Download == null ? "Update available via release page" : "Update available";
            return result;
        }

        static string NetworkFailure(Exception error, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!(error is HttpRequestException || error is IOException || error is TaskCanceledException ||
                error is ArgumentException || error is InvalidOperationException))
                throw error;
            var response = error as ProviderException;
            if (response != null)
                return response.StatusCode == 429 ? "Rate limited (429)" : "HTTP " + response.StatusCode;
            var web = error.InnerException as WebException;
            if (web != null) return web.Status.ToString();
            return error is TaskCanceledException ? "Provider timed out" :
                error is IOException ? error.Message :
                error is HttpRequestException ? error.Message : "Could not read the provider response";
        }

        async Task<Release> CurseRelease(AddonSource source, CancellationToken token)
        {
            string page = source.ReleasePage;
            if (page == null)
            {
                var project = Object(await Json("https://api.curseforge.com/v1/mods/" + source.ProjectId, token)
                    .ConfigureAwait(false), "data");
                page = Text(Object(project, "links"), "websiteUrl");
                if (!IsHost(page, "www.curseforge.com", "curseforge.com")) page = null;
            }
            var endpoint = "https://api.curseforge.com/v1/mods/" + source.ProjectId + "/files";
            var payload = await Json(endpoint + "?gameVersionTypeId=88568&pageSize=50", token).ConfigureAwait(false);
            var release = SelectCurseFile(payload, source.ProjectId);
            if (release == null)
                return new Release { Page = page, Status = "No stable Forever release found" };

            var id = Number(release, "id");
            var version = await CurseVersion(source, release, endpoint, token).ConfigureAwait(false);
            var download = Text(release, "downloadUrl");
            if (!IsHost(download, "edge.forgecdn.net", "media.forgecdn.net", "mediafilez.forgecdn.net"))
                download = null;
            var sha1 = Objects(release, "hashes").FirstOrDefault(h => Number(h, "algo") == 1);
            if (source.Slug != null && id > 0)
                page = "https://www.curseforge.com/wow/addons/" + source.Slug + "/files/" + id;
            return new Release { Version = version, FileId = id, Page = page, Download = download, Hash = Text(sha1, "value"),
                HashAlgorithm = "SHA1", Provider = "CurseForge", ProjectId = source.ProjectId };
        }

        // Reads the newest stable Forever-tagged file from the keyless community
        // proxy so live releases appear without a CurseForge API key. The proxy
        // returns the official CurseForge file schema, including hashes.
        async Task<Release> CurseToolsRelease(AddonSource source, CancellationToken token)
        {
            var endpoint = "https://api.curse.tools/v1/cf/mods/" + source.ProjectId + "/files";
            var payload = await Json(endpoint + "?pageSize=25", token).ConfigureAwait(false);
            if (!(Get(payload, "data") is System.Collections.IList))
                throw new IOException("Missing file list");
            var release = SelectCurseFile(payload, source.ProjectId);
            if (release == null) return null;
            var fileName = Text(release, "fileName");
            var version = await CurseVersion(source, release, endpoint, token).ConfigureAwait(false);
            var download = MirrorUrl(Text(release, "downloadUrl"));
            var id = Number(release, "id");
            if (download == null && id > 0 && (fileName ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                // CurseForge stores files under the first four digits of the file id.
                var digits = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (digits.Length > 4)
                    download = "https://mediafilez.forgecdn.net/files/" + digits.Substring(0, 4) + "/" +
                        Int32.Parse(digits.Substring(4), System.Globalization.CultureInfo.InvariantCulture) + "/" +
                        Uri.EscapeDataString(fileName);
            }
            var sha1 = Objects(release, "hashes").FirstOrDefault(h => Number(h, "algo") == 1);
            return new Release
            {
                Version = version, FileId = id,
                Page = source.Slug != null && id > 0
                    ? "https://www.curseforge.com/wow/addons/" + source.Slug + "/files/" + id
                    : source.ReleasePage,
                Download = download, Hash = Text(sha1, "value"), HashAlgorithm = "SHA1",
                Provider = "CurseForge (live)", ProjectId = source.ProjectId
            };
        }

        async Task<string> CurseVersion(AddonSource source, Dictionary<string, object> release,
            string endpoint, CancellationToken token)
        {
            // Strip the addon name first, e.g. Prat-3.0-3.9.119.zip.
            var file = Text(release, "fileName") ?? "";
            if (file.StartsWith(source.Folder, StringComparison.OrdinalIgnoreCase))
                file = file.Substring(source.Folder.Length);
            var match = Regex.Match(file, @"\d+(?:\.\d+)+");
            if (match.Success) return match.Value;
            var display = Text(release, "displayName");
            if (AddonVersion.Parse(display) != null) return display;
            var integer = Regex.Match(file, @"^[-_. ]*v?(\d+)\.zip$", RegexOptions.IgnoreCase);
            if (integer.Success) return integer.Groups[1].Value;
            var id = Number(release, "id");
            if (id <= 0) return null;
            var changelog = await Json(endpoint + "/" + id + "/changelog", token).ConfigureAwait(false);
            var html = Text(changelog, "data") ?? "";
            var heading = Regex.Match(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", "\n")),
                @"^\s*(?:version\s+|v)?(\d+(?:\.\d+){1,4})\s*(?:$|[-:–—])",
                RegexOptions.IgnoreCase | RegexOptions.Multiline);
            return heading.Success ? heading.Groups[1].Value : null;
        }

        // edge.forgecdn.net serves downloads only with an API key; the same file
        // path on mediafilez.forgecdn.net is the keyless mirror.
        static string MirrorUrl(string url)
        {
            if (url == null) return null;
            const string edge = "https://edge.forgecdn.net";
            if (url.StartsWith(edge + "/", StringComparison.OrdinalIgnoreCase))
                return "https://mediafilez.forgecdn.net" + url.Substring(edge.Length);
            return IsHost(url, Mirrors) ? url : null;
        }

        internal static Dictionary<string, object> SelectCurseFile(Dictionary<string, object> payload, int projectId)
        {
            return Objects(payload, "data").Where(file => Number(file, "releaseType") == 1 &&
                (!file.ContainsKey("modId") || Number(file, "modId") == projectId) &&
                Bool(file, "isAvailable") && !Bool(file, "isEarlyAccessContent") &&
                (Text(file, "fileName") ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                (Array(file, "gameVersions").OfType<string>().Any(v => Regex.IsMatch(v, @"^1\.6\d\.\d+$")) ||
                    Objects(file, "sortableGameVersions").Any(v => Number(v, "gameVersionTypeId") == 88568)))
                .OrderByDescending(file => Text(file, "fileDate"), StringComparer.Ordinal).FirstOrDefault();
        }

        async Task<Release> GitHubRelease(AddonSource source, CancellationToken token)
        {
            var endpoint = "https://api.github.com/repos/" + source.Repository + "/releases/latest";
            var payload = await Json(endpoint, token).ConfigureAwait(false);
            var assets = Objects(payload, "assets").ToList();
            var manifest = assets.FirstOrDefault(a => Text(a, "name") == "release.json");
            var manifestUrl = Text(manifest, "browser_download_url");
            Dictionary<string, object> manifestData = null;
            if (IsGitHubAsset(manifestUrl, source.Repository, "release.json"))
                manifestData = await Json(manifestUrl, token).ConfigureAwait(false);
            var asset = SelectGitHubAsset(assets, manifestData, source);
            var hash = Text(asset, "digest") ?? "";
            var page = Text(payload, "html_url");
            if (!IsHost(page, "github.com")) page = "https://github.com/" + source.Repository + "/releases";
            return new Release
            {
                Version = asset == null ? null : Text(payload, "tag_name"), Page = page, Download = Text(asset, "browser_download_url"),
                Hash = hash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? hash.Substring(7) : null,
                HashAlgorithm = "SHA256", Provider = "GitHub",
                Status = asset == null ? "Check release page for a Forever ZIP" : null
            };
        }

        internal static Dictionary<string, object> SelectGitHubAsset(IEnumerable<Dictionary<string, object>> assets,
            Dictionary<string, object> manifest, AddonSource source)
        {
            var zips = assets.Where(a =>
            {
                var name = Text(a, "name") ?? "";
                return name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    !Regex.IsMatch(name, @"nolib|source", RegexOptions.IgnoreCase) &&
                    IsGitHubAsset(Text(a, "browser_download_url"), source.Repository, name);
            }).ToArray();
            var manifestNames = new HashSet<string>(Objects(manifest, "releases")
                .Where(entry => !Bool(entry, "nolib") && Objects(entry, "metadata").Any(item =>
                    Regex.IsMatch(Text(item, "flavor") ?? "", @"^(forever|camelot)$", RegexOptions.IgnoreCase) ||
                    Regex.IsMatch(Text(item, "interface") ?? "", @"^16\d{3}$")))
                .Select(entry => Text(entry, "filename")), StringComparer.OrdinalIgnoreCase);
            var compatible = zips.Where(a => manifestNames.Contains(Text(a, "name"))).ToArray();
            if (compatible.Length == 1) return compatible[0];
            if (compatible.Length > 1) return null;
            compatible = zips.Where(a => Regex.IsMatch(Text(a, "name"), @"(?:^|[-_.])(?:forever|camelot)(?:[-_.]|$)",
                RegexOptions.IgnoreCase)).ToArray();
            if (compatible.Length == 1) return compatible[0];
            if (compatible.Length > 1 || manifest != null && !AddonSource.Catalog.Contains(source)) return null;

            // Known projects publish a shared ZIP. Package validation still checks its Forever TOC.
            if (!AddonSource.Catalog.Contains(source)) return null;
            compatible = zips.Where(a => !Regex.IsMatch(Text(a, "name"),
                @"[-_.](retail|classic|mainline|era|tbc|wrath|cata|mop|anniversary)(?:[-_.]|$)", RegexOptions.IgnoreCase)).ToArray();
            return compatible.Length == 1 ? compatible[0] : null;
        }

        static bool IsGitHubAsset(string url, string repository, string filename)
        {
            Uri uri;
            return IsHost(url, "github.com") && Uri.TryCreate(url, UriKind.Absolute, out uri) &&
                uri.AbsolutePath.StartsWith("/" + repository + "/releases/download/", StringComparison.OrdinalIgnoreCase) &&
                String.Equals(Uri.UnescapeDataString(uri.Segments.Last()), filename, StringComparison.Ordinal);
        }

        async Task<Dictionary<string, object>> Json(string url, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var buffer = new MemoryStream())
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                await Read(url, buffer, MaximumJson, timeout.Token).ConfigureAwait(false);
                buffer.Position = 0;
                using (var reader = new StreamReader(buffer))
                {
                    var json = reader.ReadToEnd().TrimStart();
                    if (json.Length == 0) throw new IOException("Provider returned an empty response");
                    if (json[0] == '<') throw new IOException("Provider returned a web page instead of JSON");
                    try
                    {
                        var payload = new JavaScriptSerializer { MaxJsonLength = MaximumJson }
                            .Deserialize<Dictionary<string, object>>(json);
                        if (payload == null) throw new IOException("Provider returned no metadata");
                        return payload;
                    }
                    catch (ArgumentException error) { throw new IOException("Provider returned invalid JSON", error); }
                    catch (InvalidOperationException error) { throw new IOException("Unexpected provider data format", error); }
                }
            }
        }

        internal async Task Download(Release release, string path, CancellationToken token)
        {
            var urls = DownloadUrls(release.Download);
            for (var attempt = 0; attempt < urls.Length; attempt++)
            {
                try
                {
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                    using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        timeout.CancelAfter(TimeSpan.FromMinutes(4));
                        await Read(urls[attempt], file, MaximumZip, timeout.Token).ConfigureAwait(false);
                    }
                    VerifyHash(path, release);
                    return;
                }
                catch (ProviderException error)
                {
                    // CurseForge has been moving downloads between CDN hosts; a gated
                    // or missing mirror is retried against the remaining hosts once.
                    if ((error.StatusCode == 401 || error.StatusCode == 403 || error.StatusCode == 404 ||
                        error.StatusCode == 410) && attempt + 1 < urls.Length &&
                        IsHost(release.Download, Mirrors))
                    {
                        try { File.Delete(path); }
                        catch (IOException) { }
                        continue;
                    }
                    throw;
                }
            }
        }

        internal static void VerifyHash(string path, Release release)
        {
            if (!String.IsNullOrEmpty(release.Hash))
            {
                using (HashAlgorithm hash = release.HashAlgorithm == "SHA1" ? (HashAlgorithm)SHA1.Create() : SHA256.Create())
                using (var stream = File.OpenRead(path))
                {
                    var actual = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
                    if (!String.Equals(actual, release.Hash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The download checksum did not match the provider's checksum.");
                }
            }
        }

        // Keeps the original address first, then the other CurseForge mirrors with
        // the same file path so a key-less download survives CDN gating changes.
        static string[] DownloadUrls(string url)
        {
            if (!IsHost(url, Mirrors)) return new[] { url };
            var original = new Uri(url);
            var hosts = new List<string> { original.Host };
            foreach (var mirror in new[] { "mediafilez.forgecdn.net", "media.forgecdn.net", "edge.forgecdn.net" })
                if (!hosts.Contains(mirror, StringComparer.OrdinalIgnoreCase))
                    hosts.Add(mirror);
            return hosts.Select(host => new UriBuilder
            {
                Scheme = Uri.UriSchemeHttps, Host = host, Path = original.AbsolutePath, Query = original.Query
            }.Uri.AbsoluteUri).ToArray();
        }

        async Task Read(string url, Stream destination, long limit, CancellationToken token)
        {
            for (var redirects = 0; redirects <= 5; redirects++)
            {
                if (!IsHost(url, "api.github.com", "github.com", "release-assets.githubusercontent.com",
                    "objects.githubusercontent.com", "api.curseforge.com", "api.curse.tools", "edge.forgecdn.net",
                    "media.forgecdn.net", "mediafilez.forgecdn.net"))
                {
                    Uri blocked;
                    var host = Uri.TryCreate(url, UriKind.Absolute, out blocked)
                        ? blocked.Scheme + "://" + blocked.Host + ":" + blocked.Port : "invalid URL";
                    throw new IOException("Blocked redirect to " + host);
                }
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    if (limit == MaximumJson) request.Headers.Accept.ParseAdd("application/json");
                    if (curseKey.Length > 0 && IsHost(url, "api.curseforge.com", "edge.forgecdn.net"))
                        request.Headers.Add("x-api-key", curseKey);
                    using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                        .ConfigureAwait(false))
                    {
                        var status = (int)response.StatusCode;
                        if (status >= 300 && status < 400 && response.Headers.Location != null)
                        {
                            var next = new Uri(request.RequestUri, response.Headers.Location);
                            // Some reverse proxies generate absolute HTTP locations. Keep
                            // requests on the original secure origin and never downgrade.
                            if (request.RequestUri.Host == "api.curse.tools" && next.Host == request.RequestUri.Host &&
                                next.Scheme == Uri.UriSchemeHttp && next.IsDefaultPort && next.UserInfo.Length == 0)
                            {
                                var secure = new UriBuilder(next) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
                                if (secure == request.RequestUri)
                                    throw new IOException("Provider redirected back to the same address.");
                                next = secure;
                            }
                            url = next.AbsoluteUri;
                            continue;
                        }
                        if (!response.IsSuccessStatusCode)
                            throw new ProviderException(status);
                        if (response.Content.Headers.ContentLength > limit)
                            throw new IOException("The provider response is larger than the allowed limit.");
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            var buffer = new byte[65536];
                            long bytes = 0;
                            int read;
                            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
                            {
                                bytes += read;
                                if (bytes > limit) throw new IOException("The provider response exceeded the allowed limit.");
                                await destination.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
                            }
                        }
                        return;
                    }
                }
            }
            throw new IOException("The provider redirected too many times.");
        }

        internal static bool IsHost(string url, params string[] hosts)
        {
            Uri parsed;
            return Uri.TryCreate(url, UriKind.Absolute, out parsed) && parsed.Scheme == Uri.UriSchemeHttps &&
                parsed.IsDefaultPort && parsed.UserInfo.Length == 0 && hosts.Contains(parsed.Host, StringComparer.OrdinalIgnoreCase);
        }

        static object Get(Dictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) ? value : null;
        }
        static IEnumerable<object> Array(Dictionary<string, object> data, string key)
        {
            var items = Get(data, key) as System.Collections.IList;
            return items == null ? Enumerable.Empty<object>() : items.Cast<object>();
        }
        static Dictionary<string, object> Object(Dictionary<string, object> data, string key)
        { return Get(data, key) as Dictionary<string, object>; }
        static IEnumerable<Dictionary<string, object>> Objects(Dictionary<string, object> data, string key)
        { return Array(data, key).OfType<Dictionary<string, object>>(); }
        static string Text(Dictionary<string, object> data, string key)
        {
            var value = Get(data, key);
            return value == null ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        static int Number(Dictionary<string, object> data, string key)
        { var value = Get(data, key); return value is int ? (int)value : 0; }
        static bool Bool(Dictionary<string, object> data, string key)
        { var value = Get(data, key); return value is bool && (bool)value; }
    }
}
