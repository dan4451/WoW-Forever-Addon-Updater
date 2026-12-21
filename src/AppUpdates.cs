using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ForeverUpdater
{
    // This client never receives addon provider credentials or addon download URLs.
    sealed class AppRelease
    {
        internal const string Repository = "dan4451/WoW-Forever-Addon-Updater";
        internal const string Releases = "https://github.com/" + Repository + "/releases";
        internal const string Feed = "https://api.github.com/repos/" + Repository + "/releases";
        internal const int MaxBytes = 16 * 1024 * 1024;
        internal Version Version;
        internal string Notes, Digest, InstallIssue;
        internal bool Preview;
        internal string Page { get { return Releases + "/tag/v" + Version; } }
        internal string FileName { get { return "ForeverAddonUpdater-v" + Version + "-windows.zip"; } }
        internal string Download { get { return Releases + "/download/v" + Version + "/" + FileName; } }

        sealed class PublishedRelease
        {
            public string tag_name { get; set; }
            public bool? draft { get; set; }
            public bool? prerelease { get; set; }
            public string body { get; set; }
            public Asset[] assets { get; set; }
        }

        sealed class Asset
        {
            public string browser_download_url { get; set; }
            public string digest { get; set; }
        }

        internal static AppRelease Select(string json, Version installed, bool beta)
        {
            var items = new JavaScriptSerializer { MaxJsonLength = MaxBytes }.Deserialize<PublishedRelease[]>(json);
            if (items == null) throw new InvalidDataException("GitHub returned an invalid release list.");
            AppRelease best = null;
            foreach (var item in items)
            {
                Version version;
                if (item == null || item.draft != false || !item.prerelease.HasValue ||
                    (item.prerelease.Value && !beta) || !Regex.IsMatch(item.tag_name ?? "", @"\Av\d+\.\d+\.\d+\z") ||
                    !System.Version.TryParse(item.tag_name.Substring(1), out version) ||
                    item.tag_name != "v" + version || version <= installed || (best != null && version <= best.Version))
                    continue;
                var release = new AppRelease { Version = version, Preview = item.prerelease.Value, Notes = item.body ?? "" };
                var assets = item.assets ?? new Asset[0];
                var asset = assets.FirstOrDefault(a => a != null &&
                    String.Equals(a.browser_download_url, release.Download, StringComparison.OrdinalIgnoreCase));
                if (assets.Length == 0)
                    release.InstallIssue = "No files are attached to this release yet. Check again after the Windows build finishes.";
                else if (asset == null)
                    release.InstallIssue = "The release is missing " + release.FileName + ". Check the release on GitHub.";
                else if (!Regex.IsMatch(asset.digest ?? "", @"\Asha256:[0-9a-fA-F]{64}\z"))
                    release.InstallIssue = "GitHub did not supply a valid SHA-256 checksum for the Windows ZIP. Check again later.";
                else release.Digest = asset.digest.Substring(7);
                best = release;
            }
            return best;
        }

        internal static HttpClient Client()
        {
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ForeverAddonUpdater/" + Program.Version);
            client.MaxResponseContentBufferSize = MaxBytes;
            return client;
        }

        internal static async Task<AppRelease> Check(HttpClient client, bool beta, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                using (var response = await client.GetAsync(Feed + "?per_page=100", timeout.Token).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return Select(json, new Version(Program.Version), beta);
                }
            }
        }

        internal async Task<byte[]> Fetch(HttpClient client, CancellationToken token)
        {
            if (Digest == null) throw new InvalidDataException(InstallIssue ?? "No verified Windows ZIP is available.");
            var url = new Uri(Download);
            for (int attempt = 0; attempt < 4; attempt++)
            {
                using (var response = await client.GetAsync(url, token).ConfigureAwait(false))
                {
                    var code = (int)response.StatusCode;
                    if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                    {
                        var next = response.Headers.Location;
                        if (next == null || !next.IsAbsoluteUri || next.Scheme != "https" ||
                            !next.IsDefaultPort || next.UserInfo != "" ||
                            (next.Host != "release-assets.githubusercontent.com" && next.Host != "objects.githubusercontent.com"))
                            throw new InvalidDataException("Unexpected GitHub download redirect.");
                        url = next;
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    Verify(bytes);
                    return bytes;
                }
            }
            throw new IOException("Too many redirects while downloading the app update.");
        }

        internal void Verify(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                if (bytes.Length > MaxBytes || !String.Equals(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", ""),
                    Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The app ZIP does not match GitHub's SHA-256 checksum.");
            }
        }

        internal void Extract(byte[] bytes, string stage, Version installed)
        {
            Verify(bytes);
            if (Version <= installed) throw new InvalidDataException("The app release must be newer.");
            using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
            {
                if (zip.Entries.Count != 2) throw new InvalidDataException("Unexpected app ZIP contents.");
                foreach (var name in new[] { AppInstaller.Exe, "catalog.json" })
                {
                    var entry = zip.GetEntry(name);
                    var limit = name == AppInstaller.Exe ? MaxBytes : 1024 * 1024;
                    if (entry == null || entry.Length == 0 || entry.Length > limit)
                        throw new InvalidDataException("Invalid app ZIP entry for " + name);
                    using (var input = entry.Open())
                    using (var output = new FileStream(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.Write))
                    {
                        var buffer = new byte[8192];
                        int count;
                        while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (output.Length + count > entry.Length) throw new InvalidDataException("Oversized ZIP entry.");
                            output.Write(buffer, 0, count);
                        }
                        if (output.Length != entry.Length) throw new InvalidDataException("Truncated app ZIP entry.");
                    }
                }
            }
            var assembly = AssemblyName.GetAssemblyName(Path.Combine(stage, AppInstaller.Exe));
            if (assembly.Name != "ForeverAddonUpdater" || assembly.Version.ToString(3) != Version.ToString() ||
                assembly.Version.Revision != 0)
                throw new InvalidDataException("The executable does not match the published version.");
            string problem;
            if (Catalog.Load(Path.Combine(stage, "catalog.json"), out problem) == null)
                throw new InvalidDataException("The app ZIP has an invalid catalog.");
        }
    }
}
