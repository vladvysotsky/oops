using Oops.Core;
using Xunit;

namespace Oops.Tests;

public class CaseCycleTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("ПРИВЕТ", "привет", "ПРИВЕТ", "Привет", "привет")]
    [InlineData("привет", "ПРИВЕТ", "привет", "Привет", "ПРИВЕТ")]
    [InlineData("Привет Мир", "привет мир", "ПРИВЕТ МИР", "Привет мир", "привет мир")]
    [InlineData("«привет, мир»", "«ПРИВЕТ, МИР»", "«привет, мир»", "«Привет, мир»", "«ПРИВЕТ, МИР»")]
    public void GoesRoundLikeWord(string selection, params string[] expected)
    {
        var cycle = new CaseCycle();
        Assert.Equal(expected[0], cycle.Start(selection, T0));
        foreach (var next in expected[1..]) Assert.Equal(next, cycle.Next(T0));
    }

    [Fact]
    public void EveryPressIsVisible()
    {
        var cycle = new CaseCycle();
        var shown = cycle.Start("а", T0);
        for (int i = 0; i < 6; i++)
        {
            var next = cycle.Next(T0);
            Assert.NotEqual(shown, next);
            shown = next;
        }
        Assert.Equal("123", cycle.Start("123", T0));   // менять нечего
    }

    [Fact]
    public void OwnResultSelectedAgainContinuesTheRound()
    {
        var cycle = new CaseCycle();
        cycle.Start("один\r\nдва", T0);
        Assert.Equal("один\nдва", cycle.Start("ОДИН\r\nДВА", T0.AddSeconds(3)));
        Assert.Equal("Один\nдва", cycle.Start("один\r\nдва", T0.AddSeconds(6)));
    }

    [Fact]
    public void SameWordMuchLaterStartsAnew()
    {
        var cycle = new CaseCycle();
        cycle.Start("привет", T0);
        cycle.Next(T0);                                                     // привет
        Assert.Equal("ПРИВЕТ", cycle.Start("привет", T0.AddMinutes(1)));    // а не «Привет»
    }

    [Fact]
    public void RewriteLeavesTheCommonBeginningAlone()
    {
        Assert.Equal((5, "ривет"), CaseCycle.Rewrite("ПРИВЕТ", "Привет"));
        Assert.Equal((4, "мама"), CaseCycle.Rewrite("    МАМА", "    мама"));
        Assert.Equal((8, "один\nдва"), CaseCycle.Rewrite("ОДИН\nДВА", "один\nдва"));
    }

    [Theory]
    [InlineData("привет 😀", "ПРИВЕТ 😀")]
    [InlineData("если\n    то", "ЕСЛИ\n    ТО")]
    [InlineData("а\tб", "А\tБ")]
    public void TextThatBackspaceDoesNotEraseOneByOneIsNotTouched(string from, string to) =>
        Assert.Null(CaseCycle.Rewrite(from, to));
}
