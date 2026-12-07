using System.ComponentModel;
using System.Diagnostics;
using Snapr.App.Capture;
using Snapr.Core;
using Snapr.Core.Settings;
using Snapr.Core.Updates;
using Forms = System.Windows.Forms;

namespace Snapr.App.Services;

public sealed class TrayService : IDisposable
{
    readonly Forms.NotifyIcon _icon;
    readonly Forms.ToolStripMenuItem _pause;
    readonly Forms.ToolStripMenuItem _stop;
    readonly Forms.ToolStripMenuItem _presets = new("Presets");
    readonly Forms.ToolStripMenuItem _update;
    readonly Forms.ToolStripSeparator _updateSep = new() { Visible = false };
    readonly AppController _app;
    string? _updateUrl;
    string? _balloonUrl;

    public TrayService(AppController app)
    {
        _app = app;
        var menu = new Forms.ContextMenuStrip();
        _update = new Forms.ToolStripMenuItem("Update available", null, (_, _) => { if (_updateUrl is { } u) Open(u); }) { Visible = false };
        menu.Items.Add(_update);
        menu.Items.Add(_updateSep);
        menu.Items.Add("Capture image", null, (_, _) => app.Fire(() => app.CaptureImageAsync()));
        menu.Items.Add("Record video", null, (_, _) => app.Fire(app.ToggleRecordingAsync));
        menu.Items.Add("Scrolling capture", null, (_, _) => app.Fire(app.ScrollingCaptureAsync));
        menu.Items.Add("Panoramic capture", null, (_, _) => app.Fire(app.PanoramicCaptureAsync));
        menu.Items.Add("Grab text", null, (_, _) => app.Fire(() => app.CaptureImageAsync(OverlayAction.GrabText)));
        menu.Items.Add(_presets);
        _pause = new Forms.ToolStripMenuItem("Pause recording", null, (_, _) => app.TogglePause()) { Visible = false };
        _stop = new Forms.ToolStripMenuItem("Stop recording", null, (_, _) => app.Fire(app.ToggleRecordingAsync)) { Visible = false };
        menu.Items.Add(_pause);
        menu.Items.Add(_stop);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Open editor", null, (_, _) => app.ShowEditor());
        menu.Items.Add("Library", null, (_, _) => app.ShowLibrary());
        menu.Items.Add("Open image…", null, (_, _) => app.OpenImageFromDialog());
        menu.Items.Add("Settings…", null, (_, _) => app.ShowSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit Snapr", null, (_, _) => app.Exit());

        _icon = new Forms.NotifyIcon { Icon = AppIcon.TrayIcon(), Text = "Snapr", Visible = true, ContextMenuStrip = menu };
        _icon.BalloonTipClicked += (_, _) => { if (_balloonUrl is { } u) Open(u); };
        // No clear on BalloonTipClosed: a timed-out pop-up stays clickable in Notification Center; Notify() clears it.
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) app.Fire(() => app.CaptureImageAsync()); };
    }

    /// <summary>Rebuilds the Presets submenu: one item per preset (hotkey shown), then Manage presets….</summary>
    public void SetPresets(IReadOnlyList<CapturePreset> presets)
    {
        _presets.DropDownItems.Clear();
        foreach (var p in presets)
        {
            var preset = p;
            _presets.DropDownItems.Add(new Forms.ToolStripMenuItem(preset.Name, null, (_, _) => _app.Fire(() => _app.RunPresetAsync(preset)))
            {
                ShortcutKeyDisplayString = preset.Hotkey,
            });
        }
        if (presets.Count > 0) _presets.DropDownItems.Add(new Forms.ToolStripSeparator());
        _presets.DropDownItems.Add("Manage presets…", null, (_, _) => _app.ShowSettings());
    }

    public void Notify(string title, string text)
    {
        _balloonUrl = null;
        _icon.ShowBalloonTip(4000, title, text, Forms.ToolTipIcon.None);
    }

    /// <summary>Shows or hides the "Update available" item at the top of the menu.</summary>
    public void SetUpdate(LatestRelease? release)
    {
        _update.Visible = _updateSep.Visible = release is not null;
        if (release is null) return;
        _update.Text = $"Update available: v{release.Version}";
        _updateUrl = release.Url;
    }

    public void NotifyUpdate(LatestRelease release)
    {
        _balloonUrl = release.Url;
        _icon.ShowBalloonTip(8000, $"Snapr {release.Version} is available", "Click to see what's new.", Forms.ToolTipIcon.Info);
    }

    static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { Log.Write("Open update link failed", ex); }
    }

    public void SetRecording(bool recording, bool paused)
    {
        _pause.Visible = _stop.Visible = recording;
        _pause.Text = paused ? "Resume recording" : "Pause recording";
        _icon.Text = !recording ? "Snapr" : paused ? "Snapr – recording paused" : "Snapr – recording";
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
