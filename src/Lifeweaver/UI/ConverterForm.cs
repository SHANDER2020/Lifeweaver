using System.Drawing.Drawing2D;
using Lifeweaver.Converter;
using Lifeweaver.Core;
using Lifeweaver.Native;

namespace Lifeweaver.UI;

/// <summary>
/// "Конвертувати фото…": a small dark window that converts many pictures at once. Files and folders come in by
/// drag-and-drop (also into the elevated app, see <see cref="FileDropFilter"/>) or the add buttons; each file's real
/// format is detected in the background; the batch runs on below-normal-priority threads with progress and cancel.
/// The target, quality and output choice are saved in settings.json. One instance at a time (the tray owns it).
/// </summary>
public sealed class ConverterForm : Form
{
    static readonly Color Background = Color.FromArgb(0x1F, 0x1F, 0x23);
    static readonly Color Field = Color.FromArgb(0x2A, 0x2A, 0x2F);
    static readonly Color Foreground = Color.FromArgb(0xEE, 0xEE, 0xEE);
    static readonly Color Muted = Color.FromArgb(0xA0, 0xA0, 0xA8);
    static readonly Color Border = Color.FromArgb(0x3A, 0x3A, 0x40);
    static readonly Color Hover = Color.FromArgb(0x30, 0x30, 0x34);
    static readonly Color Success = Color.FromArgb(0x34, 0xC7, 0x59);

    readonly AppSettings _settings;
    readonly Func<IImageConverter> _engineFactory;
    readonly Action _ensureLoaded;
    readonly Func<string, ProbeResult> _probe;
    readonly TempJournal? _journal;
    readonly Font _font = new("Segoe UI", 9f);
    readonly Font _zoneFont = new("Segoe UI", 11f);
    readonly Icon? _icon;

    readonly DropZone _zone;
    readonly Button _addFiles, _addFolder, _clear;
    readonly ListView _list;
    readonly Label _listLine;
    readonly ComboBox _format;
    readonly Label _qualityLabel, _qualityValue;
    readonly TrackBar _quality;
    readonly RadioButton _nextToOriginals, _toFolder;
    readonly TextBox _folder;
    readonly Button _browse;
    readonly DarkProgressBar _progress;
    readonly Label _summary;
    readonly Button _convert, _close;
    readonly FileDropFilter _dropFilter;

    readonly List<ConvertItem> _items = [];
    readonly Dictionary<ConvertItem, ListViewItem> _rows = [];
    CancellationTokenSource? _adding;
    int _addingCount;
    /// <summary>Bumped by "Очистити список": results of adds started before it are dropped instead of landing in the new list.</summary>
    int _generation;
    CancellationTokenSource? _job;
    Task? _batchTask;
    bool _closeWhenDone;
    bool _engineFailed;
    bool _qualityShown;

    /// <summary>Raised once the window is closed and its batch (if any) is over: the moment to give memory back.</summary>
    public event Action? Released;

    public ConverterForm(AppSettings settings)
        : this(settings, () => new MagickConverter(), MagickConverter.EnsureLoaded, MagickConverter.Probe, TempJournal.Default) { }

