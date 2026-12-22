using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyVersion("0.1.11.0")]
[assembly: System.Reflection.AssemblyTitle("WoW Forever Addon Updater")]
[assembly: System.Reflection.AssemblyDescription("World of Warcraft Forever addon manager")]
[assembly: System.Reflection.AssemblyProduct("WoW Forever Addon Updater")]
[assembly: System.Reflection.AssemblyCompany("dan4451")]
[assembly: System.Reflection.AssemblyCopyright("© 2026 dan4451")]

namespace ForeverUpdater
{
    sealed partial class MainWindow : Form
    {
        static readonly Color Background = Color.FromArgb(20, 25, 34);
        static readonly Color Surface = Color.FromArgb(30, 37, 50);
        static readonly Color Border = Color.FromArgb(61, 72, 91);
        static readonly Color Foreground = Color.FromArgb(239, 242, 247);
        static readonly Color Muted = Color.FromArgb(181, 192, 209);
        static readonly Color Accent = Color.FromArgb(239, 194, 108);

        readonly DataGridView grid = new DataGridView();
        readonly Label location = new Label(), status = new Label();
        readonly Button browse, check, update, updateAll, updateAllZips, installNew, open, import, rollback, key, findOn;
        readonly Dictionary<string, Release> releases = new Dictionary<string, Release>(StringComparer.OrdinalIgnoreCase);
        readonly string downloadsPath;
        readonly string folderPreference;
        List<InstalledAddon> inventory = new List<InstalledAddon>();
        string addonsPath, curseKey = Environment.GetEnvironmentVariable("CURSEFORGE_API_KEY");
        CancellationTokenSource operation;
        bool closing;

        readonly Catalog catalog;
        readonly string catalogNote;

        internal MainWindow(string requestedPath, string downloadsPath = null, string catalogHint = null,
            bool checkAppOnStartup = false, string folderPreference = null)
        {
            this.folderPreference = folderPreference ?? Installations.Preference;
            var restarted = AppInstaller.OnRestart(this, ref requestedPath, ref catalogHint);
            this.catalogHint = catalogHint;
            this.downloadsPath = downloadsPath;
            string catalogProblem;
            catalog = Catalog.Load(catalogHint, out catalogProblem);
            catalogNote = catalog != null
                ? "  •  CurseForge catalog: " + catalog.Count + " tracked releases."
                : catalogProblem != null ? "  •  Catalog not loaded: " + catalogProblem : null;
            Text = "WoW Forever Addon Updater";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font("Segoe UI", 10F);
            BackColor = Background;
            ForeColor = Foreground;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1000, 620);
            MinimumSize = new Size(780, 490);
            StartPosition = FormStartPosition.CenterScreen;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Padding = new Padding(25, 19, 25, 17), ColumnCount = 1, RowCount = 6
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var i = 0; i < 6; i++)
                layout.RowStyles.Add(new RowStyle(i == 3 ? SizeType.Percent : SizeType.AutoSize, i == 3 ? 100 : 0));
            Controls.Add(layout);

