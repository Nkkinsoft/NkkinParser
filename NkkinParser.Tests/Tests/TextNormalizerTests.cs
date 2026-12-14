using Xunit;

namespace NkkinParser.Tests;

public class TextNormalizerTests
{
    [Theory]
    [InlineData("hello", "hello")]
    [InlineData("  hello  ", "hello")]
    [InlineData("hello   world", "hello world")]
    [InlineData("hello\tworld", "hello world")]
    [InlineData("hello\nworld", "hello world")]
    [InlineData("hello\r\nworld", "hello world")]
    [InlineData("hello \t\n world", "hello world")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void Normalize_CollapsesAndTrimsWhitespace(string input, string expected)
    {
        Assert.Equal(expected, TextNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_HandlesLongTextThatTriggersSimdRun()
    {
        // Long enough to exercise the vectorized bulk-copy path (well past one 16-char chunk),
        // with several whitespace runs of varying widths mixed in.
        var words = Enumerable.Range(0, 200).Select(i => $"word{i}");
        var input = string.Join("   ", words); // 3-space separators need collapsing
        var expected = string.Join(" ", words);

        Assert.Equal(expected, TextNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_HandlesNonAsciiMixedWithWhitespace()
    {
        // Non-ASCII characters (as if from already-decoded entities) interleaved with
        // whitespace that needs collapsing - exercises the conservative non-ASCII fallback
        // in the SIMD scan without corrupting or dropping the non-ASCII characters.
        // Built from explicit \u escapes and `expected` is derived from `input`
        // programmatically, so there is no second hand-typed copy of the accented text that
        // could drift at the byte level and produce a false failure.
        var input = "café   — very   naïve  test"; // "café   — very   naïve  test"
        var expected = string.Join(' ', input.Split(new[] { ' ', '\t', '\n', '\r', '\v', '\f' }, StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(expected, TextNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_HandlesVeryLargeInputBeyondStackallocThreshold()
    {
        // Exceeds the 4096-char stackalloc threshold, forcing the ArrayPool-rented path.
        var words = Enumerable.Range(0, 5000).Select(i => $"w{i}");
        var input = string.Join("  ", words);
        var expected = string.Join(" ", words);

        Assert.Equal(expected, TextNormalizer.Normalize(input));
    }
}
