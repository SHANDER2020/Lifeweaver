using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Lifeweaver.Core;
using Lifeweaver.Native;
using Lifeweaver.Ocr;
using SelectionHandle = Lifeweaver.Core.Handle; // Form.Handle (the HWND) hides the enum name

namespace Lifeweaver.UI;

/// <summary>
/// Full-virtual-screen window showing the frozen capture dimmed, where the user drags out a region and
/// annotates, copies or saves it, or recognizes the text in it (OCR) and picks the words to copy (text mode). Client coordinates == virtual-relative physical
/// pixels == bitmap coordinates (the window sits exactly on the virtual screen, AutoScaleMode None, DPI changes ignored).
/// </summary>
public sealed class OverlayForm : Form
{
    enum DragMode { None, Create, Adjust, Draw, Text }

    const int CaretBlinkMs = 530;
    const int TooltipDelayMs = 500;
    const int SpinnerMs = 80;
    const string RecognizingText = "Розпізнаю текст…";
    const string NoTextFoundText = "Текст не знайдено";
    const string RecognitionFailedText = "✕ Не вдалося розпізнати текст";
    /// <summary>Extra dimming of the selection outside the words in text mode.</summary>
    static readonly Color TextModeDim = Color.FromArgb(90, 0, 0, 0);
    static readonly Color WordSelectedFill = Color.FromArgb(90, 0x4D, 0xA3, 0xFF);
    static readonly Color WordOutlineDark = Color.FromArgb(150, 0, 0, 0);
    static readonly Color WordOutlineLight = Color.FromArgb(210, 255, 255, 255);
    const string VcRuntimeMissingText = "✕ Для розпізнавання тексту потрібен Microsoft Visual C++ Redistributable (x64)";

    readonly Bitmap _shot;
    readonly Bitmap _dimmed;
    readonly Rectangle _virtualBounds;
    readonly Rectangle _area; // the whole bitmap / client area: (0, 0, W, H)
    readonly AppSettings _settings;
    readonly DateTime _capturedAt = DateTime.Now;
    readonly AnnotationDocument _doc = new();
    readonly BufferedGraphicsContext _buffers = new();
    readonly Toolbar _toolbar = new();
    readonly ToolController _tools;
    readonly System.Windows.Forms.Timer _caretTimer = new() { Interval = CaretBlinkMs };
    readonly System.Windows.Forms.Timer _tooltipTimer = new() { Interval = TooltipDelayMs };
    readonly System.Windows.Forms.Timer _spinnerTimer = new() { Interval = SpinnerMs };
    readonly OcrService? _ocr;

    Rectangle _selection;  // normalised, inside _area; Empty until the user drags one
    int _dpi;              // DPI of the monitor holding the selection centre (UI element sizes follow it)
    Font? _labelFont;
    int _labelFontDpi;
    bool _released;

    DragMode _drag;
    Point _dragStart;
    Rectangle _dragStartSelection;
    SelectionHandle _dragHandle;
    /// <summary>Set while text recognition runs: all input but Esc (cancel) is ignored meanwhile.</summary>
    CancellationTokenSource? _recognition;

    /// <summary>The last recognition (client coordinates) and the selection it was made for; reused while that stays.</summary>
    OcrResult? _textResult;
    Rectangle _textResultFor;
    /// <summary>Non-null in text mode: the recognized words are shown and picked; the pill offers copy / all / back.</summary>
    WordSelection? _words;
    /// <summary>When the pill last swapped between its normal and text-mode buttons (Environment.TickCount64).</summary>
    long _pillSwappedAt = long.MinValue / 2;

    public event Action? OverlayClosed;

    /// <param name="shot">The capture of <paramref name="virtualBounds"/> (Format32bppPArgb); the overlay owns and disposes it.</param>
    /// <param name="ocr">Text recognition (shared, not owned); null disables it.</param>
    public OverlayForm(Bitmap shot, Rectangle virtualBounds, AppSettings settings, OcrService? ocr = null)
    {
        if (shot.Size != virtualBounds.Size)
        {
            shot.Dispose();
            throw new ArgumentException("The capture must be exactly the size of the virtual screen.", nameof(shot));
        }

        _shot = shot;
        _virtualBounds = virtualBounds;
        _area = new Rectangle(Point.Empty, virtualBounds.Size);
        _settings = settings;
        _ocr = ocr;
        try
        {
            _dimmed = CreateDimmed(shot);
        }
        catch
        {
            // The overlay owns the capture from the moment it is handed over, also when construction fails.
            shot.Dispose();
            _buffers.Dispose();
            throw;
        }
        _buffers.MaximumBuffer = virtualBounds.Size; // keep one reusable back buffer instead of a temporary per paint

        _tools = new ToolController(_doc, _toolbar, shot, Invalidate);
        _tools.DocumentChanged += SyncUndoButton;
        _caretTimer.Tick += (_, _) => _tools.BlinkCaret();
        _tooltipTimer.Tick += (_, _) =>
        {
            _tooltipTimer.Stop();
            ChangeToolbar(t => t.ShowTooltip());
        };
        _spinnerTimer.Tick += (_, _) => ChangeToolbar(t => t.AdvanceSpinner());

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Text = "Lifeweaver";
        Bounds = virtualBounds;
        Cursor = Cursors.Cross;
        // Painting is buffered by hand (see OnPaint) so the back buffer is only as big as the dirty rectangle.
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
        SetStyle(ControlStyles.OptimizedDoubleBuffer, false);

        _dpi = DpiAt(ToVirtual(Cursor.Position));
    }

