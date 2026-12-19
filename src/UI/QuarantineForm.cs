using System.Drawing;
using MaxScanning.Core;
using MaxScanning.Settings;
using MaxScanning.Uninstall;

namespace MaxScanning.UI;

/// <summary>Everything removed by Max Scanning's uninstall cleanup, grouped by removal, with restore and permanent delete.</summary>
public sealed class QuarantineForm : Form
{
    readonly MainForm _main;
    readonly ListView _sessions = new() { Dock = DockStyle.Fill, View = System.Windows.Forms.View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
    readonly ListView _items = new() { Dock = DockStyle.Fill, View = System.Windows.Forms.View.Details, FullRowSelect = true };
    readonly Label _note = new() { AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
    readonly Button _btnRestore = new(), _btnPurge = new(), _btnOpen = new(), _btnClose = new();
    bool _busy;

    public QuarantineForm(MainForm main)
    {
        _main = main;
        Text = L.T("Quarantine");
        Font = new Font("Segoe UI", 9f);
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(1000, 600);
        StartPosition = FormStartPosition.CenterParent;
        Icon = main.Icon;

        _sessions.Columns.Add(L.T("Removed"), 140);
        _sessions.Columns.Add(L.T("Program"), 300);
        _sessions.Columns.Add(L.T("Items"), 70, HorizontalAlignment.Right);
        _sessions.Columns.Add(L.T("Size"), 90, HorizontalAlignment.Right);
        _sessions.Columns.Add(L.T("Status"), 300);
        _items.Columns.Add(L.T("Item"), 600);
        _items.Columns.Add(L.T("Status"), 120);
        _items.Columns.Add(L.T("Error"), 240);
        _sessions.SelectedIndexChanged += (_, _) => ShowItems();

        Setup(_btnRestore, "Restore", Restore);
        Setup(_btnPurge, "Delete permanently", Purge);
        Setup(_btnOpen, "Open folder", () => { if (Selected is { } s && Directory.Exists(s.Dir)) View.ScanView.OpenPath(s.Dir); });
        Setup(_btnClose, "Close", Close);
        _note.Text = L.T("Removed items are kept here for 30 days, then deleted automatically.");

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 240 };
        split.Panel1.Controls.Add(_sessions);
        split.Panel2.Controls.Add(_items);
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(6, 8, 6, 0), WrapContents = false };
        bottom.Controls.AddRange(new Control[] { _btnRestore, _btnPurge, _btnOpen, _btnClose, _note });
        Controls.Add(split);
        Controls.Add(bottom);
        CancelButton = _btnClose;
        FormClosing += (_, e) => { if (_busy) e.Cancel = true; };
        Shown += (_, _) => Reload();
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

    QuarantineSession Selected => _sessions.SelectedItems.Count > 0 ? _sessions.SelectedItems[0].Tag as QuarantineSession : null;

    public void Reload()
    {
        string keep = Selected?.Dir;
        _sessions.BeginUpdate();
        _sessions.Items.Clear();
        foreach (var s in Quarantine.List())
        {
            string status = s.NeedAdmin > 0 ? string.Format(L.T("{0} items still need an administrator"), s.NeedAdmin)
                : s.Held > 0 ? L.T("Can be restored")
                : s.Items.Any(i => i.Status == QuarantineStatus.Recycled) ? L.T("In the Recycle Bin") : L.T("Nothing left to restore");
            var it = new ListViewItem(new[] { s.Created.ToString("yyyy-MM-dd HH:mm"), s.App, s.Items.Count.ToString(), Util.FormatSize(s.Bytes), status }) { Tag = s };
            _sessions.Items.Add(it);
            if (s.Dir == keep) it.Selected = true;
        }
        _sessions.EndUpdate();
        if (_sessions.SelectedItems.Count == 0 && _sessions.Items.Count > 0) _sessions.Items[0].Selected = true;
        ShowItems();
    }

    void ShowItems()
    {
        _items.BeginUpdate();
        _items.Items.Clear();
        if (Selected is { } s)
            foreach (var i in s.Items)
                _items.Items.Add(new ListViewItem(new[] { i.Display, L.T(i.Status.ToString()), i.Error }));
        _items.EndUpdate();
        UpdateButtons();
    }

    void UpdateButtons()
    {
        var s = Selected;
        _btnRestore.Enabled = !_busy && s != null && s.Held > 0;
        _btnPurge.Enabled = _btnOpen.Enabled = !_busy && s != null;
        _btnClose.Enabled = !_busy;
    }

    async void Restore()
    {
        var s = Selected;
        if (s == null || _busy) return;
        if (MessageBox.Show(this, string.Format(L.T("Put back {0} items removed from {1}?"), s.Held, s.App), Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        await Busy(async () =>
        {
            string dir = s.Dir;
            await Task.Run(() => Quarantine.Restore(s));
            if (Quarantine.RestoreNeedsAdmin(s) && !Native.IsAdmin() &&
                MessageBox.Show(this, L.T("Some items can only be put back by an administrator. Continue as administrator?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            {
                IntPtr h = Handle;
                await Task.Run(() => Quarantine.RunElevated("restore", s, h));
            }
            int left = Directory.Exists(dir) ? Quarantine.Load(dir).Held : 0;
            _main.Log(string.Format(L.T("Restored items of {0}"), s.App) + (left > 0 ? $" ({left} {L.T("not restored")})" : ""), left > 0);
            if (s.Items.Any(i => i.Status == QuarantineStatus.Recycled))
                MessageBox.Show(this, L.T("Items that went to the Recycle Bin have to be restored from the Recycle Bin."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        });
    }

    async void Purge()
    {
        var s = Selected;
        if (s == null || _busy) return;
        if (MessageBox.Show(this, string.Format(L.T("Delete the quarantined items of {0} permanently? This cannot be undone."), s.App), Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        await Busy(async () =>
        {
            bool ok = await Task.Run(() => Quarantine.Purge(s));
            if (!ok && !Native.IsAdmin() &&
                MessageBox.Show(this, L.T("Some files can only be deleted by an administrator. Continue as administrator?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            {
                IntPtr h = Handle;
                await Task.Run(() => Quarantine.RunElevated("purge", s, h));
            }
        });
    }

    async Task Busy(Func<Task> work)
    {
        _busy = true;
        UpdateButtons();
        UseWaitCursor = true;
        try { await work(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { _busy = false; if (!IsDisposed) { UseWaitCursor = false; Reload(); } }
    }
}
