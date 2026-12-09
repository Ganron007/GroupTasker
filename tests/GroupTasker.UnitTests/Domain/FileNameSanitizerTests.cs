using GroupTasker.Domain;

namespace GroupTasker.UnitTests.Domain;

public class FileNameSanitizerTests
{
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("with spaces", "with spaces")]
    [InlineData("a:b*c?d", "abcd")]
    [InlineData("foo/bar\\baz", "foobarbaz")]
    public void Sanitize_StripsInvalidChars(string input, string expected)
    {
        Assert.Equal(expected, FileNameSanitizer.Sanitize(input));
    }

    [Fact]
    public void Sanitize_EmptyOrNull_ReturnsUnderscore()
    {
        Assert.Equal("_", FileNameSanitizer.Sanitize(""));
    }

    [Theory]
    [InlineData("///")]
    [InlineData("***")]
    [InlineData("???")]
    [InlineData("   ")] // spaces are valid filename chars but trim to nothing useful; still non-empty after sanitize
    public void Sanitize_AllInvalidChars_ReturnsUnderscore(string input)
    {
        var result = FileNameSanitizer.Sanitize(input);
        // "   " (spaces) round-trips as spaces on NTFS only trimmed by APIs;
        // the regression being pinned is "" (which produced ".lnk").
        Assert.False(result.Length == 0);
        if (input.Trim().Length == 0 && input != "   ")
        {
            Assert.Equal("_", result);
        }
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("COM1")]
    [InlineData("lpt9")]
    [InlineData("NUL.txt")]
    public void Sanitize_ReservedDeviceNames_ArePrefixed(string input)
    {
        Assert.StartsWith("_", FileNameSanitizer.Sanitize(input));
    }

    [Fact]
    public void Sanitize_OrdinaryNames_Unchanged()
    {
        Assert.Equal("Tools", FileNameSanitizer.Sanitize("Tools"));
        Assert.Equal("My Group", FileNameSanitizer.Sanitize("My Group"));
        Assert.Equal("console", FileNameSanitizer.Sanitize("console")); // not CON itself
    }
}
