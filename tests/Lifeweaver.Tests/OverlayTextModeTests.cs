using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Windows.Forms;
using Lifeweaver.Core;
using Lifeweaver.Ocr;
using Lifeweaver.UI;

namespace Lifeweaver.Tests;

/// <summary>
/// Drives the overlay's keyboard handling headlessly: the form is constructed (and gets a window handle) but is
/// never shown. Runs on an STA thread with a WinForms synchronization context pumped by hand.
/// </summary>
public class OverlayTextModeTests
{
    sealed class FakeEngine : IOcrEngine
    {
        public int Calls;
        public OcrResult Recognize(BgrImage image, CancellationToken cancel = default)
        {
            Interlocked.Increment(ref Calls);
            return new OcrResult(
            [
                new("one", new Rectangle(2, 2, 20, 10), 0),
                new("two", new Rectangle(30, 2, 20, 10), 0),
                new("three", new Rectangle(2, 20, 30, 10), 1),
            ]);
        }
        public void Dispose() { }
    }

    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                body();
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "the STA test thread hung");
        if (failure is not null) throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    static bool Key(OverlayForm form, Keys keys, bool repeat = false)
    {
        IntPtr lParam = repeat ? (IntPtr)(1 << 30) : IntPtr.Zero; // bit 30: the key was already down
        var args = new object[] { Message.Create(IntPtr.Zero, 0x0100 /* WM_KEYDOWN */, IntPtr.Zero, lParam), keys };
        return (bool)typeof(OverlayForm).GetMethod("ProcessCmdKey", Private)!.Invoke(form, args)!;
    }

    static T Field<T>(OverlayForm form, string name) => (T)typeof(OverlayForm).GetField(name, Private)!.GetValue(form)!;

    static void PumpUntil(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            Application.DoEvents();
            Thread.Sleep(5);
        }
    }

    [Fact]
    public void CtrlT_WithASelection_RecognizesAndEntersTextMode_EscGoesBack_CtrlTReusesTheResult()
    {
        RunSta(() =>
        {
            var engine = new FakeEngine();
            using var ocr = new OcrService(() => engine, TimeSpan.FromMinutes(5));
            var bounds = new Rectangle(0, 0, 200, 120);
            using var form = new OverlayForm(new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb), bounds, new AppSettings(), ocr);
            typeof(OverlayForm).GetMethod("SetSelection", Private)!.Invoke(form, [new Rectangle(40, 30, 100, 60)]);

            Assert.True(Key(form, Keys.Control | Keys.T));
            Assert.NotNull(Field<CancellationTokenSource?>(form, "_recognition")); // recognizing: the key reached RecognizeText
            PumpUntil(() => Field<WordSelection?>(form, "_words") is not null);

            var words = Field<WordSelection>(form, "_words");
            Assert.Equal(1, engine.Calls);
            Assert.Null(Field<CancellationTokenSource?>(form, "_recognition"));
            Assert.Equal(new Rectangle(42, 32, 20, 10), words.Result.Words[0].Bounds); // capture → overlay coordinates
            Assert.True(Field<Toolbar>(form, "_toolbar").TextMode);
            Assert.False(form.Visible);

            Assert.True(Key(form, Keys.Control | Keys.A));
            Assert.Equal("one two\r\nthree", words.SelectedText);
            Assert.True(Key(form, Keys.Control | Keys.Z)); // swallowed in text mode
            Assert.True(Key(form, Keys.R));                // no tool switching either

            Assert.True(Key(form, Keys.Escape)); // back: the overlay stays open, the normal pill returns
            Assert.Null(Field<WordSelection?>(form, "_words"));
            Assert.False(Field<Toolbar>(form, "_toolbar").TextMode);
            Assert.False(form.IsDisposed);

            Assert.True(Key(form, Keys.Control | Keys.T)); // same selection: the cached words, at once
            Assert.NotNull(Field<WordSelection?>(form, "_words"));
            Assert.Equal(1, engine.Calls);

            Assert.True(Key(form, Keys.Control | Keys.T)); // Ctrl+T toggles back as well
            Assert.Null(Field<WordSelection?>(form, "_words"));

            Assert.True(Key(form, Keys.Control | Keys.T, repeat: true)); // holding Ctrl+T: repeats change nothing
            Assert.Null(Field<WordSelection?>(form, "_words"));
            Assert.True(Key(form, Keys.Control | Keys.T));
            Assert.True(Key(form, Keys.Control | Keys.T, repeat: true));
            Assert.True(Key(form, Keys.Escape, repeat: true)); // a held Esc neither leaves text mode nor closes
            Assert.NotNull(Field<WordSelection?>(form, "_words"));
            Assert.True(Key(form, Keys.Escape));
            Assert.Null(Field<WordSelection?>(form, "_words"));

            typeof(OverlayForm).GetMethod("SetSelection", Private)!.Invoke(form, [new Rectangle(40, 30, 101, 60)]);
            Assert.Null(Field<OcrResult?>(form, "_textResult")); // another region: recognized anew next time
        });
    }

    [Fact]
    public void CtrlT_WithoutASelection_DoesNothing()
    {
        RunSta(() =>
        {
            var engine = new FakeEngine();
            using var ocr = new OcrService(() => engine, TimeSpan.FromMinutes(5));
            var bounds = new Rectangle(0, 0, 200, 120);
            using var form = new OverlayForm(new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb), bounds, new AppSettings(), ocr);

            Assert.True(Key(form, Keys.Control | Keys.T));
            Assert.Null(Field<CancellationTokenSource?>(form, "_recognition"));
            Assert.Equal(0, engine.Calls);
        });
    }
}
