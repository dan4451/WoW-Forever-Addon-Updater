using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using Microsoft.Win32;

namespace ForeverUpdater
{
    static class Installations
    {
        internal static string Preference
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ForeverAddonUpdater", "addons-folder.txt"); }
        }

        // Only an explicit, successful folder selection becomes the user's default.
        internal static bool Save(string preference, string path)
        {
            try
            {
                var resolved = Inventory.Resolve(path);
                Directory.CreateDirectory(Path.GetDirectoryName(preference));
                var temp = preference + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllText(temp, resolved);
                    if (File.Exists(preference)) File.Replace(temp, preference, null);
                    else File.Move(temp, preference);
                    return true;
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            return false;
        }

        internal static string Read(string preference)
        {
            try
            {
                if (File.Exists(preference) && new FileInfo(preference).Length <= 65536)
                    return File.ReadAllText(preference).Trim();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
            return null;
        }

        internal static string ValidFolder(string path)
        {
            try
            {
                if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return null;
                return Inventory.Resolve(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (SecurityException) { }
            return null;
        }

        internal static string[] Detect()
        {
            var roots = new List<string>
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            };
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
            {
                roots.Add(drive.RootDirectory.FullName);
                roots.Add(Path.Combine(drive.RootDirectory.FullName, "Games"));
            }
            return Find(BlizzardPaths(), roots);
        }

        static IEnumerable<string> BlizzardPaths()
        {
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            foreach (var key in new[] { @"SOFTWARE\Blizzard Entertainment\World of Warcraft",
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\World of Warcraft" })
            {
                string value;
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                    using (var subkey = baseKey.OpenSubKey(key))
                    {
                        if (subkey == null) continue;
                        value = (subkey.GetValue("InstallPath") ?? subkey.GetValue("InstallLocation")) as string;
                    }
                }
                catch (UnauthorizedAccessException) { continue; }
                catch (SecurityException) { continue; }
                catch (IOException) { continue; }
                if (!String.IsNullOrWhiteSpace(value)) yield return value.Trim().Trim('"');
            }
        }

        internal static string[] Find(IEnumerable<string> registeredPaths, IEnumerable<string> roots)
        {
            var candidates = new List<string>();
            foreach (var path in registeredPaths)
            {
                // Blizzard may record a sibling client such as _retail_ on the same install.
                if (String.IsNullOrWhiteSpace(path) || path.Length < 3 || path[1] != ':' ||
                    (path[2] != '\\' && path[2] != '/') || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
                var directory = path.TrimEnd('\\', '/');
                var name = Path.GetFileName(directory);
                if (name.StartsWith("_") && name.EndsWith("_"))
                    candidates.Add(Path.Combine(Path.GetDirectoryName(directory), "_forever_"));
                else candidates.Add(Path.Combine(path, "_forever_"));
            }
            foreach (var root in roots.Where(item => !String.IsNullOrEmpty(item)))
                foreach (var game in new[] { "World of Warcraft", "Blizzard\\World of Warcraft",
                    "Blizzard Entertainment\\World of Warcraft", "Battle.net\\World of Warcraft" })
                    candidates.Add(Path.Combine(root, game, "_forever_"));
            return candidates.Distinct(StringComparer.OrdinalIgnoreCase).Select(ValidFolder)
                .Where(path => path != null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }
}
