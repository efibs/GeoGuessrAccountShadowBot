// SPDX-License-Identifier: GPL-2.0-or-later

using GeoGuessrAccountShadowBot.Domain;

namespace GeoGuessrAccountShadowBot.Application.Chat;

/// <summary>What GeoGuessr keeps of one chat message, and how many messages one text may become.</summary>
/// <param name="MaxLength">GeoGuessr silently cuts a message at this many characters.</param>
/// <param name="MaxLineBreaks">GeoGuessr keeps this many line breaks and turns later ones into spaces. A blank line is two.</param>
/// <param name="MaxParts">A text that needs more messages is refused.</param>
public sealed record ChatLimits(int MaxLength, int MaxLineBreaks, int MaxParts);

/// <summary>
/// Cuts a text into chat messages GeoGuessr won't change. A longer text is split at a paragraph
/// break if one is near enough, else at a line or sentence end, else at a space, and only as a last
/// resort in the middle of a word. Nothing is added to the parts, so they read like messages typed
/// one after another. Ported from GeoClubBot's <c>ClubChatTextSplitter</c>, without its numbering.
/// </summary>
public static class ChatTextSplitter
{
    /// <summary>Splits the text, or explains why it can't be sent.</summary>
    /// <param name="text">What to send.</param>
    /// <param name="limits">GeoGuessr's limits, and how many parts are allowed.</param>
    /// <param name="parts">The parts, in order, when there is no error.</param>
    /// <param name="code">The error code's area, as in <c>dm-reply</c>.</param>
    public static Error? TrySplit(string text, ChatLimits limits, out IReadOnlyList<string> parts, string code = "chat")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limits.MaxLength, 20);
        ArgumentOutOfRangeException.ThrowIfLessThan(limits.MaxParts, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(limits.MaxLineBreaks);

        parts = [];
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return new Error(ErrorKind.Validation, $"{code}.empty", "There is no text to send.");
        }

        var chunks = Chunk(trimmed, limits.MaxLength, limits.MaxLineBreaks);
        if (chunks.Count > limits.MaxParts)
        {
            var excess = trimmed.Length - limits.MaxParts * limits.MaxLength;
            return new Error(
                ErrorKind.Validation,
                $"{code}.too_long",
                $"This needs {chunks.Count} GeoGuessr messages, but at most {limits.MaxParts} are allowed. "
                + $"GeoGuessr cuts each message at {limits.MaxLength} characters and keeps at most {limits.MaxLineBreaks} line breaks in one. "
                + (excess > 0 ? $"Shorten it by about {excess} characters." : "Remove some line breaks or blank lines."));
        }

        parts = chunks;
        return null;
    }

    private static List<string> Chunk(string text, int budget, int maxLineBreaks)
    {
        var chunks = new List<string>();
        var remaining = text;
        while (remaining.Length > budget || LineBreaks(remaining) > maxLineBreaks)
        {
            var cut = CutAt(remaining, Limit(remaining, budget, maxLineBreaks));
            var chunk = remaining[..cut].TrimEnd();
            if (chunk.Length > 0)
            {
                chunks.Add(chunk);
            }

            remaining = remaining[cut..].TrimStart();
        }

        if (remaining.Length > 0)
        {
            chunks.Add(remaining);
        }

        return chunks;
    }

    /// <summary>
    /// The most of <paramref name="text"/> one message can take: <paramref name="budget"/> characters,
    /// or up to the line break one past the limit if that comes first. The character at the limit is
    /// still looked at, so a boundary right there can be cut at.
    /// </summary>
    private static int Limit(string text, int budget, int maxLineBreaks)
    {
        var breaks = 0;
        for (var i = 0; i < text.Length && i < budget; i++)
        {
            if (text[i] == '\n' && ++breaks > maxLineBreaks)
            {
                return i;
            }
        }

        return budget;
    }

    /// <summary>Where to end the next chunk, at most <paramref name="limit"/>: the length of the text that goes into it.</summary>
    private static int CutAt(string text, int limit)
    {
        // A boundary in the first third would leave a stub of a message; a nearer one is better.
        var earliest = limit / 3;
        var window = text.AsSpan(0, Math.Min(limit + 1, text.Length));

        var paragraph = window.LastIndexOf("\n\n");
        if (paragraph >= earliest)
        {
            return paragraph;
        }

        var line = window.LastIndexOf('\n');
        if (line >= earliest)
        {
            return line;
        }

        var sentence = LastSentenceEnd(window);
        if (sentence >= earliest)
        {
            return sentence;
        }

        var space = window.LastIndexOfAny(' ', '\t');
        if (space > 0)
        {
            return space;
        }

        // In the middle of a word, but never between the halves of a surrogate pair.
        return char.IsHighSurrogate(text[limit - 1]) && limit > 1 ? limit - 1 : limit;
    }

    /// <summary>The position just after the last <c>.</c>, <c>!</c> or <c>?</c> followed by a space, or -1.</summary>
    private static int LastSentenceEnd(ReadOnlySpan<char> window)
    {
        for (var i = window.Length - 2; i > 0; i--)
        {
            if (window[i + 1] == ' ' && window[i] is '.' or '!' or '?')
            {
                return i + 1;
            }
        }

        return -1;
    }

    private static int LineBreaks(string text) => text.AsSpan().Count('\n');
}
