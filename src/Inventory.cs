using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ForeverUpdater
{
    sealed class AddonSource
    {
        internal readonly string Folder, Name, Slug, Repository;
        internal readonly int ProjectId;
        internal readonly string[] BundledFolders;

        internal AddonSource(string folder, string name, string slug, int projectId,
            string repository = null, params string[] bundledFolders)
        {
            Folder = folder;
            Name = name;
            Slug = slug;
            ProjectId = projectId;
            Repository = repository;
            BundledFolders = bundledFolders;
        }

        internal bool Owns(string folder)
        {
            return String.Equals(Folder, folder, StringComparison.OrdinalIgnoreCase) ||
                BundledFolders.Contains(folder, StringComparer.OrdinalIgnoreCase);
        }

        internal string ReleasePage
        {
            get
            {
                return Slug != null ? "https://www.curseforge.com/wow/addons/" + Slug + "/files/all" :
                    Repository != null ? "https://github.com/" + Repository + "/releases" : null;
            }
        }

        internal static readonly AddonSource[] Catalog =
        {
            new AddonSource("Atlas", "Atlas (fork)", "atlas-fork", 1115649, "nanderson11/Atlas"),
            new AddonSource("AtlasLootClassic", "AtlasLoot Classic Forever", "atlasloot-forever", 1422985, null,
                "AtlasBIStooltips", "AtlasLootClassic_BiS", "AtlasLootClassic_Collections", "AtlasLootClassic_Crafting",
                "AtlasLootClassic_Data", "AtlasLootClassic_DungeonsAndRaids", "AtlasLootClassic_Factions",
                "AtlasLootClassic_Options", "AtlasLootClassic_PvP"),
            new AddonSource("AtlasQuest", "AtlasQuest", "atlas-quest-fan-update", 4918, "nanderson11/AtlasQuest"),
            new AddonSource("Auctionator", "Auctionator", "auctionator", 6124),
            new AddonSource("Bagnon", "Bagnon", "bagnon", 1592, null,
                "BagBrother", "Bagnon_Bank", "Bagnon_Config", "Bagnon_GuildBank"),
            new AddonSource("BetterBlizzFrames", "BetterBlizzFrames", "betterblizzframes", 940950),
            new AddonSource("BetterFishing", "Better Fishing", "better-fishing", 709520),
            new AddonSource("BigWigs", "BigWigs", "bigwigs", 2382, "BigWigsMods/BigWigs",
                "BigWigs_Core", "BigWigs_MarchOnQuelDanas", "BigWigs_MidnightLairs", "BigWigs_MidnightWorld",
                "BigWigs_Options", "BigWigs_Plugins", "BigWigs_Sporefall", "BigWigs_TheDreamrift",
                "BigWigs_TheUnbindingOfKithix", "BigWigs_TheVenomousAbyss", "BigWigs_TheVoidspire", "BigWigs_TheWorldcore"),
            new AddonSource("Details", "Details!", "details", 61284, "Tercioo/Details-Damage-Meter",
                "Details_Compare2", "Details_DataStorage", "Details_EncounterDetails", "Details_RaidCheck",
                "Details_Streamer", "Details_TinyThreat", "Details_Vanguard"),
            new AddonSource("Disenchantry", "Disenchantry", "disenchantry", 1704637),
            new AddonSource("ForeverThreat", "ForeverThreat", "foreverthreat-threat-meter-for-wow-forever", 1704969),
            new AddonSource("LFGForever", "LFG Forever", "lfg-forever", 1707849),
            new AddonSource("OneForAll", "OneForAll", "oneforall-forever", 1714201),
            new AddonSource("OpenMap", "OpenMap", "openmap", 1735937),
            new AddonSource("Prat-3.0", "Prat 3.0", "prat-3-0", 7473, "Legacy-of-Sylvanaar/prat-3-0")
        };
    }

    sealed class InstalledAddon
    {
        internal AddonSource Source;
        internal string Version, TocVersion, Author;
        internal int FileId;
        internal string[] Folders;
        internal bool Forever;
        internal bool Tracked, CanMap, VersionFromChangelog;
    }

    sealed class Toc
    {
        internal const int MaximumBytes = 1024 * 1024;
        internal string Version, Title, Repository, Slug, Author;
        internal string[] Dependencies = new string[0];
        internal int ProjectId;
        internal bool Forever;

        internal static Toc Read(string directory)
        {
            var folder = Path.GetFileName(directory);
            var candidates = Directory.GetFiles(directory, "*.toc")
                .OrderBy(file => Priority(Path.GetFileName(file), folder)).ToArray();
            var selected = candidates.FirstOrDefault();
            if (selected == null || new FileInfo(selected).Length > MaximumBytes ||
                (File.GetAttributes(selected) & FileAttributes.ReparsePoint) != 0)
                return null;
            Toc toc;
            using (var reader = File.OpenText(selected))
                toc = Read(reader, Path.GetFileName(selected));
            // The flavor-specific TOC controls compatibility and version. Publishers
            // sometimes keep the project links only in the base TOC.
            var shared = candidates.Skip(1).FirstOrDefault(file => Priority(Path.GetFileName(file), folder) == 2);
            if (shared != null && new FileInfo(shared).Length <= MaximumBytes &&
                (File.GetAttributes(shared) & FileAttributes.ReparsePoint) == 0)
            {
                Toc metadata;
                using (var reader = File.OpenText(shared))
                    metadata = Read(reader, Path.GetFileName(shared));
                toc.UseSharedMetadata(metadata);
            }
            return toc;
        }

        internal void UseSharedMetadata(Toc metadata)
        {
            if (ProjectId <= 0 && Repository == null && Slug == null)
            {
                ProjectId = metadata.ProjectId;
                Repository = metadata.Repository;
                Slug = metadata.Slug;
            }
            Author = Author ?? metadata.Author;
            Title = Title ?? metadata.Title;
            if (Dependencies.Length == 0) Dependencies = metadata.Dependencies;
        }

        internal static int Priority(string filename, string folder)
        {
            if (filename.Equals(folder + "_Forever.toc", StringComparison.OrdinalIgnoreCase)) return 0;
            if (filename.Equals(folder + "_Camelot.toc", StringComparison.OrdinalIgnoreCase)) return 1;
            if (filename.Equals(folder + ".toc", StringComparison.OrdinalIgnoreCase)) return 2;
            return 3;
        }

        internal static Toc Read(TextReader reader, string filename)
        {
            var toc = new Toc();
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var match = Regex.Match(line, @"^##\s*([\w-]+)\s*:\s*(.*?)\s*$");
                if (!match.Success) continue;
                var value = match.Groups[2].Value;
                switch (match.Groups[1].Value.ToUpperInvariant())
                {
                    case "VERSION": toc.Version = value; break;
                    case "AUTHOR": toc.Author = value; break;
                    case "DEPENDENCIES":
                    case "REQUIREDDEPS":
                        toc.Dependencies = value.Split(',').Select(name => name.Trim()).ToArray();
                        break;
                    case "TITLE": toc.Title = Regex.Replace(value, @"\|c[\da-fA-F]{8}|\|r|\|T.*?\|t", "").Trim(); break;
                    case "X-CURSEFORGE-PROJECT-ID":
                    case "X-CURSE-PROJECT-ID": Int32.TryParse(value, out toc.ProjectId); break;
                    case "WEBSITE":
                    case "X-SOURCE":
                    case "X-CURSEFORGE":
                    case "X-WEBSITE":
                    case "X-GITHUB":
                        var repo = Regex.Match(value, @"^https://github\.com/([\w-]+/[\w-][\w.-]*?)(?:\.git)?(?:/releases)?/?$", RegexOptions.IgnoreCase);
                        if (repo.Success) toc.Repository = repo.Groups[1].Value;
                        var project = Regex.Match(value, @"^https?://(?:www\.)?curseforge\.com/wow/addons/([a-z0-9_-]+)(?:[/?#]|$)", RegexOptions.IgnoreCase);
                        if (project.Success) toc.Slug = project.Groups[1].Value;
                        break;
                    case "INTERFACE":
                        toc.Forever |= value.Split(',').Any(v => Regex.IsMatch(v.Trim(), @"^16[0-9]{3}$"));
                        break;
                    case "INTERFACE-CAMELOT":
                    case "INTERFACE-FOREVER":
                        toc.Forever = true;
                        break;
                }
            }
            toc.Forever |= Regex.IsMatch(Path.GetFileNameWithoutExtension(filename), @"_(Forever|Camelot)$",
                RegexOptions.IgnoreCase);
            return toc;
        }
    }

    static class Inventory
    {
        internal static string Detect()
        {
            var roots = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            };
            foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed))
            {
                roots.Add(drive.RootDirectory.FullName);
                roots.Add(Path.Combine(drive.RootDirectory.FullName, "Games"));
            }
            return roots.Where(root => !String.IsNullOrEmpty(root))
                .Select(root => Path.Combine(root, "World of Warcraft", "_forever_", "Interface", "AddOns"))
                .FirstOrDefault(Directory.Exists);
        }

        internal static string Resolve(string path)
        {
            path = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (String.Equals(Path.GetFileName(path), "World of Warcraft", StringComparison.OrdinalIgnoreCase))
                path = Path.Combine(path, "_forever_");
            if (String.Equals(Path.GetFileName(path), "_forever_", StringComparison.OrdinalIgnoreCase))
                path = Path.Combine(path, "Interface", "AddOns");
            var folder = new DirectoryInfo(path);
            if (!folder.Exists || folder.Parent == null || folder.Parent.Parent == null ||
                !folder.Name.Equals("AddOns", StringComparison.OrdinalIgnoreCase) ||
                !folder.Parent.Name.Equals("Interface", StringComparison.OrdinalIgnoreCase) ||
                !folder.Parent.Parent.Name.Equals("_forever_", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose your _forever_ folder or its Interface\\AddOns folder.");
            RejectLink(folder.FullName);
            RejectLink(folder.Parent.FullName);
            RejectLink(folder.Parent.Parent.FullName);
            return folder.FullName;
        }

        internal static void RejectLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked folders or files cannot be modified: " + Path.GetFileName(path));
        }

        static string UserMapPath
        { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "addons-map.json"); } }

        static Dictionary<string, int> LoadUserMap(string path)
        {
            var empty = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(path)) return empty;
                var data = ReadMap(path);
                return data == null ? empty : new Dictionary<string, int>(data, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception) { return empty; }
        }

        static Dictionary<string, int> ReadMap(string path)
        {
            RejectLink(path);
            return new System.Web.Script.Serialization.JavaScriptSerializer()
                .Deserialize<Dictionary<string, int>>(File.ReadAllText(path));
        }

        static string LocalMapPath(string root)
        {
            var storage = Path.Combine(Path.GetDirectoryName(root), ".ForeverAddonUpdater");
            if (Directory.Exists(storage)) RejectLink(storage);
            return Path.Combine(storage, "addons-map.json");
        }

        internal static void AssignUserMap(string root, string folder, int projectId)
        {
            var path = LocalMapPath(Resolve(root));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            RejectLink(Path.GetDirectoryName(path));
            using (var handle = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                var map = File.Exists(path)
                    ? new Dictionary<string, int>(ReadMap(path), StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                map[folder] = projectId;
                var temporary = path + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllText(temporary, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(map));
                    if (File.Exists(path)) File.Replace(temporary, path, null);
                    else File.Move(temporary, path);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }

        internal static List<InstalledAddon> Scan(string path)
        {
            var root = Resolve(path);
            var folders = new Dictionary<string, Toc>(StringComparer.OrdinalIgnoreCase);
            foreach (var directory in Directory.GetDirectories(root))
            {
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                var toc = Toc.Read(directory);
                if (toc != null) folders.Add(Path.GetFileName(directory), toc);
            }
            var inventory = new Dictionary<string, InstalledAddon>(StringComparer.OrdinalIgnoreCase);
            var userMap = LoadUserMap(UserMapPath);
            foreach (var mapping in LoadUserMap(LocalMapPath(root))) userMap[mapping.Key] = mapping.Value;
            foreach (var item in folders)
            {
                var known = AddonSource.Catalog.FirstOrDefault(source => source.Owns(item.Key) &&
                    (item.Value.ProjectId <= 0 || source.ProjectId == item.Value.ProjectId) &&
                    folders.ContainsKey(source.Folder) && (folders[source.Folder].ProjectId <= 0 ||
                        folders[source.Folder].ProjectId == source.ProjectId));
                if (known != null && !String.Equals(known.Folder, item.Key, StringComparison.OrdinalIgnoreCase))
                    continue;
                var sourceInfo = known ?? new AddonSource(item.Key,
                    String.IsNullOrEmpty(item.Value.Title) ? item.Key : item.Value.Title, item.Value.Slug,
                    item.Value.ProjectId, item.Value.Repository);
                if (known == null && sourceInfo.ProjectId <= 0 && sourceInfo.Repository == null)
                {
                    int mapped;
                    // A user-confirmed folder -> project mapping (addons-map.json) promotes an
                    // otherwise unidentifiable folder into a tracked, updatable addon.
                    if (userMap.TryGetValue(item.Key, out mapped) && mapped > 0)
                        sourceInfo = new AddonSource(item.Key,
                            String.IsNullOrEmpty(item.Value.Title) ? item.Key : item.Value.Title,
                            null, mapped, item.Value.Repository);
                }
                inventory.Add(item.Key, new InstalledAddon
                {
                    Source = sourceInfo,
                    Tracked = known != null || sourceInfo.ProjectId > 0 || sourceInfo.Repository != null,
                    Author = item.Value.Author,
                    TocVersion = item.Value.Version,
                    Version = item.Value.Version,
                    Forever = item.Value.Forever,
                    CanMap = known == null && item.Value.ProjectId <= 0 && item.Value.Repository == null,
                    Folders = known == null ? new[] { item.Key } : folders.Keys.Where(name => sourceInfo.Owns(name) &&
                        (folders[name].ProjectId <= 0 || folders[name].ProjectId == sourceInfo.ProjectId)).ToArray()
                });
            }
            foreach (var record in new Installer(root).InstalledPackages(folders))
            {
                InstalledAddon addon;
                if (!inventory.TryGetValue(record.Primary, out addon)) continue;
                var source = addon.Source;
                if ((source.ProjectId > 0 && record.ProjectId > 0 && source.ProjectId != record.ProjectId) ||
                    (source.Repository != null && record.Repository != null &&
                        !String.Equals(source.Repository, record.Repository, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!AddonSource.Catalog.Contains(source))
                {
                    addon.Source = new AddonSource(source.Folder, source.Name, source.Slug ?? record.Slug,
                        source.ProjectId > 0 ? source.ProjectId : record.ProjectId, source.Repository ?? record.Repository);
                    addon.Tracked = addon.Source.ProjectId > 0 || addon.Source.Repository != null;
                }
                addon.FileId = record.FileId;
                if (record.UsesReleaseVersion(addon.TocVersion)) addon.Version = record.Version;
                foreach (var module in record.Folders.Keys)
                    GroupModule(inventory, addon, module);
            }

            // A shared publisher ID and a required dependency identify a module
            // even for addons copied into AddOns by hand.
            foreach (var item in folders)
            {
                if (item.Value.ProjectId <= 0 || !inventory.ContainsKey(item.Key)) continue;
                var parents = item.Value.Dependencies.Where(name => inventory.ContainsKey(name) &&
                    inventory[name].Source.ProjectId == item.Value.ProjectId &&
                    folders[name].Dependencies.Length == 0).ToArray();
                if (parents.Length == 1) GroupModule(inventory, inventory[parents[0]], item.Key);
            }
            foreach (var addon in inventory.Values.Where(item => AddonVersion.Unknown(item.Version)))
            {
                var version = AddonVersion.FromChangelog(Path.Combine(root, addon.Source.Folder));
                if (version == null) continue;
                addon.Version = version;
                addon.VersionFromChangelog = true;
            }
            return inventory.Values.OrderBy(addon => addon.Source.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static void GroupModule(Dictionary<string, InstalledAddon> inventory, InstalledAddon parent, string name)
        {
            InstalledAddon module;
            if (!inventory.TryGetValue(name, out module) || parent == module || module.Folders.Length != 1 ||
                AddonSource.Catalog.Contains(module.Source) ||
                (module.Source.ProjectId > 0 && module.Source.ProjectId != parent.Source.ProjectId) ||
                (module.Source.Repository != null && !String.Equals(module.Source.Repository, parent.Source.Repository,
                    StringComparison.OrdinalIgnoreCase))) return;
            inventory.Remove(name);
            parent.Folders = parent.Folders.Concat(new[] { name }).ToArray();
        }
    }

    static class AddonVersion
    {
        internal static string FromChangelog(string directory)
        {
            var path = Path.Combine(directory, "CHANGELOG.md");
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length > Toc.MaximumBytes ||
                    (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                // Only use the first released heading. Unreleased changes or a
                // prerelease ahead of it make an older release an unsafe guess.
                bool unreleased = false;
                foreach (var line in File.ReadLines(path).Take(64))
                {
                    var text = line.Trim();
                    if (text.Length == 0) continue;
                    if (Regex.IsMatch(text, @"^##\s+(?:\[Unreleased\]|Unreleased)$", RegexOptions.IgnoreCase))
                    {
                        unreleased = true;
                        continue;
                    }
                    if (!unreleased && !text.StartsWith("## ", StringComparison.Ordinal)) continue;
                    var heading = Regex.Match(text, @"^##\s+(?:\[v?(\d+(?:\.\d+){1,3})\]|v?(\d+(?:\.\d+){1,3}))\s+[-–—]\s+\d{4}-\d{2}-\d{2}$");
                    if (!heading.Success) return null;
                    var version = heading.Groups[1].Success ? heading.Groups[1].Value : heading.Groups[2].Value;
                    return Parse(version) == null ? null : version;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }

        internal static bool Unknown(string value)
        {
            return String.IsNullOrWhiteSpace(value) || Regex.IsMatch(value.Trim(), @"^@project-(?:version|revision)@$", RegexOptions.IgnoreCase);
        }

        internal static int[] Parse(string value)
        {
            if (String.IsNullOrWhiteSpace(value) ||
                Regex.IsMatch(value, @"\b(?:alpha|beta|preview|rc\d*)\b", RegexOptions.IgnoreCase))
                return null;
            var match = Regex.Match(value, @"(?<![0-9])\d+(?:\.\d+)+");
            var numeric = match.Success ? match.Value : Regex.IsMatch(value.Trim(), @"^v?\d+$", RegexOptions.IgnoreCase)
                ? value.Trim().TrimStart('v', 'V') : null;
            // Addons that publish date-stamped releases (e.g. LFG Forever) compare as dates.
            var dated = Regex.Match(value.Trim(), @"^(\d{4})-(\d{2})-(\d{2})$");
            if (dated.Success)
                return new[] { int.Parse(dated.Groups[1].Value, CultureInfo.InvariantCulture),
                    int.Parse(dated.Groups[2].Value, CultureInfo.InvariantCulture),
                    int.Parse(dated.Groups[3].Value, CultureInfo.InvariantCulture) };
            if (numeric == null) return null;
            var pieces = numeric.Split('.');
            var result = new int[pieces.Length];
            for (int i = 0; i < pieces.Length; i++)
                if (!Int32.TryParse(pieces[i], NumberStyles.None, CultureInfo.InvariantCulture, out result[i])) return null;
            return result;
        }

        internal static int? Compare(string first, string second)
        {
            var left = Parse(first);
            var right = Parse(second);
            if (left == null || right == null) return null;
            for (var i = 0; i < Math.Max(left.Length, right.Length); i++)
            {
                var compare = left.ElementAtOrDefault(i).CompareTo(right.ElementAtOrDefault(i));
                if (compare != 0) return compare;
            }
            return 0;
        }
    }
}