    /// <summary>For tests: the engine, its loader, the probe and the temp-file journal (none: not recorded) are injectable.</summary>
    public ConverterForm(AppSettings settings, Func<IImageConverter> engineFactory, Action ensureLoaded, Func<string, ProbeResult> probe, TempJournal? journal = null)
    {
        _journal = journal;
        _settings = settings;
        _engineFactory = engineFactory;
        _ensureLoaded = ensureLoaded;
        _probe = probe;

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96f, 96f);
        Font = _font;
        Text = "Lifeweaver — Конвертувати фото";
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Background;
        ForeColor = Foreground;
        ClientSize = new Size(680, 540);
        MinimumSize = new Size(560, 460);
        KeyPreview = true;
        try { _icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
        catch (Exception ex) { Log.Write($"no icon for the converter: {ex.Message}"); }
        if (_icon is not null) Icon = _icon;

        const int pad = 16, width = 680 - 2 * pad;

        _zone = new DropZone(_zoneFont)
        {
            Location = new Point(pad, pad),
            Size = new Size(width, 84),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Title = "Перетягніть сюди фото або папки",
            Hint = "або натисніть тут (Enter), щоб вибрати файли · HEIC, WebP, AVIF, PNG, JPG, TIFF, GIF…",
            AccessibleName = "Додати фото: перетягніть сюди файли або папки, або натисніть Enter, щоб вибрати файли",
            TabIndex = 0,
        };
        _zone.Click += (_, _) => AddFilesDialog();

        _addFiles = DarkButton("&Додати файли…", new Point(pad, 110), 120);
        _addFiles.Click += (_, _) => AddFilesDialog();
        _addFolder = DarkButton("Додати п&апку…", new Point(pad + 128, 110), 120);
        _addFolder.Click += (_, _) => AddFolderDialog();
        _clear = DarkButton("О&чистити список", new Point(pad + 256, 110), 130);
        _clear.Click += (_, _) => ClearList();

        _list = new ListView
        {
            Location = new Point(pad, 144),
            Size = new Size(width, 210),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Field,
            ForeColor = Foreground,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            OwnerDraw = true,
            AccessibleName = "Файли для конвертації",
            ShowItemToolTips = true,
        };
        _list.Columns.Add("Назва", 300);
        _list.Columns.Add("Формат", 80);
        _list.Columns.Add("Розмір", 90, HorizontalAlignment.Right);
        _list.Columns.Add("Статус", 170);
        _list.DrawColumnHeader += DrawHeader;
        _list.DrawItem += (_, e) => e.DrawDefault = true;
        _list.DrawSubItem += (_, e) => e.DrawDefault = true;
        _list.KeyDown += OnListKeyDown;
        _list.Resize += (_, _) => FitStatusColumn();

        _listLine = new Label
        {
            Location = new Point(pad, 358),
            Size = new Size(width, 18),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            ForeColor = Muted,
            Text = ConvertSummary.ListLine(_items),
        };

        var formatLabel = new Label { Text = "&Формат:", Location = new Point(pad, 392), AutoSize = true, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        _format = new ComboBox
        {
            Location = new Point(pad + 64, 388),
            Width = 100,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = Field,
            ForeColor = Foreground,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            AccessibleName = "Формат результату",
        };
        foreach (var f in TargetFormats.All) _format.Items.Add(TargetFormats.Name(f));
        _format.SelectedIndex = IndexOf(settings.Converter.TargetFormat);
        _format.SelectedIndexChanged += (_, _) => UpdateQualityVisibility();

        _qualityLabel = new Label { Text = "&Якість:", Location = new Point(pad + 188, 392), AutoSize = true, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        _quality = new TrackBar
        {
            Location = new Point(pad + 240, 384),
            Width = 200,
            Minimum = ConvertPolicy.MinQuality,
            Maximum = ConvertPolicy.MaxQuality,
            TickFrequency = 10,
            SmallChange = 1,
            LargeChange = 10,
            Value = ConvertPolicy.ClampQuality(settings.Converter.Quality),
            BackColor = Background,
            AutoSize = false,
            Height = 32,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            AccessibleName = "Якість",
        };
        _qualityValue = new Label { Location = new Point(pad + 446, 392), AutoSize = true, Anchor = AnchorStyles.Bottom | AnchorStyles.Left };
        _quality.ValueChanged += (_, _) => UpdateQualityText();

        _nextToOriginals = new RadioButton
        {
            Text = "Поруч з &оригіналами",
            Location = new Point(pad, 428),
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            Checked = !settings.Converter.UseOutputFolder,
        };
        _toFolder = new RadioButton
        {
            Text = "&У папку:",
            Location = new Point(pad + 176, 428),
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
            Checked = settings.Converter.UseOutputFolder,
        };
        _folder = new TextBox
        {
            Text = settings.Converter.OutputFolder,
            Location = new Point(pad + 260, 427),
            Width = width - 260 - 92,
            BackColor = Field,
            ForeColor = Foreground,
            BorderStyle = BorderStyle.FixedSingle,
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            AccessibleName = "Папка для результатів",
        };
        _browse = DarkButton("О&гляд…", new Point(pad + width - 84, 425), 84);
        _browse.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        _browse.Click += (_, _) => BrowseOutput();
        _folder.TextChanged += (_, _) => { if (_folder.Focused && _folder.Text.Length > 0) _toFolder.Checked = true; };

        _progress = new DarkProgressBar
        {
            Location = new Point(pad, 472),
            Size = new Size(width - 2 * 116, 10),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            AccessibleName = "Перебіг конвертації",
        };
        _summary = new Label
        {
            Location = new Point(pad, 490),
            Size = new Size(width - 2 * 116, 36),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            ForeColor = Muted,
        };
        _convert = DarkButton("&Конвертувати", new Point(pad + width - 224, 466), 112);
        _convert.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        _convert.Click += (_, _) => OnConvertClicked();
        _close = DarkButton("&Закрити", new Point(pad + width - 104, 466), 104);
        _close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        _close.Click += (_, _) => Close();

        Control[] tabOrder = [_zone, _addFiles, _addFolder, _clear, _list, formatLabel, _format, _qualityLabel, _quality,
            _nextToOriginals, _toFolder, _folder, _browse, _convert, _close, _listLine, _progress, _summary, _qualityValue];
        for (int i = 0; i < tabOrder.Length; i++) tabOrder[i].TabIndex = i;
        Controls.AddRange(tabOrder);
        CancelButton = _close;

        _dropFilter = new FileDropFilter(this, AddPaths);
        UpdateQualityVisibility();
        UpdateQualityText();
        UpdateButtons();
    }

    // ---------------------------------------------------------------- look

    static Button DarkButton(string text, Point location, int width)
    {
        var b = new Button
        {
            Text = text,
            Location = location,
            Size = new Size(width, 28),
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

    static int IndexOf(TargetFormat f) => Math.Max(0, TargetFormats.All.ToList().IndexOf(f));

    TargetFormat SelectedFormat => TargetFormats.All[Math.Max(0, _format.SelectedIndex)];

    void DrawHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        using (var back = new SolidBrush(Hover)) e.Graphics.FillRectangle(back, e.Bounds);
        using (var line = new Pen(Border)) e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                    (e.Header?.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
        var r = Rectangle.Inflate(e.Bounds, -6, 0);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text, _list.Font, r, Foreground, flags);
    }

    /// <summary>The status column takes the width the other columns leave (at least enough for a short reason).</summary>
    void FitStatusColumn()
    {
        if (_list.Columns.Count < 4) return;
        int used = _list.Columns[0].Width + _list.Columns[1].Width + _list.Columns[2].Width;
        _list.Columns[3].Width = Math.Max(150, _list.ClientSize.Width - used - 2);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1; // dark title bar (Windows 11); ignored where unsupported
        Win32.DwmSetWindowAttribute(Handle, Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        Win32.SetWindowTheme(_list.Handle, "DarkMode_Explorer", null);
        _dropFilter.Attach(Handle, _zone.Handle, _list.Handle);
    }

    void UpdateQualityVisibility()
    {
        bool lossy = TargetFormats.IsLossy(SelectedFormat);
        _qualityLabel.Visible = _quality.Visible = _qualityValue.Visible = _qualityShown = lossy;
    }

    void UpdateQualityText()
    {
        _qualityValue.Text = _quality.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _quality.AccessibleDescription = $"Якість {_quality.Value} зі 100";
    }

    bool Busy => _job is not null;

    void UpdateButtons()
    {
        bool busy = Busy;
        _convert.Text = busy ? "&Скасувати" : "&Конвертувати";
        _convert.Enabled = busy || _items.Any(i => i.IsConvertible);
        foreach (var c in new Control[] { _zone, _addFiles, _addFolder, _clear, _format, _quality, _nextToOriginals, _toFolder, _folder, _browse })
            c.Enabled = !busy;
        _clear.Enabled = !busy && _items.Count > 0;
        _listLine.Text = _addingCount > 0 ? $"{ConvertSummary.ListLine(_items)} · перевіряю ще {_addingCount}…" : ConvertSummary.ListLine(_items);
    }

    // ---------------------------------------------------------------- adding files

    void AddFilesDialog()
    {
        if (Busy) return;
        using var dialog = new OpenFileDialog
        {
            Title = "Додати фото",
            Multiselect = true,
            Filter = "Зображення|*.heic;*.heif;*.webp;*.avif;*.png;*.jpg;*.jpeg;*.jfif;*.gif;*.bmp;*.tif;*.tiff;*.ico;*.jxl;*.psd;*.tga;*.dng;*.cr2;*.cr3;*.nef;*.arw|Усі файли|*.*",
            RestoreDirectory = true, // the browsed folder must not become the current directory (see WorkingDirectory)
        };
        var answer = dialog.ShowDialog(this);
        App.WorkingDirectory.Pin();
        if (answer == DialogResult.OK) AddPaths(dialog.FileNames);
    }

    void AddFolderDialog()
    {
        if (Busy) return;
        using var dialog = new FolderBrowserDialog { Description = "Додати папку з фото (разом з підпапками)", UseDescriptionForTitle = true };
        var answer = dialog.ShowDialog(this);
        App.WorkingDirectory.Pin();
        if (answer == DialogResult.OK) AddPaths([dialog.SelectedPath]);
    }

    /// <summary>Lists the files among <paramref name="paths"/> (folders recursively) and detects their formats in the background.</summary>
    public void AddPaths(IReadOnlyList<string> paths)
    {
        if (Busy || paths.Count == 0 || IsDisposed) return;
        _adding ??= new CancellationTokenSource();
        var cancel = _adding.Token;
        int generation = _generation;
        var listed = _items.Select(i => i.Path).ToList();
        _addingCount++;
        UpdateButtons();

        // Results of this add only land in the list it was started for: after "Очистити список" they are dropped.
        void PostCurrent(Action action) => Post(() => { if (generation == _generation) action(); });

        Task.Run(() =>
        {
            List<ConvertItem> fresh = [];
            int checkedCount = 0;
            try
            {
                var files = FileCollector.Expand(paths, listed, cancel).Where(f => !ConvertJob.IsTempFile(f)).ToList();
                fresh = files.Select(f => new ConvertItem(f, SafeLength(f))).ToList();
                PostCurrent(() => AddRows(fresh.ToList())); // a copy: this thread keeps going through fresh
                if (!EnsureEngine()) return;
                // Probe in small chunks so rows update while a big folder is still being checked.
                foreach (var chunk in fresh.Chunk(16))
                {
                    cancel.ThrowIfCancellationRequested();
                    var results = chunk.Select(i => (Item: i, Probe: SafeProbe(i.Path))).ToList();
                    checkedCount += chunk.Length;
                    PostCurrent(() => { foreach (var (item, probe) in results) { item.Checked(probe); UpdateRow(item); } UpdateButtons(); });
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Error("adding files to the converter failed", ex); }
            finally
            {
                // Whatever was listed but not checked (engine missing, an unexpected error) must not stay "перевіряю…".
                List<ConvertItem> pending = cancel.IsCancellationRequested ? [] : fresh.Skip(checkedCount).ToList();
                PostCurrent(() => { _addingCount--; MarkUnavailable(pending); });
            }
        }); // no token here: the finally must run so the "checking" count goes back down
    }

    /// <summary>The probe for one file; an unexpected exception makes that file "помилка", never stalls the rest.</summary>
    ProbeResult SafeProbe(string path)
    {
        try { return _probe(path); }
        catch (Exception ex)
        {
            Log.Error($"checking {path} for the converter failed", ex);
            return new ProbeResult(null, 0, ConvertError.Unknown);
        }
    }

    static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Loads ImageMagick once (off the UI thread). False, after one error toast, if it cannot be loaded.</summary>
    bool EnsureEngine()
    {
        try
        {
            _ensureLoaded();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("loading ImageMagick failed", ex);
            Post(() =>
            {
                if (_engineFailed) return;
                _engineFailed = true;
                Toast.Show("✕ Не вдалося запустити конвертер — див. log.txt", error: true);
            });
            return false;
        }
    }

    void MarkUnavailable(IEnumerable<ConvertItem> items)
    {
        foreach (var i in items) { i.Checked(new ProbeResult(null, 0, ConvertError.Unknown)); UpdateRow(i); }
        UpdateButtons();
    }

    /// <summary>Runs <paramref name="action"/> on the UI thread unless the window is gone.</summary>
    void Post(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (!IsDisposed) action(); }); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
    }

    void AddRows(List<ConvertItem> fresh)
    {
        var listed = new HashSet<string>(_items.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
        fresh.RemoveAll(i => !listed.Add(i.Path)); // two quick drops of the same folder
        _list.BeginUpdate();
        foreach (var item in fresh)
        {
            _items.Add(item);
            var row = new ListViewItem([item.Name, "", ConvertTexts.Size(item.Bytes), item.StatusText]) { Tag = item, ToolTipText = item.Path };
            _rows[item] = row;
            _list.Items.Add(row);
        }
        _list.EndUpdate();
        UpdateButtons();
    }

    void UpdateRow(ConvertItem item)
    {
        if (!_rows.TryGetValue(item, out var row)) return;
        row.SubItems[1].Text = item.Format ?? "—";
        row.SubItems[3].Text = item.StatusText;
        row.ForeColor = item.State switch
        {
            ItemState.NotImage => Muted,
            ItemState.Failed => Theme.Error,
            ItemState.Done => Success,
            _ => Foreground,
        };
        row.ToolTipText = item.Output is { } o ? $"{item.Path}\n→ {o}" : item.Path;
    }

    void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Delete && !Busy)
        {
            RemoveSelected();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.A && e.Control)
        {
            _list.BeginUpdate();
            foreach (ListViewItem r in _list.Items) r.Selected = true;
            _list.EndUpdate();
            e.Handled = true;
        }
    }

    void RemoveSelected()
    {
        var selected = _list.SelectedItems.Cast<ListViewItem>().ToList();
        if (selected.Count == 0) return;
        _list.BeginUpdate();
        foreach (var row in selected)
        {
            if (row.Tag is ConvertItem item) { _items.Remove(item); _rows.Remove(item); }
            _list.Items.Remove(row);
        }
        _list.EndUpdate();
        UpdateButtons();
    }

    void ClearList()
    {
        if (Busy) return;
        _adding?.Cancel();
        _adding?.Dispose();
        _adding = null;
        _generation++; // adds still running drop their results (see AddPaths)
        _addingCount = 0;
        _items.Clear();
        _rows.Clear();
        _list.Items.Clear();
        _progress.Value = 0;
        _summary.Text = "";
        UpdateButtons();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Busy) return;
        if (e.Control && e.Shift && e.KeyCode == Keys.O) { AddFolderDialog(); e.Handled = true; }
        else if (e.Control && e.KeyCode == Keys.O) { AddFilesDialog(); e.Handled = true; }
        else if (e.Control && e.KeyCode == Keys.V && !(ActiveControl is TextBoxBase) && Clipboard.ContainsFileDropList())
        {
            AddPaths(Clipboard.GetFileDropList().Cast<string>().ToList());
            e.Handled = true;
        }
    }

    // ---------------------------------------------------------------- output folder

    void BrowseOutput()
    {
        using var dialog = new FolderBrowserDialog { Description = "Папка для результатів", UseDescriptionForTitle = true, SelectedPath = _folder.Text };
        var answer = dialog.ShowDialog(this);
        App.WorkingDirectory.Pin();
        if (answer != DialogResult.OK) return;
        _folder.Text = dialog.SelectedPath;
        _toFolder.Checked = true;
    }

    /// <summary>Copies the window's choices into the settings and saves them (errors are logged, not shown).</summary>
    void SaveChoices()
    {
        var c = _settings.Converter;
        c.TargetFormat = SelectedFormat;
        c.Quality = _quality.Value;
        c.OutputFolder = _folder.Text.Trim();
        c.UseOutputFolder = _toFolder.Checked && OutputNaming.IsUsableFolder(c.OutputFolder);
        try { _settings.Save(AppSettings.DefaultPath); }
        catch (Exception ex) { Log.Write($"saving converter settings failed: {ex}"); }
    }

    // ---------------------------------------------------------------- converting

    void OnConvertClicked()
    {
        if (Busy) { _job?.Cancel(); _convert.Enabled = false; return; }
        StartBatch();
    }

    void StartBatch()
    {
        var batch = _items.Where(i => i.IsConvertible).ToList();
        if (batch.Count == 0) return;
        if (_toFolder.Checked && !OutputNaming.IsUsableFolder(_folder.Text))
        {
            Toast.Show(_folder.Text.Trim().Length == 0 ? "✕ Виберіть папку для результатів" : "✕ Вкажіть повний шлях до папки (наприклад, D:\\Фото)", error: true);
            _browse.Focus();
            return;
        }
        SaveChoices();

        var target = SelectedFormat;
        string? folder = _settings.Converter.EffectiveOutputFolder;
        var request = new ConvertRequest(target, _quality.Value, folder,
            ConvertPolicy.Parallelism(Environment.ProcessorCount, target, batch.Max(i => i.Pixels)));
        foreach (var item in batch) { item.Queue(); UpdateRow(item); }

        _job = new CancellationTokenSource();
        var cancel = _job.Token;
        int finished = 0;
        _progress.Maximum = batch.Count;
        _progress.Value = 0;
        _summary.ForeColor = Muted;
        _summary.Text = ConvertSummary.Progress(0, batch.Count);
        UpdateButtons();
        _convert.Focus();

        var sources = batch.Select(i => i.Path).ToList();
        _batchTask = Task.Run(() =>
        {
            BatchResult result;
            try
            {
                if (!EnsureEngine()) result = new BatchResult(0, batch.Select((_, i) => new ItemOutcome(i, null, ConvertError.Unknown)).ToList(), false);
                else result = ConvertJob.Run(sources, request, _engineFactory(),
                    i => Post(() => { batch[i].Started(); UpdateRow(batch[i]); }),
                    o => Post(() =>
                    {
                        batch[o.Index].Finished(o);
                        UpdateRow(batch[o.Index]);
                        _progress.Value = ++finished;
                        _summary.Text = ConvertSummary.Progress(finished, batch.Count);
                    }),
                    cancel, _journal);
            }
            catch (Exception ex)
            {
                Log.Error("the conversion batch failed", ex);
                result = new BatchResult(0, [], cancel.IsCancellationRequested);
            }
            Post(() => FinishBatch(batch, result));
        });
    }

    void FinishBatch(List<ConvertItem> batch, BatchResult result)
    {
        foreach (var o in result.Failed.Where(o => o.Index < batch.Count && batch[o.Index].State is ItemState.Ready or ItemState.Converting))
        {
            batch[o.Index].Finished(o);
            UpdateRow(batch[o.Index]);
        }
        _job?.Dispose();
        _job = null;
        _progress.Value = _progress.Maximum;
        int failed = result.Failed.Count(f => f.Error != ConvertError.Cancelled);
        _summary.ForeColor = failed > 0 ? Theme.Error : Muted;
        _summary.Text = ConvertSummary.AfterBatch(result);
        if (result.Converted > 0) Toast.Show(ConvertTexts.Done(result.Converted));
        else if (failed > 0) Toast.Show("✕ Не вдалося конвертувати", error: true);
        UpdateButtons();
        if (failed > 0 && _rows.TryGetValue(batch[result.Failed.First(f => f.Error != ConvertError.Cancelled).Index], out var firstFailed))
            firstFailed.EnsureVisible();
        if (_closeWhenDone) Close();
    }

    // ---------------------------------------------------------------- closing

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (Busy && e.CloseReason == CloseReason.UserClosing)
        {
            // The user closed the window: let the running file finish cleanly (its temp file is removed), then close.
            _closeWhenDone = true;
            _job?.Cancel();
            _convert.Enabled = false;
            _summary.Text = "Зупиняю…";
            e.Cancel = true;
            return;
        }
        // Windows shutting down or logging off, the app exiting…: never hold that up; stop the batch and go.
        if (Busy) StopBatchForExit();
        base.OnFormClosing(e);
    }

