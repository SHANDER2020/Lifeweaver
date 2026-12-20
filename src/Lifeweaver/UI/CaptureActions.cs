using System.Drawing.Imaging;
using Lifeweaver.Core;

namespace Lifeweaver.UI;

/// <summary>
/// The overlay's output commands: clipboard (image or recognized text), instant save, Save As. Each shows the success or error toast and
/// returns true only on success (the caller then closes the overlay; on failure the overlay must stay open).
/// <c>compose</c> produces the final image and is called at most once, only when it is actually needed.
/// </summary>
internal static class CaptureActions
{
    const string CopiedText = "✓ Скопійовано";
    const string TextCopiedText = "✓ Текст скопійовано";
    const string SavedText = "✓ Збережено";
    const string CopyFailedText = "✕ Не вдалося скопіювати";
    const string SaveFailedText = "✕ Не вдалося зберегти";

    public static bool Copy(Func<Bitmap> compose)
    {
        bool copied;
        try
        {
            using var image = compose();
            SetClipboard(image);
            copied = true;
        }
        catch (Exception ex) // any failure (compose, clipboard busy or refusing the data) must leave the overlay open
        {
            Log.Error("copying to the clipboard failed", ex);
            copied = false;
        }
        Toast.Show(copied ? CopiedText : CopyFailedText, error: !copied);
        return copied;
    }

    /// <summary>Puts recognized <paramref name="text"/> on the clipboard (Unicode text), with the same retries as an image.</summary>
    public static bool CopyText(string text)
    {
        try
        {
            Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), copy: true, retryTimes: 5, retryDelay: 50);
        }
        catch (Exception ex) // clipboard busy or refusing the data: the overlay stays open
        {
            Log.Error("copying the recognized text to the clipboard failed", ex);
            Toast.Show(CopyFailedText, error: true);
            return false;
        }
        Toast.Show(TextCopiedText);
        return true;
    }

    /// <summary>PNG into <paramref name="folder"/> (created if missing) under the next free capture-time name.</summary>
    public static bool Save(Func<Bitmap> compose, string folder, DateTime capturedAt)
    {
        try
        {
            Directory.CreateDirectory(folder);
            string path = FileNaming.NextPath(folder, capturedAt, File.Exists);
            WriteImage(compose, path, ImageFormat.Png, FileMode.CreateNew);
        }
        catch (Exception ex) // any failure (missing drive, no access, disk full, bad path) must leave the overlay open
        {
            Log.Error("saving the screenshot failed", ex);
            Toast.Show(SaveFailedText, error: true);
            return false;
        }
        Toast.Show(SavedText);
        return true;
    }

    /// <summary>PNG/JPG Save As dialog owned by <paramref name="owner"/> (so it shows above the topmost overlay).
    /// Cancelling returns false without a toast.</summary>
    public static bool SaveAs(IWin32Window owner, Func<Bitmap> compose, string folder, DateTime capturedAt)
    {
        try { Directory.CreateDirectory(folder); }
        catch (Exception) { /* the dialog falls back to its own default folder */ }

        using var dialog = new SaveFileDialog
        {
            Filter = "PNG (*.png)|*.png|JPEG (*.jpg)|*.jpg;*.jpeg",
            DefaultExt = "png",
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = folder,
            FileName = Path.GetFileName(FileNaming.NextPath(folder, capturedAt, File.Exists)),
            RestoreDirectory = true, // the chosen folder must not become the current directory (see WorkingDirectory)
        };
        var answer = dialog.ShowDialog(owner);
        App.WorkingDirectory.Pin();
        if (answer != DialogResult.OK) return false;

        string ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
        var format = ext is ".jpg" or ".jpeg" ? ImageFormat.Jpeg : ImageFormat.Png;
        try
        {
            WriteImage(compose, dialog.FileName, format, FileMode.Create); // overwrite was confirmed in the dialog
        }
        catch (Exception ex)
        {
            Log.Error("saving the screenshot (Save As) failed", ex);
            Toast.Show(SaveFailedText, error: true);
            return false;
        }
        Toast.Show(SavedText);
        return true;
    }

    /// <summary>Puts <paramref name="image"/> on the clipboard (same data as <c>Clipboard.SetImage</c>),
    /// retrying 5 times 50 ms apart while another app holds the clipboard open. Throws on failure.</summary>
    static void SetClipboard(Image image)
    {
        var data = new DataObject();
        data.SetData(DataFormats.Bitmap, autoConvert: true, image);
        Clipboard.SetDataObject(data, copy: true, retryTimes: 5, retryDelay: 50);
    }

    /// <summary>Writes the composed image; a file this call created is removed again if writing fails.</summary>
    static void WriteImage(Func<Bitmap> compose, string path, ImageFormat format, FileMode mode)
    {
        using var image = compose();
        FileStream? stream = null;
        try
        {
            stream = new FileStream(path, mode, FileAccess.Write, FileShare.None);
            image.Save(stream, format);
        }
        catch
        {
            if (stream is not null)
            {
                stream.Dispose();
                stream = null;
                try { File.Delete(path); } catch (Exception) { /* best effort */ }
            }
            throw;
        }
        finally { stream?.Dispose(); }
    }
}
