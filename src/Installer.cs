using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace ForeverUpdater
{
    // Stored with the transaction so a failed install or rollback also removes
    // its version baseline and folder ownership.
    sealed class PackageRecord
    {
        public string Primary { get; set; }
        public int ProjectId { get; set; }
        public string Slug { get; set; }
        public string Repository { get; set; }
        public int FileId { get; set; }
        public string Version { get; set; }
        public bool StaleToc { get; set; }
        public Dictionary<string, string> Folders { get; set; }

        internal bool UsesReleaseVersion(string tocVersion)
        {
            return StaleToc || AddonVersion.Unknown(tocVersion);
        }

        internal bool Matches(string addons, Dictionary<string, Toc> folders)
        {
            try
            {
                return Folders.All(pair => folders.ContainsKey(pair.Key) &&
                    pair.Value == Stamp(Path.Combine(addons, pair.Key),
                        String.Equals(pair.Key, Primary, StringComparison.OrdinalIgnoreCase) &&
                        UsesReleaseVersion(folders[pair.Key].Version)));
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static string Stamp(string directory, bool verifyContents)
        {
            var files = new DirectoryInfo(directory);
            using (var hash = SHA256.Create())
            using (var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            using (var writer = new BinaryWriter(stream))
            {
                WriteDirectory(files, writer, verifyContents);
                writer.Flush();
                stream.FlushFinalBlock();
                return Convert.ToBase64String(hash.Hash);
            }
        }

        static void WriteDirectory(DirectoryInfo directory, BinaryWriter writer, bool verifyContents)
        {
            foreach (var entry in directory.GetFileSystemInfos().OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked package entry: " + entry.Name);
                var file = entry as FileInfo;
                writer.Write(entry.Name);
                if (file == null)
                {
                    writer.Write(-1L);
                    WriteDirectory((DirectoryInfo)entry, writer, verifyContents);
                    writer.Write("");
                    continue;
                }
                writer.Write(file.Length);
                writer.Write(file.LastWriteTimeUtc.Ticks);
                if (verifyContents)
                    using (var input = file.OpenRead()) input.CopyTo(writer.BaseStream);
            }
        }
    }

    sealed class UnchangedTocException : IOException
    {
        internal readonly string TocVersion;

        internal UnchangedTocException(string version)
            : base("The ZIP still reports " + version + ". Confirm the release before installing.")
        {
            TocVersion = version;
        }
    }

    sealed class Installer
    {
        // 2 GB: map-addon bundles are legitimately huge (OpenMap 0.8.18 Forever expands to ~589 MB).
        // Zip-bomb protection still comes from MaximumZip on the download, the entry cap below,
        // the blocked-extension list, and this ceiling on total declared expansion.
        const long MaxExpanded = 2048L * 1024 * 1024;
        const int MaxEntries = 30000;
        static readonly HashSet<string> BlockedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".dll", ".bat", ".cmd", ".com", ".msi", ".msp", ".scr", ".ps1", ".vbs", ".vbe",
            ".js", ".jse", ".wsf", ".wsh", ".hta", ".lnk", ".url", ".reg", ".pif", ".cpl", ".sys"
        };
        readonly string addonsPath, addons, storage;

        internal Installer(string path)
        {
            addonsPath = Inventory.Resolve(path);
            // Use extended paths for the transaction even on Windows systems with the default path limit.
            addons = addonsPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? addonsPath :
                addonsPath.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + addonsPath.Substring(2) :
                @"\\?\" + addonsPath;
            storage = Path.Combine(Path.GetDirectoryName(addons), ".ForeverAddonUpdater");
        }

        internal bool HasBackup(string primary)
        {
            return FindBackup(primary) != null;
        }

        internal IEnumerable<PackageRecord> InstalledPackages(Dictionary<string, Toc> folders)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tx in Transactions())
            {
                var path = Path.Combine(tx, "package.json");
                if (!File.Exists(path) || !File.Exists(Path.Combine(tx, "committed")) ||
                    File.Exists(Path.Combine(tx, "restoring"))) continue;
                Inventory.RejectLink(path);
                PackageRecord record;
                try { record = new JavaScriptSerializer().Deserialize<PackageRecord>(File.ReadAllText(path)); }
                catch (ArgumentException) { continue; }
                catch (InvalidOperationException) { continue; }
                if (record == null || String.IsNullOrEmpty(record.Primary) || !seen.Add(record.Primary) ||
                    record.Folders == null || !record.Folders.Keys.Contains(record.Primary, StringComparer.OrdinalIgnoreCase))
                    continue;
                if (record.Matches(addons, folders)) yield return record;
            }
        }

        string FindBackup(string primary)
        {
            foreach (var tx in Transactions())
            {
                var journal = Path.Combine(tx, "changes");
                if (!File.Exists(journal) || !File.Exists(Path.Combine(tx, "committed")) ||
                    File.Exists(Path.Combine(tx, "restoring"))) continue;
                var changes = File.ReadAllLines(journal);
                var hadPreviousFiles = changes.Skip(1).Any(line => line.StartsWith("1|", StringComparison.Ordinal));
                if (String.Equals(changes.FirstOrDefault(), primary, StringComparison.OrdinalIgnoreCase))
                    return hadPreviousFiles ? tx : null;
                if (!hadPreviousFiles && changes.Skip(1).Contains("0|" + primary, StringComparer.OrdinalIgnoreCase))
                    return null;
            }
            return null;
        }

        internal string Apply(InstalledAddon addon, string archive, string expectedVersion, CancellationToken token,
            Release release = null, bool approveUnchangedToc = false)
        {
            using (AcquireLock())
            {
                GameProcess.RequireClosed(addonsPath);
                Recover();
                var current = Inventory.Scan(addonsPath).FirstOrDefault(item =>
                    item.Source.Folder.Equals(addon.Source.Folder, StringComparison.OrdinalIgnoreCase));
                if (current == null || current.Forever != addon.Forever || current.Version != addon.Version ||
                    current.TocVersion != addon.TocVersion || current.Source.ProjectId != addon.Source.ProjectId ||
                    current.Source.Repository != addon.Source.Repository || current.Source.Slug != addon.Source.Slug ||
                    current.FileId != addon.FileId || current.Source.Name != addon.Source.Name || current.Author != addon.Author ||
                    !new HashSet<string>(current.Folders, StringComparer.OrdinalIgnoreCase).SetEquals(addon.Folders))
                    throw new IOException("The addon changed on disk. Rescan before updating it.");
                var source = release != null && release.Discovered != null ? release.Discovered : current.Source;
                using (var file = File.OpenRead(archive))
                using (var zip = OpenZip(file))
                {
                    var entries = PackageEntries(ReadEntries(zip, token), source, current.Folders);
                    var manifests = ReadPackageTocs(entries, token);
                    Toc primary;
                    if (!manifests.TryGetValue(source.Folder, out primary) || !primary.Forever)
                        throw new InvalidDataException("The ZIP does not contain a compatible Forever version of this addon.");
                    if (source.ProjectId > 0 && manifests.Values.Any(toc =>
                        toc.ProjectId > 0 && toc.ProjectId != source.ProjectId))
                        throw new InvalidDataException("A folder in the ZIP belongs to a different addon project.");
                    if (source.ProjectId <= 0 && source.Repository != null && primary.Repository != null &&
                        !String.Equals(source.Repository, primary.Repository, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The ZIP names a different GitHub repository.");
                    if (source.Slug != null && primary.Slug != null &&
                        !String.Equals(source.Slug, primary.Slug, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The ZIP names a different CurseForge project.");
                    var version = primary.Version;
                    // A publisher can ship changed files without bumping the TOC.
                    // Only a newer live file for this same project can establish that.
                    var staleToc = release != null && !release.FromCatalog && release.CanInstall &&
                        release.HasVerifiedVersion && release.FileId > current.FileId &&
                        release.ProjectId > 0 && release.ProjectId == current.Source.ProjectId &&
                        release.ProjectId == primary.ProjectId && release.Version == expectedVersion &&
                        AddonVersion.Compare(version, current.TocVersion) == 0 &&
                        AddonVersion.Compare(release.Version, current.Version) > 0;
                    if (staleToc || (AddonVersion.Unknown(version) && release != null && release.HasVerifiedVersion))
                    {
                        ReleaseClient.VerifyHash(archive, release);
                        version = release.Version;
                    }
                    if (AddonVersion.Parse(version) == null)
                        throw new InvalidDataException("The ZIP has no verifiable version.");
                    if (AddonVersion.Compare(version, current.Version) <= 0)
                        throw new InvalidDataException("The ZIP reports " + version + " and the installed version is " +
                            current.Version + ". A newer version is required.");
                    if (expectedVersion != null && AddonVersion.Compare(version, expectedVersion) != 0)
                        throw new InvalidDataException("The ZIP version differs from the checked release.");
                    // Fail closed before any disk write when the ZIP carries a folder that is
                    // not part of this package but is already installed as another addon, so
                    // the collision is reported as a rejected download (InvalidDataException)
                    // instead of WritePackage's IOException state guard.
                    var managedFolders = new HashSet<string>(current.Folders, StringComparer.OrdinalIgnoreCase);
                    var installedFolders = new HashSet<string>(Directory.EnumerateFileSystemEntries(addonsPath)
                        .Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
                    foreach (var folder in manifests.Keys)
                        if (!managedFolders.Contains(folder) && installedFolders.Contains(folder))
                            throw new InvalidDataException(
                                "A folder in the ZIP belongs to a different addon project: " + folder);

                    if (staleToc && !approveUnchangedToc)
                        throw new UnchangedTocException(primary.Version);

                    var record = new PackageRecord
                    {
                        Primary = source.Folder, ProjectId = source.ProjectId, Repository = source.Repository, Slug = source.Slug,
                        Version = version, FileId = release == null ? 0 : release.FileId, StaleToc = staleToc
                    };
                    WritePackage(entries, manifests.Keys, current.Folders, source.Folder, primary.Version, token, record);
                    return version;
                }
            }
        }

        internal void InstallNew(string archive, CancellationToken token)
        {
            Inventory.RejectLink(archive);
            using (AcquireLock())
            {
                GameProcess.RequireClosed(addonsPath);
                Recover();
                using (var file = File.OpenRead(archive))
                using (var zip = OpenZip(file))
                {
                    var entries = NewPackageEntries(ReadEntries(zip, token, includeRootFiles: true));
                    var manifests = ReadPackageTocs(entries, token);
                    var compatible = manifests.Where(item => item.Value.Forever).ToArray();
                    if (compatible.Length == 0)
                        throw new InvalidDataException("The ZIP has no addon marked for WoW: Forever.");
                    var bundled = AddonSource.Catalog.Where(source => compatible.Any(item =>
                        item.Key.Equals(source.Folder, StringComparison.OrdinalIgnoreCase) &&
                        (item.Value.ProjectId <= 0 || source.ProjectId == item.Value.ProjectId))).ToArray();
                    foreach (var item in manifests)
                        if (!item.Value.Forever && !bundled.Any(source => source.Owns(item.Key) &&
                            (item.Value.ProjectId <= 0 || source.ProjectId == item.Value.ProjectId)))
                            throw new InvalidDataException("This addon folder is not marked for WoW: Forever: " + item.Key);
                    // Multiple independent addons can share a ZIP. Only remember a
                    // bundle when every other manifest requires the same primary.
                    var roots = compatible.Where(candidate => manifests.All(item =>
                        item.Key == candidate.Key || (item.Value.Dependencies.Contains(candidate.Key, StringComparer.OrdinalIgnoreCase) &&
                        (item.Value.ProjectId <= 0 || item.Value.ProjectId == candidate.Value.ProjectId)))).ToList();
                    var primary = roots.Count == 1 ? roots[0] : compatible[0];
                    PackageRecord record = null;
                    if (manifests.Count > 1 && roots.Count == 1)
                        record = new PackageRecord { Primary = primary.Key, ProjectId = primary.Value.ProjectId,
                            Repository = primary.Value.Repository, Slug = primary.Value.Slug, Version = primary.Value.Version };
                    WritePackage(entries, manifests.Keys, new string[0], primary.Key, primary.Value.Version, token, record);
                }
            }
        }

        void WritePackage(Dictionary<string, ZipArchiveEntry> entries, IEnumerable<string> replacementFolders,
            IEnumerable<string> managedFolders, string primary, string version, CancellationToken token,
            PackageRecord record = null)
        {
            var managed = new HashSet<string>(managedFolders, StringComparer.OrdinalIgnoreCase);
            var replacement = new HashSet<string>(replacementFolders, StringComparer.OrdinalIgnoreCase);
            var existing = new HashSet<string>(Directory.EnumerateFileSystemEntries(addons).Select(Path.GetFileName),
                StringComparer.OrdinalIgnoreCase);
            foreach (var folder in replacement)
                if (!managed.Contains(folder) && existing.Contains(folder))
                    throw new IOException("An installed addon folder already uses this name: " + folder);
            var names = managed.Union(replacement, StringComparer.OrdinalIgnoreCase)
                .OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase).ToArray();
            var tx = Path.Combine(storage, DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff") + "-" + Guid.NewGuid().ToString("N"));
            var staged = Directory.CreateDirectory(Path.Combine(tx, "staged")).FullName;
            try
            {
                Extract(entries, staged, token);
                if (record != null)
                {
                    record.Primary = replacement.Single(name => name.Equals(primary, StringComparison.OrdinalIgnoreCase));
                    record.Folders = replacement.ToDictionary(name => name, name =>
                        PackageRecord.Stamp(Path.Combine(staged, name),
                            name.Equals(primary, StringComparison.OrdinalIgnoreCase) && record.UsesReleaseVersion(version)));
                    Publish(Path.Combine(tx, "package.json"), new[] { new JavaScriptSerializer().Serialize(record) });
                }
                foreach (var folder in managed) ValidateTree(Path.Combine(addons, folder), token);
                GameProcess.RequireClosed(addonsPath);
                Directory.CreateDirectory(Path.Combine(tx, "backup"));
                // Publish the journal before changing any live directory.
                Publish(Path.Combine(tx, "changes"), new[] { primary }.Concat(names.Select(folder =>
                    (managed.Contains(folder) ? "1|" : "0|") + folder)));
                foreach (var folder in names)
                {
                    token.ThrowIfCancellationRequested();
                    var target = Path.Combine(addons, folder);
                    if (managed.Contains(folder)) Directory.Move(target, Path.Combine(tx, "backup", folder));
                    if (replacement.Contains(folder)) Directory.Move(Path.Combine(staged, folder), target);
                }
                Publish(Path.Combine(tx, "committed"), new[] { version });
            }
            catch
            {
                if (File.Exists(Path.Combine(tx, "changes"))) Restore(tx);
                else if (Directory.Exists(tx)) Directory.Delete(tx, true);
                throw;
            }
        }

        internal void Rollback(string primary)
        {
            using (AcquireLock())
            {
                GameProcess.RequireClosed(addonsPath);
                Recover();
                var tx = FindBackup(primary);
                if (tx == null) throw new IOException("There is no backup for this addon.");
                var toc = Toc.Read(Path.Combine(addons, primary));
                if (toc == null || (toc.Version ?? "") != File.ReadAllText(Path.Combine(tx, "committed")).Trim())
                    throw new IOException("The current version differs from the one this updater installed.");
                var packagePath = Path.Combine(tx, "package.json");
                if (File.Exists(packagePath))
                {
                    Inventory.RejectLink(packagePath);
                    var record = new JavaScriptSerializer().Deserialize<PackageRecord>(File.ReadAllText(packagePath));
                    if (record.UsesReleaseVersion(toc.Version) &&
                        record.Folders[record.Primary] != PackageRecord.Stamp(Path.Combine(addons, primary), true))
                        throw new IOException("The addon files have changed since installation.");
                }
                Restore(tx);
            }
        }

        FileStream AcquireLock()
        {
            Directory.CreateDirectory(storage);
            Inventory.RejectLink(storage);
            var path = Path.Combine(storage, "lock");
            if (File.Exists(path)) Inventory.RejectLink(path);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        IEnumerable<string> Transactions()
        {
            if (!Directory.Exists(storage)) yield break;
            Inventory.RejectLink(storage);
            foreach (var path in Directory.GetDirectories(storage).OrderByDescending(p => p, StringComparer.Ordinal))
            {
                if (!Regex.IsMatch(Path.GetFileName(path), @"^\d{21}-[0-9a-f]{32}$")) continue;
                Inventory.RejectLink(path);
                yield return path;
            }
        }

        void Recover()
        {
            foreach (var tx in Transactions())
                if (File.Exists(Path.Combine(tx, "changes")) && !File.Exists(Path.Combine(tx, "restored")) &&
                    (!File.Exists(Path.Combine(tx, "committed")) || File.Exists(Path.Combine(tx, "restoring"))))
                    Restore(tx);
        }

        void Restore(string tx)
        {
            var journal = Path.Combine(tx, "changes");
            Inventory.RejectLink(journal);
            var entries = File.ReadAllLines(journal);
            if (entries.Length < 2 || !SafeSegment(entries[0]) || entries.Skip(1).Any(line =>
                line.Length < 3 || line[1] != '|' || "01".IndexOf(line[0]) < 0 || !SafeSegment(line.Substring(2))))
                throw new IOException("The addon backup journal is invalid: " + journal);
            var backupPath = Path.Combine(tx, "backup");
            var stagedPath = Path.Combine(tx, "staged");
            var discard = Directory.CreateDirectory(Path.Combine(tx, "discard")).FullName;
            Inventory.RejectLink(backupPath);
            Inventory.RejectLink(stagedPath);
            Inventory.RejectLink(discard);
            var restoring = Path.Combine(tx, "restoring");
            if (!File.Exists(restoring)) Publish(restoring, new[] { entries[0] });
            foreach (var entry in entries.Skip(1))
            {
                var name = entry.Substring(2);
                var target = Path.Combine(addons, name);
                var backup = Path.Combine(backupPath, name);
                var staged = Path.Combine(stagedPath, name);
                var originalExists = entry[0] == '1';
                if (originalExists && !Directory.Exists(backup)) continue;
                if (!originalExists && Directory.Exists(staged)) continue;
                if (Directory.Exists(target))
                {
                    Inventory.RejectLink(target);
                    Directory.Move(target, Path.Combine(discard, name));
                }
                if (originalExists)
                {
                    Inventory.RejectLink(backup);
                    Directory.Move(backup, target);
                }
            }
            Publish(Path.Combine(tx, "restored"), new[] { entries[0] });
            // Once restored, only this application's staging and replaced files are disposable.
            Directory.Delete(tx, true);
        }

        static void Publish(string path, IEnumerable<string> lines)
        {
            var pending = path + "." + Guid.NewGuid().ToString("N") + ".new";
            using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file))
            {
                foreach (var line in lines) writer.WriteLine(line);
                writer.Flush();
                file.Flush(true);
            }
            File.Move(pending, path);
        }

        static void ValidateTree(string folder, CancellationToken token)
        {
            Inventory.RejectLink(folder);
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                token.ThrowIfCancellationRequested();
                Inventory.RejectLink(entry);
                if (Directory.Exists(entry)) ValidateTree(entry, token);
            }
        }

        internal static DownloadedAddon MatchZip(string archive, Dictionary<string, InstalledAddon> installed, CancellationToken token)
        {
            using (var file = File.OpenRead(archive))
            using (var zip = OpenZip(file))
            {
                var contents = ReadEntries(zip, token);
                var matches = contents.Where(item => item.Value.Length == 2 || item.Value.Length == 3)
                    .Where(item => Toc.Priority(item.Value.Last(), item.Value[item.Value.Length - 2]) < 3)
                    .Select(item => item.Value[item.Value.Length - 2]).Where(installed.ContainsKey)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
                if (matches.Length != 1) return null;

                var addon = installed[matches[0]];
                var entries = PackageEntries(contents, addon.Source, addon.Folders);
                var manifests = ReadPackageTocs(entries, token);
                Toc primary;
                if (!manifests.TryGetValue(addon.Source.Folder, out primary) || !primary.Forever ||
                    (addon.Source.ProjectId > 0 && manifests.Values.Any(toc =>
                        toc.ProjectId > 0 && toc.ProjectId != addon.Source.ProjectId)))
                    return null;
                var comparison = AddonVersion.Compare(primary.Version, addon.Version);
                return comparison.HasValue ? new DownloadedAddon(addon, archive, primary.Version, comparison.Value) : null;
            }
        }

        static Dictionary<string, Toc> ReadPackageTocs(Dictionary<string, ZipArchiveEntry> entries, CancellationToken token)
        {
            var manifests = new Dictionary<string, Toc>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in entries.GroupBy(entry => entry.Key.Substring(0, entry.Key.IndexOf(Path.DirectorySeparatorChar)),
                StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var candidates = folder.Where(item => String.Equals(Path.GetDirectoryName(item.Key), folder.Key,
                    StringComparison.OrdinalIgnoreCase) && item.Key.EndsWith(".toc", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(item => Toc.Priority(Path.GetFileName(item.Key), folder.Key)).ToArray();
                var manifest = candidates.FirstOrDefault();
                if (manifest.Value == null || manifest.Value.Length > Toc.MaximumBytes)
                    throw new InvalidDataException("Missing or invalid addon manifest in " + folder.Key + ".");
                var toc = ReadZipToc(manifest.Value, Path.GetFileName(manifest.Key));
                var shared = candidates.Skip(1).FirstOrDefault(item => Toc.Priority(Path.GetFileName(item.Key), folder.Key) == 2);
                if (shared.Value != null && shared.Value.Length <= Toc.MaximumBytes)
                    toc.UseSharedMetadata(ReadZipToc(shared.Value, Path.GetFileName(shared.Key)));
                manifests.Add(folder.Key, toc);
            }
            return manifests;
        }

        static Toc ReadZipToc(ZipArchiveEntry entry, string name)
        {
            var bytes = new byte[(int)entry.Length];
            using (var stream = entry.Open())
            {
                int offset = 0;
                while (offset < bytes.Length)
                {
                    var count = stream.Read(bytes, offset, bytes.Length - offset);
                    if (count == 0) throw new InvalidDataException("The ZIP contains a truncated addon manifest.");
                    offset += count;
                }
                if (stream.ReadByte() != -1) throw new InvalidDataException("The ZIP contains an oversized addon manifest.");
            }
            using (var reader = new StreamReader(new MemoryStream(bytes)))
                return Toc.Read(reader, name);
        }

        static ZipArchive OpenZip(FileStream file)
        {
            if (file.Length > ReleaseClient.MaximumZip)
                throw new InvalidDataException("The ZIP is larger than the allowed limit.");
            return new ZipArchive(file, ZipArchiveMode.Read);
        }

        static List<KeyValuePair<ZipArchiveEntry, string[]>> ReadEntries(ZipArchive zip, CancellationToken token,
            bool includeRootFiles = false)
        {
            if (zip.Entries.Count > MaxEntries)
                throw new InvalidDataException("The ZIP has too many files.");
            var contents = new List<KeyValuePair<ZipArchiveEntry, string[]>>();
            long declaredSize = 0;
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                var path = entry.FullName.Replace('\\', '/');
                var parts = path.TrimEnd('/').Split('/');
                if (parts.Any(part => !SafeSegment(part)) ||
                    (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                    (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                    throw new InvalidDataException("The ZIP contains an unsafe path or linked file.");
                if (path.EndsWith("/", StringComparison.Ordinal)) continue;
                if (entry.Length > MaxExpanded - declaredSize || BlockedExtensions.Contains(Path.GetExtension(path)))
                    throw new InvalidDataException("The ZIP contains a disallowed file type or is too large.");
                declaredSize += entry.Length;
                if ((includeRootFiles || parts.Length > 1) && !parts[0].Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))
                    contents.Add(new KeyValuePair<ZipArchiveEntry, string[]>(entry, parts));
            }
            return contents;
        }

        static Dictionary<string, ZipArchiveEntry> PackageEntries(List<KeyValuePair<ZipArchiveEntry, string[]>> contents,
            AddonSource source, string[] installedFolders)
        {
            var owned = new HashSet<string>(installedFolders, StringComparer.OrdinalIgnoreCase);
            owned.UnionWith(source.BundledFolders);
            var wrapper = contents.Count != 0 && contents.All(entry => !owned.Contains(entry.Value[0]) &&
                entry.Value[0].Equals(contents[0].Value[0], StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
            var paths = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in contents)
            {
                if (item.Value.Length <= wrapper + 1) continue;
                var name = item.Value[wrapper];
                // ReadPackageTocs validates each folder once, and both callers
                // reject conflicting IDs before accepting a project bundle.
                if (!owned.Contains(name) && source.ProjectId <= 0)
                    throw new InvalidDataException("The ZIP contains an unexpected addon folder: " + name);
                AddEntry(paths, Path.Combine(item.Value.Skip(wrapper).ToArray()), item.Key);
            }
            return paths;
        }

        static Dictionary<string, ZipArchiveEntry> NewPackageEntries(List<KeyValuePair<ZipArchiveEntry, string[]>> contents)
        {
            var paths = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            var direct = contents.Where(item => item.Value.Length == 2 &&
                Toc.Priority(item.Value[1], item.Value[0]) < 3).Select(item => item.Value[0]).ToArray();
            if (direct.Length > 0)
            {
                var folders = new HashSet<string>(direct, StringComparer.OrdinalIgnoreCase);
                foreach (var item in contents.Where(item => item.Value.Length > 1 && folders.Contains(item.Value[0])))
                    AddEntry(paths, Path.Combine(item.Value), item.Key);
                return paths;
            }

            var flat = contents.Where(item => item.Value.Length == 1 && item.Key.Length <= Toc.MaximumBytes &&
                item.Value[0].EndsWith(".toc", StringComparison.OrdinalIgnoreCase))
                .Where(item => ReadZipToc(item.Key, item.Value[0]).Forever)
                .Select(item => Regex.Replace(Path.GetFileNameWithoutExtension(item.Value[0]), @"_(Forever|Camelot)$",
                    "", RegexOptions.IgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            if (flat.Length == 1 && SafeSegment(flat[0]))
            {
                foreach (var item in contents)
                    AddEntry(paths, Path.Combine(flat[0], Path.Combine(item.Value)), item.Key);
                return paths;
            }
            if (flat.Length > 1)
                throw new InvalidDataException("Keep each addon in its own folder inside the ZIP.");

            var wrapped = contents.Where(item => item.Value.Length == 3 &&
                Toc.Priority(item.Value[2], item.Value[1]) < 3).ToArray();
            var wrapperNames = wrapped.Select(item => item.Value[0]).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            if (wrapperNames.Length != 1)
                throw new InvalidDataException("No addon folders with matching .toc files were found in the ZIP.");
            var wrappedFolders = new HashSet<string>(wrapped.Select(item => item.Value[1]), StringComparer.OrdinalIgnoreCase);
            foreach (var item in contents.Where(item => item.Value.Length > 2 &&
                item.Value[0].Equals(wrapperNames[0], StringComparison.OrdinalIgnoreCase) && wrappedFolders.Contains(item.Value[1])))
                AddEntry(paths, Path.Combine(item.Value.Skip(1).ToArray()), item.Key);
            return paths;
        }

        static void AddEntry(Dictionary<string, ZipArchiveEntry> entries, string path, ZipArchiveEntry file)
        {
            if (entries.ContainsKey(path)) throw new InvalidDataException("The ZIP contains duplicate file paths.");
            entries.Add(path, file);
        }

        static void Extract(Dictionary<string, ZipArchiveEntry> entries, string staged, CancellationToken token)
        {
            var buffer = new byte[65536];
            long expanded = 0;
            foreach (var item in entries)
            {
                token.ThrowIfCancellationRequested();
                var target = Path.Combine(staged, item.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using (var input = item.Value.Open())
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        expanded += read;
                        if (expanded > MaxExpanded) throw new InvalidDataException("The extracted ZIP is too large.");
                        output.Write(buffer, 0, read);
                    }
                    if (output.Length != item.Value.Length)
                        throw new InvalidDataException("The ZIP contains a truncated file.");
                }
            }
        }

        static bool SafeSegment(string name)
        {
            return name.Length > 0 && name.Length <= 255 && name != "." && name != ".." &&
                !name.EndsWith(".", StringComparison.Ordinal) && !name.EndsWith(" ", StringComparison.Ordinal) &&
                name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                !Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$)(?:\.|$)", RegexOptions.IgnoreCase);
        }
    }
}
