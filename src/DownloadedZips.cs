using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace ForeverUpdater
{
    sealed class DownloadedAddon
    {
        internal readonly InstalledAddon Addon;
        internal readonly string Archive, Version;
        internal readonly int Comparison;

        internal DownloadedAddon(InstalledAddon addon, string archive, string version, int comparison)
        {
            Addon = addon;
            Archive = archive;
            Version = version;
            Comparison = comparison;
        }
    }

    sealed class DownloadedZips
    {
        internal int Checked;
        internal DownloadedAddon[] Matches;

        internal static DownloadedZips Scan(string downloads, IEnumerable<InstalledAddon> inventory, CancellationToken token)
        {
            var installed = inventory.ToDictionary(addon => addon.Source.Folder, StringComparer.OrdinalIgnoreCase);
            var selected = new Dictionary<string, DownloadedAddon>(StringComparer.OrdinalIgnoreCase);
            var checkedCount = 0;
            foreach (var path in Directory.EnumerateFiles(downloads, "*.zip", SearchOption.TopDirectoryOnly)
                .Where(path => Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                checkedCount++;
                DownloadedAddon match;
                try
                {
                    var name = Path.GetFileNameWithoutExtension(path);
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                        Regex.IsMatch(name, @"(?:^|[-_. ])nolib(?:[-_. (]|$)", RegexOptions.IgnoreCase))
                        continue;
                    match = Installer.MatchZip(path, installed, token);
                }
                catch (InvalidDataException) { continue; }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                catch (NotSupportedException) { continue; }

                if (match == null) continue;
                var folder = match.Addon.Source.Folder;
                DownloadedAddon previous;
                if (!selected.TryGetValue(folder, out previous) || AddonVersion.Compare(match.Version, previous.Version) > 0)
                    selected[folder] = match;
            }
            return new DownloadedZips
            {
                Checked = checkedCount,
                Matches = selected.Values.OrderBy(match => match.Addon.Source.Name, StringComparer.OrdinalIgnoreCase).ToArray()
            };
        }

        internal static string DownloadsFolder()
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            var path = IntPtr.Zero;
            try
            {
                if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out path) == 0 && path != IntPtr.Zero)
                    return Marshal.PtrToStringUni(path);
            }
            finally { if (path != IntPtr.Zero) Marshal.FreeCoTaskMem(path); }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    }
}
