using System.Drawing;
using MaxScanning.Core;
using MaxScanning.Scan;
using MaxScanning.Settings;
using MaxScanning.Uninstall;

namespace MaxScanning.UI;

/// <summary>
/// Installed programs: list, real install-folder sizes (taken from open scans when possible), run the uninstaller,
/// and jump into the treemap for the install folder or what an uninstaller left behind.
/// </summary>
public sealed class ProgramsForm : Form
{
    readonly MainForm _main;
    readonly TextBox _search = new() { Width = 260, PlaceholderText = "" };
    readonly ListView _list = new() { Dock = DockStyle.Fill, View = System.Windows.Forms.View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
    readonly Label _summary = new() { AutoSize = true, Padding = new Padding(8, 6, 0, 0) };
    readonly ToolStripStatusLabel _detail = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly Button _btnUninstall = new(), _btnOpen = new(), _btnTreemap = new(), _btnRefresh = new(), _btnQuarantine = new();
    readonly CancellationTokenSource _cts = new();
    readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 400 };
    List<InstalledApp> _apps = new();
    int _sortCol = 0;
    bool _sortDesc;
    bool _busy, _dirty;
    CancellationTokenSource _sizeCts, _waitCts;

    static readonly string[] Columns = { "Name", "Size", "Publisher", "Installed", "Version", "Location" };
    static readonly int[] Widths = { 300, 90, 180, 90, 110, 360 };

