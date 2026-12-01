// SPDX-License-Identifier: GPL-2.0-or-later

using AwesomeAssertions;
using GeoGuessrAccountShadowBot.Application.Chat;
using GeoGuessrAccountShadowBot.Domain.Model;

namespace GeoGuessrAccountShadowBot.Tests.Application;

public sealed class ChatTextSplitterTests
{
    private static readonly ChatLimits Limits = new(300, 4, 5);

    private static IReadOnlyList<string> Split(string text, ChatLimits? limits = null)
    {
        ChatTextSplitter.TrySplit(text, limits ?? Limits, out var parts).Should().BeNull();
        return parts;
    }

    [Fact]
    public void AShortText_IsOneMessage()
    {
        Split("  Hello there!  ").Should().Equal("Hello there!");
    }

    [Fact]
    public void AnEmptyText_IsRefused()
    {
        ChatTextSplitter.TrySplit(" \n ", Limits, out _, "dm-reply")!.Code.Should().Be("dm-reply.empty");
    }

    [Fact]
    public void ALongText_IsSplitAtParagraphs_WithNothingAdded()
    {
        var first = new string('a', 200);
        var second = new string('b', 200);

        Split($"{first}\n\n{second}").Should().Equal(first, second);
    }

    [Fact]
    public void WithoutParagraphs_ItSplitsAtSentences()
    {
        var sentence = string.Join(' ', Enumerable.Repeat("word", 20)) + ".";
        var parts = Split(string.Join(' ', Enumerable.Repeat(sentence, 4)));

        parts.Should().HaveCount(2);
        parts[0].Should().EndWith(".");
        parts.Should().OnlyContain(part => part.Length <= 300);
    }

    [Fact]
    public void AWordLongerThanAMessage_IsCut()
    {
        var parts = Split(new string('x', 650));

        parts.Should().HaveCount(3).And.OnlyContain(part => part.Length <= 300);
        string.Concat(parts).Should().Be(new string('x', 650));
    }

    [Fact]
    public void ExactlyTheLimit_IsOneMessage()
    {
        Split(new string('x', 300)).Should().ContainSingle();
    }

    [Fact]
    public void ATextNeedingTooManyMessages_IsRefused_SayingByHowMuch()
    {
        var error = ChatTextSplitter.TrySplit(string.Join(' ', Enumerable.Repeat("word", 400)), Limits, out var parts, "dm-reply");

        parts.Should().BeEmpty();
        error!.Code.Should().Be("dm-reply.too_long");
        error.Message.Should().Contain("at most 5").And.Contain("Shorten it by about");
    }

    [Fact]
    public void MoreLineBreaksThanGeoGuessrKeeps_StartANewMessage_BeforeTheFirstBreakItWouldDrop()
    {
        Split("Hello!\n\nFirst line\nSecond line\nThird line\nFourth line")
            .Should().Equal("Hello!\n\nFirst line\nSecond line\nThird line", "Fourth line");
    }

    [Fact]
    public void ATextNeedingTooManyMessagesOnlyForItsLineBreaks_AsksForFewerLineBreaks()
    {
        var error = ChatTextSplitter.TrySplit(string.Join('\n', Enumerable.Range(1, 30)), Limits, out _);

        error!.Message.Should().Contain("Remove some line breaks").And.NotContain("Shorten it by");
    }

    [Fact]
    public void AnEmojiIsNeverCutInHalf()
    {
        var parts = Split(new string('x', 293) + "😀😀😀😀😀😀😀😀");

        parts.Should().OnlyContain(part => !char.IsHighSurrogate(part[part.Length - 1]) && !char.IsLowSurrogate(part[0]));
    }

    /// <summary>
    /// GeoGuessr silently drops whatever goes past its limits, so no part may break them, and
    /// nothing but whitespace at the cuts may be lost, whatever the text.
    /// </summary>
    [Fact]
    public void RandomTexts_StayWithinTheLimits_AndLoseNothing()
    {
        var random = new Random(31);
        string[] pieces = [" ", ". ", "\n", "\n\n", "😀", "word", "GeoGuessr", new string('x', 250)];

        for (var round = 0; round < 2000; round++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(0, 80)).Select(_ => pieces[random.Next(pieces.Length)]));
            var limits = new ChatLimits(random.Next(20, 400), random.Next(0, 8), int.MaxValue / 2);

            var error = ChatTextSplitter.TrySplit(text, limits, out var parts);

            if (string.IsNullOrWhiteSpace(text))
            {
                error!.Code.Should().Be("chat.empty");
                continue;
            }

            error.Should().BeNull();
            parts.Should().OnlyContain(part => part.Length <= limits.MaxLength
                                               && part.Trim().Length > 0
                                               && part.Count(c => c == '\n') <= limits.MaxLineBreaks);
            WithoutWhitespace(string.Concat(parts)).Should().Be(WithoutWhitespace(text));
        }
    }

    private static string WithoutWhitespace(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
}

public sealed class ChatEchoesTests
{
    private static readonly ChatRoom Room = ChatRoom.Direct("peer");

    private static ChatMessage Sent(string id, string text) =>
        new(id, ChatPayloadType.Text, text, "own", "peer", false, DateTimeOffset.UnixEpoch, "own:peer");

    [Fact]
    public void AnEcho_ConfirmsTheMessageWaitedFor()
    {
        var echoes = new ChatEchoes();
        using var expectation = echoes.Expect(Room, "hi");

        echoes.Offer(Room, Sent("m1", "hi"));

        expectation.Echoed.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public void AnEchoInAnotherRoom_ConfirmsNothing()
    {
        var echoes = new ChatEchoes();
        using var expectation = echoes.Expect(Room, "hi");

        echoes.Offer(ChatRoom.Club("peer"), Sent("m1", "hi"));

        expectation.Echoed.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public void TheSameEchoOfferedTwice_CantConfirmALaterPartWithTheSameText()
    {
        var echoes = new ChatEchoes();
        using var first = echoes.Expect(Room, "same");
        echoes.Offer(Room, Sent("m1", "same"));
        using var second = echoes.Expect(Room, "same");

        // Catch-up hands over the first echo a second time.
        echoes.Offer(Room, Sent("m1", "same"));
        second.Echoed.IsCompleted.Should().BeFalse();

        echoes.Offer(Room, Sent("m2", "same"));
        second.Echoed.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public void AMessage_IsAwaitedUntilEchoedOrGivenUp()
    {
        var echoes = new ChatEchoes();
        var hash = GeoGuessrAccountShadowBot.Application.Handlers.ChatText.Hash("hi");

        var expectation = echoes.Expect(Room, "hi");
        echoes.IsAwaited(Room, hash).Should().BeTrue();

        expectation.Dispose();
        echoes.IsAwaited(Room, hash).Should().BeFalse();
    }
}