    /// <summary>The longest the app waits for the files being converted when it has to close mid-batch.</summary>
    static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Cancels the batch, gives the files in progress a moment to finish, and removes the temporary files that are
    /// left; any still in use are removed at the next start (<see cref="TempJournal"/>).
    /// </summary>
    void StopBatchForExit()
    {
        _job?.Cancel();
        try { _batchTask?.Wait(ExitWait); }
        catch (AggregateException) { } // the batch logs its own errors
        _journal?.CleanUp();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _adding?.Cancel();
        SaveChoices();
        base.OnFormClosed(e);
        Released?.Invoke();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _dropFilter.Dispose();
            if (_job is not null) StopBatchForExit(); // disposed without closing (the app is exiting)
            _adding?.Cancel();
            _adding?.Dispose();
            _adding = null;
        }
        base.Dispose(disposing);
        if (disposing)
        {
            _icon?.Dispose();
            _font.Dispose();
            _zoneFont.Dispose();
        }
    }

    /// <summary>Test hook: the rows' texts (name, format, size, status).</summary>
    internal IReadOnlyList<string[]> RowTexts => _list.Items.Cast<ListViewItem>().Select(r => r.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text).ToArray()).ToList();

    /// <summary>Test hook: controls in tab order.</summary>
    internal IReadOnlyList<Control> TabOrder => Controls.Cast<Control>().Where(c => c.TabStop).OrderBy(c => c.TabIndex).ToList();

    /// <summary>Test hook: whether the quality slider is meant to show (Visible itself is false while the form is hidden).</summary>
    internal bool QualityVisible => _qualityShown;

    internal void SelectFormat(TargetFormat f) => _format.SelectedIndex = IndexOf(f);

    /// <summary>Test hook: "Очистити список".</summary>
    internal void ClearListForTest() => ClearList();

    /// <summary>Test hook: whether files are still being checked (the list line says "перевіряю ще N…").</summary>
    internal bool IsChecking => _addingCount > 0;

    /// <summary>Test hook: behave as if a batch were running (no threads, no toast).</summary>
    internal void SimulateBusyForTest() => _job = new CancellationTokenSource();

    /// <summary>Test hook: whether the running batch was told to stop.</summary>
    internal bool BatchCancelRequested => _job?.IsCancellationRequested == true;

    /// <summary>Test hook: closing for <paramref name="e"/>'s reason, without a real close.</summary>
    internal void RaiseFormClosingForTest(FormClosingEventArgs e) => OnFormClosing(e);

    // ---------------------------------------------------------------- pieces

    /// <summary>
    /// The obvious drop target: a dashed, rounded box with a title and a hint. It is also a button (Tab to it, Enter or
    /// Space, or click) that opens the file picker, so adding files never needs the mouse.
    /// </summary>
    sealed class DropZone : Control
    {
        readonly Font _titleFont;
        bool _hot;

        public DropZone(Font titleFont)
        {
            _titleFont = titleFont;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
            Cursor = Cursors.Hand;
            BackColor = Background;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Title { get; set; } = "";
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Hint { get; set; } = "";

        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override bool IsInputKey(Keys keyData) => keyData is Keys.Enter or Keys.Space || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is Keys.Enter or Keys.Space && Enabled)
            {
                e.Handled = e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(1, 1, Width - 3, Height - 3);
            bool active = Enabled && (_hot || Focused);
            using (var fill = new SolidBrush(active ? Hover : Field))
            using (var path = Theme.RoundedRect(r, 10))
            {
                g.FillPath(fill, path);
                using var pen = new Pen(active ? Theme.Accent : Border, Focused ? 2f : 1.5f) { DashStyle = DashStyle.Dash };
                g.DrawPath(pen, path);
            }
            var titleRect = new Rectangle(r.X, r.Y + r.Height / 2 - _titleFont.Height - 2, r.Width, _titleFont.Height + 4);
            var hintRect = new Rectangle(r.X + 8, r.Y + r.Height / 2 + 4, r.Width - 16, Font.Height + 4);
            const TextFormatFlags centre = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, "⬇  " + Title, _titleFont, titleRect, Enabled ? Foreground : Muted, centre);
            TextRenderer.DrawText(g, Hint, Font, hintRect, Muted, centre);
        }
    }

    /// <summary>A flat accent-coloured progress bar that fits the dark theme.</summary>
    sealed class DarkProgressBar : Control
    {
        int _value, _maximum = 1;

        public DarkProgressBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            AccessibleRole = AccessibleRole.ProgressBar;
            BackColor = Background;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Maximum { get => _maximum; set { _maximum = Math.Max(1, value); _value = Math.Min(_value, _maximum); Changed(); } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int Value { get => _value; set { _value = Math.Clamp(value, 0, _maximum); Changed(); } }

        void Changed()
        {
            AccessibleDescription = $"{_value} з {_maximum}";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var track = new Rectangle(0, 0, Width - 1, Height - 1);
            int radius = Height / 2;
            using (var back = new SolidBrush(Field))
            using (var path = Theme.RoundedRect(track, radius))
                g.FillPath(back, path);
            int w = (int)Math.Round((Width - 1) * (double)_value / _maximum);
            if (w <= 0) return;
            using var fill = new SolidBrush(Theme.Accent);
            using var bar = Theme.RoundedRect(new Rectangle(0, 0, Math.Max(w, Height), Height - 1), radius);
            g.FillPath(fill, bar);
        }
    }
}