    public ProgramsForm(MainForm main)
    {
        _main = main;
        Text = L.T("Installed programs");
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(1180, 680);
        StartPosition = FormStartPosition.CenterParent;
        Icon = main.Icon;
        KeyPreview = true;

        for (int i = 0; i < Columns.Length; i++)
            _list.Columns.Add(L.T(Columns[i]), Widths[i], i == 1 ? HorizontalAlignment.Right : HorizontalAlignment.Left);
        _list.ColumnClick += (_, e) => { _sortDesc = e.Column == _sortCol ? !_sortDesc : e.Column == 1; _sortCol = e.Column; Populate(); };
        _list.DoubleClick += (_, _) => { if (!_busy) UninstallSelected(); };
        _list.SelectedIndexChanged += (_, _) => UpdateDetail();
        _list.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right && Selected != null) BuildMenu().Show(_list, e.Location); };

        _search.PlaceholderText = L.T("Search name, publisher or folder");
        _search.TextChanged += (_, _) => Populate();

        Setup(_btnUninstall, "Uninstall", UninstallSelected);
        Setup(_btnOpen, "Open location", OpenSelected);
        Setup(_btnTreemap, "Show in treemap", TreemapSelected);
        Setup(_btnRefresh, "Refresh", () => Reload());
        Setup(_btnQuarantine, "Quarantine...", () => _main.ShowQuarantine());

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(6, 6, 6, 0), WrapContents = false };
        top.Controls.AddRange(new Control[] { _search, _btnUninstall, _btnOpen, _btnTreemap, _btnRefresh, _btnQuarantine, _summary });
        var status = new StatusStrip();
        status.Items.Add(_detail);
        Controls.Add(_list);
        Controls.Add(top);
        Controls.Add(status);

        _refreshTimer.Tick += (_, _) => { if (_dirty) { _dirty = false; RefreshSizes(); } };
        _refreshTimer.Start();
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete && Selected != null && !_busy && !_search.Focused) { e.Handled = true; UninstallSelected(); }
            else if (e.KeyCode == Keys.F5) { e.Handled = true; Reload(); }
            else if (e.KeyCode == Keys.F && e.Control) { e.Handled = true; _search.Focus(); }
            else if (e.KeyCode == Keys.Escape && !_busy) Close();
        };
        FormClosed += (_, _) => { _cts.Cancel(); _sizeCts?.Cancel(); _refreshTimer.Stop(); };
        Shown += (_, _) =>
        {
            Reload(AppCatalog.Current);
            Task.Run(() => { try { Quarantine.PurgeOlderThan(TimeSpan.FromDays(30)); } catch { } });
        };
        UpdateButtons();
    }

    void Setup(Button b, string text, Action a)
    {
        b.Text = L.T(text);
        b.AutoSize = true;
        b.Height = 26;
        b.Margin = new Padding(6, 0, 0, 0);
        b.Click += (_, _) => a();
    }

    InstalledApp Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as InstalledApp : null;

    /// <summary>Select the program installed in (or above) this folder, if any.</summary>
    public void SelectByFolder(string folder)
    {
        var app = AppCatalog.FindByFolder(folder);
        if (app == null) return;
        foreach (ListViewItem it in _list.Items)
            if (ReferenceEquals(it.Tag, app) || (it.Tag is InstalledApp a && a.KeyName == app.KeyName && a.Hive == app.Hive && a.View == app.View))
            { it.Selected = true; it.Focused = true; it.EnsureVisible(); _list.Focus(); break; }
    }

    string _pendingSelect;
    public void SelectWhenLoaded(string folder) { _pendingSelect = folder; if (_apps.Count > 0) { SelectByFolder(folder); _pendingSelect = null; } }

    // ------------------------------------------------------------------ loading
    async void Reload(IReadOnlyList<InstalledApp> cached = null)
    {
        if (_busy) return;
        _sizeCts?.Cancel();
        _summary.Text = L.T("Reading installed programs...");
        _list.Items.Clear();
        UseWaitCursor = true;
        try
        {
            var list = cached != null ? new List<InstalledApp>(cached) : await Task.Run(() => AppRegistry.Enumerate());
            if (IsDisposed) return;
            if (cached == null) AppCatalog.Set(list);
            _apps = list;
            Populate();
            if (_pendingSelect != null) { SelectByFolder(_pendingSelect); _pendingSelect = null; }
            StartSizing();
        }
        catch (Exception ex) { _summary.Text = ex.Message; }
        finally { UseWaitCursor = false; }
    }

    IEnumerable<InstalledApp> Filtered()
    {
        string q = _search.Text.Trim();
        var src = q.Length == 0 ? _apps : _apps.Where(a =>
            a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            a.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            a.Location.Contains(q, StringComparison.OrdinalIgnoreCase));
        IOrderedEnumerable<InstalledApp> o = _sortCol switch
        {
            1 => src.OrderBy(a => a.SizeBytes),
            2 => src.OrderBy(a => a.Publisher, StringComparer.CurrentCultureIgnoreCase),
            3 => src.OrderBy(a => a.InstallDate ?? DateTime.MinValue),
            4 => src.OrderBy(a => a.Version, StringComparer.OrdinalIgnoreCase),
            5 => src.OrderBy(a => a.Location, StringComparer.OrdinalIgnoreCase),
            _ => src.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
        };
        var list = o.ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (_sortDesc) list.Reverse();
        return list;
    }

    void Populate()
    {
        var keep = Selected;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var a in Filtered())
        {
            var it = new ListViewItem(new[] { a.IsStore ? a.Name + "  [Store]" : a.Name, SizeText(a), a.Publisher, a.InstallDate?.ToString("yyyy-MM-dd") ?? "", a.Version, LocationText(a) }) { Tag = a };
            if (!a.HasLocation) it.ForeColor = SystemColors.GrayText;
            _list.Items.Add(it);
            if (ReferenceEquals(a, keep)) it.Selected = true;
        }
        _list.EndUpdate();
        UpdateSummary();
        UpdateButtons();
    }

    void RefreshSizes()
    {
        _list.BeginUpdate();
        foreach (ListViewItem it in _list.Items)
            if (it.Tag is InstalledApp a) { string s = SizeText(a); if (it.SubItems[1].Text != s) it.SubItems[1].Text = s; }
        _list.EndUpdate();
        UpdateSummary();
    }

    string SizeText(InstalledApp a)
    {
        if (a.MeasuredBytes >= 0) return Util.FormatSize(a.MeasuredBytes);
        if (a.HasLocation && !_sizingDone) return a.EstimatedBytes > 0 ? "~" + Util.FormatSize(a.EstimatedBytes) + " …" : "…";
        return a.EstimatedBytes > 0 ? "~" + Util.FormatSize(a.EstimatedBytes) : "";
    }

    static string LocationText(InstalledApp a)
    {
        if (!a.HasLocation) return "";
        string s = a.Location;
        if (a.LocationSource == LocationSource.NameMatch) s += "  (?)";
        if (a.SharedLocation) s += "  [" + L.T("shared") + "]";
        return s;
    }

    void UpdateSummary()
    {
        long total = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in _apps) if (!a.HasLocation || seen.Add(a.Location)) total += Math.Max(0, a.SizeBytes);
        _summary.Text = string.Format(L.T("{0} programs · {1}"), _apps.Count, Util.FormatSize(total)) +
                        (_list.Items.Count != _apps.Count ? "  ·  " + string.Format(L.T("{0} shown"), _list.Items.Count) : "");
    }

    void UpdateButtons()
    {
        var a = Selected;
        _btnUninstall.Text = L.T(_busy ? "Stop waiting" : "Uninstall");
        _btnUninstall.Enabled = _busy || a != null;
        _btnOpen.Enabled = _btnTreemap.Enabled = a?.HasLocation == true;
        _btnRefresh.Enabled = !_busy;
    }

    void UpdateDetail()
    {
        UpdateButtons();
        var a = Selected;
        if (a == null) { _detail.Text = ""; return; }
        var (file, args) = UninstallRunner.BuildCommand(a);
        string where = a.HasLocation ? $"{L.T("Location")}: {L.T(a.Confidence)} ({L.T(a.LocationSource.ToString())})" : L.T("Install folder unknown");
        _detail.Text = $"{where}   ·   {a.RegistryPath}   ·   {file} {args}";
    }

    // ------------------------------------------------------------------ sizes
    bool _sizingDone;

    /// <summary>
    /// Real folder sizes. A folder already inside an open scan costs nothing (look it up in the tree); others are
    /// scanned two at a time so the disk is not thrashed. Shared folders (launchers) are measured once.
    /// </summary>
    void StartSizing()
    {
        _sizeCts?.Cancel();
        _sizeCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var ct = _sizeCts.Token;
        _sizingDone = false;
        bool alloc = Config.Current.ShowSizeOnDisk;
        var trees = _main.AllViews().Where(v => !v.Scanning && v.Tree != null).Select(v => v.Tree).Distinct().ToList();
        var todo = new List<InstalledApp>();
        foreach (var a in _apps)
        {
            if (!a.HasLocation) continue;
            long fromTree = LookupInTrees(trees, a.Location, alloc);
            if (fromTree >= 0) a.MeasuredBytes = fromTree; else todo.Add(a);
        }
        RefreshSizes();
        var byFolder = todo.GroupBy(a => a.Location, StringComparer.OrdinalIgnoreCase).ToList();
        int threads = Math.Max(4, Config.Current.ScanThreads / 2);
        Task.Run(async () =>
        {
            using var gate = new SemaphoreSlim(2);
            var tasks = byFolder.Select(async g =>
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var t = DirScanner.ScanSub(g.Key, new ScanOptions { PreferMft = false, Threads = threads }, ct);
                    long v = t.Root >= 0 ? (alloc ? t.Alloc[t.Root] : t.Size[t.Root]) : 0;
                    foreach (var a in g) a.MeasuredBytes = v;
                }
                catch (OperationCanceledException) { throw; }
                catch { foreach (var a in g) a.MeasuredBytes = 0; }
                finally { gate.Release(); }
                _dirty = true;
            }).ToList();
            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            if (ct.IsCancellationRequested) return;
            _sizingDone = true;
            _dirty = true;
        }, ct);
    }

    static long LookupInTrees(List<FileTree> trees, string folder, bool alloc)
    {
        foreach (var t in trees)
        {
            string root = t.RootPath?.TrimEnd('\\') ?? "";
            if (root.Length == 0) continue;
            string f = folder.TrimEnd('\\');
            bool under = f.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                         (f.Length > root.Length && f[root.Length] == '\\' && f.StartsWith(root, StringComparison.OrdinalIgnoreCase)) ||
                         root.Length == 2 && f.StartsWith(root, StringComparison.OrdinalIgnoreCase); // "C:" root
            if (!under) continue;
            int n = t.FindPath(f);
            if (n >= 0) return alloc ? t.Alloc[n] : t.Size[n];
        }
        return -1;
    }

    // ------------------------------------------------------------------ actions
    ContextMenuStrip BuildMenu()
    {
        var a = Selected;
        var m = new ContextMenuStrip();
        if (!_busy) m.Items.Add(L.T("Uninstall"), null, (_, _) => UninstallSelected());
        if (a.HasLocation)
        {
            m.Items.Add(L.T("Open location"), null, (_, _) => OpenSelected());
            m.Items.Add(L.T("Show in treemap"), null, (_, _) => TreemapSelected());
        }
        if (!_busy && !a.IsStore) m.Items.Add(L.T("Force remove..."), null, (_, _) => ForceRemove(a));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(L.T("Copy name"), null, (_, _) => Clipboard.SetText(a.Name));
        if (a.HasLocation) m.Items.Add(L.T("Copy path"), null, (_, _) => Clipboard.SetText(a.Location));
        m.Items.Add(L.T("Copy uninstall command"), null, (_, _) => { var (f, ar) = UninstallRunner.BuildCommand(a); Clipboard.SetText(ar.Length > 0 ? $"\"{f}\" {ar}" : f); });
        m.Items.Add(L.T("Copy registry key"), null, (_, _) => Clipboard.SetText(a.RegistryPath));
        return m;
    }

    void OpenSelected()
    {
        var a = Selected;
        if (a?.HasLocation == true) View.ScanView.OpenPath(a.Location);
    }

    void TreemapSelected()
    {
        var a = Selected;
        if (a?.HasLocation != true) return;
        _main.NewScan(a.Location);
        _main.Activate();
    }

    async void UninstallSelected()
    {
        if (_busy) { _waitCts?.Cancel(); return; }
        var a = Selected;
        if (a == null) return;
        if (UninstallRunner.UninstallerMissing(a))
        {
            if (MessageBox.Show(this, string.Format(L.T("The uninstaller of {0} is missing:\n{1}\n\nForce remove it? Max Scanning removes its folder, shortcuts and registry entries instead (undoable)."),
                    a.Name, UninstallRunner.BuildCommand(a).File), L.T("Uninstall"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                ShowLeftovers(a, true);
            return;
        }
        var (file, args) = UninstallRunner.BuildCommand(a);
        string msg = string.Format(L.T("Uninstall {0}?"), a.Name) + "\n\n" +
                     (a.Publisher.Length > 0 ? a.Publisher + "  " : "") + a.Version + "\n" +
                     (a.HasLocation ? a.Location + "\n" : "") + "\n" +
                     L.T("Command") + ": " + file + " " + args;
        if (MessageBox.Show(this, msg, L.T("Uninstall"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

        _busy = true;
        UpdateButtons();
        string oldTitle = Text;
        Text = L.T("Installed programs") + " — " + string.Format(L.T("waiting for {0} uninstaller..."), a.Name);
        _main.Log(string.Format(L.T("Uninstall {0}: {1}"), a.Name, $"{file} {args}"), false);
        UninstallResult r;
        _waitCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        try { r = await UninstallRunner.RunAsync(a, Handle, _waitCts.Token); }
        finally { _busy = false; _waitCts.Dispose(); _waitCts = null; if (!IsDisposed) { Text = oldTitle; UpdateButtons(); } }
        if (IsDisposed) return;

        if (r.Cancelled) { _main.Log(L.T("Uninstall cancelled"), false); return; }
        if (!r.Started)
        {
            _main.Log(L.T("Could not start uninstaller") + ": " + r.Error, true);
            MessageBox.Show(this, L.T("Could not start uninstaller") + "\n\n" + r.Error + "\n\n" + r.Command, L.T("Uninstall"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!r.Removed)
        {
            _main.Log(string.Format(L.T("{0} is still installed (exit code {1})"), a.Name, r.ExitCode?.ToString() ?? "?"), true);
            _summary.Text = string.Format(L.T("{0} is still installed (exit code {1})"), a.Name, r.ExitCode?.ToString() ?? "?");
            return;
        }

        _main.Log(string.Format(L.T("{0} removed in {1:F0} s"), a.Name, r.Elapsed.TotalSeconds), false);
        _apps.Remove(a);
        AppCatalog.Remove(a);
        Populate();

        // what the uninstaller left behind: folders, shortcuts, settings, registry keys
        ShowLeftovers(a, false);
    }

    void ForceRemove(InstalledApp a)
    {
        if (MessageBox.Show(this, string.Format(L.T("Force remove {0}?\n\nIts uninstaller will not run. Max Scanning removes the program's folder, shortcuts and registry entries, and keeps them in quarantine so you can undo it."), a.Name),
                L.T("Force remove..."), MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
            ShowLeftovers(a, true);
    }

    void ShowLeftovers(InstalledApp a, bool forced)
    {
        var f = new LeftoversForm(_main, a, forced, _apps.ToList());
        f.EntryRemoved += app =>
        {
            if (IsDisposed) return;
            _apps.Remove(app);
            AppCatalog.Remove(app);
            Populate();
        };
        f.Show(this);
    }
}
