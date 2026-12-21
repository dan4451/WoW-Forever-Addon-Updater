using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ForeverUpdater
{
    static partial class PrototypeTests
    {
        static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        sealed class AppServer : HttpMessageHandler
        {
            internal string Feed, Download, Redirect = "https://release-assets.githubusercontent.com/file";
            internal byte[] Package;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var address = request.RequestUri.AbsoluteUri;
                Require(!request.Headers.Contains("x-api-key"), "No addon credentials in app requests");
                if (address == AppRelease.Feed + "?per_page=100")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Feed) });
                if (address == Download)
                {
                    var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                    response.Headers.Location = new Uri(Redirect);
                    return Task.FromResult(response);
                }
                Require(address == "https://release-assets.githubusercontent.com/file", "Only GitHub receives redirects");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Package) });
            }
        }

        static int RunTestUpdate()
        {
            var package = File.ReadAllBytes("input.zip");
            var release = new AppRelease { Version = new Version("42.0.0"), Digest = Hash(package) };
            AppInstaller.Begin(release, package, "Fixture folder", null, CancellationToken.None);
            return 0;
        }

        static async Task TestApplicationUpdate(string fixture, string target)
        {
            var root = Directory.CreateDirectory(Path.Combine(fixture, "app test")).FullName;
            var package = Path.Combine(root, "input.zip");
            const string catalog = "{\"addons\":[{\"projectId\":6124,\"slug\":\"auctionator\",\"version\":\"1.0\"}]}";
            using (var zip = new ZipArchive(File.Create(package), ZipArchiveMode.Create))
            {
                using (var file = zip.CreateEntry(AppInstaller.Exe).Open())
                using (var input = File.OpenRead(target)) input.CopyTo(file);
                using (var writer = new StreamWriter(zip.CreateEntry("catalog.json").Open())) writer.Write(catalog);
            }
            var bytes = File.ReadAllBytes(package);
            var expected = new AppRelease { Version = new Version("42.0.0"), Digest = Hash(bytes) };
            var feed = new JavaScriptSerializer().Serialize(new object[]
            {
                new { tag_name = "v43.0.0", draft = false, prerelease = true },
                new { tag_name = "v44.0.0", draft = true, prerelease = false },
                new { tag_name = "v42.0.0", draft = false, prerelease = false, body = "New version",
                    assets = new[] { new { browser_download_url = expected.Download, digest = "sha256:" + expected.Digest } } },
                new { tag_name = "v41.9.0", draft = false, prerelease = false }
            });
            Require(AppRelease.Select(feed, expected.Version, false) == null, "No reinstall or downgrade");
            var empty = AppRelease.Select(feed, expected.Version, true);
            Require(empty.Preview && empty.Digest == null && empty.InstallIssue.Contains("No files"),
                "Beta includes pre-releases, excludes drafts and explains an empty release");
            var wrongUrl = AppRelease.Select(feed.Replace("github.com/", "other.invalid/"), new Version("1.0.0"), false);
            var wrongDigest = AppRelease.Select(feed.Replace("sha256:", "sha1:"), new Version("1.0.0"), false);
            Require(wrongUrl.Digest == null && wrongUrl.InstallIssue.Contains(expected.FileName) &&
                wrongDigest.Digest == null && wrongDigest.InstallIssue.Contains("SHA-256"),
                "Missing Windows asset and invalid checksum have distinct explanations");
            var server = new AppServer { Feed = feed, Download = expected.Download, Package = bytes };
            var token = CancellationToken.None;
            using (var client = new HttpClient(server))
            {
                var selected = await AppRelease.Check(client, false, token);
                Require(selected.Version == expected.Version && selected.Notes == "New version" && selected.InstallIssue == null &&
                    (await selected.Fetch(client, token)).SequenceEqual(bytes), "Stable release and GitHub asset download");
                server.Redirect = "https://example.invalid/file";
                Throws<InvalidDataException>(() => selected.Fetch(client, token).GetAwaiter().GetResult());
                server.Redirect = "https://release-assets.githubusercontent.com/file";
                server.Package = new byte[] { 1, 2 };
                Throws<InvalidDataException>(() => selected.Fetch(client, token).GetAwaiter().GetResult());
            }
            var stage = Directory.CreateDirectory(Path.Combine(root, "stage")).FullName;
            var installed = new Version(Program.Version);
            Throws<InvalidDataException>(() => expected.Extract(bytes, stage, expected.Version));
            var unsafeZip = File.ReadAllBytes(Zip(fixture, "unexpected.zip", "../other.exe", "bad", "catalog.json", catalog));
            var invalid = new AppRelease { Version = expected.Version, Digest = Hash(unsafeZip) };
            Throws<InvalidDataException>(() => invalid.Extract(unsafeZip, stage, installed));
            Require(!File.Exists(Path.Combine(root, "other.exe")), "Foreign entries cannot escape staging");
            var wrong = new AppRelease { Version = new Version("42.1.0"), Digest = expected.Digest };
            var mismatch = Directory.CreateDirectory(Path.Combine(root, "mismatch")).FullName;
            Throws<InvalidDataException>(() => wrong.Extract(bytes, mismatch, installed));

            var exe = Path.Combine(root, AppInstaller.Exe);
            var manifest = Path.Combine(root, "catalog.json");
            var settings = Path.Combine(root, "addons-map.json");
            File.Copy(typeof(PrototypeTests).Assembly.Location, exe);
            var original = Hash(File.ReadAllBytes(exe));
            File.WriteAllText(manifest, "previous");
            File.WriteAllText(settings, "unchanged");
            expected.Extract(bytes, stage, installed);
            Throws<IOException>(() => AppInstaller.Replace(root, stage, () => { throw new IOException("launch failed"); }));
            Require(Hash(File.ReadAllBytes(exe)) == original && File.ReadAllText(manifest) == "previous",
                "A failed restart restores the old application and catalog");

            using (var process = Process.Start(new ProcessStartInfo(exe, "--test-self-update")
                { UseShellExecute = false, WorkingDirectory = root, CreateNoWindow = true }))
                Require(process.WaitForExit(35000) && process.ExitCode == 0, "Parent launches and hands off to the helper");
            var marker = Path.Combine(root, "restarted.txt");
            var end = DateTime.UtcNow.AddSeconds(12);
            while ((!File.Exists(marker) || Directory.GetFiles(root, "previous.exe", SearchOption.AllDirectories).Any())
                && DateTime.UtcNow < end) Thread.Sleep(50);
            Require(File.Exists(marker) && File.ReadAllText(marker) == "Fixture folder" &&
                File.ReadAllText(manifest) == catalog && File.ReadAllText(settings) == "unchanged" &&
                Hash(File.ReadAllBytes(exe)) == Hash(File.ReadAllBytes(target)), "Helper installs and relaunches in isolation");
            Console.WriteLine("App releases, checksum, ZIP validation, restart, settings and rollback passed.");
        }
    }
}
