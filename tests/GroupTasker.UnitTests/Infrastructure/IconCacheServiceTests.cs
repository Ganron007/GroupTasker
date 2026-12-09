using System.Drawing;
using GroupTasker.Domain.Entities;
using GroupTasker.Domain.Logging;
using GroupTasker.Infrastructure.IconExtraction;

namespace GroupTasker.UnitTests.Infrastructure;

public class IconCacheServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"gt-iconcache-{Guid.NewGuid():N}");
    private readonly IconCacheService _svc;

    public IconCacheServiceTests()
    {
        Directory.CreateDirectory(_root);
        _svc = new IconCacheService(new IconExtractor(), null, NullLogger.Instance);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string WriteSolidIco(string fileName, Color color)
    {
        var path = Path.Combine(_root, fileName);
        using var bmp = new Bitmap(32, 32);
        // Patterned (not solid) fill: a solid 64x64 PNG compresses to
        // under the cache's 300-byte "usable icon" threshold, which would
        // make the missing-source test meaningless.
        var rng = new Random(1234);
        for (var y = 0; y < 32; y++)
        for (var x = 0; x < 32; x++)
        {
            var v = rng.Next(0, 96);
            bmp.SetPixel(x, y, Color.FromArgb(
                Math.Min(255, color.R + v),
                Math.Min(255, color.G + v / 2),
                Math.Min(255, color.B + v / 3)));
        }
        using var fs = File.Create(path);
        IconFactory.SavePngsAsIcon(new[] { bmp }, fs);
        return path;
    }

    // Regression: an exe that was recoloured kept showing the old icon
    // forever because GetIconPathAsync returned the >300-byte cached PNG
    // without re-extracting. The cache must follow the source.
    [Fact]
    public async Task GetIconPathAsync_RecoloredSource_RefreshesCachedIcon()
    {
        var redIco = WriteSolidIco("red.ico", Color.Red);
        var blueIco = WriteSolidIco("blue.ico", Color.Blue);
        var groupPath = Path.Combine(_root, "group");
        var shortcut = new Shortcut
        {
            SourcePath = redIco,
            IconSourcePath = redIco,
            DisplayName = "App",
            Type = ShortcutType.Application
        };

        var firstPath = await _svc.GetIconPathAsync(shortcut, groupPath);
        var firstBytes = await File.ReadAllBytesAsync(firstPath);

        // Same source again: cache bytes stay identical (no churn).
        var secondPath = await _svc.GetIconPathAsync(shortcut, groupPath);
        Assert.Equal(firstPath, secondPath);
        Assert.Equal(firstBytes, await File.ReadAllBytesAsync(secondPath));

        // Source recoloured (the .ico the shortcut points at changed):
        // the cached PNG must change too. IconSourcePath has top priority
        // in ResolveSourceForIconExtraction.
        shortcut.IconSourcePath = blueIco;
        var thirdPath = await _svc.GetIconPathAsync(shortcut, groupPath);
        var thirdBytes = await File.ReadAllBytesAsync(thirdPath);

        Assert.NotEqual(firstBytes, thirdBytes);
    }

    [Fact]
    public async Task GetIconPathAsync_MissingSource_KeepsUsableCache()
    {
        var ico = WriteSolidIco("app.ico", Color.Green);
        var groupPath = Path.Combine(_root, "group2");
        var shortcut = new Shortcut
        {
            SourcePath = ico,
            IconSourcePath = ico,
            DisplayName = "App",
            Type = ShortcutType.Application
        };

        var path = await _svc.GetIconPathAsync(shortcut, groupPath);
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.True(bytes.Length > 300, "precondition: real icon cached");

        // Source temporarily unavailable: do not clobber with grey fallback.
        shortcut.IconSourcePath = Path.Combine(_root, "does-not-exist.ico");
        shortcut.TargetPath = shortcut.IconSourcePath;
        var after = await _svc.GetIconPathAsync(shortcut, groupPath);

        Assert.Equal(bytes, await File.ReadAllBytesAsync(after));
    }
}
