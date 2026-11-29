using ScreenTrail.Core.Privacy;

namespace ScreenTrail.Tests.Privacy;

/// <summary>
/// A card number after a card cue that the OCR engine read with a character wrong (ST-042, the viewer
/// probe of 2026-11-24): one digit misread and the checksum fails, so the card rule let it through.
/// </summary>
public sealed class CardCueTests
{
    private static readonly RedactionEngine Engine = new();

    [Theory]
    [InlineData("Customer paid by card 47a6 0407 7686 4768 and asked for a receipt by post")]
    [InlineData("Customer paid by card 4746 e407 7686 4768 and asked for a receipt by post")]
    [InlineData("Customer paid by card 47Z6 e407 7686 4768 and asked for a receipt by post")]
    [InlineData("Customer paid by card 4451 3588 9407 8463 and asked for a receipt by post")]
    [InlineData("Card number: 4451-3588-9407-8463")]
    [InlineData("visa 4451.3588.9407.8463")]
    [InlineData("card no. 4451 3588 9407 8463")]
    [InlineData("card 4451 3588 7686 476%")] // the last character misread as a sign
    [InlineData("card 4451 3588 7686 476| next")]
    [InlineData("card_number: 4451 3588 7686 8463")]
    [InlineData("card-number: 4451 3588 7686 8463")]
    [InlineData("cc_num=4451 3588 7686 8463")]
    [InlineData("credit card 4451 3588 7686 8463")]
    public void AMisreadCardAfterACueIsMasked(string text)
    {
        var scrubbed = Engine.ScrubText(text).Text;

        Assert.Contains("[CARD]", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("7686", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("3588", scrubbed, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Ticket 4451 3588 9407 8463 is the order")] // no cue, and not a card by the checksum
    [InlineData("scorecard 4451 3588 9407 8463")] // the cue inside a word
    [InlineData("card 47ab cdef 7686 4768")] // too few digits
    [InlineData("card 4451 3588 9407")] // three groups
    [InlineData("the card reader in room 12 is broken")]
    [InlineData("Credit 1250 3400 2200 1800")] // a ledger's column heading and its row
    [InlineData("Debit 2021 2022 2023 2024")]
    [InlineData("card 4451 3588 9407 84631")] // a longer run is not four groups of four
    public void WithoutACueOrEnoughDigitsNothingIsMasked(string text) =>
        Assert.Equal(text, Engine.ScrubText(text).Text);

    [Theory]
    [InlineData("47a6 0407 7686 4768", true)]
    [InlineData("4746 0407 7686 476%", true)]
    [InlineData("47ab 0407 7686 4768", true)] // two misread, fourteen digits
    [InlineData("47ab 0407 7686 47a8", false)] // thirteen
    [InlineData("4abc 0407 7686 4768", false)]
    public void EnoughDigitsAndTwoInEveryGroup(string value, bool expected) =>
        Assert.Equal(expected, PatternLibrary.LooksLikeMisreadCard(value));
}
