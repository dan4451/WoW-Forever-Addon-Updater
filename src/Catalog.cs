using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace ForeverUpdater
{
    // The bundled manifest provides a fallback when live metadata is unavailable.
    // Regenerate it with tools\Refresh-Catalog.ps1, then ship the file next to
    // the executable or point --catalog / FOREVER_UPDATER_CATALOG at a copy.
    sealed class CatalogEntry
    {
        internal int ProjectId, FileId;
        internal string Slug, FileName, Version, Date, DownloadUrl, Sha1;
    }

    sealed class Catalog
    {
        const int MaximumJson = 1024 * 1024;
        readonly Dictionary<int, CatalogItem> entries = new Dictionary<int, CatalogItem>();
        internal string Origin;
        internal int Count { get { return entries.Count; } }

        internal AddonSource Identify(InstalledAddon addon)
        {
            var source = addon.Source;
            if (source.ProjectId > 0 || source.Repository != null || String.IsNullOrWhiteSpace(addon.Author))
                return source;
            var matches = entries.Values.Where(item => item.HasIdentity &&
                String.Equals(item.Folder, source.Folder, StringComparison.OrdinalIgnoreCase) &&
                String.Equals(item.Name, source.Name, StringComparison.OrdinalIgnoreCase) &&
                String.Equals(item.Author, addon.Author, StringComparison.OrdinalIgnoreCase) &&
                (source.Slug == null || String.Equals(item.Slug, source.Slug, StringComparison.OrdinalIgnoreCase)))
                .Take(2).ToArray();
            return matches.Length == 1
                ? new AddonSource(source.Folder, source.Name, matches[0].Slug, matches[0].ProjectId)
                : source;
        }

        internal bool TryGet(AddonSource source, out CatalogEntry entry)
        {
            CatalogItem found;
            entry = null;
            // A project id is authoritative: TOC-discovered addons carry no slug,
            // but their X-Curse-Project-ID still identifies the pinned catalog file.
            return source.ProjectId > 0 &&
                entries.TryGetValue(source.ProjectId, out found) &&
                (source.Slug == null || String.Equals(found.Slug, source.Slug, StringComparison.OrdinalIgnoreCase)) &&
                ToEntry(found, out entry);
        }

        // Reads the first usable manifest from the hint, the FOREVER_UPDATER_CATALOG
        // environment variable, or catalog.json next to the executable. Only the
        // explicitly requested locations report a load problem.
        internal static Catalog Load(string hint, out string problem)
        {
            problem = null;
            foreach (var location in Locations(hint))
            {
                string text;
                try { text = Read(location, out problem); }
                catch (Exception error) { problem = location + ": " + Describe(error); continue; }
                if (text == null) continue;
                Catalog catalog;
                try { catalog = Parse(text, location); }
                catch (Exception error) { problem = location + ": " + Describe(error); continue; }
                if (catalog.entries.Count > 0) return catalog;
                problem = location + ": contains no usable CurseForge entries";
            }
            if (problem == null && !String.IsNullOrWhiteSpace(hint))
                problem = hint.Trim() + ": catalog file or address was not found";
            return null;
        }

        static IEnumerable<string> Locations(string hint)
        {
            if (!String.IsNullOrWhiteSpace(hint))
            {
                yield return hint.Trim();
                yield break;
            }
            var environment = Environment.GetEnvironmentVariable("FOREVER_UPDATER_CATALOG");
            if (!String.IsNullOrWhiteSpace(environment)) yield return environment.Trim();
            yield return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "catalog.json");
        }

        static string Read(string location, out string problem)
        {
            problem = null;
            if (location.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                location.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (!ReleaseClient.IsHost(location, "raw.githubusercontent.com", "github.com"))
                    throw new IOException("The catalog must be a local file or a GitHub raw address.");
                var request = (HttpWebRequest)WebRequest.Create(location);
                request.UserAgent = "ForeverAddonUpdater/" + Program.Version;
                request.Timeout = 15000;
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var stream = response.GetResponseStream())
                using (var buffer = new MemoryStream())
                {
                    var chunk = new byte[8192];
                    int read;
                    while ((read = stream.Read(chunk, 0, chunk.Length)) != 0)
                    {
                        if (buffer.Length + read > MaximumJson)
                            throw new IOException("The catalog is larger than the allowed limit.");
                        buffer.Write(chunk, 0, read);
                    }
                    return new StreamReader(buffer, Encoding.UTF8).ReadToEnd();
                }
            }
            var path = Path.GetFullPath(location);
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length > MaximumJson)
                throw new IOException("The catalog is larger than the allowed limit.");
            return File.ReadAllText(path, Encoding.UTF8);
        }

        static Catalog Parse(string text, string origin)
        {
            var catalog = new Catalog { Origin = origin };
            var root = new JavaScriptSerializer { MaxJsonLength = MaximumJson }
                .Deserialize<Dictionary<string, object>>(text);
            foreach (var item in Objects(root, "addons").Select(ToItem).Where(item => item != null))
                catalog.entries[item.ProjectId] = item;
            return catalog;
        }

        static CatalogItem ToItem(Dictionary<string, object> raw)
        {
            var item = new CatalogItem
            {
                ProjectId = Number(raw, "projectId"),
                Folder = Text(raw, "folder"), Name = Text(raw, "name"), Author = Text(raw, "author"),
                Slug = Text(raw, "slug"),
                FileName = Text(raw, "fileName"),
                Version = Text(raw, "version") ?? Text(raw, "displayName"),
                Date = Text(raw, "fileDate"),
                DownloadUrl = Text(raw, "downloadUrl"),
                FileId = Number(raw, "fileId"),
                Sha1 = Text(raw, "sha1")
            };
            if (item.ProjectId <= 0 || String.IsNullOrWhiteSpace(item.Slug) || item.Version == null)
                return null;
            return item;
        }

        static bool ToEntry(CatalogItem item, out CatalogEntry entry)
        {
            entry = null;
            if (!item.HasIdentity && !AddonSource.Catalog.Any(source => source.ProjectId == item.ProjectId &&
                String.Equals(source.Slug, item.Slug, StringComparison.OrdinalIgnoreCase)))
                return false;
            var download = item.DownloadUrl;
            if (download != null && !ReleaseClient.IsHost(download,
                "edge.forgecdn.net", "media.forgecdn.net", "mediafilez.forgecdn.net"))
                download = null;
            if (download == null && item.FileId > 0 &&
                (item.FileName ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                // CurseForge stores files under the first four digits of the file id.
                var id = item.FileId.ToString(CultureInfo.InvariantCulture);
                if (id.Length > 4)
                    download = "https://mediafilez.forgecdn.net/files/" + id.Substring(0, 4) + "/" +
                        Int32.Parse(id.Substring(4), CultureInfo.InvariantCulture) + "/" +
                        Uri.EscapeDataString(item.FileName);
            }
            if (download == null) return false;
            entry = new CatalogEntry
            {
                ProjectId = item.ProjectId, Slug = item.Slug, FileName = item.FileName,
                Version = item.Version, Date = item.Date, FileId = item.FileId,
                DownloadUrl = download, Sha1 = item.Sha1
            };
            return true;
        }

        static string Describe(Exception error)
        {
            var message = error.Message;
            return message.Length > 160 ? message.Substring(0, 160) : message;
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
            return value == null ? null : System.Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        static int Number(Dictionary<string, object> data, string key)
        { var value = Get(data, key); return value is int ? (int)value : 0; }

        sealed class CatalogItem
        {
            internal int ProjectId, FileId;
            internal string Slug, FileName, Version, Date, DownloadUrl, Sha1, Folder, Name, Author;
            internal bool HasIdentity
            {
                get
                {
                    return FileId > 0 && !String.IsNullOrWhiteSpace(Folder) && !String.IsNullOrWhiteSpace(Name) &&
                        !String.IsNullOrWhiteSpace(Author) && !String.IsNullOrEmpty(FileName) &&
                        FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        System.Text.RegularExpressions.Regex.IsMatch(Slug, @"^[a-z0-9_-]+$") &&
                        System.Text.RegularExpressions.Regex.IsMatch(Sha1 ?? "", @"^[a-fA-F0-9]{40}$");
                }
            }
        }
    }
}