/// <summary>
/// Receives files dropped from Explorer on the converter window. OLE drag-and-drop cannot cross into an elevated
/// process (UIPI), so this uses the shell's WM_DROPFILES: the window and the children that accept drops are marked
/// with DragAcceptFiles and the three messages the drop needs are let through the message filter. It works the same
/// when the app is not elevated. The message is posted, so a thread message filter sees it for any of those windows.
/// </summary>
public sealed class FileDropFilter : IMessageFilter, IDisposable
{
    readonly Control _owner;
    readonly Action<IReadOnlyList<string>> _dropped;
    bool _installed;

    public FileDropFilter(Control owner, Action<IReadOnlyList<string>> dropped)
    {
        _owner = owner;
        _dropped = dropped;
    }

    /// <summary>Accepts drops on <paramref name="windows"/> (the owner and children that show where to drop).</summary>
    public void Attach(params IntPtr[] windows)
    {
        foreach (var hwnd in windows)
        {
            foreach (int msg in new[] { Win32.WM_DROPFILES, Win32.WM_COPYDATA, Win32.WM_COPYGLOBALDATA })
                if (!Win32.ChangeWindowMessageFilterEx(hwnd, (uint)msg, Win32.MSGFLT_ALLOW, IntPtr.Zero))
                    Log.Write($"allowing message 0x{msg:X} through UIPI failed (error {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}).");
            Win32.DragAcceptFiles(hwnd, true);
        }
        if (_installed) return;
        Application.AddMessageFilter(this);
        _installed = true;
    }

    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != Win32.WM_DROPFILES || _owner.IsDisposed || !_owner.IsHandleCreated) return false;
        if (m.HWnd != _owner.Handle && !Win32.IsChild(_owner.Handle, m.HWnd)) return false;
        var files = Read(m.WParam);
        if (files.Count > 0) _dropped(files);
        return true;
    }

    /// <summary>The paths in a WM_DROPFILES handle; frees the handle.</summary>
    static List<string> Read(IntPtr hDrop)
    {
        var files = new List<string>();
        try
        {
            uint count = Win32.DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
            for (uint i = 0; i < count; i++)
            {
                uint length = Win32.DragQueryFileW(hDrop, i, null, 0);
                if (length == 0) continue;
                var buffer = new char[length + 1];
                if (Win32.DragQueryFileW(hDrop, i, buffer, (uint)buffer.Length) > 0) files.Add(new string(buffer, 0, (int)length));
            }
        }
        finally { Win32.DragFinish(hDrop); }
        return files;
    }

    public void Dispose()
    {
        if (!_installed) return;
        Application.RemoveMessageFilter(this);
        _installed = false;
    }
}
