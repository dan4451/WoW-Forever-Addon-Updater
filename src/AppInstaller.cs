using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace ForeverUpdater
{
    // Run the current executable from a private staging directory so Windows
    // can release the installed EXE before the two files are swapped.
    static class AppInstaller
    {
        internal const string Exe = "ForeverAddonUpdater.exe";
        const string Helper = "update-helper.exe";
        const string Prefix = ".forever-update-";
        const string RestartKey = "FOREVER_UPDATER_RESTART";
        const string FolderKey = "FOREVER_UPDATER_FOLDER";
        const string CatalogKey = "FOREVER_UPDATER_CATALOG_HINT";

        static string EventName(string id) { return @"Local\ForeverUpdater-" + id; }

        static ProcessStartInfo StartInfo(string path, string folder, string catalog)
        {
            var start = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path) };
            if (folder != null) start.EnvironmentVariables[FolderKey] = folder;
            if (catalog != null) start.EnvironmentVariables[CatalogKey] = catalog;
            return start;
        }

        internal static void Begin(AppRelease release, byte[] package, string folder, string catalog, CancellationToken token)
        {
            var app = Application.ExecutablePath;
            if (!String.Equals(Path.GetFileName(app), Exe, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Extract the release under its original name, " + Exe + ", before updating.");
            var id = Guid.NewGuid().ToString("N");
            var stage = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(app), Prefix + id)).FullName;
            try
            {
                Inventory.RejectLink(stage);
                release.Verify(package);
                File.WriteAllBytes(Path.Combine(stage, "package.zip"), package);
                var helper = Path.Combine(stage, Helper);
                File.Copy(app, helper);
                using (var ready = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(id) + "-ready"))
                {
                    var start = StartInfo(helper, folder, catalog);
                    start.Arguments = "--finish-app-update " + Process.GetCurrentProcess().Id + " " +
                        release.Version + " " + release.Digest;
                    token.ThrowIfCancellationRequested();
                    using (var child = Process.Start(start))
                    {
                        if (!WaitForSignal(ready, child, 30000))
                            throw new IOException("The update helper could not verify the release. The installed app was left in place.");
                    }
                }
            }
            catch
            {
                Clean(stage);
                throw;
            }
        }

        static bool WaitForSignal(EventWaitHandle signal, Process child, int milliseconds)
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < milliseconds)
            {
                if (signal.WaitOne(100)) return true;
                if (child.HasExited) return false;
            }
            return false;
        }

        internal static void Finish(string[] args)
        {
            var stage = new FileInfo(Application.ExecutablePath).Directory;
            if (args.Length != 4 || Path.GetFileName(Application.ExecutablePath) != Helper ||
                !Regex.IsMatch(stage.Name, @"\A\.forever-update-[a-f0-9]{32}\z")) return;
            var id = stage.Name.Substring(Prefix.Length);
            var root = stage.Parent.FullName;
            var app = Path.Combine(root, Exe);
            var readyToSwap = false;
            try
            {
                Inventory.RejectLink(stage.FullName);
                Inventory.RejectLink(app);
                var release = new AppRelease { Version = new Version(args[2]), Digest = args[3] };
                using (var parent = Process.GetProcessById(Int32.Parse(args[1])))
                using (var ready = EventWaitHandle.OpenExisting(EventName(id) + "-ready"))
                {
                    if (!String.Equals(parent.MainModule.FileName, app, StringComparison.OrdinalIgnoreCase)) return;
                    release.Extract(File.ReadAllBytes(Path.Combine(stage.FullName, "package.zip")),
                        stage.FullName, new Version(Program.Version));
                    ready.Set();
                    if (!parent.WaitForExit(30000)) return;
                }
                readyToSwap = true;
                var installed = AssemblyName.GetAssemblyName(app).Version;
                if (installed != typeof(Program).Assembly.GetName().Version)
                    throw new IOException("The installed application changed during the update.");
                Replace(root, stage.FullName, () => Restart(app, id));
            }
            catch (Exception error)
            {
                if (!readyToSwap) return; // The original window reports failed preparation.
                try
                {
                    if (File.Exists(app)) Restart(app, id);
                }
                catch (Exception) { }
                MessageBox.Show("Update failed. " + error.Message + "\n\nCheck the installation and backups in " +
                    stage.FullName, "WoW Forever Addon Updater", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        internal static void Replace(string root, string stage, Action restart)
        {
            var app = Path.Combine(root, Exe);
            var catalog = Path.Combine(root, "catalog.json");
            var oldApp = Path.Combine(stage, "previous.exe");
            var oldCatalog = Path.Combine(stage, "previous.json");
            var hadCatalog = File.Exists(catalog);
            if (hadCatalog) Inventory.RejectLink(catalog);
            File.Replace(Path.Combine(stage, Exe), app, oldApp);
            try
            {
                if (hadCatalog) File.Replace(Path.Combine(stage, "catalog.json"), catalog, oldCatalog);
                else File.Move(Path.Combine(stage, "catalog.json"), catalog);
                try { restart(); }
                catch
                {
                    if (hadCatalog) File.Replace(oldCatalog, catalog, null);
                    else File.Delete(catalog);
                    throw;
                }
            }
            catch
            {
                File.Replace(oldApp, app, null);
                throw;
            }
            // A cleanup failure must never launch a second instance or undo a
            // successful restart. Leave any locked backups for manual recovery.
            try
            {
                File.Delete(oldApp);
                if (hadCatalog) File.Delete(oldCatalog);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static void Restart(string app, string id)
        {
            var start = StartInfo(app, Environment.GetEnvironmentVariable(FolderKey), Environment.GetEnvironmentVariable(CatalogKey));
            start.EnvironmentVariables[RestartKey] = id;
            using (var launched = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(id)))
            using (var child = Process.Start(start))
            {
                if (WaitForSignal(launched, child, 45000)) return;
                if (!child.HasExited) child.Kill();
                child.WaitForExit();
                throw new IOException("The new app did not start. Restoring the previous version.");
            }
        }

        internal static bool OnRestart(Form window, ref string folder, ref string catalog)
        {
            var id = Environment.GetEnvironmentVariable(RestartKey);
            if (id == null || !Regex.IsMatch(id, @"\A[a-f0-9]{32}\z")) return false;
            var stage = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Prefix + id);
            folder = Environment.GetEnvironmentVariable(FolderKey);
            catalog = Environment.GetEnvironmentVariable(CatalogKey);
            foreach (var key in new[] { RestartKey, FolderKey, CatalogKey })
                Environment.SetEnvironmentVariable(key, null);
            window.Shown += delegate
            {
                try { using (var signal = EventWaitHandle.OpenExisting(EventName(id))) signal.Set(); }
                catch (WaitHandleCannotBeOpenedException) { return; }
                ThreadPool.QueueUserWorkItem(delegate
                {
                    for (var attempt = 0; attempt < 60; attempt++)
                    {
                        Thread.Sleep(500);
                        if (Clean(stage)) break;
                    }
                });
            };
            return true;
        }

        static bool Clean(string stage)
        {
            try
            {
                if (!Directory.Exists(stage)) return true;
                Inventory.RejectLink(stage);
                foreach (var name in new[] { Helper, "package.zip", Exe, "catalog.json" })
                    File.Delete(Path.Combine(stage, name));
                Directory.Delete(stage);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
