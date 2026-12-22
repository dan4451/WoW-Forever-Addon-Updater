using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ForeverUpdater
{
    static partial class PrototypeTests
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Program.ConfigureFilePaths();
            if (args.Length > 0 && args[0] == "--finish-app-update")
            {
                AppInstaller.Finish(args);
                return 0;
            }
            if (args.Length > 0 && args[0] == "--test-self-update") return RunTestUpdate();
            // Live-feed retries must not stall the suite; production keeps the real pause.
            ReleaseClient.FeedRetryDelayMs = 0;
            if (args.SequenceEqual(new[] { "--wait-for-test" }))
            {
                Console.ReadLine();
                return 0;
            }

            var parent = Path.GetFullPath(Path.GetTempPath());
            var fixture = Path.Combine(parent, "ForeverUpdaterFixture-" + Guid.NewGuid().ToString("N"));
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "_forever_", "Interface", "AddOns")).FullName;
            try
            {
                TestApplicationUpdate(fixture, args[0]).GetAwaiter().GetResult();
                TestInstall(addons, fixture);
                TestInstallationPaths(fixture);
                TestLongStagingPath(fixture);
                TestGameProcess(addons, fixture);
                TestProviders(addons, fixture).GetAwaiter().GetResult();
                TestBigWigsLatest(fixture).GetAwaiter().GetResult();
                TestAtlasQuest(fixture).GetAwaiter().GetResult();
                TestAuctionatorAndBagnon(fixture).GetAwaiter().GetResult();
                TestCatalog(fixture).GetAwaiter().GetResult();
                TestCurseForgeSearch(fixture);
                TestDiscovery(fixture).GetAwaiter().GetResult();
                TestUnchangedToc(fixture).GetAwaiter().GetResult();
                TestPlaceholderCatalog(fixture).GetAwaiter().GetResult();
                TestLiveFeed(fixture).GetAwaiter().GetResult();
                TestFeedRedirects(fixture).GetAwaiter().GetResult();
                TestDownloadedZips(fixture);
                TestNewInstall(fixture);
                TestWindow(addons, fixture);
                var live = Installations.Detect().FirstOrDefault();
                if (live != null)
                {
                    var packages = Inventory.Scan(live);
                    Console.WriteLine("Live read-only scan: {0} packages, {1} addon folders.",
                        packages.Count, packages.Sum(package => package.Folders.Length));
                    Console.WriteLine("Live game process check: {0}.",
                        GameProcess.FindRunning(live).HasValue ? "running" : "closed");
                }
                Console.WriteLine("Passed inventory, version checks, provider integration, live feed, catalog manifest, " +
                    "CDN mirror fallback, ZIP validation, " +
                    "interrupted update recovery, rollback, game process detection, Downloads ZIP matching, new addon installation, and desktop window smoke tests.");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
            finally
            {
                if (String.Equals(Path.GetDirectoryName(fixture), parent.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase) && Directory.Exists(fixture))
                    Directory.Delete(fixture, true);
            }
        }

        static void TestGameProcess(string addons, string fixture)
        {
            var forever = Path.Combine(fixture, "_forever_");
            var other = Directory.CreateDirectory(Path.Combine(fixture, "_retail_")).FullName;
            using (var unrelated = StartGameFixture(other))
            {
                try
                {
                    Require(GameProcess.FindRunning(addons) == null, "Another WoW installation does not block updates");
                    using (var matching = StartGameFixture(forever))
                    {
                        try
                        {
                            Require(GameProcess.FindRunning(addons) == matching.Id, "The selected WoW installation blocks updates");
                            var addon = Inventory.Scan(addons).First();
                            Throws<IOException>(() => new Installer(addons).Apply(addon,
                                Path.Combine(fixture, "valid.zip"), null, CancellationToken.None));
                        }
                        finally { CloseGameFixture(matching); }
                    }
                    Require(GameProcess.FindRunning(addons) == null, "A fresh check succeeds after the matching process exits");
                }
                finally { CloseGameFixture(unrelated); }
            }
        }

        static Process StartGameFixture(string directory)
        {
            var executable = Path.Combine(directory, "Wow.exe");
            File.Copy(System.Reflection.Assembly.GetExecutingAssembly().Location, executable);
            return Process.Start(new ProcessStartInfo(executable, "--wait-for-test")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
            });
        }

        static void CloseGameFixture(Process process)
        {
            process.StandardInput.Close();
            if (process.WaitForExit(5000)) return;
            process.Kill();
            process.WaitForExit(5000);
            throw new Exception("The test process did not exit on its own.");
        }

        static void TestInstall(string addons, string fixture)
        {
            WriteAddon(addons, "BigWigs", "v427.8", "16001, 120107");
            WriteAddon(addons, "BigWigs_Core", "v427.8", "16001");
            WriteAddon(addons, "BigWigs_TheVoidspire", "v427.8", "120107");
            WriteAddon(addons, "BigWigs_SeparatePlugin", "2.0", "16001");
            WriteAddon(addons, "LFGForever", "2.5.0", "16001");
            var list = Inventory.Scan(addons);
            var boss = list.Single(addon => addon.Source.Folder == "BigWigs");
            Require(list.Count == 3 && boss.Folders.Length == 3, "Bundle grouping");
            Require(AddonVersion.Compare("1.16.2", "1.9.10") > 0 &&
                AddonVersion.Compare("#Details.20261107.15404.172", "Details.20261124.15450.172") < 0 &&
                AddonVersion.Compare("v5.6.9", "5.6.9") == 0, "Version order");

            var valid = Zip(fixture, "valid.zip", "wrapped/BigWigs/BigWigs.toc", Header("v429.1", "16001, 120107"),
                "wrapped/BigWigs_Core/BigWigs_Core.toc", Header("v429.1", "16001"),
                "wrapped/BigWigs_TheWorldcore/BigWigs_TheWorldcore.toc", Header("v429.1", "120107"));
            var traversal = Zip(fixture, "traversal.zip", "BigWigs/../escape.lua", "invalid");
            var wrongGame = Zip(fixture, "wrong-game.zip", "BigWigs/BigWigs.toc", Header("v429.1", "120107"));
            var wrongVersion = Zip(fixture, "wrong-version.zip", "BigWigs/BigWigs.toc", Header("v428.0", "16001"));
            var foreign = Zip(fixture, "foreign.zip", "BigWigs/BigWigs.toc", Header("v429.1", "16001"),
                "BigWigs_SeparatePlugin/BigWigs_SeparatePlugin.toc", Header("v429.1", "16001"));
            var installer = new Installer(addons);
            foreach (var invalid in new[] { traversal, wrongGame, wrongVersion, foreign })
                Throws<InvalidDataException>(() => installer.Apply(boss, invalid, "v429.1", CancellationToken.None));
            Require(Toc.Read(Path.Combine(addons, "BigWigs")).Version == "v427.8", "Invalid downloads leave files intact");
            Require(File.Exists(Path.Combine(addons, "BigWigs_SeparatePlugin", "original.lua")), "Independent addon preserved");

            // Simulate interruption after the old root was moved and the new root was placed.
            var storage = Path.Combine(Path.GetDirectoryName(addons), ".ForeverAddonUpdater");
            var interrupted = Path.Combine(storage, new string('1', 21) + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(interrupted, "backup"));
            Directory.CreateDirectory(Path.Combine(interrupted, "staged"));
            File.WriteAllLines(Path.Combine(interrupted, "changes"), new[] { "BigWigs", "1|BigWigs" });
            Directory.Move(Path.Combine(addons, "BigWigs"), Path.Combine(interrupted, "backup", "BigWigs"));
            WriteAddon(addons, "BigWigs", "v428.0", "16001");

            Require(installer.Apply(boss, valid, "v429.1", CancellationToken.None) == "v429.1", "Apply compatible ZIP");
            Require(Inventory.Scan(addons).Single(addon => addon.Source.Folder == "BigWigs").Folders.Contains("BigWigs_TheWorldcore"),
                "BigWigs' Worldcore module installs as part of its package");
            Require(!Directory.Exists(Path.Combine(addons, "BigWigs_TheVoidspire")) &&
                installer.HasBackup("BigWigs"), "Stale bundled folder is moved to backup");
            installer.Rollback("BigWigs");
            Require(Toc.Read(Path.Combine(addons, "BigWigs")).Version == "v427.8" &&
                File.Exists(Path.Combine(addons, "BigWigs_TheVoidspire", "original.lua")) &&
                !Directory.Exists(Path.Combine(addons, "BigWigs_TheWorldcore")) &&
                !installer.HasBackup("BigWigs"), "Rollback restores the original package after recovery");
        }

        static void TestLongStagingPath(string fixture)
        {
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "long-path", "_forever_", "Interface", "AddOns")).FullName;
            WriteAddon(addons, "Auctionator", "356", "16001");
            var relativeFolder = Path.Combine("Auctionator", new string('a', 70));
            var installedFolder = Directory.CreateDirectory(Path.Combine(addons, relativeFolder)).FullName;
            var filename = new string('b', Math.Max(16, 235 - installedFolder.Length)) + ".lua";
            var installedFile = Path.Combine(installedFolder, filename);
            File.WriteAllText(installedFile, "old");
            var zip = Zip(fixture, "long-path.zip", "Auctionator/Auctionator.toc", Header("357", "16001"),
                Path.Combine(relativeFolder, filename).Replace('\\', '/'), "new");

            var installer = new Installer(addons);
            installer.Apply(Inventory.Scan(addons).Single(), zip, "357", CancellationToken.None);
            Require(File.ReadAllText(installedFile) == "new", "ZIP staging accepts paths beyond 260 characters");
            installer.Rollback("Auctionator");
            Require(File.ReadAllText(installedFile) == "old", "Rollback restores a file from a long backup path");
        }

        static async Task TestProviders(string addons, string fixture)
        {
            var list = Inventory.Scan(addons);
            var boss = list.Single(addon => addon.Source.Folder == "BigWigs");
            var lfg = list.Single(addon => addon.Source.Folder == "LFGForever");
            using (var github = new ReleaseClient(null, new FixtureServer(false)))
            {
                var release = await github.Check(boss, CancellationToken.None);
                Require(release.CanInstall && release.Version == "v429.1" &&
                    release.Download.EndsWith("BigWigs-forever.zip"), "GitHub chooses the Forever package");
                var unavailable = await github.Check(lfg, CancellationToken.None);
                Require(unavailable.Page != null && !unavailable.CanInstall && unavailable.Status.Contains("manual"),
                    "No-key flow keeps provider link");
                var path = Path.Combine(fixture, "github-download.zip");
                release.Hash = new string('0', 64);
                try
                {
                    await github.Download(release, path, CancellationToken.None);
                    throw new Exception("A wrong checksum was accepted.");
                }
                catch (IOException error)
                {
                    Require(error.Message.Contains("checksum"), "Provider checksum validation");
                }
            }
            using (var github = new ReleaseClient(null, new FixtureServer(false, failDownload: true)))
            {
                var release = await github.Check(boss, CancellationToken.None);
                try
                {
                    await github.Download(release, Path.Combine(fixture, "failed-download.zip"), CancellationToken.None);
                    throw new Exception("An unavailable download was accepted.");
                }
                catch (HttpRequestException error)
                {
                    Require(error.Message.Contains("503") && Toc.Read(Path.Combine(addons, "BigWigs")).Version == boss.Version &&
                        File.ReadAllText(Path.Combine(addons, "BigWigs", "original.lua")) == "local original = true",
                        "A failed provider download leaves the existing addon intact");
                }
            }
            using (var curse = new ReleaseClient("test-key", new FixtureServer(true)))
            {
                var release = await curse.Check(lfg, CancellationToken.None);
                Require(release.CanInstall && release.Version == "2.10.0" && release.Page.EndsWith("/100"),
                    "CurseForge selects stable Forever files and resolves a generic filename");
            }
        }

        static async Task TestBigWigsLatest(string fixture)
        {
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "bigwigs", "_forever_", "Interface", "AddOns")).FullName;
            WriteAddon(addons, "BigWigs", "v430", "16001, 120107");
            var addon = Inventory.Scan(addons).Single();
            var manifest = Path.Combine(fixture, "bigwigs-catalog.json");
            File.WriteAllText(manifest, "{\"addons\":[{\"projectId\":2382,\"slug\":\"bigwigs\"," +
                "\"version\":\"v430-5-g063c5e8\",\"downloadUrl\":\"https://mediafilez.forgecdn.net/files/10203/96/BigWigs-v430-5-g063c5e8.zip\"}]}");
            string problem;
            var catalog = Catalog.Load(manifest, out problem);
            Require(catalog != null, "The BigWigs catalog fixture loaded: " + problem);

            const string feed = "{\"data\":[{\"id\":10200000,\"releaseType\":1,\"isAvailable\":true," +
                "\"displayName\":\"v430\",\"fileName\":\"BigWigs-v430.zip\",\"gameVersions\":[\"1.60.1\"]," +
                "\"downloadUrl\":\"https://edge.forgecdn.net/files/10200/0/BigWigs-v430.zip\"}]}";
            foreach (var proxyFeed in new[] { feed, null })
            {
                using (var client = new ReleaseClient(null,
                    new FixtureServer(false, proxyFeed: proxyFeed, bigWigsTag: "v431.1"), catalog))
                {
                    var release = await client.Check(addon, CancellationToken.None);
                    Require(release.CanInstall && release.Version == "v431.1" && release.Provider == "GitHub" &&
                        release.Download.EndsWith("/BigWigs-v431.1.zip"),
                        "BigWigs detects the newer GitHub release over older CurseForge metadata");
                }
            }

            using (var client = new ReleaseClient(null,
                new FixtureServer(false, proxyFeed: feed.Replace("v430", "v432"), bigWigsTag: "v431.1"), catalog))
            {
                var release = await client.Check(addon, CancellationToken.None);
                Require(release.CanInstall && release.Version == "v432" && release.Provider == "CurseForge (live)",
                    "BigWigs keeps a newer compatible CurseForge release when GitHub is older");
            }
        }

        static async Task TestAtlasQuest(string fixture)
        {
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "keyless", "_forever_", "Interface", "AddOns")).FullName;
            WriteAddon(addons, "AtlasQuest", "v5.6.9", "16001");
            var addon = Inventory.Scan(addons).Single();
            var zip = Zip(fixture, "atlasquest.zip", "AtlasQuest/AtlasQuest_Camelot.toc", Header("v5.8.0", "16001"));
            using (var client = new ReleaseClient(null, new FixtureServer(false, File.ReadAllBytes(zip))))
            {
                var release = await client.Check(addon, CancellationToken.None);
                Require(release.CanInstall && release.Download.EndsWith("/AtlasQuest-v5.8.0.zip"),
                    "AtlasQuest chooses the packaged GitHub release without an API key");
                var download = Path.Combine(fixture, "atlasquest-download.zip");
                await client.Download(release, download, CancellationToken.None);
                var installer = new Installer(addons);
                Require(installer.Apply(addon, download, release.Version, CancellationToken.None) == "v5.8.0",
                    "AtlasQuest installs the keyless release through the Forever TOC check");
            }
        }

        static async Task TestAuctionatorAndBagnon(string fixture)
        {
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "catalog", "_forever_", "Interface", "AddOns")).FullName;
            var downloads = Directory.CreateDirectory(Path.Combine(fixture, "catalog-downloads")).FullName;
            var modules = new[] { "BagBrother", "Bagnon_Bank", "Bagnon_Config", "Bagnon_GuildBank" };
            WriteAddon(addons, "Auctionator", "357", "16001");
            File.AppendAllText(Path.Combine(addons, "Auctionator", "Auctionator.toc"),
                "## X-Website: https://www.curseforge.com/wow/addons/auctionator\n");
            WriteAddon(addons, "Bagnon", "12.1.14", "16001");
            foreach (var module in modules)
                WriteAddon(addons, module, "", "16001");

            var inventory = Inventory.Scan(addons);
            Require(inventory.Count == 2, "Auctionator and the Bagnon bundle each appear once");
            var auctionator = inventory.Single(addon => addon.Source.Folder == "Auctionator");
            var bagnon = inventory.Single(addon => addon.Source.Folder == "Bagnon");
            Require(auctionator.Source.ProjectId == 6124 && bagnon.Source.ProjectId == 1592 &&
                new HashSet<string>(bagnon.Folders).SetEquals(modules.Concat(new[] { "Bagnon" })),
                "The catalog resolves both CurseForge projects and groups Bagnon's bundled folders");

            using (var client = new ReleaseClient(null, new FixtureServer(false)))
            {
                foreach (var addon in inventory)
                {
                    var release = await client.Check(addon, CancellationToken.None);
                    Require(release.Status.StartsWith("No CurseForge feed response") && !release.CanInstall &&
                        release.Page == "https://www.curseforge.com/wow/addons/" + addon.Source.Folder.ToLowerInvariant() + "/files/all",
                        "Checking without a key offers the official release page for " + addon.Source.Name);
                }
            }

            Zip(downloads, "Auctionator-358.zip", "Auctionator/Auctionator.toc", Header("358", "16001"));
            Zip(downloads, "Bagnon-12.1.16.zip", new[] { "Bagnon/Bagnon.toc", Header("12.1.16", "16001") }
                .Concat(modules.SelectMany(module => new[] { module + "/" + module + ".toc", Header("", "16001") })).ToArray());
            var plan = DownloadedZips.Scan(downloads, inventory, CancellationToken.None);
            Require(plan.Matches.Length == 2 && plan.Matches.All(match => match.Comparison > 0),
                "Downloads matches newer ZIPs for both packages");
            var installer = new Installer(addons);
            var update = plan.Matches.Single(match => match.Addon == bagnon);
            installer.Apply(bagnon, update.Archive, update.Version, CancellationToken.None);
            Require(Inventory.Scan(addons).Single(addon => addon.Source.Folder == "Bagnon").Version == "12.1.16" &&
                modules.All(module => !File.Exists(Path.Combine(addons, module, "original.lua"))),
                "Updating Bagnon replaces each bundled folder along with the main addon");
            installer.Rollback("Bagnon");
            Require(modules.All(module => File.Exists(Path.Combine(addons, module, "original.lua"))),
                "Rolling back Bagnon restores its bundled folders");
        }

        static void TestDownloadedZips(string fixture)
        {
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "download-test", "_forever_", "Interface", "AddOns")).FullName;
            var downloads = Directory.CreateDirectory(Path.Combine(fixture, "downloads")).FullName;
            var nested = Directory.CreateDirectory(Path.Combine(downloads, "old")).FullName;
            WriteAddon(addons, "AtlasLootClassic", "1.3.2", "16001");
            WriteAddon(addons, "AtlasBIStooltips", "1.0.1", "16001");
            WriteAddon(addons, "LFGForever", "2.5.0", "16001");
            WriteAddon(addons, "BetterFishing", "67", "16001");

            Zip(downloads, "AtlasLoot.zip", "wrapper\\AtlasLootClassic\\AtlasLootClassic_Forever.toc", Header("1.5.5", "16001"),
                "wrapper\\AtlasBIStooltips\\AtlasBIStooltips.toc", Header("1.0.1", "16001"));
            Zip(downloads, "LFGForever.zip", "LFGForever/LFGForever.toc", Header("2.10.0", "16001"));
            Zip(downloads, "LFGForever (1).zip", "LFGForever/LFGForever.toc", Header("2.10.0", "16001"));
            Zip(downloads, "LFGForever older.zip", "LFGForever/LFGForever.toc", Header("2.9.0", "16001"));
            Zip(downloads, "LFGForever-retail.zip", "LFGForever/LFGForever.toc", Header("90.0.0", "120107"));
            Zip(downloads, "LFGForever-nolib.zip", "LFGForever/LFGForever.toc", Header("91.0.0", "16001"));
            Zip(downloads, "Another project.zip", "LFGForever/LFGForever.toc",
                Header("92.0.0", "16001") + "## X-Curse-Project-ID: 123\n");
            Zip(downloads, "BetterFishing-66.zip", "BetterFishing/BetterFishing.toc", Header("66", "16001"));
            Zip(downloads, "Uninstalled addon.zip", "Uninstalled/Uninstalled.toc", Header("99.0.0", "16001"));
            Zip(downloads, "Unsafe paths.zip", "LFGForever/LFGForever.toc", Header("99.0.0", "16001"),
                "LFGForever/../outside.txt", "unsafe");
            Zip(nested, "Do not recurse.zip", "LFGForever/LFGForever.toc", Header("99.0.0", "16001"));
            File.WriteAllText(Path.Combine(downloads, "Broken archive.zip"), "incomplete download");

            var plan = DownloadedZips.Scan(downloads, Inventory.Scan(addons), CancellationToken.None);
            var updates = plan.Matches.Where(match => match.Comparison > 0).ToArray();
            Require(plan.Checked == 11 && plan.Matches.Length == 3 && updates.Length == 2 &&
                plan.Matches.Single(match => match.Addon.Source.Folder == "BetterFishing").Comparison < 0,
                "Downloads picks one candidate per installed package and identifies older ZIPs");
            Require(updates.Single(update => update.Addon.Source.Folder == "LFGForever").Version == "2.10.0",
                "Matching checks actual TOC versions and ignores older, incompatible and unsafe ZIPs");
            var installer = new Installer(addons);
            foreach (var update in updates)
            {
                Require(installer.Apply(update.Addon, update.Archive, update.Version, CancellationToken.None) == update.Version,
                    "Each matched ZIP installs");
                Require(installer.HasBackup(update.Addon.Source.Folder) && File.Exists(update.Archive),
                    "Downloads updates keep the source ZIP and produce a rollback copy");
            }
            var rescanned = DownloadedZips.Scan(downloads, Inventory.Scan(addons), CancellationToken.None);
            Require(rescanned.Matches.Count(match => match.Comparison == 0) == 2 &&
                !rescanned.Matches.Any(match => match.Comparison > 0), "Already-installed ZIPs are recognized and skipped");
        }

        static void TestNewInstall(string fixture)
        {
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "new-install", "_forever_", "Interface", "AddOns")).FullName;
            var installer = new Installer(addons);
            var core = Zip(fixture, "first-addon.zip", "FreshAddon/FreshAddon.toc", Header("1.0", "16001"),
                "FreshAddon/main.lua", "local original = true");
            installer.InstallNew(core, CancellationToken.None);
            Require(Inventory.Scan(addons).Single().Source.Folder == "FreshAddon" &&
                File.Exists(Path.Combine(addons, "FreshAddon", "main.lua")) && File.Exists(core) &&
                !installer.HasBackup("FreshAddon"), "A new addon installs from a ZIP without a previous version");

            var mix = Zip(fixture, "collision.zip", "FreshAddon/FreshAddon.toc", Header("2.0", "16001"),
                "AnotherAddon/AnotherAddon.toc", Header("1.0", "16001"));
            Throws<IOException>(() => installer.InstallNew(mix, CancellationToken.None));
            Require(Inventory.Scan(addons).Single().Version == "1.0" &&
                !Directory.Exists(Path.Combine(addons, "AnotherAddon")), "A collision leaves every folder from the ZIP untouched");

            var wrapped = Zip(fixture, "wrapped-addons.zip",
                "release/AnotherAddon/AnotherAddon_Forever.toc", Header("1.0", "16001"),
                "release/ThirdAddon/ThirdAddon_Camelot.toc", Header("1.1", "16001"), "release/README.txt", "docs");
            var flat = Zip(fixture, "flat-addon.zip", "FlatAddon_Camelot.toc", "## Interface: 16001\n",
                "scripts/main.lua", "local ready = true");
            installer.InstallNew(wrapped, CancellationToken.None);
            installer.InstallNew(flat, CancellationToken.None);
            Require(Inventory.Scan(addons).Count == 4 &&
                File.Exists(Path.Combine(addons, "FlatAddon", "scripts", "main.lua")), "Wrapped and flat archives install correctly");

            var bundle = Zip(fixture, "bundled-addon.zip", "BigWigs/BigWigs.toc", Header("v429.1", "16001, 120107"),
                "BigWigs_TheVoidspire/BigWigs_TheVoidspire.toc", Header("v429.1", "120107"));
            installer.InstallNew(bundle, CancellationToken.None);
            Require(Inventory.Scan(addons).Single(addon => addon.Source.Folder == "BigWigs").Folders.Length == 2,
                "A known package can include companion modules for other WoW editions");

            var mixed = Zip(fixture, "mixed-flavors.zip", "NewForever/NewForever.toc", Header("1.0", "16001"),
                "RetailAddon/RetailAddon.toc", Header("1.0", "120107"));
            var traversal = Zip(fixture, "new-traversal.zip", "Invalid/Invalid.toc", Header("1.0", "16001"),
                "Invalid/../escape.lua", "invalid");
            Throws<InvalidDataException>(() => installer.InstallNew(mixed, CancellationToken.None));
            Throws<InvalidDataException>(() => installer.InstallNew(traversal, CancellationToken.None));
            Require(!Directory.Exists(Path.Combine(addons, "NewForever")) && !File.Exists(Path.Combine(addons, "escape.lua")),
                "An incompatible or unsafe archive leaves no partially installed addon");
            var custom = Zip(fixture, "custom-bundle.zip",
                "Panel/Panel.toc", Header("1.0", "16001") + "## Dependencies: FrameRoot\n",
                "FrameRoot/FrameRoot.toc", Header("1.0", "16001"));
            installer.InstallNew(custom, CancellationToken.None);
            var package = Inventory.Scan(addons).Single(item => item.Source.Folder == "FrameRoot");
            Require(package.Folders.Contains("Panel"), "An archive can identify its main folder by required dependencies");
            var upgrade = Zip(fixture, "custom-upgrade.zip", "FrameRoot/FrameRoot.toc", Header("1.1", "16001"),
                "Panel/Panel.toc", Header("1.1", "16001"));
            installer.Apply(package, upgrade, "1.1", CancellationToken.None);
            Require(Inventory.Scan(addons).Single(item => item.Source.Folder == "FrameRoot").Folders.Contains("Panel"),
                "A local update retains the original ZIP's companion ownership");
        }

        static void TestInstallationPaths(string fixture)
        {
            var root = Directory.CreateDirectory(Path.Combine(fixture, "installations")).FullName;
            var custom = Path.Combine(root, "Custom WoW");
            var forever = Path.Combine(custom, "_forever_");
            var first = Directory.CreateDirectory(Path.Combine(forever, "Interface", "AddOns")).FullName;
            var second = Directory.CreateDirectory(Path.Combine(root, "Blizzard", "World of Warcraft", "_forever_",
                "Interface", "AddOns")).FullName;
            var retail = Directory.CreateDirectory(Path.Combine(custom, "_retail_")).FullName;
            var retailAddons = Directory.CreateDirectory(Path.Combine(retail, "Interface", "AddOns")).FullName;
            var candidates = Installations.Find(new[] { "", "invalid", "X:\0bad", custom, retail, forever + "\\",
                Path.Combine(root, "missing"), Path.Combine(root, "Blizzard", "World of Warcraft") },
                new[] { root, root });
            Require(candidates.SequenceEqual(new[] { first, second }), "Registry and common paths combine without duplicates");
            Require(Installations.Find(new string[0], new[] { root }).Single() == second,
                "Common drive paths include Blizzard installations");
            Require(Installations.Find(new[] { retail }, new string[0]).Single() == first &&
                Installations.ValidFolder(retailAddons) == null, "A sibling client locates only the Forever folder");
            var preference = Path.Combine(root, "settings", "addons-folder.txt");
            Require(Installations.Read(preference) == null && Installations.Save(preference, custom) &&
                Installations.Read(preference) == first, "A custom game folder persists as its AddOns path");
            Require(!Installations.Save(preference, retailAddons) && Installations.Read(preference) == first,
                "An invalid selection preserves the last good choice");
            Require(Installations.Save(preference, second) && Installations.Read(preference) == second,
                "A later selection replaces the saved choice");
            File.WriteAllText(preference, Path.Combine(root, "removed"));
            Require(Installations.ValidFolder(Installations.Read(preference)) == null,
                "Missing saved paths return to discovery");
            File.WriteAllText(preference, "bad\0path");
            Require(Installations.ValidFolder(Installations.Read(preference)) == null,
                "A corrupt preference cannot prevent launch");
            Console.WriteLine("Saved folder validation, Blizzard paths and multiple installations passed.");
        }

        static void TestWindow(string addons, string fixture)
        {
            var downloads = Directory.CreateDirectory(Path.Combine(fixture, "window-downloads")).FullName;
            Zip(downloads, "LFGForever.zip", "LFGForever/LFGForever.toc", Header("2.10.0", "16001"));
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var dialog = new SearchDialog("Tiny Hint", null, new List<SearchHit>()))
            {
                dialog.ShowInTaskbar = false;
                dialog.StartPosition = FormStartPosition.Manual;
                dialog.Location = new Point(-16000, -16000);
                dialog.Show();
                var controls = dialog.Controls.OfType<TableLayoutPanel>().Single().Controls;
                var search = controls.OfType<TableLayoutPanel>().Single();
                search.Controls.OfType<TextBox>().Single().Text = "42123";
                search.Controls.OfType<Button>().Single().PerformClick();
                controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>()
                    .Single(button => button.Text == "Track this addon").PerformClick();
                Require(dialog.Selected != null && dialog.Selected.ProjectId == 42123,
                    "A user can select a project ID when search is offline");
            }
            var preference = Path.Combine(fixture, "window-preference.txt");
            Require(Installations.Save(preference, addons), "Prepare an isolated saved folder");
            using (var window = new MainWindow(null, downloads, folderPreference: preference))
            {
                window.ShowInTaskbar = false;
                window.StartPosition = FormStartPosition.Manual;
                window.Location = new Point(-16000, -16000);
                window.Show();
                var grid = window.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<DataGridView>().Single();
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (grid.Rows.Count != 3 && DateTime.UtcNow < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Require(grid.Rows.Count == 3 && grid.Columns.Count == 4 && grid.Height > 200, "Window loads the scanned grid");
                var version = window.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<FlowLayoutPanel>()
                    .SelectMany(panel => panel.Controls.OfType<Label>()).Single(label => label.AccessibleName == "Updater version");
                Require(version.Visible && version.Text == "v" + typeof(MainWindow).Assembly.GetName().Version.ToString(3) &&
                    version.Right <= version.Parent.ClientSize.Width, "The updater heading shows the executable version");
                var metadata = FileVersionInfo.GetVersionInfo(typeof(MainWindow).Assembly.Location);
                Require(metadata.CompanyName == "dan4451" && metadata.ProductName == "WoW Forever Addon Updater" &&
                    metadata.ProductVersion == typeof(MainWindow).Assembly.GetName().Version.ToString() &&
                    metadata.LegalCopyright.Contains("dan4451"), "Windows metadata identifies the project and maintainer");
                Require(window.Icon != null && version.Parent.Controls.OfType<PictureBox>().Single().Image != null,
                    "The updater icon is present in the window and heading");
                using (var license = new StreamReader(typeof(MainWindow).Assembly.GetManifestResourceStream("LICENSE")))
                    Require(license.ReadToEnd().Contains("Copyright (c) 2026 dan4451"), "The MIT notice ships in the app");
                Require(version.Parent.Controls.OfType<Button>().Single(b => b.Text == "Check for app updates").Enabled &&
                    version.Parent.Controls.OfType<ComboBox>().Single().Items.Count == 2, "App updates and channel selector are available");
                var zipButton = window.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<FlowLayoutPanel>()
                    .SelectMany(panel => panel.Controls.OfType<Button>()).Single(button => button.Text == "Update all ZIPs");
                Require(zipButton.Enabled, "The Downloads update button is available after scanning");
                foreach (var row in grid.Rows.Cast<DataGridViewRow>())
                    Require(row.Cells[3].Value.ToString() == "Ready to check", "Startup performs only a local scan");
                zipButton.PerformClick();
                deadline = DateTime.UtcNow.AddSeconds(5);
                while ((!zipButton.Enabled || !grid.Rows.Cast<DataGridViewRow>().Any(row =>
                    Equals(row.Cells[0].Value, "LFG Forever") && Equals(row.Cells[1].Value, "2.10.0"))) &&
                    DateTime.UtcNow < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Require(zipButton.Enabled && Equals(grid.Rows.Cast<DataGridViewRow>()
                    .Single(row => Equals(row.Cells[0].Value, "LFG Forever")).Cells[1].Value, "2.10.0") &&
                    new Installer(addons).HasBackup("LFGForever"), "The Downloads button installs and refreshes the addon row");
                zipButton.PerformClick();
                deadline = DateTime.UtcNow.AddSeconds(5);
                while (!zipButton.Enabled && DateTime.UtcNow < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Require(zipButton.Enabled && Equals(grid.Rows.Cast<DataGridViewRow>()
                    .Single(row => Equals(row.Cells[0].Value, "LFG Forever")).Cells[3].Value, "ZIP matches installed version"),
                    "The Downloads button reports the matching installed version on a second run");
                var preview = Environment.GetEnvironmentVariable("FOREVER_UPDATER_TEST_PREVIEW");
                if (!String.IsNullOrEmpty(preview))
                {
                    using (var bitmap = new Bitmap(window.Width, window.Height))
                    {
                        window.DrawToBitmap(bitmap, new Rectangle(0, 0, window.Width, window.Height));
                        bitmap.Save(preview, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                window.Close();
            }

            var empty = Directory.CreateDirectory(Path.Combine(fixture, "empty-window", "_forever_", "Interface", "AddOns")).FullName;
            var first = Zip(downloads, "starter.zip", "Starter/Starter.toc", Header("1.0", "16001"));
            var second = Zip(downloads, "second.zip", "Second/Second.toc", Header("1.0", "16001"));
            using (var window = new MainWindow(empty, downloads, folderPreference: preference))
            {
                window.ShowInTaskbar = false;
                window.StartPosition = FormStartPosition.Manual;
                window.Location = new Point(-16000, -16000);
                window.Show();
                var layout = window.Controls.OfType<TableLayoutPanel>().Single();
                var grid = layout.Controls.OfType<DataGridView>().Single();
                var install = layout.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.OfType<Button>())
                    .Single(button => button.Text == "Install new ZIPs");
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!install.Enabled && DateTime.UtcNow < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                var check = layout.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.OfType<Button>())
                    .Single(button => button.Text == "Check for updates");
                Require(grid.Rows.Count == 0 && install.Enabled && check.Enabled,
                    "An empty AddOns folder can be checked after files are copied in");
                WriteAddon(empty, "OtherEdition", "@project-version@", "120107");
                check.PerformClick();
                while (!check.Enabled && DateTime.UtcNow < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Require(grid.Rows.Count == 1 && Equals(grid.Rows[0].Cells[1].Value, "Unknown") &&
                    Equals(grid.Rows[0].Cells[3].Value, "Forever compatibility unverified"),
                    "Check refreshes a running window and labels placeholder versions");
                var setup = window.InstallNewZips(new[] { first, second });
                while (!setup.IsCompleted && DateTime.UtcNow < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Require(setup.Status == TaskStatus.RanToCompletion && grid.Rows.Count == 3,
                    "The file-picker handler installs multiple new ZIPs and refreshes the grid");
                Require(Installations.Read(preference) == addons, "An explicit launch folder leaves the saved choice intact");
                window.Close();
            }
        }

        static string Header(string version, string game)
        {
            return "## Interface: " + game + "\n## Version: " + version + "\n";
        }

        static void WriteAddon(string addons, string name, string version, string game)
        {
            var root = Directory.CreateDirectory(Path.Combine(addons, name)).FullName;
            File.WriteAllText(Path.Combine(root, name + ".toc"), Header(version, game));
            File.WriteAllText(Path.Combine(root, "original.lua"), "local original = true");
        }

        static string Zip(string root, string name, params string[] pairs)
        {
            var path = Path.Combine(root, name);
            using (var archive = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
            {
                for (var i = 0; i < pairs.Length; i += 2)
                    using (var writer = new StreamWriter(archive.CreateEntry(pairs[i]).Open()))
                        writer.Write(pairs[i + 1]);
            }
            return path;
        }

        static void Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception("Expected " + typeof(T).Name);
        }

        static void Require(bool condition, string description)
        {
            if (!condition) throw new Exception(description);
        }

        static void TestCurseForgeSearch(string fixture)
        {
            var json = "{\"data\":[{\"id\":1704637,\"name\":\"Disenchantry\",\"slug\":\"disenchantry\"," +
                "\"summary\":\"Disenchant bag items.\",\"downloadCount\":1299874," +
                "\"dateReleased\":\"2026-12-12T05:33:16.96Z\"," +
                "\"latestFiles\":[{\"fileName\":\"Disenchantry-1.3.8.zip\"}]}," +
                "{\"id\":999,\"name\":\"Small Mod\",\"slug\":\"small-mod\",\"downloadCount\":5}]," +
                "\"pagination\":{\"index\":0,\"pageSize\":20,\"resultCount\":2,\"totalCount\":2}}";
            var hits = CurseForgeSearch.ParseHits(json);
            Require(hits.Count == 2 && hits[0].ProjectId == 1704637 &&
                hits[0].Downloads > hits[1].Downloads &&
                hits[0].FileName == "Disenchantry-1.3.8.zip" &&
                hits[0].Released == "2026-12-12T05:33:16.96Z", "search results parse and sort by downloads");
            Require(CurseForgeSearch.SlugCandidate("Details!") == "details" &&
                CurseForgeSearch.SlugCandidate("BigWigs-v430") == "bigwigs-v430", "folder names normalize to slug candidates");
            var folder = "ZZMapTest" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var root = Directory.CreateDirectory(Path.Combine(fixture, "mapping", "_forever_", "Interface", "AddOns")).FullName;
            var other = Directory.CreateDirectory(Path.Combine(fixture, "second", "_forever_", "Interface", "AddOns")).FullName;
            WriteAddon(root, folder, "1.0", "16001");
            WriteAddon(other, folder, "1.0", "16001");
            Inventory.AssignUserMap(root, folder, 424242);
            Inventory.AssignUserMap(root, "AnotherAddon", 424243);
            Require(Inventory.Scan(root).Single().Source.ProjectId == 424242 && !Inventory.Scan(other).Single().Tracked,
                "Mappings persist only in the selected installation");
            Inventory.AssignUserMap(root, folder, 424244);
            Require(Inventory.Scan(root).Single().Source.ProjectId == 424244, "User can correct a previous match");
            Console.WriteLine("curseforge-search: parse/sort/slug/user-map round-trip passed");
        }

        sealed class DiscoveryServer : HttpMessageHandler
        {
            internal byte[] Archive;
            internal string Hits, Query;
            internal int FileRequests;
            internal bool Fail;
            internal string Version = "1.4.0";

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var uri = request.RequestUri;
                Require(!request.Headers.Contains("x-api-key"), "Search and feed stay keyless");
                if (Fail) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                if (uri.Host == "mediafilez.forgecdn.net")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Archive) });
                Require(uri.Host == "api.curse.tools", "Discovery uses the existing community provider");
                string json;
                if (uri.AbsolutePath.EndsWith("/search"))
                {
                    Query = uri.Query;
                    json = "{\"data\":[" + Hits + "]}";
                }
                else
                {
                    FileRequests++;
                    Require(uri.AbsolutePath == "/v1/cf/mods/42123/files", "Only the identified project is queried");
                    string digest;
                    using (var sha = System.Security.Cryptography.SHA1.Create())
                        digest = BitConverter.ToString(sha.ComputeHash(Archive)).Replace("-", "");
                    json = "{\"data\":[{\"id\":1234567,\"releaseType\":1,\"isAvailable\":true," +
                        "\"fileName\":\"TinyHint-" + Version + ".zip\",\"gameVersions\":[\"1.60.1\"]," +
                        "\"hashes\":[{\"algo\":1,\"value\":\"" + digest + "\"}]," +
                        "\"downloadUrl\":\"https://mediafilez.forgecdn.net/files/1234/567/TinyHint.zip\"}]}";
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
            }
        }

        static async Task TestDiscovery(string fixture)
        {
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "discovery", "_forever_", "Interface", "AddOns")).FullName;
            var root = Directory.CreateDirectory(Path.Combine(addons, "TinyHint")).FullName;
            var header = Header("@project-version@", "16001") + "## Title: Tiny Hint\n## Author: SampleOwner\n";
            File.WriteAllText(Path.Combine(root, "TinyHint.toc"), header);
            var addon = Inventory.Scan(addons).Single();
            var archive = Zip(fixture, "hint.zip", "TinyHint/TinyHint.toc", header,
                "TinyHint/feature.lua", "local enabled = true", "SidePanel/SidePanel.toc", Header("1.4.0", "16001"));
            const string match = "{\"id\":42123,\"name\":\"Tiny Hint\",\"slug\":\"tiny-hint\"," +
                "\"authors\":[{\"name\":\"SampleOwner\"}],\"latestFiles\":[{\"fileName\":\"TinyHint-1.4.0.zip\"}]}";
            var server = new DiscoveryServer { Archive = File.ReadAllBytes(archive) };
            var token = CancellationToken.None;
            var installer = new Installer(addons);
            using (var client = new ReleaseClient(null, server))
            {
                server.Hits = match.Replace("SampleOwner", "OtherOwner");
                var result = await client.Check(addon, token);
                Require(result.Candidates.Count == 1 && result.Discovered == null && server.FileRequests == 0,
                    "A matching title alone never authorizes an update");
                server.Hits = match + "," + match.Replace("42123", "42124");
                result = await client.Check(addon, token);
                Require(!result.CanInstall && result.Candidates.Count == 2 && server.FileRequests == 0,
                    "Ambiguous results wait for user confirmation");
                server.Fail = true;
                Require((await client.Check(addon, token)).Status.Contains("Search failed"), "Search errors stay on the affected row");
                server.Fail = false;
                server.Hits = match;
                result = await client.Check(addon, token);
                Require(server.Query.Contains("Tiny%20Hint") && result.Discovered.ProjectId == 42123 &&
                    result.NeedsReview && !result.CanInstall && !result.Newer && result.Version == "1.4.0",
                    "Unknown installed version requires an individual review, even for a strong match");
                var downloaded = Path.Combine(fixture, "downloaded-hint.zip");
                await client.Download(result, downloaded, token);
                installer.Apply(addon, downloaded, result.Version, token, result);
                var installed = Inventory.Scan(addons).Single();
                Require(installed.Source.ProjectId == 42123 && installed.FileId == 1234567 &&
                    installed.Version == "1.4.0" && installed.Folders.Contains("SidePanel"),
                    "A verified release supplies the placeholder baseline and remembers its companion folder");
                server.Query = null;
                Require((await client.Check(installed, token)).Status.StartsWith("Current on") && server.Query == null,
                    "A new scan checks the recorded project directly");
                var next = Zip(fixture, "hint-next.zip", "TinyHint/TinyHint.toc", Header("1.5.0", "16001"));
                installer.Apply(installed, next, "1.5.0", token);
                Require(!Directory.Exists(Path.Combine(addons, "SidePanel")), "Retired companion goes to backup");
                installer.Rollback("TinyHint");
                Require(Inventory.Scan(addons).Single().Version == "1.4.0", "Rollback restores the release baseline");
                var lua = Path.Combine(root, "feature.lua");
                var date = File.GetLastWriteTimeUtc(lua);
                File.WriteAllText(lua, "local enabled = null", new UTF8Encoding(false));
                File.SetLastWriteTimeUtc(lua, date);
                Require(Inventory.Scan(addons).Single(item => item.Source.Folder == "TinyHint").FileId == 0,
                    "Changing files outside the updater invalidates a placeholder baseline");
                Throws<IOException>(() => installer.Rollback("TinyHint"));
                File.WriteAllText(lua, "local enabled = true", new UTF8Encoding(false));
                File.SetLastWriteTimeUtc(lua, date);
                installer.Rollback("TinyHint");
                Require(Inventory.Scan(addons).Single().Source.ProjectId == 0, "Rollback removes inferred project data");

                File.WriteAllText(Path.Combine(root, "TinyHint_Forever.toc"), Header("1.2", "16001"));
                File.WriteAllText(Path.Combine(root, "TinyHint.toc"), Header("9.0", "120000") +
                    "## X-Website: https://www.curseforge.com/wow/addons/tiny-hint/files\n");
                addon = Inventory.Scan(addons).Single();
                result = await client.Check(addon, token);
                Require(server.Query.Contains("slug=tiny-hint") && addon.Version == "1.2" && result.CanInstall,
                    "An explicit base TOC project link resolves without replacing the flavor version");
                var wrongProject = Zip(fixture, "wrong-project.zip",
                    "TinyHint/TinyHint_Forever.toc", Header("1.4.0", "16001"),
                    "TinyHint/TinyHint.toc", Header("1.4.0", "120000") + "## X-Curse-Project-ID: 11111\n");
                Throws<InvalidDataException>(() => installer.Apply(addon, wrongProject, result.Version, token, result));
                Require(Inventory.Scan(addons).Single().Version == "1.2", "Reject a foreign ID in the base manifest");
                File.AppendAllText(Path.Combine(root, "TinyHint.toc"), "## X-Curse-Project-ID: 42123\n");
                WriteAddon(addons, "TinyConfig", "1.2", "16001");
                File.AppendAllText(Path.Combine(addons, "TinyConfig", "TinyConfig.toc"),
                    "## X-Curse-Project-ID: 42123\n## RequiredDeps: TinyHint\n");
                WriteAddon(addons, "TinyHint_Plugin", "1.2", "16001");
                var scan = Inventory.Scan(addons);
                Require(scan.Count == 2 && scan.Single(item => item.Source.Folder == "TinyHint").Folders.Contains("TinyConfig"),
                    "Required modules with the same project group together and similarly named plugins stay independent");
            }
            Console.WriteLine("Discovery, source review, version baselines, dynamic bundles and rollback passed.");
        }

        static async Task TestUnchangedToc(string fixture)
        {
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "unchanged", "_forever_", "Interface", "AddOns")).FullName;
            var root = Directory.CreateDirectory(Path.Combine(addons, "TinyHint")).FullName;
            var header = Header("v1.7.4", "16001") + "## X-Curse-Project-ID: 42123\n";
            File.WriteAllText(Path.Combine(root, "TinyHint.toc"), header);
            var archive = Zip(fixture, "unchanged.zip", "TinyHint/TinyHint_Forever.toc", header,
                "TinyHint/TinyHint.toc", header, "TinyHint/feature.lua", "local enabled = true");
            var token = CancellationToken.None;
            var installer = new Installer(addons);
            var addon = Inventory.Scan(addons).Single();
            var server = new DiscoveryServer { Archive = File.ReadAllBytes(archive), Version = "1.7.5" };
            using (var client = new ReleaseClient(null, server))
            {
                var release = await client.Check(addon, token);
                Require(release.CanInstall && release.ProjectId == 42123, "Live file belongs to the installed project");
                Action apply = () => installer.Apply(addon, archive, release.Version, token, release);
                Throws<InvalidDataException>(() => installer.Apply(addon, archive, null, token));
                release.FromCatalog = true;
                Throws<InvalidDataException>(apply);
                release.FromCatalog = false;
                release.ProjectId++;
                Throws<InvalidDataException>(apply);
                release.ProjectId--;
                var digest = release.Hash;
                release.Hash = null;
                Throws<InvalidDataException>(apply);
                release.Hash = new string('0', 40);
                Throws<IOException>(apply);
                release.Hash = digest;
                var older = Zip(fixture, "older.zip", "TinyHint/TinyHint.toc", header.Replace("1.7.4", "1.7.3"));
                server.Archive = File.ReadAllBytes(older);
                var other = await client.Check(addon, token);
                Throws<InvalidDataException>(() => installer.Apply(addon, older, other.Version, token, other));
                Require(!installer.HasBackup("TinyHint") && Inventory.Scan(addons).Single().Version == "v1.7.4",
                    "Rejected packages leave the installed addon intact");

                server.Archive = File.ReadAllBytes(archive);
                Throws<UnchangedTocException>(apply);
                var prompts = 0;
                var accepted = await MainWindow.ApplyCheckedRelease(installer, addon, archive, release, token, prompt =>
                {
                    prompts++;
                    Require(prompt.Contains("TinyHint") && prompt.Contains("v1.7.4") && prompt.Contains("1.7.5") &&
                        prompt.Contains("1234567"), "Prompt identifies the addon, versions and file");
                    return false;
                });
                Require(!accepted && prompts == 1 && !installer.HasBackup("TinyHint") && release.CanInstall &&
                    Inventory.Scan(addons).Single().Version == "v1.7.4", "Declining skips the update and allows retry");
                var changed = false;
                try
                {
                    await MainWindow.ApplyCheckedRelease(installer, addon, archive, release, token, prompt =>
                    {
                        File.AppendAllText(Path.Combine(root, "TinyHint.toc"), "## Author: Changed\n");
                        return true;
                    });
                }
                catch (IOException error) { changed = error.Message.Contains("changed on disk"); }
                Require(changed && !installer.HasBackup("TinyHint"), "Approval rechecks the addon after the prompt");
                File.WriteAllText(Path.Combine(root, "TinyHint.toc"), header);
                accepted = await MainWindow.ApplyCheckedRelease(installer, addon, archive, release, token, prompt =>
                {
                    prompts++;
                    return true;
                });
                Require(accepted && prompts == 2 && installer.HasBackup("TinyHint"), "Approval installs once with a backup");
                addon = Inventory.Scan(addons).Single();
                Require(addon.Version == "1.7.5" && addon.TocVersion == "v1.7.4" && addon.FileId == release.FileId &&
                    !(await client.Check(addon, token)).Newer, "A verified release with an unchanged TOC stays current");
                release.Version = "1.7.6";
                Throws<InvalidDataException>(apply);
                release.FileId++;
                Throws<UnchangedTocException>(apply);
                Require(await MainWindow.ApplyCheckedRelease(installer, addon, archive, release, token,
                    prompt => prompt.Contains("1.7.5") && prompt.Contains("1.7.6") && prompt.Contains("v1.7.4")),
                    "Each subsequent release needs its own approval");
                Require(Inventory.Scan(addons).Single().Version == "1.7.6", "Consecutive releases can share the TOC version");
                installer.Rollback("TinyHint");
                Require(Inventory.Scan(addons).Single().Version == "1.7.5", "Rollback restores the verified version");
                var lua = Path.Combine(root, "feature.lua");
                var date = File.GetLastWriteTimeUtc(lua);
                File.WriteAllText(lua, "local enabled = null");
                File.SetLastWriteTimeUtc(lua, date);
                Require(Inventory.Scan(addons).Single().Version == "v1.7.4", "Edited files invalidate the verified version");
                Throws<IOException>(() => installer.Rollback("TinyHint"));
            }
            Console.WriteLine("Unchanged TOC confirmation, skip, retry, revalidation and rollback passed.");
        }

        static async Task TestPlaceholderCatalog(string fixture)
        {
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "placeholder", "_forever_", "Interface", "AddOns")).FullName;
            var directory = Directory.CreateDirectory(Path.Combine(addons, "TinyHint")).FullName;
            var toc = Path.Combine(directory, "TinyHint.toc");
            var changelog = Path.Combine(directory, "CHANGELOG.md");
            var metadata = "## Title: Tiny Hint\n## Author: SampleOwner\n";
            File.WriteAllText(toc, Header("@project-version@", "16001") + metadata);
            File.WriteAllText(changelog, "# Changelog\n## [Unreleased]\n\n## [1.4.0] - 2026-10-03\n## [1.3.0] - 2026-09-01");
            var addon = Inventory.Scan(addons).Single();
            Require(addon.VersionFromChangelog && addon.Version == "1.4.0", "A released changelog heading resolves a placeholder");
            var manifest = Path.Combine(fixture, "placeholder-catalog.json");
            File.WriteAllText(manifest, "{\"addons\":[{\"projectId\":42123,\"slug\":\"tiny-hint\"," +
                "\"name\":\"Tiny Hint\",\"folder\":\"TinyHint\",\"author\":\"SampleOwner\",\"fileId\":1234567," +
                "\"fileName\":\"TinyHint-1.4.0.zip\",\"version\":\"1.4.0\",\"sha1\":\"" + new string('a', 40) + "\"}]}");
            string problem;
            var catalog = Catalog.Load(manifest, out problem);
            using (var client = new ReleaseClient(null, new FixtureServer(false, proxyFeed: "<html>Unavailable</html>"), catalog))
            {
                var result = await client.Check(addon, CancellationToken.None);
                Require(result.FromCatalog && result.Version == "1.4.0" && !result.NeedsReview && !result.CanInstall &&
                    result.Status.StartsWith("Matches catalog") && result.Page.EndsWith("/tiny-hint/files/1234567"),
                    "Non-JSON provider response falls back to a matching local catalog without claiming live currency");
                addon.Author = "OtherOwner";
                result = await client.Check(addon, CancellationToken.None);
                Require(!result.FromCatalog && result.Status.Contains("web page"),
                    "A different author cannot inherit an inferred project");
            }
            var live = "\uFEFF{\"data\":[{\"id\":1234568,\"releaseType\":1,\"isAvailable\":true," +
                "\"fileName\":\"TinyHint-1.5.0.zip\",\"gameVersions\":[\"1.60.1\"]}]}";
            using (var client = new ReleaseClient(null, new FixtureServer(false, proxyFeed: live), catalog))
            {
                var result = await client.Check(Inventory.Scan(addons).Single(), CancellationToken.None);
                Require(!result.FromCatalog && result.Newer && result.Version == "1.5.0" && result.NeedsReview && !result.CanInstall,
                    "A live response with a byte order mark wins over the pinned version and requires review");
            }
            File.WriteAllText(changelog, "## [Unreleased]\n- New code\n## [1.4.0] - 2026-10-03");
            Require(AddonVersion.Unknown(Inventory.Scan(addons).Single().Version), "Skip changelogs with unreleased changes");
            File.WriteAllText(changelog, "## [1.5.0-beta] - 2026-10-04\n## [1.4.0] - 2026-10-03");
            Require(AddonVersion.Unknown(Inventory.Scan(addons).Single().Version), "Do not infer an older stable version from a beta");
            File.WriteAllText(changelog, "## [1.4.0] - 2026-10-03");
            File.WriteAllText(toc, Header("1.6.0", "16001") + metadata);
            Require(Inventory.Scan(addons).Single().Version == "1.6.0", "A numeric TOC supersedes the changelog");
        }

        static async Task TestCatalog(string fixture)
        {
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "manifest", "_forever_", "Interface", "AddOns")).FullName;
            WriteAddon(addons, "LFGForever", "2.9.0", "16001");
            var addon = Inventory.Scan(addons).Single(item => item.Source.Folder == "LFGForever");
            var payload = Encoding.UTF8.GetBytes("Forever manifest fixture payload");
            var sha1 = BitConverter.ToString(System.Security.Cryptography.SHA1.Create().ComputeHash(payload)).Replace("-", "");
            var entry = "{\"projectId\":1707849,\"slug\":\"lfg-forever\",\"name\":\"LFG Forever\",\"fileId\":4567890," +
                "\"displayName\":\"2.10.0\",\"fileName\":\"LFGForever-2.10.0.zip\",\"version\":\"2.10.0\"," +
                "\"downloadUrl\":\"https://edge.forgecdn.net/files/456/7890/LFGForever-2.10.0.zip\",\"sha1\":\"" + sha1 + "\"}";
            var manifest = Path.Combine(fixture, "catalog.json");
            File.WriteAllText(manifest, "{\"generated\":\"2026-12-01T00:00:00Z\",\"addons\":[" + entry + "," +
                "{\"projectId\":999999,\"slug\":\"not-in-the-app-catalog\",\"fileName\":\"Ignored.zip\"," +
                "\"downloadUrl\":\"https://mediafilez.forgecdn.net/files/1/2/Ignored.zip\"}]}");
            string problem;
            var catalog = Catalog.Load(manifest, out problem);
            Require(catalog != null && catalog.Count == 1 && problem == null,
                "The manifest loads and ignores projects outside the built-in catalog: " + problem);
            using (var client = new ReleaseClient(null, new CdnMirrorServer(payload), catalog))
            {
                var release = await client.Check(addon, CancellationToken.None);
                Require(release.CanInstall && release.Version == "2.10.0" && release.Provider == "CurseForge" &&
                    release.Page.EndsWith("/files/4567890"), "Keyless catalog checks find the latest Forever release");
                var path = Path.Combine(fixture, "catalog-download.zip");
                await client.Download(release, path, CancellationToken.None);
                Require(File.ReadAllBytes(path).SequenceEqual(payload),
                    "A gated mirror host falls back to a working CDN host and verifies the checksum");
            }
            File.WriteAllText(manifest, "{\"addons\":[" + entry.Replace("2.10.0", "2.8.0") + "]}");
            using (var client = new ReleaseClient(null, new CdnMirrorServer(payload), Catalog.Load(manifest, out problem)))
            {
                var release = await client.Check(addon, CancellationToken.None);
                Require(!release.Newer && release.Status == "Local version is newer",
                    "A stale manifest never claims an update");
            }
        }

        static async Task TestLiveFeed(string fixture)
        {
            Require(AddonVersion.Compare("2026-12-09", "2026-12-07").GetValueOrDefault() > 0 &&
                AddonVersion.Compare("2026-12-09", "2026-12-09").GetValueOrDefault() == 0,
                "Date-stamped releases compare as dates");
            var addons = Directory.CreateDirectory(Path.Combine(fixture, "livefeed", "_forever_", "Interface", "AddOns")).FullName;
            WriteAddon(addons, "Auctionator", "356", "16001");
            var addon = Inventory.Scan(addons).Single(item => item.Source.Folder == "Auctionator");
            const string sha1 = "fe783a79803f8d9b1234567890abcdef12345678";
            Func<long, int, string, string, string, string> file = (id, type, name, zip, date) =>
                "{\"id\":" + id + ",\"releaseType\":" + type + ",\"isAvailable\":true,\"displayName\":\"" + name +
                "\",\"fileName\":\"" + zip + "\",\"fileDate\":\"" + date +
                "\",\"gameVersions\":[\"1.60.1\"],\"downloadUrl\":\"https://edge.forgecdn.net/files/10115/" + id + "/auctionator.zip\"}";
            var feed = "{\"data\":[" +
                file(10115299, 1, "358", "Auctionator-358.zip", "2026-12-01T00:00:00.000Z") + "," +
                file(10115300, 2, "360-beta", "Auctionator-360-beta.zip", "2026-12-08T00:00:00.000Z") + "," +
                "{\"id\":10115301,\"releaseType\":1,\"isAvailable\":true,\"displayName\":\"359\",\"fileName\":\"Auctionator-359.zip\"," +
                "\"fileDate\":\"2026-12-07T14:42:22.58Z\",\"gameVersions\":[\"1.60.1\",\"115.0\"]," +
                "\"hashes\":[{\"algo\":1,\"value\":\"" + sha1 + "\"}," +
                "{\"algo\":2,\"value\":\"" + new string('0', 64) + "\"}]," +
                "\"downloadUrl\":\"https://edge.forgecdn.net/files/10115/301/Auctionator-359.zip\"}]}";

            // The live feed outranks a stale pinned manifest.
            var manifest = Path.Combine(fixture, "live-catalog.json");
            File.WriteAllText(manifest, "{\"addons\":[{\"projectId\":6124,\"slug\":\"auctionator\",\"fileId\":10115100," +
                "\"fileName\":\"Auctionator-357.zip\",\"version\":\"357\"," +
                "\"downloadUrl\":\"https://mediafilez.forgecdn.net/files/10115/100/Auctionator-357.zip\"}]}");
            string problem;
            using (var client = new ReleaseClient(null, new FixtureServer(false, proxyFeed: feed), Catalog.Load(manifest, out problem)))
            {
                var release = await client.Check(addon, CancellationToken.None);
                Require(release.CanInstall && release.Version == "359" && release.Provider == "CurseForge (live)" &&
                    release.Download == "https://mediafilez.forgecdn.net/files/10115/301/Auctionator-359.zip" &&
                    release.Hash == sha1 && release.HashAlgorithm == "SHA1" && release.Status == "Update available",
                    "The live keyless feed reports the newest stable Forever file, not the beta or the manifest");
            }

            // A dead feed falls back to the pinned manifest without changing behavior.
            using (var client = new ReleaseClient(null, new FixtureServer(false), Catalog.Load(manifest, out problem)))
            {
                var release = await client.Check(addon, CancellationToken.None);
                Require(release.CanInstall && release.Version == "357" && release.Provider == "CurseForge" &&
                    release.Status == "Update available",
                    "The pinned catalog takes over when the live feed is unavailable");
            }
        }

        static async Task TestFeedRedirects(string fixture)
        {
            var root = Directory.CreateDirectory(Path.Combine(fixture, "redirects", "_forever_", "Interface", "AddOns")).FullName;
            WriteAddon(root, "LFGForever", "3.7.0", "16001");
            var addon = Inventory.Scan(root).Single();
            using (var client = new ReleaseClient(null, new RedirectServer("http://api.curse.tools/redirected")))
            {
                var result = await client.Check(addon, CancellationToken.None);
                Require(result.Version == "3.12.0" && result.CanInstall && !result.FromCatalog,
                    "Same-host redirects retain HTTPS and generic ZIPs use their changelog version");
            }
            foreach (var target in new[] { "http://other.invalid/path", "http://api.curse.tools:123/path",
                "http://user@api.curse.tools/path", "http://api.curse.tools/v1/cf/mods/1707849/files?pageSize=25" })
            {
                using (var client = new ReleaseClient(null, new RedirectServer(target)))
                {
                    var result = await client.Check(addon, CancellationToken.None);
                    Require(!result.CanInstall && result.Status.StartsWith("No CurseForge feed response"),
                        "Unsafe and circular redirects stop before a second request");
                }
            }
            addon.Source = new AddonSource("Prat-3.0", "Prat 3.0", "prat-3-0", 7473);
            var feed = "{\"data\":[{\"id\":9984519,\"releaseType\":1,\"isAvailable\":true," +
                "\"fileName\":\"Prat-3.0-3.9.119-2-g4004097.zip\",\"gameVersions\":[\"1.60.1\"]}]}";
            using (var client = new ReleaseClient(null, new FixtureServer(false, proxyFeed: feed)))
            {
                var result = await client.Check(addon, CancellationToken.None);
                Require(result.Version == "3.9.119", "Digits in the addon folder name are excluded from release versions");
            }
        }

        sealed class RedirectServer : HttpMessageHandler
        {
            readonly string location;
            int requests;
            internal RedirectServer(string location) { this.location = location; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var uri = request.RequestUri;
                Require(uri.Scheme == "https" && uri.Host == "api.curse.tools" && uri.IsDefaultPort &&
                    uri.UserInfo.Length == 0 && !request.Headers.Contains("x-api-key"), "Only secure proxy requests leave the client");
                if (++requests == 1)
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                    redirect.Headers.Location = new Uri(location);
                    return Task.FromResult(redirect);
                }
                Require(uri.AbsolutePath == "/redirected" || uri.AbsolutePath.EndsWith("/changelog"),
                    "Reject a redirect back to the same endpoint");
                var json = uri.AbsolutePath.EndsWith("/changelog") ? "{\"data\":\"<h2>3.12.0</h2>\"}" :
                    "{\"data\":[{\"id\":10426660,\"releaseType\":1,\"isAvailable\":true,\"fileName\":\"LFGForever.zip\"," +
                    "\"fileDate\":\"2026-12-19T01:00:00Z\",\"gameVersions\":[\"1.60.1\"]}]}";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
            }
        }

        sealed class CdnMirrorServer : HttpMessageHandler
        {
            readonly byte[] payload;
            internal CdnMirrorServer(byte[] payload) { this.payload = payload; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var url = request.RequestUri;
                if (url.Host == "api.curse.tools")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                if (url.Host == "edge.forgecdn.net")
                {
                    Require(!request.Headers.Contains("x-api-key"), "Keyless downloads send no API key");
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                }
                Require(url.Host == "mediafilez.forgecdn.net" &&
                    url.AbsolutePath == "/files/456/7890/LFGForever-2.10.0.zip", "The mirror keeps the provider path");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
            }
        }

        sealed class FixtureServer : HttpMessageHandler
        {
            readonly bool curse;
            readonly byte[] atlasQuestZip;
            readonly bool failDownload;
            readonly string proxyFeed;
            readonly string bigWigsTag;
            internal FixtureServer(bool curse, byte[] atlasQuestZip = null, bool failDownload = false,
                string proxyFeed = null, string bigWigsTag = null)
            {
                this.curse = curse;
                this.atlasQuestZip = atlasQuestZip;
                this.failDownload = failDownload;
                this.proxyFeed = proxyFeed;
                this.bigWigsTag = bigWigsTag;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                var url = request.RequestUri;
                if (failDownload && url.AbsolutePath.EndsWith(".zip"))
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                if (url.Host == "api.curse.tools")
                {
                    Require(!request.Headers.Contains("x-api-key"), "The live feed is queried without an API key");
                    if (proxyFeed == null)
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    { Content = new StringContent(proxyFeed, Encoding.UTF8) });
                }
                string response;
                if (curse)
                {
                    Require(url.Host == "api.curseforge.com" && request.Headers.GetValues("x-api-key").Single() == "test-key",
                        "CurseForge authentication is scoped to the provider");
                    response = url.AbsolutePath.EndsWith("/changelog") ? "{\"data\":\"<h2>2.10.0</h2><p>Release notes</p>\"}" :
                        "{\"data\":[{\"id\":101,\"releaseType\":2,\"isAvailable\":true,\"fileName\":\"beta.zip\",\"gameVersions\":[\"1.60.1\"]}," +
                        "{\"id\":102,\"releaseType\":1,\"isAvailable\":true,\"fileName\":\"retail.zip\",\"gameVersions\":[\"12.0.0\"]}," +
                        "{\"id\":100,\"releaseType\":1,\"isAvailable\":true,\"displayName\":\"LFGForever.zip\",\"fileName\":\"LFGForever.zip\",\"gameVersions\":[\"1.60.1\"]," +
                        "\"downloadUrl\":\"https://edge.forgecdn.net/files/100/LFGForever.zip\"}]}";
                }
                else
                {
                    Require(!request.Headers.Contains("x-api-key"), "No API key is sent to GitHub");
                    if (atlasQuestZip != null)
                    {
                        const string atlasQuest = "https://github.com/nanderson11/AtlasQuest/releases/download/v5.8.0/";
                        Require(url.AbsolutePath == "/repos/nanderson11/AtlasQuest/releases/latest" ||
                            url.AbsoluteUri == atlasQuest + "AtlasQuest-v5.8.0.zip", "AtlasQuest uses the author's release");
                        if (url.AbsolutePath.EndsWith(".zip"))
                            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                            { Content = new ByteArrayContent(atlasQuestZip) });
                        response = "{\"tag_name\":\"v5.8.0\",\"assets\":[" +
                            "{\"name\":\"AtlasQuest-v5.8.0-nolib.zip\",\"browser_download_url\":\"" + atlasQuest + "AtlasQuest-v5.8.0-nolib.zip\"}," +
                            "{\"name\":\"AtlasQuest-v5.8.0.zip\",\"browser_download_url\":\"" + atlasQuest + "AtlasQuest-v5.8.0.zip\"}]}";
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        { Content = new StringContent(response, Encoding.UTF8) });
                    }
                    if (bigWigsTag != null)
                    {
                        var zip = "BigWigs-" + bigWigsTag + ".zip";
                        var releaseUrl = "https://github.com/BigWigsMods/BigWigs/releases/download/" + bigWigsTag + "/";
                        Require(url.AbsolutePath == "/repos/BigWigsMods/BigWigs/releases/latest" ||
                            url.AbsoluteUri == releaseUrl + "release.json", "BigWigs uses the author's release");
                        response = url.AbsolutePath.EndsWith("release.json") ?
                            "{\"releases\":[{\"filename\":\"" + zip + "\",\"metadata\":[{\"interface\":16001}]}]}" :
                            "{\"tag_name\":\"" + bigWigsTag + "\",\"assets\":[" +
                            "{\"name\":\"release.json\",\"browser_download_url\":\"" + releaseUrl + "release.json\"}," +
                            "{\"name\":\"" + zip + "\",\"browser_download_url\":\"" + releaseUrl + zip + "\"}]}";
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        { Content = new StringContent(response, Encoding.UTF8) });
                    }
                    const string download = "https://github.com/BigWigsMods/BigWigs/releases/download/v429.1/";
                    response = url.AbsolutePath.EndsWith("release.json") ?
                        "{\"releases\":[{\"filename\":\"BigWigs-forever.zip\",\"metadata\":[{\"flavor\":\"camelot\"}]}]}" :
                        url.AbsolutePath.EndsWith(".zip") ? "Fixture contents" :
                        "{\"tag_name\":\"v429.1\",\"assets\":[" +
                        "{\"name\":\"release.json\",\"browser_download_url\":\"" + download + "release.json\"}," +
                        "{\"name\":\"BigWigs-forever.zip\",\"browser_download_url\":\"" + download + "BigWigs-forever.zip\"}," +
                        "{\"name\":\"BigWigs-retail.zip\",\"browser_download_url\":\"" + download + "BigWigs-retail.zip\"}]}";
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(response, Encoding.UTF8) });
            }
        }
    }
}
