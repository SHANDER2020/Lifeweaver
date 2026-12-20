using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using ImageMagick;
using Lifeweaver.Converter;

namespace Lifeweaver.Tests;

/// <summary>
/// Configuration files an attacker could plant where ImageMagick looks for them, set up before any test runs (and so
/// before ImageMagick loads in this test host): a policy.xml denying PNG and a log.xml writing a file, in a folder
/// that MAGICK_CONFIGURE_PATH, MAGICK_HOME, XDG_CONFIG_HOME, LOCALAPPDATA (…\ImageMagick) and HOME point at, and in
/// the current directory. Every converter test then runs against them; <see cref="MagickSandboxTests"/> checks that
/// none was honoured.
/// </summary>
static class PlantedConfiguration
{
    public static readonly string Root = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "planted-" + Guid.NewGuid().ToString("N"));
    public static string LogMarker => Path.Combine(Root, "written-by-planted-log.txt");
    public static string StartDirectory => Path.Combine(Root, "cwd");

    [ModuleInitializer] // before any test loads ImageMagick, whatever the test order
    internal static void Plant()
    {
        foreach (var old in Directory.Exists(Path.GetDirectoryName(Root)) ? Directory.GetDirectories(Path.GetDirectoryName(Root)!, "planted-*") : [])
            try { Directory.Delete(old, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }

        string policy = """
            <policymap>
              <policy domain="coder" rights="none" pattern="PNG"/>
              <policy domain="coder" rights="none" pattern="WEBP"/>
            </policymap>
            """;
        string log = $"""
            <logmap>
              <log events="All"/>
              <log output="file"/>
              <log filename="{LogMarker.Replace('\\', '/')}"/>
              <log format="%e"/>
            </logmap>
            """;
        string[] folders =
        [
            Path.Combine(Root, "configure"),            // MAGICK_CONFIGURE_PATH
            Path.Combine(Root, "home"),                 // MAGICK_HOME
            Path.Combine(Root, "xdg", "ImageMagick"),   // XDG_CONFIG_HOME
            Path.Combine(Root, "local", "ImageMagick"), // LOCALAPPDATA
            Path.Combine(Root, "profile", ".config", "ImageMagick"), // HOME
            StartDirectory,                             // the current directory
        ];
        foreach (var folder in folders)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "policy.xml"), policy);
            File.WriteAllText(Path.Combine(folder, "log.xml"), log);
        }
        Environment.SetEnvironmentVariable("MAGICK_CONFIGURE_PATH", folders[0]);
        Environment.SetEnvironmentVariable("MAGICK_HOME", folders[1]);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", Path.Combine(Root, "xdg"));
        Environment.SetEnvironmentVariable("LOCALAPPDATA", Path.Combine(Root, "local"));
        Environment.SetEnvironmentVariable("HOME", Path.Combine(Root, "profile"));
        Environment.SetEnvironmentVariable("MAGICK_DEBUG", "All");
        Environment.SetEnvironmentVariable("MAGICK_TMPDIR", Root);
        Environment.CurrentDirectory = StartDirectory;
    }
}

