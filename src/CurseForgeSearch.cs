using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ForeverUpdater
{
    // One CurseForge search result: enough context for the user to confirm
    // which project an untracked addon folder belongs to.
    sealed class SearchHit
    {
        internal int ProjectId;
        internal string Name, Slug, Summary, FileName, Released;
        internal string[] Authors, Files;
        internal long Downloads;
    }

    // Keyless CurseForge search through the api.curse.tools community proxy,
    // used to map untracked addon folders to projects from inside the app.
    static class CurseForgeSearch
    {
        const int MaximumJson = 4 * 1024 * 1024;

        internal static string SlugCandidate(string folder)
        {
            // Folder names like "Details!" rarely match a slug exactly; strip to
            // alphanumerics, dashes and underscores so close name matches survive.
            var cleaned = new string((folder ?? String.Empty).Where(character =>
                (character >= 'a' && character <= 'z') || (character >= 'A' && character <= 'Z') ||
                (character >= '0' && character <= '9') || character == '-' || character == '_').ToArray())
                .ToLowerInvariant();
            return cleaned.Length == 0 ? folder : cleaned;
        }

        internal static string Query(string term, bool slug, bool official)
        {
            if (String.IsNullOrWhiteSpace(term)) throw new ArgumentException("Enter a search term.");
            var host = official ? "https://api.curseforge.com/v1" : "https://api.curse.tools/v1/cf";
            return host + "/mods/search?gameId=1&" + (slug ? "slug=" : "searchFilter=") +
                Uri.EscapeDataString(term.Trim()) + "&pageSize=20";
        }

        static string Normalize(string name)
        {
            return Regex.Replace(name ?? "", @"[^\p{L}\p{Nd}]", "").ToLowerInvariant();
        }

        internal static SearchHit Identify(InstalledAddon addon, List<SearchHit> hits)
        {
            var source = addon.Source;
            if (source.Slug != null)
            {
                var exact = hits.Where(hit => String.Equals(hit.Slug, source.Slug, StringComparison.OrdinalIgnoreCase)).ToList();
                return exact.Count == 1 ? exact[0] : null;
            }
            var title = Normalize(source.Name);
            if (title.Length == 0 || String.IsNullOrWhiteSpace(addon.Author)) return null;
            var matches = hits.Where(hit => Normalize(hit.Name) == title &&
                hit.Authors.Contains(addon.Author, StringComparer.OrdinalIgnoreCase) &&
                hit.Files.Any(file => Regex.IsMatch(file, "^" + Regex.Escape(source.Folder) + @"(?:[-_. ]|$)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))).ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        internal static List<SearchHit> ParseHits(string json)
        {
            var root = new JavaScriptSerializer { MaxJsonLength = MaximumJson }
                .Deserialize<Dictionary<string, object>>(json);
            return ParseHits(root);
        }

        internal static List<SearchHit> ParseHits(Dictionary<string, object> root)
        {
            var hits = new List<SearchHit>();
            object data;
            if (root == null || !root.TryGetValue("data", out data)) return hits;
            // JavaScriptSerializer materializes JSON arrays as ArrayList, not object[].
            var list = data as System.Collections.IList;
            if (list == null) return hits;
            foreach (var raw in list)
            {
                var item = raw as Dictionary<string, object>;
                if (item == null) continue;
                int id;
                if (!Int32.TryParse(Text(item, "id"), out id)) continue;
                long downloads;
                Int64.TryParse(Text(item, "downloadCount"), out downloads);
                var files = Names(item, "latestFiles", "fileName");
                var hit = new SearchHit
                {
                    ProjectId = id,
                    Name = Text(item, "name"),
                    Slug = Text(item, "slug"),
                    Summary = Text(item, "summary"),
                    Released = Text(item, "dateReleased"),
                    FileName = files.FirstOrDefault(), Files = files,
                    Authors = Names(item, "authors", "name"),
                    Downloads = downloads
                };
                if (hit.ProjectId > 0 && !String.IsNullOrEmpty(hit.Name)) hits.Add(hit);
            }
            return hits.OrderByDescending(hit => hit.Downloads).ToList();
        }

        static string[] Names(Dictionary<string, object> item, string collection, string key)
        {
            object values;
            var list = item.TryGetValue(collection, out values) ? values as System.Collections.IList : null;
            return list == null ? new string[0] : list.OfType<Dictionary<string, object>>()
                .Select(value => Text(value, key)).Where(value => !String.IsNullOrWhiteSpace(value)).ToArray();
        }

        static string Text(Dictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) && value != null ? value.ToString() : null;
        }

    }
}
