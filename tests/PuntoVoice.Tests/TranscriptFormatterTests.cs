using PuntoVoice.Application;

namespace PuntoVoice.Tests;

public sealed class TranscriptFormatterTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   \t\r\n ", "")]
    [InlineData("[BLANK_AUDIO]", "")]
    [InlineData("  [BLANK_AUDIO]  ", "")]
    [InlineData("(music)", "")]
    [InlineData("♪ ♪", "")]
    [InlineData("[Music]", "")]
    public void Format_ReturnsEmpty_ForEmptyOrNonSpeech(string? raw, string expected)
    {
        Assert.Equal(expected, TranscriptFormatter.Format(raw));
    }

    [Fact]
    public void Format_TrimsAndAppendsSingleTrailingSpace()
    {
        Assert.Equal("привет мир ", TranscriptFormatter.Format("  привет   мир  "));
    }

    [Fact]
    public void Format_DoesNotAppendTrailingSpace_WhenDisabled()
    {
        Assert.Equal("hello world", TranscriptFormatter.Format(" hello world ", appendTrailingSpace: false));
    }

    [Fact]
    public void Format_DoesNotDuplicateTrailingSpace()
    {
        Assert.Equal("hello ", TranscriptFormatter.Format("hello "));
    }

    [Fact]
    public void Format_FlattensParagraphBreaksToSingleLine()
    {
        string result = TranscriptFormatter.Format("Привет,   мир! \r\n  Сегодня\tхорошо\r\n\r\n\r\nПока", appendTrailingSpace: false);
        Assert.Equal("Привет, мир! Сегодня хорошо Пока", result);
        Assert.DoesNotContain('\n', result);
        Assert.DoesNotContain('\r', result);
    }

    [Fact]
    public void Format_KeepsPunctuationAndMixedLanguages()
    {
        Assert.Equal("Привет, world! 42 ", TranscriptFormatter.Format("  Привет,   world!   42  "));
    }
}
