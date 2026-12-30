using OptikSinav.BLL.Scoring;

namespace OptikSinav.Tests;

public class AnswerSheetParserTests
{
    [Fact]
    public void Parses_options_blanks_multiple_and_unclear_marks()
    {
        var result = AnswerSheetParser.Parse("AbC-*?", optionCount: 5);

        Assert.True(result.Success);
        Assert.Equal("ABC-*?", result.Normalized);
        Assert.Equal(1, result.BlankCount);
        Assert.Equal(1, result.MultipleCount);
        Assert.Equal(1, result.UnclearCount);
    }

    [Fact]
    public void Ignores_whitespace_and_accepts_alternative_blank_characters()
    {
        var result = AnswerSheetParser.Parse("ABCDE  ab_.e\nE", optionCount: 5);

        Assert.True(result.Success);
        Assert.Equal("ABCDEAB--EE", result.Normalized);
    }

    [Fact]
    public void Rejects_option_outside_option_count()
    {
        var result = AnswerSheetParser.Parse("ABCE", optionCount: 4);

        Assert.False(result.Success);
        Assert.Contains("4. soruda", result.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Rejects_empty_input(string? raw)
    {
        Assert.False(AnswerSheetParser.Parse(raw, 5).Success);
    }

    [Fact]
    public void Rejects_unknown_characters()
    {
        var result = AnswerSheetParser.Parse("AB#C", 5);
        Assert.False(result.Success);
        Assert.Contains("3. soruda", result.Error);
    }
}
