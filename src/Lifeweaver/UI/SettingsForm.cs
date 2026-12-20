using Lifeweaver.App;
using Lifeweaver.Core;
using Lifeweaver.Native;

namespace Lifeweaver.UI;

/// <summary>
/// Small dark settings dialog: save folder and autostart. The autostart checkbox reflects and changes the
/// scheduled task directly (not the settings file); the folder is persisted on "Зберегти".
/// </summary>
public sealed class SettingsForm : Form
{
    static readonly Color Background = Color.FromArgb(0x1F, 0x1F, 0x23);
    static readonly Color Field = Color.FromArgb(0x2A, 0x2A, 0x2F);
    static readonly Color Foreground = Color.FromArgb(0xEE, 0xEE, 0xEE);
    static readonly Color Border = Color.FromArgb(0x3A, 0x3A, 0x40);
    static readonly Color Hover = Color.FromArgb(0x30, 0x30, 0x34);

    readonly AppSettings _settings;
    readonly TextBox _folder;
    readonly CheckBox _autostart;
    readonly Font _font = new("Segoe UI", 9f);
    readonly Icon? _icon;
    bool _reverting;

    public SettingsForm(AppSettings settings)
    {
        _settings = settings;

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Font = _font;
        Text = "Lifeweaver — Налаштування";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Background;
        ForeColor = Foreground;
        ClientSize = new Size(424, 148);
        try { _icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
        catch (Exception ex) { Log.Write($"no icon for settings: {ex.Message}"); }
        if (_icon is not null) Icon = _icon;

        var label = new Label { Text = "Папка для збереження", Location = new Point(16, 14), AutoSize = true };
        _folder = new TextBox
        {
            Text = settings.SaveFolder,
            Location = new Point(16, 38),
            Width = 300,
            BackColor = Field,
            ForeColor = Foreground,
            BorderStyle = BorderStyle.FixedSingle,
        };
        var browse = DarkButton("Огляд…", new Point(324, 36));
        browse.Click += (_, _) => Browse();

        _autostart = new CheckBox
        {
            Text = "Запускати разом з Windows",
            Location = new Point(16, 76),
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            Checked = IsTaskRegisteredSafe(),
        };
        _autostart.FlatAppearance.BorderColor = Border;
        _autostart.FlatAppearance.CheckedBackColor = Field;
        _autostart.CheckedChanged += (_, _) => OnAutostartChanged();

        var save = DarkButton("Зберегти", new Point(232, 108));
        save.Click += (_, _) => SaveAndClose();
        var cancel = DarkButton("Скасувати", new Point(324, 108));
        cancel.Click += (_, _) => Close();

        Controls.AddRange([label, _folder, browse, _autostart, save, cancel]);
        AcceptButton = save;
        CancelButton = cancel;
    }

    static Button DarkButton(string text, Point location)
    {
        var b = new Button
        {
            Text = text,
            Location = location,
            Size = new Size(84, 26),
            FlatStyle = FlatStyle.Flat,
            BackColor = Field,
            ForeColor = Foreground,
            UseVisualStyleBackColor = false,
        };
        b.FlatAppearance.BorderColor = Border;
        b.FlatAppearance.MouseOverBackColor = Hover;
        b.FlatAppearance.MouseDownBackColor = Border;
        return b;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1; // dark title bar (Windows 11); ignored where unsupported
        Win32.DwmSetWindowAttribute(Handle, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }

    static bool IsTaskRegisteredSafe()
    {
        try { return Installer.IsTaskRegistered(); }
        catch (Exception ex)
        {
            Log.Write($"querying the autostart task failed: {ex}");
            return false;
        }
    }

    void Browse()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Папка для збереження",
            UseDescriptionForTitle = true,
            SelectedPath = _folder.Text,
        };
        var answer = dialog.ShowDialog(this);
        WorkingDirectory.Pin();
        if (answer == DialogResult.OK) _folder.Text = dialog.SelectedPath;
    }

    void OnAutostartChanged()
    {
        if (_reverting) return;
        try
        {
            switch (InstallFlow.OnAutostartToggled(_autostart.Checked, Installer.IsRunningFromInstallPath(), Elevation.IsElevated()))
            {
                case AutostartAction.Register:
                    Installer.SetAutostart(true);
                    break;
                case AutostartAction.Remove:
                    Installer.SetAutostart(false);
                    break;
                case AutostartAction.RunInstaller:
                    // Install (copy to Program Files if needed + task, one UAC prompt). The installer then stops this
                    // instance and starts the installed one, elevated.
                    if (!Elevation.TryRelaunch(LaunchCommand.Install)) Revert();
                    break;
                case AutostartAction.RunUninstaller:
                    if (!Elevation.TryRelaunch(LaunchCommand.Uninstall)) Revert();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"changing autostart failed: {ex}");
            Toast.Show("✕ Не вдалося змінити автозапуск", error: true);
            Revert();
        }
    }

    /// <summary>Puts the checkbox back without acting on the change.</summary>
    void Revert()
    {
        _reverting = true;
        _autostart.Checked = !_autostart.Checked;
        _reverting = false;
    }

    void SaveAndClose()
    {
        string folder = _folder.Text.Trim();
        if (folder.Length == 0)
        {
            Toast.Show("✕ Вкажіть папку для збереження", error: true);
            return;
        }
        _settings.SaveFolder = folder;
        try
        {
            _settings.Save(AppSettings.DefaultPath);
        }
        catch (Exception ex)
        {
            Log.Write($"saving settings failed: {ex}");
            Toast.Show("✕ Не вдалося зберегти налаштування", error: true);
            return;
        }
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _icon?.Dispose();
            _font.Dispose();
        }
    }
}
