using System.Drawing;
using MaxScanning.Core;
using MaxScanning.Settings;
using MaxScanning.Uninstall;

namespace MaxScanning.UI;

/// <summary>
/// What a program left behind (or, for a forced removal, everything that belongs to it). Selected items go into the
/// quarantine, so the whole step can be undone from File › Quarantine.
/// </summary>
public sealed class LeftoversForm : Form
{
    readonly MainForm _main;
    readonly InstalledApp _app;
    readonly bool _forced;
    readonly List<InstalledApp> _installed;
    readonly ListView _list = new() { Dock = DockStyle.Fill, View = System.Windows.Forms.View.Details, FullRowSelect = true, CheckBoxes = true, HideSelection = false };
    readonly Label _head = new() { Dock = DockStyle.Top, Height = 34, Padding = new Padding(10, 10, 10, 0), Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
    readonly Label _foot = new() { AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
    readonly Button _btnRemove = new(), _btnTreemap = new(), _btnAll = new(), _btnNone = new(), _btnClose = new();
    readonly CancellationTokenSource _cts = new();
    List<Leftover> _items = new();
    bool _busy;

    /// <summary>Raised when a forced removal deleted the program's Uninstall entry, so it is no longer installed.</summary>
    public event Action<InstalledApp> EntryRemoved;

    public LeftoversForm(MainForm main, InstalledApp app, bool forced, List<InstalledApp> installed)
    {
        _main = main; _app = app; _forced = forced; _installed = installed;
        Text = (forced ? L.T("Force remove...").TrimEnd('.') : L.T("Leftovers")) + " — " + app.Name;
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(1000, 560);
        StartPosition = FormStartPosition.CenterParent;
        Icon = main.Icon;

        _list.Columns.Add(L.T("Item"), 560);
        _list.Columns.Add(L.T("Type"), 110);
        _list.Columns.Add(L.T("Size"), 90, HorizontalAlignment.Right);
        _list.Columns.Add(L.T("Why"), 200);
        _list.Groups.Add(new ListViewGroup("files", L.T("Files and folders")));
        _list.Groups.Add(new ListViewGroup("reg", L.T("Registry")));
        _list.ItemChecked += (_, _) => UpdateFoot();
        _list.SelectedIndexChanged += (_, _) => UpdateButtons();
        _list.DoubleClick += (_, _) => Treemap();

        Setup(_btnRemove, forced ? "Remove (undoable)" : "Remove selected (undoable)", Remove);
        Setup(_btnTreemap, "Show in treemap", Treemap);
        Setup(_btnAll, "Select all", () => CheckAll(true));
        Setup(_btnNone, "Select none", () => CheckAll(false));
        Setup(_btnClose, "Close", Close);
        _btnRemove.Font = new Font(Font, FontStyle.Bold);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6, 8, 6, 0), FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        bottom.Controls.AddRange(new Control[] { _btnRemove, _btnTreemap, _btnAll, _btnNone, _btnClose, _foot });
        Controls.Add(_list);
        Controls.Add(_head);
        Controls.Add(bottom);
        AcceptButton = _btnRemove;
        CancelButton = _btnClose;

        Shown += (_, _) => ScanAsync();
        FormClosing += (_, e) => { if (_busy) e.Cancel = true; };
        FormClosed += (_, _) => _cts.Cancel();
        UpdateButtons();
    }

    void Setup(Button b, string text, Action a)
    {
        b.Text = L.T(text);
        b.AutoSize = true;
        b.Height = 28;
        b.Margin = new Padding(6, 0, 0, 0);
        b.Click += (_, _) => a();
    }

    async void ScanAsync()
    {
        _head.Text = string.Format(L.T("Looking for what {0} left behind..."), _app.Name);
        UseWaitCursor = true;
        try
        {
            _items = await Task.Run(() => LeftoverScanner.Scan(_app, _installed, _forced, _cts.Token));
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { _head.Text = ex.Message; return; }
        finally { if (!IsDisposed) UseWaitCursor = false; }
        if (IsDisposed) return;
        Populate();
        _head.Text = _items.Count == 0
            ? string.Format(L.T("{0} left nothing behind."), _app.Name)
            : string.Format(L.T("{0} items found. Checked items look safe to remove; grey ones are less certain."), _items.Count);
        if (_items.Count == 0 && !_forced) _btnClose.Focus();
    }

    void Populate()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var l in _items)
        {
            var it = new ListViewItem(new[] { l.Display, KindText(l.Kind), l.IsRegistry ? "" : Util.FormatSize(l.Bytes), L.T(l.Reason) })
            {
                Tag = l, Checked = l.Selected, Group = _list.Groups[l.IsRegistry ? 1 : 0], ToolTipText = l.Display,
            };
            if (l.Confidence < 2) it.ForeColor = SystemColors.GrayText;
            _list.Items.Add(it);
        }
        _list.EndUpdate();
        UpdateFoot();
        UpdateButtons();
    }

    static string KindText(LeftoverKind k) => L.T(k switch
    {
        LeftoverKind.Folder => "Folder", LeftoverKind.File => "File",
        LeftoverKind.RegistryKey => "Registry key", _ => "Registry value",
    });