            var heading = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty
            };
            var title = new Label
            {
                Text = "WoW Forever Addon Updater", AutoSize = true, ForeColor = Foreground,
                Font = new Font("Segoe UI Semibold", 22F), Margin = new Padding(0, 0, 0, 6)
            };
            var emblem = new PictureBox
            {
                AccessibleName = "WoW Forever Addon Updater", Size = new Size(36, 36),
                SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 5, 6, 5),
                Image = Icon.ToBitmap()
            };
            emblem.Disposed += delegate { emblem.Image.Dispose(); };
            heading.Controls.Add(emblem);
            heading.Controls.Add(title);
            heading.Controls.Add(new Label
            {
                Text = "v" + Program.Version, AccessibleName = "Updater version", AutoSize = true,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
                ForeColor = Muted, Margin = new Padding(8, 0, 0, 12)
            });
            AddAppControls(heading);
            layout.Controls.Add(heading, 0, 0);

            var folderRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1 };
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            location.AutoEllipsis = true;
            location.AccessibleName = "WoW Forever AddOns folder";
            location.Dock = DockStyle.Fill;
            location.TextAlign = ContentAlignment.MiddleLeft;
            location.ForeColor = Muted;
            location.Margin = new Padding(0, 0, 10, 8);
            browse = ActionButton("Choose folder", ChooseFolder);
            folderRow.Controls.Add(location, 0, 0);
            folderRow.Controls.Add(browse, 1, 0);
            layout.Controls.Add(folderRow, 0, 1);

            check = ActionButton("Check for updates", async () => await Check(), true);
            updateAll = ActionButton("Update all", async () => await ApplyUpdates(inventory.Where(CanUpdate).ToArray()));
            updateAllZips = ActionButton("Update all ZIPs", async () => await ApplyDownloadedZips());
            installNew = ActionButton("Install new ZIPs", async () => await ChooseNewZips());
            key = ActionButton("CurseForge API key", SetApiKey);
            var commands = Toolbar();
            commands.Controls.AddRange(new Control[] { check, updateAll, updateAllZips, installNew, key });
            layout.Controls.Add(commands, 0, 2);

            SetUpGrid();
            layout.Controls.Add(grid, 0, 3);

            update = ActionButton("Update selected", async () => await UpdateSelected());
            open = ActionButton("Open release page", OpenRelease);
            findOn = ActionButton("Find on CurseForge", async () => await FindOnCurseForge());
            import = ActionButton("Install ZIP", async () => await ImportZip());
            rollback = ActionButton("Roll back", async () => await Rollback());
            var rowActions = Toolbar();
            rowActions.Margin = new Padding(0, 11, 0, 8);
            rowActions.Controls.AddRange(new Control[] { update, open, findOn, import, rollback });
            layout.Controls.Add(rowActions, 0, 4);

            status.Dock = DockStyle.Fill;
            status.AutoSize = true;
            status.MinimumSize = new Size(0, 20);
            status.ForeColor = Muted;
            status.AccessibleName = "Operation status";
            status.Margin = new Padding(0);
            layout.Controls.Add(status, 0, 5);
            grid.SelectionChanged += delegate { RefreshActions(); };
            FormClosing += delegate(object sender, FormClosingEventArgs args)
            {
                if (operation == null) return;
                args.Cancel = true;
                closing = true;
                operation.Cancel();
                status.Text = "Finishing safely before closing…";
            };
            Shown += async delegate
            {
                try
                {
                    if (requestedPath != null) await Scan(requestedPath);
                    else await FindInstallation();
                }
                catch (Exception error) { ShowError(error.Message); }
                if (checkAppOnStartup && !restarted && !closing && !IsDisposed) await CheckApplication(true);
            };
            RefreshActions();
        }

        void SetUpGrid()
        {
            grid.Dock = DockStyle.Fill;
            grid.Margin = new Padding(0);
            grid.MinimumSize = new Size(0, 140);
            grid.AccessibleName = "Installed addons";
            grid.BackgroundColor = Surface;
            grid.BorderStyle = BorderStyle.None;
            grid.GridColor = Border;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersHeight = 35;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Surface;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9.5F);
            grid.DefaultCellStyle.BackColor = Background;
            grid.DefaultCellStyle.ForeColor = Foreground;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(54, 67, 91);
            grid.DefaultCellStyle.SelectionForeColor = Foreground;
            grid.DefaultCellStyle.Padding = new Padding(8, 3, 5, 3);
            grid.DefaultCellStyle.NullValue = "—";
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(25, 31, 42);
            grid.RowTemplate.Height = 35;
            grid.RowHeadersVisible = false;
            grid.ReadOnly = true;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            foreach (var column in new[] { "Addon", "Installed", "Latest", "Status" })
                grid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    HeaderText = column, Name = column,
                    FillWeight = column == "Addon" ? 32 : column == "Status" ? 36 : 16,
                    SortMode = DataGridViewColumnSortMode.NotSortable
                });
        }

        static FlowLayoutPanel Toolbar()
        {
            return new FlowLayoutPanel
            {
                AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 10), WrapContents = true
            };
        }

        static Button ActionButton(string text, Action action, bool accent = false)
        {
            var button = new ToolbarButton
            {
                Text = text, AutoSize = true, MinimumSize = new Size(0, 35),
                Padding = new Padding(11, 3, 11, 3), Margin = new Padding(0, 0, 8, 5),
                FlatStyle = FlatStyle.Flat, BackColor = accent ? Accent : Surface,
                ForeColor = accent ? Background : Foreground
            };
            button.FlatAppearance.BorderColor = accent ? Accent : Border;
            button.Click += delegate { action(); };
            return button;
        }

        sealed class ToolbarButton : Button
        {
            protected override void OnPaint(PaintEventArgs args)
            {
                if (Enabled)
                {
                    base.OnPaint(args);
                    return;
                }
                args.Graphics.Clear(Surface);
                using (var outline = new Pen(Border))
                    args.Graphics.DrawRectangle(outline, 0, 0, Width - 1, Height - 1);
                TextRenderer.DrawText(args.Graphics, Text, Font, ClientRectangle, Color.FromArgb(145, 157, 177),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        async Task FindInstallation()
        {
            var saved = Installations.Read(folderPreference);
            var path = Installations.ValidFolder(saved);
            if (path != null)
            {
                await Scan(path);
                return;
            }
            var candidates = Installations.Detect();
            if (candidates.Length == 1 && String.IsNullOrEmpty(saved))
            {
                await Scan(candidates[0]);
                return;
            }
            location.Text = "Choose your WoW Forever installation";
            status.Text = String.IsNullOrEmpty(saved) ? "Use Choose folder to select your WoW Forever installation." :
                "Saved folder unavailable. Use Choose folder to select a new location.";
            if (candidates.Length == 0) return;
            using (var dialog = new Form
            {
                Text = "Choose a Forever installation", ClientSize = new Size(660, 165),
                StartPosition = FormStartPosition.CenterParent, Font = Font, BackColor = Background,
                ForeColor = Foreground, AutoScaleMode = AutoScaleMode.Dpi, ShowInTaskbar = false,
                FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false
            })
            {
                var label = new Label { Left = 15, Top = 14, Width = 630, Height = 28, Text =
                    String.IsNullOrEmpty(saved) ? "Several installations were found. Which folder should the updater remember?" :
                    "Your saved folder is unavailable. Choose a replacement or cancel to keep the saved path." };
                var choices = new ComboBox { Left = 15, Top = 48, Width = 630, DropDownStyle = ComboBoxStyle.DropDownList,
                    AccessibleName = "Detected AddOns folders" };
                choices.Items.AddRange(candidates);
                choices.SelectedIndex = 0;
                var use = ActionButton("Use this folder", () => dialog.DialogResult = DialogResult.OK, true);
                var cancel = ActionButton("Cancel", () => dialog.DialogResult = DialogResult.Cancel);
                use.Location = new Point(15, 100);
                cancel.Location = new Point(180, 100);
                dialog.Controls.AddRange(new Control[] { label, choices, use, cancel });
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog(this) == DialogResult.OK) await Scan((string)choices.SelectedItem, true);
            }
        }

        async void ChooseFolder()
        {
            using (var dialog = new FolderBrowserDialog
            {
                Description = "Choose your WoW Forever folder or its Interface\\AddOns folder.",
                SelectedPath = addonsPath ?? "", ShowNewFolderButton = false
            })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    await Scan(dialog.SelectedPath, true);
            }
        }

        Task Scan(string path, bool remember = false)
        {
            return Run("Scanning installed addons…", async token =>
            {
                var resolved = Inventory.Resolve(path);
                var items = await Task.Run(() => Inventory.Scan(resolved), token);
                addonsPath = resolved;
                location.Text = resolved;
                inventory = items;
                releases.Clear();
                Populate(null);
                status.Text = PackageCount() + "  •  Check for updates when you’re ready." + (catalogNote ?? "");
                if (remember && !Installations.Save(folderPreference, resolved))
                    status.Text = "Folder opened, but Windows could not save the choice for next time.";
            });
        }

        Task Check()
        {
            return Run("Checking addon providers…", async token =>
            {
                var selected = Selected();
                releases.Clear();
                await Rescan(selected, token);
                using (var client = new ReleaseClient(curseKey, null, catalog))
                using (var limit = new SemaphoreSlim(4))
                {
                    var results = await Task.WhenAll(inventory.Select(async addon =>
                    {
                        await limit.WaitAsync(token);
                        try { return await client.Check(addon, token); }
                        finally { limit.Release(); }
                    }));
                    for (var i = 0; i < inventory.Count; i++)
                        releases.Add(inventory[i].Source.Folder, results[i]);
                }
                Populate(selected);
                var available = releases.Values.Count(result => result.Newer && !result.NeedsReview);
                var review = releases.Values.Count(result => result.NeedsReview);
                var unresolved = releases.Values.Count(result => !result.Newer && !result.NeedsReview && !result.Status.StartsWith("Current on ") &&
                    result.Status != "Local version is newer");
                status.Text = Count(available, "update", "updates") + " found  •  " + review +
                    " for review  •  " + unresolved + " could not be verified";
            });
        }

        Task UpdateSelected()
        {
            var addon = Selected();
            Release release;
            if (addon == null || !releases.TryGetValue(addon.Source.Folder, out release)) return Task.FromResult(0);
            if (release.NeedsReview)
            {
                var source = release.Discovered ?? addon.Source;
                var project = source.ProjectId > 0 ? "CurseForge project " + source.ProjectId +
                    (source.Slug == null ? "" : " (" + source.Slug + ")") : source.Repository;
                var prompt = "Install " + release.Version + " from " + project + " into " + source.Folder + "?" +
                    (addon.VersionFromChangelog ? "\n\nThe installed version is estimated from the changelog." : "") +
                    (AddonVersion.Unknown(addon.Version) ? "\n\nThe installed version is unknown. This may replace a newer copy." : "") +
                    "\n\nThe updater will back up the installed files first.";
                if (MessageBox.Show(this, prompt, "Review addon install", MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return Task.FromResult(0);
            }
            else if (!release.CanInstall) return Task.FromResult(0);
            return ApplyUpdates(new[] { addon });
        }

        internal static async Task<bool> ApplyCheckedRelease(Installer installer, InstalledAddon addon,
            string archive, Release release, CancellationToken token, Func<string, bool> confirm)
        {
            try
            {
                await Task.Run(() => installer.Apply(addon, archive, release.Version, token, release), token);
                return true;
            }
            catch (UnchangedTocException issue)
            {
                token.ThrowIfCancellationRequested();
                var prompt = addon.Source.Name + "\n\nInstalled version: " + addon.Version +
                    "\nCurseForge release: " + release.Version + " (file " + release.FileId + ")" +
                    "\nVersion inside the ZIP: " + issue.TocVersion +
                    "\n\nThe ZIP matches the CurseForge checksum, but its TOC version hasn't changed." +
                    "\n\nBack up the installed files and install " + release.Version + " anyway?" +
                    "\nChoose No to skip this addon.";
                if (!confirm(prompt)) return false;
            }
            // The installer released its lock for the prompt. Recheck the ZIP and
            // installed files before honoring this one-time approval.
            await Task.Run(() => installer.Apply(addon, archive, release.Version, token, release,
                approveUnchangedToc: true), token);
            return true;
        }

        Task ApplyUpdates(InstalledAddon[] addons)
        {
            if (addons.Length == 0 || !ReadyToWrite()) return Task.FromResult(0);
            return Run("Preparing addon updates…", async token =>
            {
                var failures = new List<string>();
                var updated = 0;
                var skipped = 0;
                using (var client = new ReleaseClient(curseKey, null, catalog))
                {
                    var installer = new Installer(addonsPath);
                    foreach (var addon in addons)
                    {
                        var release = releases[addon.Source.Folder];
                        var destination = Path.Combine(Path.GetTempPath(), "ForeverAddonUpdater-" + Guid.NewGuid().ToString("N") + ".zip");
                        try
                        {
                            status.Text = "Updating " + addon.Source.Name + "…";
                            await client.Download(release, destination, token);
                            if (!await ApplyCheckedRelease(installer, addon, destination, release, token, prompt =>
                                MessageBox.Show(this, prompt, "Override unchanged addon version?", MessageBoxButtons.YesNo,
                                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes))
                            {
                                release.Status = "Skipped – unchanged ZIP version";
                                skipped++;
                                continue;
                            }
                            release.Newer = false;
                            release.NeedsReview = false;
                            release.Status = "Updated from " + release.Provider;
                            updated++;
                        }
                        catch (Exception error)
                        {
                            token.ThrowIfCancellationRequested();
                            release.Status = "Update failed (retry available)";
                            failures.Add(addon.Source.Name + ": " + error.Message);
                        }
                        finally
                        {
                            if (File.Exists(destination)) File.Delete(destination);
                        }
                    }
                }
                await Rescan(addons[0], token);
                status.Text = Count(updated, "addon", "addons") + " updated" +
                    (skipped == 0 ? "" : "  •  " + skipped + " skipped") + "  •  " + failures.Count + " failed";
                if (failures.Count > 0) ShowError(String.Join(Environment.NewLine, failures));
            });
        }

        Task ApplyDownloadedZips()
        {
            if (!ReadyToWrite()) return Task.FromResult(0);
            return Run("Scanning Downloads for addon ZIPs…", async token =>
            {
                var selected = Selected();
                var downloads = downloadsPath ?? DownloadedZips.DownloadsFolder();
                if (!Directory.Exists(downloads)) throw new IOException("Windows Downloads folder was not found: " + downloads);
                var plan = await Task.Run(() => DownloadedZips.Scan(downloads, Inventory.Scan(addonsPath), token), token);
                var installer = new Installer(addonsPath);
                var failures = new List<string>();
                var zipStatuses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var updated = 0;
                foreach (var match in plan.Matches)
                {
                    token.ThrowIfCancellationRequested();
                    var addon = match.Addon;
                    var folder = addon.Source.Folder;
                    if (match.Comparison <= 0)
                    {
                        zipStatuses[folder] = match.Comparison == 0 ? "ZIP matches installed version" :
                            "Downloads ZIP is older (" + match.Version + ")";
                        continue;
                    }
                    status.Text = "Updating " + addon.Source.Name + " from Downloads…";
                    zipStatuses[folder] = "Downloads update failed";
                    try
                    {
                        await Task.Run(() => installer.Apply(addon, match.Archive, match.Version, token), token);
                        releases.Remove(folder);
                        zipStatuses[folder] = "Updated from Downloads";
                        updated++;
                    }
                    catch (IOException error) { failures.Add(addon.Source.Name + ": " + error.Message); }
                    catch (InvalidDataException error) { failures.Add(addon.Source.Name + ": " + error.Message); }
                    catch (UnauthorizedAccessException error) { failures.Add(addon.Source.Name + ": " + error.Message); }
                    catch (NotSupportedException error) { failures.Add(addon.Source.Name + ": " + error.Message); }
                }
                await Rescan(selected, token, zipStatuses);
                var current = plan.Matches.Count(match => match.Comparison == 0);
                var older = plan.Matches.Count(match => match.Comparison < 0);
                var summary = new List<string>();
                if (plan.Matches.Length == 0) summary.Add("No compatible ZIPs matched installed addons");
                if (updated > 0) summary.Add(Count(updated, "addon", "addons") + " updated");
                if (current > 0) summary.Add(Count(current, "addon", "addons") + " already installed at ZIP version");
                if (older > 0) summary.Add(Count(older, "addon", "addons") + " with older ZIPs");
                if (failures.Count > 0) summary.Add(Count(failures.Count, "update", "updates") + " failed");
                summary.Add(Count(plan.Checked, "ZIP", "ZIPs") + " checked in Downloads");
                status.Text = String.Join("  •  ", summary);
                if (failures.Count > 0) ShowError(String.Join(Environment.NewLine, failures));
            });
        }

        async Task ImportZip()
        {
            var addon = Selected();
            if (addon == null || !ReadyToWrite()) return;
            using (var dialog = new OpenFileDialog { Filter = "Addon ZIP files (*.zip)|*.zip", Title = "Select a ZIP for " + addon.Source.Name })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                await Run("Validating and installing ZIP…", async token =>
                {
                    var version = await Task.Run(() => new Installer(addonsPath).Apply(addon, dialog.FileName, null, token), token);
                    releases.Remove(addon.Source.Folder);
                    await Rescan(addon, token);
                    status.Text = addon.Source.Name + " updated to " + version + ".";
                });
            }
        }

        async Task ChooseNewZips()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "Select new WoW Forever addon ZIPs",
                Filter = "Addon ZIP files (*.zip)|*.zip",
                InitialDirectory = downloadsPath ?? DownloadedZips.DownloadsFolder(),
                Multiselect = true
            })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    await InstallNewZips(dialog.FileNames);
            }
        }

        internal Task InstallNewZips(string[] archives)
        {
            if (archives.Length == 0 || addonsPath == null || !ReadyToWrite()) return Task.FromResult(0);
            return Run("Installing new addons…", async token =>
            {
                var selected = Selected();
                var installer = new Installer(addonsPath);
                var failures = new List<string>();
                var installed = 0;
                foreach (var archive in archives)
                {
                    token.ThrowIfCancellationRequested();
                    var filename = Path.GetFileName(archive);
                    status.Text = "Installing " + filename + "…";
                    try
                    {
                        await Task.Run(() => installer.InstallNew(archive, token), token);
                        installed++;
                    }
                    catch (IOException error) { failures.Add(filename + ": " + error.Message); }
                    catch (InvalidDataException error) { failures.Add(filename + ": " + error.Message); }
                    catch (UnauthorizedAccessException error) { failures.Add(filename + ": " + error.Message); }
                    catch (NotSupportedException error) { failures.Add(filename + ": " + error.Message); }
                }
                await Rescan(selected, token);
                status.Text = Count(installed, "ZIP", "ZIPs") + " installed" +
                    (failures.Count > 0 ? "  •  " + failures.Count + " failed" : "");
                if (failures.Count > 0) ShowError(String.Join(Environment.NewLine, failures));
            });
        }

        async Task FindOnCurseForge()
        {
            var selection = Selected();
            if (selection == null || addonsPath == null) return;
            SearchHit hit;
            Release result;
            releases.TryGetValue(selection.Source.Folder, out result);
            using (var dialog = new SearchDialog(selection.Source.Name, curseKey, result == null ? null : result.Candidates))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                hit = dialog.Selected;
            }
            if (hit == null) return;
            await Run("Checking selected project…", async token =>
            {
                var folder = selection.Source.Folder;
                Inventory.AssignUserMap(addonsPath, folder, hit.ProjectId);
                releases.Remove(folder);
                await Rescan(selection, token);
                var mapped = inventory.FirstOrDefault(item => item.Source.Folder == folder);
                if (mapped == null || mapped.Source.ProjectId != hit.ProjectId)
                    throw new IOException("The installed addon changed. Check its source again.");
                using (var client = new ReleaseClient(curseKey, null, catalog))
                    releases[folder] = await client.Check(mapped, token);
                Populate(mapped);
                status.Text = "Tracking " + folder + " as CurseForge project " + hit.ProjectId + ".";
            });
        }

        Task Rollback()
        {
            var addon = Selected();
            if (addon == null || !ReadyToWrite() ||
                MessageBox.Show(this, "Restore the previous files for " + addon.Source.Name + "?",
                    "Roll back addon", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return Task.FromResult(0);
            return Run("Restoring previous addon files…", async token =>
            {
                await Task.Run(() => new Installer(addonsPath).Rollback(addon.Source.Folder), token);
                releases.Remove(addon.Source.Folder);
                await Rescan(addon, token);
                status.Text = addon.Source.Name + " rolled back.";
            });
        }

        bool ReadyToWrite()
        {
            try
            {
                GameProcess.RequireClosed(addonsPath);
                return true;
            }
            catch (IOException error)
            {
                ShowError(error.Message);
                return false;
            }
        }

        async Task Rescan(InstalledAddon addon, CancellationToken token, Dictionary<string, string> zipStatuses = null)
        {
            inventory = await Task.Run(() => Inventory.Scan(addonsPath), token);
            Populate(addon, zipStatuses);
        }

        async Task Run(string message, Func<CancellationToken, Task> work)
        {
            if (operation != null) return;
            operation = new CancellationTokenSource();
            status.Text = message;
            RefreshActions();
            try { await work(operation.Token); }
            catch (OperationCanceledException)
            {
                if (!closing) ShowError("The operation was canceled or timed out.");
            }
            catch (UnauthorizedAccessException)
            {
                if (!closing) ShowError("Windows denied access to the addon folder. Check your folder permissions.");
            }
            catch (Exception error) { if (!closing) ShowError(error.Message); }
            finally
            {
                operation.Dispose();
                operation = null;
                if (closing) Close();
                else RefreshActions();
            }
        }

        void SetApiKey()
        {
            using (var dialog = new Form
            {
                Text = "CurseForge API key", ClientSize = new Size(465, 135), StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
                BackColor = Background, ForeColor = Foreground, Font = Font
            })
            {
                var note = new Label { Left = 15, Top = 12, Width = 435, Height = 38,
                    Text = "Optional. This key is kept in memory for this session." };
                var field = new TextBox { Left = 15, Top = 51, Width = 435, UseSystemPasswordChar = true,
                    Text = curseKey ?? "", AccessibleName = "CurseForge API key" };
                var save = ActionButton("Use key", () => dialog.DialogResult = DialogResult.OK, true);
                save.Location = new Point(15, 86);
                var cancel = ActionButton("Cancel", () => dialog.DialogResult = DialogResult.Cancel);
                cancel.Location = new Point(115, 86);
                dialog.Controls.AddRange(new Control[] { note, field, save, cancel });
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                curseKey = field.Text.Trim();
                releases.Clear();
                Populate(Selected());
                status.Text = curseKey.Length == 0 ? "CurseForge API key cleared." : "CurseForge API key available for this session.";
            }
        }

        void OpenRelease()
        {
            var page = Page(Selected());
            if (page == null) return;
            try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); }
            catch (Exception error) { ShowError(error.Message); }
        }

        string Page(InstalledAddon addon)
        {
            if (addon == null) return null;
            Release release;
            if (!releases.TryGetValue(addon.Source.Folder, out release)) return addon.Source.ReleasePage;
            if (release.Provider == "GitHub" && !release.Newer && addon.Source.Slug != null)
                return addon.Source.ReleasePage;
            return release.Page ?? addon.Source.ReleasePage;
        }

        bool CanUpdate(InstalledAddon addon)
        {
            Release release;
            return addon != null && releases.TryGetValue(addon.Source.Folder, out release) && release.CanInstall;
        }

        InstalledAddon Selected()
        {
            return grid.SelectedRows.Count == 0 ? null : grid.SelectedRows[0].Tag as InstalledAddon;
        }

        void Populate(InstalledAddon selection, Dictionary<string, string> zipStatuses = null)
        {
            grid.Rows.Clear();
            foreach (var addon in inventory)
            {
                Release release;
                releases.TryGetValue(addon.Source.Folder, out release);
                string zipStatus = null;
                if (zipStatuses != null) zipStatuses.TryGetValue(addon.Source.Folder, out zipStatus);
                var row = grid.Rows[grid.Rows.Add(addon.Source.Name, AddonVersion.Unknown(addon.Version) ? "Unknown" : addon.Version,
                    release == null ? null : release.Version,
                    zipStatus ?? (release != null ? release.Status : addon.Forever ? "Ready to check" : "Forever compatibility unverified"))];
                row.Tag = addon;
                row.Cells[0].ToolTipText = String.Join(", ", addon.Folders);
                if (addon.VersionFromChangelog) row.Cells[1].ToolTipText = "Version from the bundled CHANGELOG.md";
                else if (addon.Version != addon.TocVersion && !AddonVersion.Unknown(addon.TocVersion))
                    row.Cells[1].ToolTipText = "Verified CurseForge release. The addon TOC still reports " + addon.TocVersion + ".";
                if (release != null && release.Discovered != null)
                    row.Cells[3].ToolTipText = "Matched CurseForge project " + release.Discovered.ProjectId + " (" + release.Discovered.Slug + ")";
                if (release != null && release.FromCatalog)
                    row.Cells[3].ToolTipText = "Using the saved CurseForge catalog. " + release.LiveIssue;
                if (zipStatus == null && release != null && (release.Newer || release.NeedsReview)) row.Cells[3].Style.ForeColor = Accent;
            }
            var active = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(row => selection != null &&
                ((InstalledAddon)row.Tag).Source.Folder == selection.Source.Folder);
            if (active != null) grid.CurrentCell = active.Cells[0];
            RefreshActions();
        }

        void RefreshActions()
        {
            var idle = operation == null;
            appCheck.Enabled = channel.Enabled = idle;
            var selection = Selected();
            grid.Enabled = idle;
            browse.Enabled = key.Enabled = idle;
            check.Enabled = idle && addonsPath != null;
            Release release;
            var review = selection != null && releases.TryGetValue(selection.Source.Folder, out release) && release.NeedsReview;
            update.Text = review ? "Review install" : "Update selected";
            update.Enabled = idle && (review || CanUpdate(selection));
            updateAll.Enabled = idle && inventory.Any(CanUpdate);
            updateAllZips.Enabled = idle && inventory.Count > 0;
            installNew.Enabled = idle && addonsPath != null;
            open.Enabled = idle && Page(selection) != null;
            import.Enabled = idle && selection != null;
            findOn.Enabled = idle && selection != null && selection.CanMap && addonsPath != null;
            rollback.Enabled = false;
            if (idle && selection != null && addonsPath != null)
            {
                try { rollback.Enabled = new Installer(addonsPath).HasBackup(selection.Source.Folder); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        string PackageCount()
        {
            var untracked = inventory.Count(addon => !addon.Tracked);
            return Count(inventory.Count, "addon package", "addon packages") + " in " +
                Count(inventory.Sum(addon => addon.Folders.Length), "folder", "folders") +
                (untracked == 0 ? "" : " - " + Count(untracked, "untracked addon", "untracked addons") +
                    " (check for updates to search for matches)");
        }

        static string Count(int count, string singular, string plural)
        { return count + " " + (count == 1 ? singular : plural); }

        void ShowError(string message)
        {
            MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    static class Program
    {
        internal static readonly string Version = typeof(Program).Assembly.GetName().Version.ToString(3);

        [STAThread]
        public static void Main(string[] args)
        {
            ConfigureFilePaths();
            if (args.Length > 0 && args[0] == "--finish-app-update")
            {
                AppInstaller.Finish(args);
                return;
            }
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string folder = null, catalog = null;
            for (var i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] == "--folder" && folder == null) folder = args[i + 1];
                else if (args[i] == "--catalog" && catalog == null) catalog = args[i + 1];
            }
            Application.Run(new MainWindow(folder, null, catalog, true));
        }

        internal static void ConfigureFilePaths()
        {
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
        }
    }
}
