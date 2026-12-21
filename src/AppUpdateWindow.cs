using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ForeverUpdater
{
    sealed partial class MainWindow
    {
        readonly ComboBox channel = new ComboBox();
        readonly string catalogHint;
        Button appCheck;
        CancellationTokenSource startupCheck;
        const string CheckLabel = "Check for app updates";

        static string ChannelPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ForeverAddonUpdater", "channel.txt"); }
        }

        void AddAppControls(FlowLayoutPanel heading)
        {
            appCheck = ActionButton(CheckLabel, async () => await CheckApplication(false));
            appCheck.Margin = new Padding(18, 5, 8, 4);
            channel.AccessibleName = "App update channel";
            channel.DropDownStyle = ComboBoxStyle.DropDownList;
            channel.Items.AddRange(new object[] { "Stable", "Beta" });
            channel.Width = 92;
            channel.Margin = new Padding(0, 10, 0, 4);
            channel.SelectedIndex = 0;
            try
            {
                if (File.Exists(ChannelPath) && File.ReadAllText(ChannelPath).Trim() == "Beta")
                    channel.SelectedIndex = 1;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            channel.SelectionChangeCommitted += delegate
            {
                if (startupCheck != null) startupCheck.Cancel();
                appCheck.Text = CheckLabel;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(ChannelPath));
                    File.WriteAllText(ChannelPath, channel.SelectedItem.ToString());
                }
                catch (IOException) { ShowError("The update channel could only be changed for this session."); }
                catch (UnauthorizedAccessException) { ShowError("Windows blocked saving the update channel."); }
            };
            FormClosed += delegate { if (startupCheck != null) startupCheck.Cancel(); };
            heading.Controls.Add(appCheck);
            heading.Controls.Add(channel);
        }

        async Task CheckApplication(bool automatic)
        {
            var beta = channel.SelectedIndex == 1;
            if (!automatic)
            {
                if (startupCheck != null) startupCheck.Cancel();
                await Run("Checking GitHub for application updates…", async token =>
                {
                    AppRelease release;
                    using (var client = AppRelease.Client())
                    {
                        try { release = await AppRelease.Check(client, beta, token); }
                        catch (Exception error)
                        {
                            token.ThrowIfCancellationRequested();
                            status.Text = "App update check unavailable. Try again later.";
                            throw new IOException("Could not check GitHub releases. " + error.Message, error);
                        }
                    }
                    await OfferApplication(release, token);
                });
                return;
            }

            // Startup checks never block scanning, show network errors or interrupt addon work.
            AppRelease available;
            using (var stop = new CancellationTokenSource())
            using (var client = AppRelease.Client())
            {
                startupCheck = stop;
                try { available = await AppRelease.Check(client, beta, stop.Token); }
                catch (Exception) { return; }
                finally { startupCheck = null; }
                if (stop.IsCancellationRequested || closing || IsDisposed || available == null) return;
            }
            if (available.Digest == null)
            {
                appCheck.Text = "Check v" + available.Version + " availability";
                return;
            }
            appCheck.Text = "Update to v" + available.Version;
            if (operation == null && Enabled && Visible)
                await Run("App update available", token => OfferApplication(available, token));
        }

        async Task OfferApplication(AppRelease release, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            appCheck.Text = CheckLabel;
            if (release == null)
            {
                status.Text = "No newer app release found for " + channel.SelectedItem + " (installed v" + Program.Version + ").";
                return;
            }
            if (release.Digest != null) appCheck.Text = "Update to v" + release.Version;
            status.Text = release.InstallIssue ?? ("App version " + release.Version + " is available.");
            if (!ConfirmApplication(release)) return;
            try
            {
                status.Text = "Downloading and verifying the application update…";
                byte[] bytes;
                using (var client = AppRelease.Client()) bytes = await release.Fetch(client, token);
                var folder = addonsPath;
                status.Text = "Preparing to restart…";
                await Task.Run(() => AppInstaller.Begin(release, bytes, folder, catalogHint, token), token);
                closing = true;
            }
            catch (Exception error)
            {
                status.Text = "The application update was not installed.";
                token.ThrowIfCancellationRequested();
                throw new IOException("Could not prepare the app update. " + error.Message, error);
            }
        }

        bool ConfirmApplication(AppRelease release)
        {
            using (var dialog = new Form
            {
                Text = "Application update", ClientSize = new Size(555, 365), Font = Font,
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, BackColor = Background,
                ForeColor = Foreground, AutoScaleMode = AutoScaleMode.Dpi
            })
            {
                var title = new Label { Left = 18, Top = 16, Width = 515, Height = 34,
                    Font = new Font("Segoe UI Semibold", 14), ForeColor = Accent,
                    Text = "v" + Program.Version + "  →  v" + release.Version + (release.Preview ? "  •  Pre-release" : "") };
                var notes = new TextBox { Left = 20, Top = 55, Width = 515, Height = 185, ReadOnly = true,
                    Multiline = true, ScrollBars = ScrollBars.Vertical, BackColor = Surface, ForeColor = Foreground,
                    AccessibleName = "Release notes", Text = String.IsNullOrWhiteSpace(release.Notes) ?
                        "No release notes provided." : release.Notes.Replace("\r\n", "\n").Replace("\n", "\r\n") };
                var help = new Label { Left = 18, Top = 252, Width = 515, Height = 48, ForeColor = Muted,
                    Text = release.InstallIssue ??
                        "The updater will verify the ZIP, replace the app and its catalog, then restart. Your addons will stay in place." };
                var page = ActionButton("View on GitHub", () =>
                {
                    try { Process.Start(new ProcessStartInfo(release.Page) { UseShellExecute = true }); }
                    catch (Exception error) { ShowError(error.Message); }
                });
                var later = ActionButton("Remind me later", () => dialog.DialogResult = DialogResult.Cancel);
                var install = ActionButton("Update and restart", () => dialog.DialogResult = DialogResult.OK, true);
                install.Enabled = release.Digest != null;
                var actions = new FlowLayoutPanel { Left = 20, Top = 308, Width = 530, Height = 52 };
                actions.Controls.AddRange(new Control[] { page, later, install });
                dialog.Controls.AddRange(new Control[] { title, notes, help, actions });
                dialog.CancelButton = later;
                dialog.AcceptButton = later;
                dialog.ActiveControl = later;
                return dialog.ShowDialog(this) == DialogResult.OK;
            }
        }
    }
}