    IEnumerable<Leftover> Checked() => _list.CheckedItems.Cast<ListViewItem>().Select(i => (Leftover)i.Tag);

    void UpdateFoot()
    {
        var c = Checked().ToList();
        _foot.Text = string.Format(L.T("{0} selected · {1}"), c.Count, Util.FormatSize(c.Where(l => !l.IsRegistry).Sum(l => l.Bytes)));
        UpdateButtons();
    }

    void UpdateButtons()
    {
        _btnRemove.Enabled = !_busy && _list.CheckedItems.Count > 0;
        _btnTreemap.Enabled = _list.SelectedItems.Count > 0 && _list.SelectedItems[0].Tag is Leftover { Kind: LeftoverKind.Folder or LeftoverKind.File };
        _btnAll.Enabled = _btnNone.Enabled = !_busy && _list.Items.Count > 0;
        _btnClose.Enabled = !_busy;
    }

    void CheckAll(bool on)
    {
        _list.BeginUpdate();
        foreach (ListViewItem it in _list.Items) it.Checked = on;
        _list.EndUpdate();
        UpdateFoot();
    }

    void Treemap()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not Leftover l || l.IsRegistry) return;
        string path = l.Kind == LeftoverKind.Folder ? l.Path : Path.GetDirectoryName(l.Path) ?? l.Path;
        if (!Directory.Exists(path)) return;
        _main.NewScan(path);
        _main.Activate();
    }

    async void Remove()
    {
        var sel = Checked().ToList();
        if (sel.Count == 0 || _busy) return;
        long bytes = sel.Where(l => !l.IsRegistry).Sum(l => l.Bytes);
        if (MessageBox.Show(this, string.Format(L.T("Remove {0} items ({1})?\n\nThey are moved to the quarantine and can be restored from File › Quarantine for 30 days."), sel.Count, Util.FormatSize(bytes)),
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

        _busy = true;
        UpdateButtons();
        UseWaitCursor = true;
        QuarantineSession s = null;
        try
        {
            s = await Task.Run(() => { var q = Quarantine.Create(_app, sel); Quarantine.Apply(q); return q; });
            if (s.NeedAdmin > 0 && !Native.IsAdmin())
            {
                if (MessageBox.Show(this, string.Format(L.T("{0} items can only be removed by an administrator (Program Files, ProgramData, machine-wide registry).\n\nContinue as administrator?"), s.NeedAdmin),
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                {
                    IntPtr h = Handle;
                    var dir = s.Dir;
                    await Task.Run(() => Quarantine.RunElevated("apply", s, h));
                    s = Quarantine.Load(dir);
                }
            }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { _busy = false; if (!IsDisposed) { UseWaitCursor = false; UpdateButtons(); } }
        if (s == null || IsDisposed) return;
        Report(s);
    }

    void Report(QuarantineSession s)
    {
        var done = s.Items.Where(i => i.Status is QuarantineStatus.Quarantined or QuarantineStatus.Recycled or QuarantineStatus.Missing).ToList();
        var bad = s.Items.Where(i => i.Status is QuarantineStatus.Denied or QuarantineStatus.Failed or QuarantineStatus.Pending).ToList();
        var doneKeys = new HashSet<string>(done.Select(Key), StringComparer.OrdinalIgnoreCase);
        _items = _items.Where(l => !doneKeys.Contains(l.Kind + "|" + l.Path + "|" + l.ValueName + "|" + l.Wow32)).ToList();
        foreach (var l in _items) l.Selected = bad.Any(b => Key(b).Equals(l.Kind + "|" + l.Path + "|" + l.ValueName + "|" + l.Wow32, StringComparison.OrdinalIgnoreCase));
        Populate();

        long freed = done.Where(i => !i.IsRegistry).Sum(i => i.Bytes);
        string msg = string.Format(L.T("Removed {0} items ({1}). Undo any time from File › Quarantine."), done.Count, Util.FormatSize(freed));
        _main.Log($"{_app.Name}: " + msg, false);
        foreach (var b in bad) _main.Log($"{_app.Name}: {b.Display} — {b.Status} {b.Error}", true);
        if (s.Items.Any(i => i.Status == QuarantineStatus.Recycled)) msg += "\n" + L.T("Items on other drives went to the Recycle Bin.");
        if (bad.Count > 0)
            msg += "\n\n" + string.Format(L.T("{0} items could not be removed (in use or access denied). Close the program or restart Windows, then try again:"), bad.Count) +
                   "\n" + string.Join("\n", bad.Take(8).Select(b => "• " + b.Display + (b.Error.Length > 0 ? "  (" + b.Error + ")" : "")));
        _head.Text = msg.Split('\n')[0];

        // a forced removal that deleted the Uninstall entry means the program is gone from the list
        if (_forced && !AppRegistry.StillInstalled(_app)) EntryRemoved?.Invoke(_app);
        MessageBox.Show(this, msg, Text, MessageBoxButtons.OK, bad.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        if (bad.Count == 0 && _items.Count == 0) Close();
    }

    static string Key(QuarantineItem i) => i.Kind + "|" + i.Original + "|" + i.ValueName + "|" + i.Wow32;
}