public sealed class MagickSandboxTests : IDisposable
{
    static readonly string NativeDirectory = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "magick");
    readonly string _dir = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", "sandbox-" + Guid.NewGuid().ToString("N"));

    public MagickSandboxTests()
    {
        MagickConverter.EnsureLoaded(NativeDirectory);
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    string P(string name) => Path.Combine(_dir, name);

    string MakePng(string name)
    {
        using var img = ConverterEndToEndTests.Gradient(40, 30, alpha: false);
        img.Write(P(name), MagickFormat.Png);
        return P(name);
    }

    [Fact]
    public void PlantedPolicyAndLog_InEveryConfigurationPlaceAndTheCurrentDirectory_AreIgnored()
    {
        Assert.True(File.Exists(Path.Combine(PlantedConfiguration.StartDirectory, "log.xml")), "the plants are in place");

        // The planted policies deny PNG and WebP: both still work.
        string png = MakePng("in.png");
        var result = ConvertJob.Run([png], new ConvertRequest(TargetFormat.WebP, 80, null, 1), new MagickConverter(), null, null, default);
        Assert.Equal(1, result.Converted);
        Assert.Equal("PNG", MagickConverter.Probe(png).Format);

        // The planted log.xml would have written its file on the first logged event.
        Assert.False(File.Exists(PlantedConfiguration.LogMarker), "a planted log.xml was honoured");

        string config = Path.Combine(NativeDirectory, MagickSandbox.ConfigSubdirectory);
        Assert.Equal(config, Environment.GetEnvironmentVariable("MAGICK_CONFIGURE_PATH"));
        Assert.Equal(config, Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"));
        Assert.Equal(Path.Combine(NativeDirectory, MagickSandbox.TempSubdirectory), Environment.GetEnvironmentVariable("MAGICK_TEMPORARY_PATH"));
        foreach (var name in new[] { "MAGICK_HOME", "MAGICK_DEBUG", "MAGICK_TMPDIR", "HOME" })
            Assert.Null(Environment.GetEnvironmentVariable(name));
        Assert.NotEqual(Path.GetFullPath(PlantedConfiguration.StartDirectory), Path.GetFullPath(Environment.CurrentDirectory));
    }

    [Fact]
    public void ThePolicy_IsTheEmbeddedOne()
    {
        string written = Path.Combine(NativeDirectory, MagickSandbox.ConfigSubdirectory, MagickSandbox.PolicyFileName);
        Assert.Equal(SHA256.HashData(MagickSandbox.ReadPolicy()), SHA256.HashData(File.ReadAllBytes(written)));
        Assert.Equal([MagickSandbox.PolicyFileName], Directory.GetFiles(Path.GetDirectoryName(written)!).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("xc:red")]
    [InlineData("gradient:red-blue")]
    [InlineData("rose:")]
    [InlineData("logo:")]
    public void ThePolicy_DeniesPseudoFormats(string spec) =>
        Assert.Throws<MagickPolicyErrorException>(() => new MagickImage(spec));

    [Fact]
    public void ThePolicy_DeniesFileListIndirection()
    {
        string png = MakePng("listed.png");
        File.WriteAllText(P("list.txt"), png);
        Assert.Throws<MagickPolicyErrorException>(() => new MagickImage("@" + P("list.txt")));
    }

    [Theory]
    [InlineData(MagickFormat.Svg)]
    [InlineData(MagickFormat.Mvg)]
    [InlineData(MagickFormat.Msl)]
    [InlineData(MagickFormat.Txt)]
    [InlineData(MagickFormat.Pdf)]
    [InlineData(MagickFormat.Ps)]
    [InlineData(MagickFormat.Https)]
    [InlineData(MagickFormat.Xps)]
    public void ThePolicy_DeniesScriptAndReferenceCoders(MagickFormat format)
    {
        using var stream = new MemoryStream("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"4\" height=\"4\"/>"u8.ToArray());
        Assert.Throws<MagickPolicyErrorException>(() => new MagickImage(stream, new MagickReadSettings { Format = format }));
    }

    /// <summary>The review's cases: scripts named like pictures, each reaching for msl: (writes a file) or ephemeral: (deletes one).</summary>
    [Fact]
    public void ScriptsDisguisedAsPictures_NeverReachTheirCoders()
    {
        string written = P("pwned.png").Replace('\\', '/');
        string victim1 = P("victim1.txt"), victim2 = P("victim2.txt");
        File.WriteAllText(victim1, "x");
        File.WriteAllText(victim2, "x");
        string msl = P("a.msl").Replace('\\', '/');
        File.WriteAllText(msl, $"<?xml version=\"1.0\"?>\n<image>\n<read filename=\"{MakePng("rose.png").Replace('\\', '/')}\" />\n<write filename=\"{written}\" />\n</image>\n");
        File.WriteAllText(P("mvg-msl.jpg"), $"push graphic-context\nviewbox 0 0 64 64\nimage over 0,0 64,64 'msl:{msl}'\npop graphic-context\n");
        File.WriteAllText(P("mvg-eph.jpg"), $"push graphic-context\nviewbox 0 0 64 64\nimage over 0,0 64,64 'ephemeral:{victim1.Replace('\\', '/')}'\npop graphic-context\n");
        File.WriteAllText(P("svg.png"), $"<?xml version=\"1.0\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"64\" height=\"64\"><image xlink:href=\"msl:{msl}\" width=\"64\" height=\"64\"/><image xlink:href=\"ephemeral:{victim2.Replace('\\', '/')}\" width=\"64\" height=\"64\"/></svg>\n");
        File.Copy(msl, P("msl.png"));
        File.WriteAllBytes(P("empty.jpg"), []);

        string[] disguised = ["mvg-msl.jpg", "mvg-eph.jpg", "svg.png", "msl.png", "empty.jpg"];
        foreach (var name in disguised)
            Assert.Equal(ConvertError.NotAnImage, MagickConverter.Probe(P(name)).Error);
        var result = ConvertJob.Run(disguised.Select(P).ToList(), new ConvertRequest(TargetFormat.Png, 85, P("out"), 2), new MagickConverter(), null, null, default);
        Assert.Equal(0, result.Converted);
        Assert.All(result.Failed, f => Assert.Equal(ConvertError.NotAnImage, f.Error));

        // Even handed to ImageMagick as the PNG its name claims, the SVG goes to the PNG coder, which rejects it.
        using (var stream = File.OpenRead(P("svg.png")))
        {
            var ex = Assert.ThrowsAny<MagickException>(() => new MagickImage(stream, new MagickReadSettings { Format = MagickFormat.Png }));
            Assert.Contains("png", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("svg", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        Assert.False(File.Exists(written));
        Assert.True(File.Exists(victim1));
        Assert.True(File.Exists(victim2));
    }

    [Fact]
    public void EnvironmentFor_PointsConfigAndTempIntoTheNativeFolder_AndDropsTheRest()
    {
        var changes = MagickSandbox.EnvironmentFor(@"C:\App\magick", ["PATH", "MAGICK_HOME", "magick_font_path", "MAGICK_GHOSTSCRIPT_PATH", "MAGICK_CONFIGURE_PATH", "TEMP"]);
        Assert.Equal(@"C:\App\magick\config", changes["MAGICK_CONFIGURE_PATH"]);
        Assert.Equal(@"C:\App\magick\config", changes["XDG_CONFIG_HOME"]);
        Assert.Equal(@"C:\App\magick\tmp", changes["MAGICK_TEMPORARY_PATH"]);
        foreach (var removed in new[] { "MAGICK_HOME", "magick_font_path", "MAGICK_GHOSTSCRIPT_PATH", "HOME" })
            Assert.Null(changes[removed]);
        Assert.False(changes.ContainsKey("PATH"));
        Assert.False(changes.ContainsKey("TEMP"));
    }
}

public class ImageSnifferTests
{
    static byte[] B(params int[] bytes) => bytes.Select(b => (byte)b).ToArray();
    static byte[] A(string ascii, int pad = 16) => System.Text.Encoding.ASCII.GetBytes(ascii).Concat(new byte[pad]).ToArray();

    static byte[] Ftyp(string major, params string[] compatible)
    {
        var body = System.Text.Encoding.ASCII.GetBytes(major + "\0\0\0\0" + string.Concat(compatible));
        int size = 8 + body.Length;
        return [(byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size, .. "ftyp"u8, .. body];
    }

    public static TheoryData<byte[], MagickFormat?> Cases => new()
    {
        { B(0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10), MagickFormat.Jpeg },
        { B(0x89, 'P', 'N', 'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0), MagickFormat.Png },
        { A("GIF89a"), MagickFormat.Gif },
        { A("RIFF\x10\0\0\0WEBPVP8 "), MagickFormat.WebP },
        { Ftyp("heic", "mif1", "heic"), MagickFormat.Heic },
        { Ftyp("mif1", "mif1", "heic"), MagickFormat.Heic },
        { Ftyp("avif", "mif1", "avif"), MagickFormat.Avif },
        { Ftyp("mif1", "mif1", "avif"), MagickFormat.Avif },
        { Ftyp("crx ", "crx "), MagickFormat.Cr3 },
        { Ftyp("isom", "mp41"), null },                 // a video
        { A("BM\x36\0\0\0\0\0\0\0\x36\0\0\0"), MagickFormat.Bmp },
        { B('I', 'I', '*', 0, 8, 0, 0, 0), MagickFormat.Tiff },
        { B('M', 'M', 0, '*', 0, 0, 0, 8), MagickFormat.Tiff },
        { B(0, 0, 1, 0, 1, 0, 16, 16), MagickFormat.Ico },
        { B(0, 0, 2, 0, 1, 0, 16, 16), MagickFormat.Cur },
        { A("8BPS\0\x01"), MagickFormat.Psd },
        { A("P6\n4 4\n255\n"), MagickFormat.Pnm },
        { A("qoif"), MagickFormat.Qoi },
        { A("<?xml version=\"1.0\"?><svg"), null },
        { A("<svg xmlns=\"http://www.w3.org/2000/svg\""), null },
        { A("push graphic-context\nviewbox 0 0 64 64"), null },
        { A("%PDF-1.7"), null },
        { A("%!PS-Adobe-3.0"), null },
        { A("Pfoo bar"), null },
        { A("just some text"), null },
        { B(), null },
        { B(0xFF), null },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Sniff_NamesOnlyAcceptedRasterFormats(byte[] header, MagickFormat? expected) =>
        Assert.Equal(expected, ImageSniffer.Sniff(header));
}
