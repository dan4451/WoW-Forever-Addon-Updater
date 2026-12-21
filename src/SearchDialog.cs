using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace ForeverUpdater
{
    // Lets the user confirm which CurseForge project an untracked addon folder
    // belongs to and save that mapping (addons-map.json) without leaving the app.
    sealed class SearchDialog : Form
    {
        static readonly Color Background = Color.FromArgb(20, 25, 34);
        static readonly Color Surface = Color.FromArgb(30, 37, 50);
        static readonly Color Border = Color.FromArgb(61, 72, 91);
        static readonly Color Foreground = Color.FromArgb(239, 242, 247);
        static readonly Color Muted = Color.FromArgb(181, 192, 209);
        static readonly Color Accent = Color.FromArgb(239, 194, 108);
        static readonly Color Alert = Color.FromArgb(224, 108, 108);

        readonly TextBox query = new TextBox();
        readonly DataGridView results = new DataGridView();
        readonly Label note = new Label();
        readonly Button searchButton, mapButton, cancelButton;
        readonly CancellationTokenSource pending = new CancellationTokenSource();
        readonly string curseKey;
        bool busy;
        internal SearchHit Selected { get; private set; }

        internal SearchDialog(string term, string key, List<SearchHit> candidates)
        {
            curseKey = key;
            Text = "Find on CurseForge";
            Font = new Font("Segoe UI", 10F);
            BackColor = Background;
            ForeColor = Foreground;
            ClientSize = new Size(880, 540);
            MinimumSize = new Size(700, 420);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Padding = new Padding(18, 14, 18, 12),
                ColumnCount = 1, RowCount = 4
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var i = 0; i < 4; i++)
                layout.RowStyles.Add(new RowStyle(i == 1 ? SizeType.Percent : SizeType.AutoSize, i == 1 ? 100 : 0));
            Controls.Add(layout);

            var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var heading = new Label
            {
                Text = "Addon name or project ID", AutoSize = true, ForeColor = Muted,
                Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 8, 3)
            };
            query.Text = term ?? String.Empty;
            query.TextChanged += delegate
            {
                if (busy) return;
                results.Rows.Clear();
                UpdateMapButton();
            };
            query.Dock = DockStyle.Fill;
            query.BackColor = Surface;
            query.ForeColor = Foreground;
            query.BorderStyle = BorderStyle.FixedSingle;
            query.Margin = new Padding(0, 3, 8, 3);
            searchButton = MakeButton("Search", Accent, Background);
            searchButton.Click += delegate { SearchAsync(); };
            query.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode == Keys.Enter && !busy) { args.SuppressKeyPress = true; SearchAsync(); }
            };
            searchRow.Controls.Add(heading, 0, 0);
            searchRow.Controls.Add(query, 1, 0);
            searchRow.Controls.Add(searchButton, 2, 0);
            layout.Controls.Add(searchRow, 0, 0);

            results.Dock = DockStyle.Fill;
            results.Margin = new Padding(0, 8, 0, 8);
            results.BackgroundColor = Background;
            results.BorderStyle = BorderStyle.None;
            results.EnableHeadersVisualStyles = false;
            results.ColumnHeadersDefaultCellStyle.BackColor = Surface;
            results.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
            results.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9.5F);
            results.DefaultCellStyle.BackColor = Background;
            results.DefaultCellStyle.ForeColor = Foreground;
            results.DefaultCellStyle.SelectionBackColor = Color.FromArgb(54, 67, 91);
            results.DefaultCellStyle.SelectionForeColor = Foreground;
            results.DefaultCellStyle.Padding = new Padding(8, 3, 5, 3);
            results.DefaultCellStyle.NullValue = "-";
            results.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(25, 31, 42);
            results.RowTemplate.Height = 30;
            results.RowHeadersVisible = false;
            results.ReadOnly = true;
            results.AllowUserToAddRows = false;
            results.AllowUserToDeleteRows = false;
            results.AllowUserToResizeRows = false;
            results.MultiSelect = false;
            results.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            results.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            foreach (var column in new[] { "Project", "Addon", "Author", "Latest file", "Downloads", "Updated", "Summary" })
            {
                var cell = new DataGridViewTextBoxColumn
                {
                    HeaderText = column, Name = column, SortMode = DataGridViewColumnSortMode.NotSortable,
                    FillWeight = column == "Summary" ? 20 : column == "Addon" || column == "Latest file" ? 18 :
                        column == "Author" ? 14 : 10
                };
                results.Columns.Add(cell);
            }
            results.CellDoubleClick += delegate { TrackSelected(); };
            results.SelectionChanged += delegate { UpdateMapButton(); };
            layout.Controls.Add(results, 0, 1);

            note.Dock = DockStyle.Fill;
            note.AutoSize = false;
            note.ForeColor = Muted;
            note.Text = "Pick a term close to the addon's name, select the right project, then click Track this addon.";
            note.Margin = new Padding(3, 0, 3, 8);
            layout.Controls.Add(note, 0, 2);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
            mapButton = MakeButton("Track this addon", Accent, Background);
            mapButton.Click += delegate { TrackSelected(); };
            cancelButton = MakeButton("Cancel", Surface, Foreground);
            cancelButton.FlatAppearance.BorderColor = Border;
            cancelButton.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            bottom.Controls.Add(mapButton);
            bottom.Controls.Add(cancelButton);
            layout.Controls.Add(bottom, 0, 3);

            FormClosed += delegate
            {
                pending.Cancel();
                pending.Dispose();
            };
            UpdateMapButton();
            Shown += delegate
            {
                if (candidates == null) SearchAsync();
                else ShowHits(candidates);
            };
        }

        Button MakeButton(string text, Color back, Color fore)
        {
            var button = new Button
            {
                Text = text, AutoSize = true, MinimumSize = new Size(0, 33),
                Padding = new Padding(11, 3, 11, 3), Margin = new Padding(0, 0, 8, 0),
                FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = fore
            };
            button.FlatAppearance.BorderColor = back == Surface ? Border : back;
            return button;
        }

        async void SearchAsync()
        {
            if (busy) return;
            SetBusy(true);
            note.ForeColor = Muted;
            note.Text = "Searching CurseForge...";
            try
            {
                int projectId;
                if (Int32.TryParse(query.Text.Trim(), out projectId) && projectId > 0)
                {
                    ShowHits(new List<SearchHit> { new SearchHit
                    {
                        ProjectId = projectId, Name = "Entered project ID", Authors = new string[0],
                        Summary = "Manual selection"
                    } });
                    note.Text = "Confirm the project ID on CurseForge. Tracking will check for a Forever release.";
                    SetBusy(false);
                    return;
                }
                using (var client = new ReleaseClient(curseKey))
                {
                    var hits = await client.Search(query.Text, false, pending.Token);
                    if (!IsDisposed) ShowHits(hits);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (IsDisposed) return;
                results.Rows.Clear();
                note.ForeColor = Alert;
                note.Text = "Enter a numeric project ID to track directly. Search failed: " + error.Message;
            }
            if (!IsDisposed) SetBusy(false);
        }

        void ShowHits(List<SearchHit> hits)
        {
            results.Rows.Clear();
            foreach (var hit in hits)
            {
                var index = results.Rows.Add(hit.ProjectId.ToString(), hit.Name,
                    String.Join(", ", hit.Authors), hit.FileName ?? "-", hit.Downloads == 0 ? "-" : hit.Downloads.ToString("N0"),
                    ShortDate(hit.Released), Summarize(hit.Summary));
                results.Rows[index].Tag = hit;
            }
            note.ForeColor = hits.Count == 0 ? Alert : Muted;
            note.Text = hits.Count == 0 ? "No matches. Try another name."
                : "Check the author and file name before tracking a project.";
            UpdateMapButton();
        }

        void SetBusy(bool value)
        {
            busy = value;
            query.Enabled = !value;
            searchButton.Enabled = !value;
            UpdateMapButton();
        }

        void UpdateMapButton()
        {
            mapButton.Enabled = !busy && results.CurrentRow != null && results.CurrentRow.Tag != null;
        }

        void TrackSelected()
        {
            if (busy) return;
            var row = results.CurrentRow;
            if (row == null || row.Tag == null) return;
            Selected = (SearchHit)row.Tag;
            DialogResult = DialogResult.OK;
            Close();
        }

        static string ShortDate(string value)
        {
            return value != null && value.Length >= 10 ? value.Substring(0, 10) : "-";
        }

        static string Summarize(string value)
        {
            if (String.IsNullOrEmpty(value)) return "-";
            return value.Length <= 96 ? value : value.Substring(0, 93) + "...";
        }
    }
}