    // ---------------------------------------------------------------- window plumbing

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Window creation on a mixed-DPI desktop may have rescaled us; pin the window back onto the virtual screen.
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, _virtualBounds.X, _virtualBounds.Y,
            _virtualBounds.Width, _virtualBounds.Height, Win32.SWP_NOACTIVATE);
    }

    protected override void WndProc(ref Message m)
    {
        // Spanning monitors with different DPIs must not resize the window: swallow the DPI change.
        if (m.Msg == Win32.WM_DPICHANGED)
        {
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>
    /// Brings the overlay to the foreground after <c>Show()</c>, working around the foreground lock
    /// (the hotkey arrives while another app is active). Returns whether the overlay is now foreground.
    /// </summary>
    public bool ForceForeground() => ForceForeground(Handle);

    /// <summary>
    /// Whether a modal dialog (e.g. Save As) has disabled the overlay. Checks the native window state: a common
    /// dialog disables its owner with EnableWindow, which <see cref="Control.Enabled"/> does not reflect.
    /// </summary>
    public bool IsBlockedByModal => IsHandleCreated && !Win32.IsWindowEnabled(Handle);

    /// <summary>Brings the modal dialog that blocks the overlay to the foreground; does nothing if there is none.</summary>
    public void BringModalToFront()
    {
        IntPtr popup = Win32.GetLastActivePopup(Handle);
        if (popup != IntPtr.Zero && popup != Handle) ForceForeground(popup);
    }

    static bool ForceForeground(IntPtr hwnd)
    {
        Win32.TapUnassignedKey(); // being the last input source makes SetForegroundWindow allowed
        Win32.SetForegroundWindow(hwnd);
        IntPtr foreground = Win32.GetForegroundWindow();
        if (foreground == hwnd) return true;

        uint self = Win32.GetCurrentThreadId();
        uint other = foreground == IntPtr.Zero ? 0 : Win32.GetWindowThreadProcessId(foreground, out _);
        if (other != 0 && other != self && Win32.AttachThreadInput(self, other, true))
        {
            try
            {
                Win32.BringWindowToTop(hwnd);
                Win32.SetForegroundWindow(hwnd);
            }
            finally { Win32.AttachThreadInput(self, other, false); }
        }
        return Win32.GetForegroundWindow() == hwnd;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        ReleaseResources();
        OverlayClosed?.Invoke();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ReleaseResources();
        base.Dispose(disposing);
    }

    void ReleaseResources()
    {
        if (_released) return;
        _released = true;
        _recognition?.Cancel(); // its continuation sees _released and does nothing
        _shot.Dispose();
        _dimmed.Dispose();
        _buffers.Dispose();
        _labelFont?.Dispose();
        _caretTimer.Dispose();
        _tooltipTimer.Dispose();
        _spinnerTimer.Dispose();
        _tools.Dispose();
        _doc.Dispose();
        _toolbar.Dispose();
    }

    // ---------------------------------------------------------------- coordinates and monitors

    Point ToVirtual(Point desktop) => new(desktop.X - _virtualBounds.X, desktop.Y - _virtualBounds.Y);

    Point ClampToArea(Point p) =>
        new(SelectionMath.Clamp(p.X, 0, _area.Width), SelectionMath.Clamp(p.Y, 0, _area.Height));

    /// <summary>Effective DPI of the monitor at virtual-relative point <paramref name="p"/>.</summary>
    int DpiAt(Point p)
    {
        IntPtr monitor = Win32.MonitorFromPoint(new Win32.POINT(p.X + _virtualBounds.X, p.Y + _virtualBounds.Y), Win32.MONITOR_DEFAULTTONEAREST);
        return Win32.GetDpiForMonitor(monitor, Win32.MDT_EFFECTIVE_DPI, out uint dpi, out _) == 0 ? (int)dpi : 96;
    }

    /// <summary>Bounds of the monitor at virtual-relative point <paramref name="p"/>, in virtual-relative coordinates.</summary>
    Rectangle MonitorAt(Point p)
    {
        var bounds = Screen.FromPoint(new Point(p.X + _virtualBounds.X, p.Y + _virtualBounds.Y)).Bounds;
        bounds.Offset(-_virtualBounds.X, -_virtualBounds.Y);
        return bounds;
    }

    static Point Centre(Rectangle r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    // ---------------------------------------------------------------- selection

    /// <summary>The single place the selection changes: repaints only what the old and new selection touch.</summary>
    void SetSelection(Rectangle selection)
    {
        if (selection == _selection) return;
        if (_textResult is not null && selection != _textResultFor) _textResult = null; // recognized another region
        Rectangle dirty = ChromeBounds(_selection);
        _selection = selection;
        if (!selection.IsEmpty) _dpi = DpiAt(Centre(selection));
        dirty = UnionNonEmpty(dirty, ChromeBounds(selection));
        if (!dirty.IsEmpty) Invalidate(dirty);
        UpdateToolbar();
    }

    SelectionHandle HitTestSelection(Point p) =>
        SelectionMath.HitTest(_selection, p, Theme.EffectiveTolerance(_selection, _dpi));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _drag != DragMode.None || IsRecognizing) return;

        Point p = ClampToArea(e.Location);
        _tooltipTimer.Stop();
        ChangeToolbar(t => t.HideTooltip());
        if (_toolbar.Contains(p) || _toolbar.PaletteOpen)
        {
            // The second press of a double-click on «Текст» / «Назад» lands on whatever button the swapped pill has there.
            if (e.Clicks >= 2 && Environment.TickCount64 - _pillSwappedAt < SystemInformation.DoubleClickTime) return;
            ClickToolbar(p);
            return;
        }
        if (_words is not null)
        {
            PressWords(p, e.Clicks);
            return;
        }
        if (_tools.IsEditingText)
        {
            if (_tools.TextBoxContains(p)) return;
            CommitText();
            // A click elsewhere only commits; with the text tool, a click in the selection also starts the next text.
            if (_toolbar.Active != Tool.Text) return;
        }

        SelectionHandle handle = HitTestSelection(p);
        Tool tool = _toolbar.Active;
        _dragStart = p;
        if (handle == SelectionHandle.Move && tool != Tool.Select)
        {
            _tools.Press(tool, p, _selection);
            if (_tools.IsDrawing) _drag = DragMode.Draw;
            SyncCaretTimer();
        }
        else if (handle == SelectionHandle.None)
        {
            if (tool != Tool.Select && !_selection.IsEmpty) return; // drawing tools never start a new selection
            _drag = DragMode.Create; // a press outside the selection starts a new one
            SetSelection(Rectangle.Empty);
        }
        else
        {
            _drag = DragMode.Adjust;
            _dragHandle = handle;
            _dragStartSelection = _selection;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsRecognizing) return;
        switch (_drag)
        {
            case DragMode.Create:
                SetSelection(SelectionMath.Normalize(_dragStart, ClampToArea(e.Location)));
                break;
            case DragMode.Adjust:
                var delta = new Point(e.X - _dragStart.X, e.Y - _dragStart.Y);
                SetSelection(SelectionMath.Resize(_dragStartSelection, _dragHandle, delta, _area));
                break;
            case DragMode.Draw:
                _tools.Drag(ClampToArea(e.Location));
                break;
            case DragMode.Text:
                DragWords(ClampToArea(e.Location));
                break;
            default:
                UpdateHover(e.Location);
                UpdateCursor(e.Location);
                break;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (_drag == DragMode.Draw) _tools.Drag(ClampToArea(e.Location));
        EndDrag();
        UpdateCursor(e.Location);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        EndDrag(); // capture lost mid-drag (e.g. a system dialog): keep whatever selection or stroke we have
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        UpdateHover(new Point(int.MinValue, int.MinValue));
    }

    void EndDrag()
    {
        DragMode ended = _drag;
        _drag = DragMode.None;
        if (ended == DragMode.Draw) _tools.Release();
        if (ended == DragMode.Create) UpdateToolbar(); // the pill was hidden while the selection was dragged out
    }

    void UpdateCursor(Point p)
    {
        Tool tool = _toolbar.Active;
        Cursor cursor = IsRecognizing ? Cursors.AppStarting : _toolbar.Contains(p) ? Cursors.Default
            : _words is not null ? (_words.Result.WordAt(p) >= 0 ? Cursors.IBeam : Cursors.Default) : HitTestSelection(p) switch
        {
            SelectionHandle.Move when tool == Tool.Text => Cursors.IBeam,
            SelectionHandle.Move when tool != Tool.Select => Cursors.Cross,
            SelectionHandle.Move => Cursors.SizeAll,
            SelectionHandle.N or SelectionHandle.S => Cursors.SizeNS,
            SelectionHandle.E or SelectionHandle.W => Cursors.SizeWE,
            SelectionHandle.NW or SelectionHandle.SE => Cursors.SizeNWSE,
            SelectionHandle.NE or SelectionHandle.SW => Cursors.SizeNESW,
            SelectionHandle.None when tool != Tool.Select && !_selection.IsEmpty => Cursors.Default, // nothing happens there
            _ => Cursors.Cross,
        };
        if (Cursor != cursor) Cursor = cursor;
    }

    // ---------------------------------------------------------------- toolbar

    /// <summary>Shows the pill under a finished selection (not while a new one is dragged out), re-placed on every change.</summary>
    void UpdateToolbar() => ChangeToolbar(t =>
    {
        if (_selection.IsEmpty || _drag == DragMode.Create) t.Hide();
        else t.Layout(_selection, MonitorAt(Centre(_selection)), _dpi);
    });

    /// <summary>Applies <paramref name="change"/> and repaints what the toolbar covered before and after it.</summary>
    void ChangeToolbar(Action<Toolbar> change) => ChangeToolbar(t => { change(t); return true; });

    /// <summary>Like <see cref="ChangeToolbar(Action{Toolbar})"/>, repainting only when <paramref name="change"/> returns true.</summary>
    void ChangeToolbar(Func<Toolbar, bool> change)
    {
        Rectangle before = _toolbar.PaintBounds;
        if (!change(_toolbar)) return;
        Rectangle dirty = UnionNonEmpty(before, _toolbar.PaintBounds);
        if (!dirty.IsEmpty) Invalidate(dirty);
    }

    void UpdateHover(Point p)
    {
        ChangeToolbar(t => t.SetHover(p));
        if (!_toolbar.HasHoverTip) _tooltipTimer.Stop();
        else if (!_toolbar.TooltipShown && !_tooltipTimer.Enabled) _tooltipTimer.Start();
    }

    /// <summary>A press on the pill or while the palette is open (a press anywhere else just closes the palette).</summary>
    void ClickToolbar(Point p)
    {
        ToolbarHit hit = _toolbar.HitTest(p);
        // Colour and thickness also restyle the text being typed; every other click commits it first.
        if (hit.Kind is not (ToolbarHitKind.Color or ToolbarHitKind.Swatch or ToolbarHitKind.Width)) CommitText();
        if (hit.Kind != ToolbarHitKind.Color) ChangeToolbar(t => t.ClosePalette());

        switch (hit.Kind)
        {
            case ToolbarHitKind.Tool:
                SelectTool(hit.Tool);
                break;
            case ToolbarHitKind.Color:
                ChangeToolbar(t => t.TogglePalette());
                break;
            case ToolbarHitKind.Swatch:
                ChangeToolbar(t => t.Color = Theme.Palette[hit.Swatch]);
                _tools.RefreshText();
                break;
            case ToolbarHitKind.Width:
                ChangeToolbar(t => t.CycleWidth());
                _tools.RefreshText();
                break;
            case ToolbarHitKind.Ocr:
                RecognizeText();
                break;
            case ToolbarHitKind.Undo:
                Undo();
                break;
            case ToolbarHitKind.Copy:
                CopyAndClose();
                break;
            case ToolbarHitKind.Save:
                SaveAndClose();
                break;
            case ToolbarHitKind.Close:
                Close();
                break;
            case ToolbarHitKind.TextCopy when _words is not null:
                CopyWords(_words.CopyText);
                break;
            case ToolbarHitKind.TextAll when _words is not null:
                CopyWords(_words.Result.Text);
                break;
            case ToolbarHitKind.TextBack:
                ExitTextMode();
                break;
        }
    }

    /// <summary>Activates <paramref name="tool"/>, or goes back to moving the selection if it is already active.</summary>
    void SelectTool(Tool tool)
    {
        ChangeToolbar(t => t.ToggleTool(tool));
        UpdateCursor(PointToClient(Cursor.Position));
    }

    void SyncUndoButton() => ChangeToolbar(t =>
    {
        bool canUndo = _doc.Items.Count > 0;
        if (t.CanUndo == canUndo) return false;
        t.CanUndo = canUndo;
        return true;
    });

    // ---------------------------------------------------------------- text editing

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (!_tools.IsEditingText || IsRecognizing) return;
        _tools.Type(e.KeyChar); // WM_CHAR: the character of whatever keyboard layout is active
        e.Handled = true;
        RestartCaret();
    }

    void CommitText()
    {
        _tools.CommitText();
        SyncCaretTimer();
    }

    void SyncCaretTimer()
    {
        if (_tools.IsEditingText) RestartCaret();
        else _caretTimer.Stop();
    }

    /// <summary>Keeps the caret solid right after an edit; blinking resumes one interval later.</summary>
    void RestartCaret()
    {
        _caretTimer.Stop();
        _caretTimer.Start();
    }

    // ---------------------------------------------------------------- keys and commands

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.KeyCode) == Keys.T && (keyData & Keys.Control) != 0 && !IsAutoRepeat(msg))
            Log.Write($"overlay: {keyData} (selection {_selection}, recognizing {IsRecognizing}, typing {_tools.IsEditingText}, text mode {_words is not null}, drag {_drag})");
        // Holding a toggle must not flip text mode back and forth (or go back and then close the overlay).
        if (IsAutoRepeat(msg) && (keyData == (Keys.Control | Keys.T) || keyData == Keys.Escape && (_words is not null || IsRecognizing)))
            return true;
        if (IsRecognizing)
        {
            if (keyData == Keys.Escape) CancelRecognition();
            else if (keyData == (Keys.Alt | Keys.F4)) return base.ProcessCmdKey(ref msg, keyData);
            return true;
        }
        if (_words is not null)
        {
            switch (keyData)
            {
                case Keys.Escape:
                case Keys.Control | Keys.T:
                    ExitTextMode();
                    break;
                case Keys.Control | Keys.C:
                case Keys.Enter:
                    CopyWords(_words.CopyText);
                    break;
                case Keys.Control | Keys.A:
                    ChangeWords(w => w.SelectAll());
                    break;
                case Keys.Alt | Keys.F4:
                    return base.ProcessCmdKey(ref msg, keyData);
            }
            return true; // tools, undo, save… do not apply to the words
        }
        if (_tools.IsEditingText)
        {
            switch (keyData)
            {
                case Keys.Escape: // commits only; the overlay stays open
                    CommitText();
                    return true;
                case Keys.Enter:
                case Keys.Shift | Keys.Enter:
                    _tools.NewLine();
                    RestartCaret();
                    return true;
                case Keys.Back:
                    _tools.Backspace();
                    RestartCaret();
                    return true;
                case Keys.Control | Keys.Z: // no undo while typing
                    return true;
                case Keys.Control | Keys.C:
                case Keys.Control | Keys.S:
                case Keys.Control | Keys.Shift | Keys.S:
                case Keys.Control | Keys.T:
                    CommitText(); // then copy / save / recognize below
                    break;
                default:
                    return base.ProcessCmdKey(ref msg, keyData); // characters arrive in OnKeyPress
            }
        }

        switch (keyData)
        {
            case Keys.Escape:
                if (_toolbar.PaletteOpen) ChangeToolbar(t => t.ClosePalette());
                else Close(); // always works, also with no selection
                return true;
            case Keys.Control | Keys.C:
            case Keys.Enter:
                CopyAndClose();
                return true;
            case Keys.Control | Keys.S:
                SaveAndClose();
                return true;
            case Keys.Control | Keys.Shift | Keys.S:
                SaveAs();
                return true;
            case Keys.Control | Keys.Z:
                Undo();
                return true;
            case Keys.Control | Keys.T:
                RecognizeText();
                return true;
        }
        if (Toolbar.ToolForKey(keyData) is Tool tool)
        {
            SelectTool(tool);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>A WM_KEYDOWN / WM_SYSKEYDOWN generated by holding the key (lParam bit 30: the key was already down).</summary>
    internal static bool IsAutoRepeat(Message msg) =>
        msg.Msg is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN && ((long)msg.LParam & (1L << 30)) != 0;

    void Undo()
    {
        if (_selection.IsEmpty || _doc.Items.Count == 0) return;
        // Annotations are painted clipped to the selection.
        Rectangle dirty = Rectangle.Intersect(_doc.Items[^1].Bounds, _selection);
        _doc.Undo();
        if (!dirty.IsEmpty) Invalidate(dirty);
        SyncUndoButton();
    }

    void CopyAndClose()
    {
        if (_selection.IsEmpty) return;
        if (CaptureActions.Copy(ComposeSelection)) Close();
    }

    void SaveAndClose()
    {
        if (_selection.IsEmpty) return;
        if (CaptureActions.Save(ComposeSelection, _settings.SaveFolder, _capturedAt)) Close();
    }

    void SaveAs()
    {
        if (_selection.IsEmpty) return;
        if (CaptureActions.SaveAs(this, ComposeSelection, _settings.SaveFolder, _capturedAt)) Close();
    }

    bool IsRecognizing => _recognition is not null;

    /// <summary>
    /// Recognizes the text in the selection of the raw capture (annotations are not part of it) on a background
    /// thread and enters text mode to pick what to copy. The result is kept for the selection, so going back and
    /// in again does not recognize anew. No text or an error leave the overlay as it was, with a toast.
    /// </summary>
    async void RecognizeText()
    {
        string? skip = _selection.IsEmpty ? "no selection" : _ocr is null ? "OCR unavailable" : IsRecognizing ? "already recognizing"
            : _drag != DragMode.None ? $"dragging ({_drag})" : _released ? "overlay closed" : _words is not null ? "already in text mode" : null;
        if (skip is not null)
        {
            Log.Write($"text recognition not started: {skip}");
            return;
        }
        if (_textResult is not null && _textResultFor == _selection)
        {
            EnterTextMode();
            return;
        }

        Rectangle region = _selection;
        BgrImage image;
        try { image = BgrImage.FromBitmap(_shot, region); }
        catch (Exception ex)
        {
            Log.Error("copying the selection for text recognition failed", ex);
            Toast.Show(RecognitionFailedText, error: true);
            return;
        }

        var recognition = _recognition = new CancellationTokenSource();
        _tooltipTimer.Stop();
        ChangeToolbar(t => t.ShowStatus(RecognizingText));
        _spinnerTimer.Start();
        UpdateCursor(PointToClient(Cursor.Position));

        OcrResult? result = null;
        Exception? error = null;
        try { result = await _ocr!.RecognizeAsync(image, recognition.Token); }
        catch (OperationCanceledException) when (recognition.IsCancellationRequested) { /* Esc or the overlay closed */ }
        catch (Exception ex) { error = ex; }

        bool cancelled = recognition.IsCancellationRequested;
        recognition.Dispose();
        if (cancelled || _released) return; // Esc already gave the overlay back; a closed overlay shows nothing
        EndRecognition();

        if (error is not null)
        {
            Log.Error("text recognition failed", error);
            Toast.Show(error is OcrRuntimeMissingException ? VcRuntimeMissingText : RecognitionFailedText, error: true);
        }
        else if (result is null || result.IsEmpty) Toast.Show(NoTextFoundText);
        else if (_selection == region) // input is blocked while recognizing, so this always holds
        {
            _textResult = result.Offset(region.X, region.Y);
            _textResultFor = region;
            EnterTextMode();
        }
    }

    /// <summary>Esc while recognizing: the overlay is usable again at once; the running recognition's result is discarded.</summary>
    void CancelRecognition()
    {
        _recognition?.Cancel();
        EndRecognition();
    }

    void EndRecognition()
    {
        _recognition = null;
        _spinnerTimer.Stop();
        ChangeToolbar(t => t.HideStatus());
        UpdateCursor(PointToClient(Cursor.Position));
    }

    // ---------------------------------------------------------------- text mode

    void EnterTextMode()
    {
        CommitText();
        _tooltipTimer.Stop();
        _words = new WordSelection(_textResult!);
        _pillSwappedAt = Environment.TickCount64;
        ChangeToolbar(t =>
        {
            t.HideTooltip();
            t.ClosePalette();
            t.TextMode = true;
        });
        UpdateToolbar();
        Invalidate(_selection);
        UpdateCursor(PointToClient(Cursor.Position));
    }

    /// <summary>"Назад" / Esc: the normal pill again; annotations and the recognized text (for next time) are kept.</summary>
    void ExitTextMode()
    {
        if (_words is null) return;
        _words = null;
        _pillSwappedAt = Environment.TickCount64;
        if (_drag == DragMode.Text) _drag = DragMode.None;
        _tooltipTimer.Stop();
        ChangeToolbar(t =>
        {
            t.HideTooltip();
            t.TextMode = false;
        });
        UpdateToolbar();
        Invalidate(_selection);
        UpdateCursor(PointToClient(Cursor.Position));
    }

    /// <summary>A press in text mode: a word, a double-click (its line), Shift (extend) or empty space (clear), then drag.</summary>
    void PressWords(Point p, int clicks)
    {
        OcrResult result = _words!.Result;
        int hit = result.WordAt(p);
        if (clicks >= 2 && hit >= 0) ChangeWords(w => w.SelectLine(hit));
        else if ((ModifierKeys & Keys.Shift) != 0) ChangeWords(w => w.ExtendTo(result.NearestWord(p)));
        else
        {
            ChangeWords(w => { if (hit >= 0) w.Click(hit); else w.Clear(); });
            _drag = DragMode.Text;
            _dragStart = p;
        }
    }

    /// <summary>Dragging selects from the word nearest the press to the word nearest the pointer, in reading order.</summary>
    void DragWords(Point p)
    {
        OcrResult result = _words!.Result;
        Size slop = SystemInformation.DragSize;
        if (_words.IsEmpty && Math.Abs(p.X - _dragStart.X) <= slop.Width / 2 && Math.Abs(p.Y - _dragStart.Y) <= slop.Height / 2) return;
        ChangeWords(w =>
        {
            if (w.IsEmpty) w.Click(result.NearestWord(_dragStart));
            w.ExtendTo(result.NearestWord(p));
        });
    }

    /// <summary>Applies <paramref name="change"/> and repaints just the words whose selected state flipped.</summary>
    void ChangeWords(Action<WordSelection> change)
    {
        var words = _words!;
        if (words.Result.IsEmpty) return;
        int first = words.First, last = words.Last;
        change(words);
        for (int i = 0; i < words.Result.Words.Count; i++)
        {
            bool was = i >= first && i <= last && first >= 0;
            if (was != words.Contains(i)) Invalidate(WordPaintBounds(words.Result.Words[i].Bounds));
        }
    }

    void CopyWords(string text)
    {
        if (text.Length > 0 && CaptureActions.CopyText(text)) Close();
    }

    /// <summary>A word's outline box: the recognized box itself (it already has margins; neighbouring words and lines
    /// only touch), so what is outlined is exactly what <see cref="OcrResult.WordAt"/> hits.</summary>
    static Rectangle WordBox(Rectangle word) => word;

    /// <summary>Everything painted for a word (box plus its outline strokes).</summary>
    Rectangle WordPaintBounds(Rectangle word) => Rectangle.Intersect(Rectangle.Inflate(WordBox(word), 3, 3), _selection);

    /// <summary>Text mode: the selection outside the words dimmed a bit more, selected words filled with the accent,
    /// and every word outlined dark-then-light so it reads on light and dark captures alike.</summary>
    void PaintWords(Graphics g, WordSelection words, Rectangle clip)
    {
        Rectangle area = Rectangle.Intersect(_selection, clip);
        if (area.IsEmpty) return;
        var state = g.Save();
        g.SetClip(area);
        int radius = Math.Max(2, Theme.Scale(3, _dpi));
        var visible = new List<(int Index, Rectangle Box)>();
        for (int i = 0; i < words.Result.Words.Count; i++)
        {
            Rectangle box = WordBox(words.Result.Words[i].Bounds);
            if (Rectangle.Inflate(box, 3, 3).IntersectsWith(area)) visible.Add((i, box));
        }

        // One path: the area plus every word box; the alternate fill leaves the (non-overlapping) boxes as holes.
        using (var dimmed = new GraphicsPath(FillMode.Alternate))
        {
            dimmed.AddRectangle(area);
            foreach (var (_, box) in visible) dimmed.AddRectangle(box);
            using var dim = new SolidBrush(TextModeDim);
            g.FillPath(dim, dimmed);
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(WordSelectedFill);
        using var dark = new Pen(WordOutlineDark, 3f);
        using var light = new Pen(WordOutlineLight, 1f);
        foreach (var (i, box) in visible)
        {
            using var path = Theme.RoundedRect(box, radius);
            if (words.Contains(i)) g.FillPath(fill, path);
            g.DrawPath(dark, path);
            g.DrawPath(light, path);
        }
        g.Restore(state);
    }

    /// <summary>The selection cropped from the frozen capture with all annotations burnt in (caller disposes).</summary>
    Bitmap ComposeSelection() => _doc.Compose(_shot, _selection);

    // ---------------------------------------------------------------- painting

    protected override void OnPaintBackground(PaintEventArgs e) { /* everything is painted in OnPaint */ }

    protected override void OnPaint(PaintEventArgs e)
    {
        Rectangle clip = Rectangle.Intersect(e.ClipRectangle, _area);
        if (clip.IsEmpty || _released) return;
        // The buffer covers only the dirty rectangle; its Graphics is pre-translated, so we draw in client coordinates.
        using var buffer = _buffers.Allocate(e.Graphics, clip);
        PaintScene(buffer.Graphics, clip);
        buffer.Render(e.Graphics);
    }

    /// <summary>Layers, bottom to top: dimmed capture, undimmed capture + annotations inside the selection,
    /// annotation preview and text editor, recognized words (text mode), selection chrome (border, handles, size label), toolbar.</summary>
    void PaintScene(Graphics g, Rectangle clip)
    {
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(_dimmed, clip, clip, GraphicsUnit.Pixel);
        if (_selection.IsEmpty) return;

        Rectangle inside = Rectangle.Intersect(_selection, clip);
        if (!inside.IsEmpty) g.DrawImage(_shot, inside, inside, GraphicsUnit.Pixel);
        g.CompositingMode = CompositingMode.SourceOver;
        g.PixelOffsetMode = PixelOffsetMode.Default;

        PaintAnnotations(g);
        _tools.Paint(g, _selection);
        if (_words is not null) PaintWords(g, _words, clip);
        PaintSelectionChrome(g);
        _toolbar.Paint(g);
    }

    void PaintAnnotations(Graphics g)
    {
        if (_doc.Items.Count == 0) return;
        var state = g.Save();
        g.SetClip(_selection);
        _doc.DrawAll(g, _shot);
        g.Restore(state);
    }

    void PaintSelectionChrome(Graphics g)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half; // coordinates are pixel edges, so the border sits just outside the selection

        float border = Theme.Scale(Theme.SelectionBorder, _dpi);
        using (var pen = new Pen(Theme.Accent, border))
            g.DrawRectangle(pen, _selection.X - border / 2, _selection.Y - border / 2, _selection.Width + border, _selection.Height + border);

        using (var fill = new SolidBrush(Color.White))
        using (var outline = new Pen(Theme.Accent, 1f))
        {
            foreach (var h in HandleRects(_selection))
            {
                g.FillRectangle(fill, h);
                g.DrawRectangle(outline, h.X + 0.5f, h.Y + 0.5f, h.Width - 1, h.Height - 1);
            }
        }

        PaintSizeLabel(g);
        g.Restore(state);
    }

    void PaintSizeLabel(Graphics g)
    {
        Rectangle box = LabelBounds(_selection);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using (var path = Theme.RoundedRect(box, Theme.Scale(4, _dpi)))
        using (var back = new SolidBrush(Color.FromArgb(220, 0x1F, 0x1F, 0x23)))
            g.FillPath(back, path);
        using var text = new SolidBrush(Color.White);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(LabelText(_selection), LabelFont, text, box, format);
    }

    /// <summary>The 8 handle squares centred on the corners and edge midpoints.</summary>
    Rectangle[] HandleRects(Rectangle s)
    {
        int size = Theme.Scale(Theme.HandleSize, _dpi), half = size / 2;
        int cx = s.X + s.Width / 2, cy = s.Y + s.Height / 2;
        Point[] centres =
        [
            new(s.Left, s.Top), new(cx, s.Top), new(s.Right, s.Top),
            new(s.Left, cy), new(s.Right, cy),
            new(s.Left, s.Bottom), new(cx, s.Bottom), new(s.Right, s.Bottom),
        ];
        return Array.ConvertAll(centres, c => new Rectangle(c.X - half, c.Y - half, size, size));
    }

    static string LabelText(Rectangle s) => $"{s.Width} × {s.Height}";

    Font LabelFont
    {
        get
        {
            if (_labelFont is null || _labelFontDpi != _dpi)
            {
                _labelFont?.Dispose();
                _labelFont = new Font("Segoe UI", Theme.Scale(Theme.LabelFontPx, _dpi), FontStyle.Regular, GraphicsUnit.Pixel);
                _labelFontDpi = _dpi;
            }
            return _labelFont;
        }
    }

    /// <summary>Size label box: above the top-left corner, or just inside it when there is no room on the monitor.</summary>
    Rectangle LabelBounds(Rectangle s)
    {
        Size text = TextRenderer.MeasureText(LabelText(s), LabelFont);
        int w = text.Width + 2 * Theme.Scale(4, _dpi), h = text.Height + Theme.Scale(2, _dpi);
        int gap = Theme.Scale(Theme.LabelGap, _dpi);
        Rectangle monitor = MonitorAt(s.Location);

        int y = s.Y - gap - h;
        if (y < monitor.Top) y = s.Y + gap;
        int x = SelectionMath.Clamp(s.X, monitor.Left, monitor.Right - w);
        return new Rectangle(x, y, w, h);
    }

    /// <summary>Everything painted for selection <paramref name="s"/> beyond the plain capture: border, handles, label.</summary>
    Rectangle ChromeBounds(Rectangle s)
    {
        if (s.IsEmpty) return Rectangle.Empty;
        int pad = Theme.Scale(Theme.HandleSize, _dpi) / 2 + (int)Math.Ceiling(Theme.Scale(Theme.SelectionBorder, _dpi)) + 2;
        Rectangle label = LabelBounds(s);
        label.Inflate(1, 1);
        return Rectangle.Union(Rectangle.Inflate(s, pad, pad), label);
    }

    static Rectangle UnionNonEmpty(Rectangle a, Rectangle b) =>
        a.IsEmpty ? b : b.IsEmpty ? a : Rectangle.Union(a, b);

    static Bitmap CreateDimmed(Bitmap shot)
    {
        var dimmed = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppPArgb);
        try
        {
            var all = new Rectangle(0, 0, shot.Width, shot.Height);
            using var g = Graphics.FromImage(dimmed);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(shot, all, all, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;
            using var dim = new SolidBrush(Theme.Dim);
            g.FillRectangle(dim, all);
            return dimmed;
        }
        catch
        {
            dimmed.Dispose();
            throw;
        }
    }
}
