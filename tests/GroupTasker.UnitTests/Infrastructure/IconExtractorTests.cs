using GroupTasker.Infrastructure.IconExtraction;
using GroupTasker.Infrastructure.Shell;

namespace GroupTasker.UnitTests.Infrastructure;

public class IconExtractorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"gt-iconextract-{Guid.NewGuid():N}");

    public IconExtractorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    // Regression: a .lnk whose IconLocation points at itself recursed
    // ExtractFromLink -> ExtractIcon forever until StackOverflowException
    // killed the (tray) process. Extraction must degrade to the fallback.
    [Fact]
    public void ExtractIcon_SelfReferentialLnk_DoesNotStackOverflow()
    {
        var lnkPath = Path.Combine(_root, "self.ico.lnk");
        ShellLinkInterop.CreateShortcut(
            targetPath: @"C:\Windows\explorer.exe",
            appUserModelId: "grouptasker.test.selfref",
            description: "self-referential icon",
            workingDirectory: _root,
            iconLocation: lnkPath,
            savePath: lnkPath);

        using var bmp = new IconExtractor().ExtractIcon(lnkPath);

        Assert.NotNull(bmp);
        Assert.True(bmp.Width > 0 && bmp.Height > 0);
    }
}
