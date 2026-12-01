// SPDX-License-Identifier: GPL-2.0-or-later

using System.Collections.Concurrent;
using GeoGuessrAccountShadowBot.Application.Handlers;
using GeoGuessrAccountShadowBot.Application.Ports;
using GeoGuessrAccountShadowBot.Domain;
using Microsoft.Extensions.Logging;

namespace GeoGuessrAccountShadowBot.Application.Chat;

/// <summary>What a caller does around each part, such as recording it so its echo is recognized.</summary>
/// <param name="BeforeSend">Runs before a part goes out.</param>
/// <param name="Forget">Runs for a part whose send failed or whose echo didn't come, even if the history shows it arrived.</param>
public sealed record ChatPartHooks(Func<string, CancellationToken, Task> BeforeSend, Func<string, CancellationToken, Task> Forget);

/// <summary>
/// Sends a split text one part at a time. Each part waits for its echo before the next goes out, so
/// the parts arrive in order, and the first one that fails stops the rest. Nothing is ever resent:
/// a part that may have gone out is reported as such instead.
/// </summary>
public sealed partial class ChatPartSender(
    IGeoGuessrChatSender sender,
    ChatEchoes echoes,
    IGeoGuessrApi api,
    AccountContext account,
    TimeProvider timeProvider,
    ILogger<ChatPartSender> logger)
{
    /// <summary>Two texts to the same chat would otherwise interleave their parts.</summary>
    private readonly ConcurrentDictionary<ChatRoom, SemaphoreSlim> _roomLocks = new();

    public async Task<Result> SendAsync(
        ChatRoom room,
        IReadOnlyList<string> parts,
        TimeSpan echoTimeout,
        ChatPartHooks? hooks,
        CancellationToken cancellationToken)
    {
        var roomLock = _roomLocks.GetOrAdd(room, _ => new SemaphoreSlim(1, 1));
        await roomLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var index = 0; index < parts.Count; index++)
            {
                if (await SendPartAsync(room, parts[index], echoTimeout, hooks, cancellationToken).ConfigureAwait(false) is { } failure)
                {
                    return Describe(failure, index, parts.Count);
                }
            }

            return Result.Success();
        }
        finally
        {
            roomLock.Release();
        }
    }

    private async Task<PartFailure?> SendPartAsync(ChatRoom room, string part, TimeSpan echoTimeout, ChatPartHooks? hooks, CancellationToken cancellationToken)
    {
        var sentAt = timeProvider.GetUtcNow();
        using var expectation = echoes.Expect(room, part);
        if (hooks is not null)
        {
            await hooks.BeforeSend(part, cancellationToken).ConfigureAwait(false);
        }

        var sent = room.IsClub
            ? await sender.SendClubMessageAsync(room.Id, part, cancellationToken).ConfigureAwait(false)
            : await sender.SendDirectMessageAsync(room.Id, part, cancellationToken).ConfigureAwait(false);
        if (!sent.IsSuccess)
        {
            await ForgetAsync(hooks, part, cancellationToken).ConfigureAwait(false);
            return new PartFailure(sent.Error!, Unconfirmed: false);
        }

        try
        {
            await expectation.Echoed.WaitAsync(echoTimeout, timeProvider, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (TimeoutException)
        {
            // A dropped socket can lose the echo of a message that did arrive.
            var arrived = !room.IsClub && await IsInHistoryAsync(room.Id, expectation.TextHash, sentAt, cancellationToken).ConfigureAwait(false);
            await ForgetAsync(hooks, part, cancellationToken).ConfigureAwait(false);
            if (arrived)
            {
                return null;
            }

            LogEchoMissing(room.ToString());
            return new PartFailure(null, Unconfirmed: true);
        }
    }

    private static async Task ForgetAsync(ChatPartHooks? hooks, string part, CancellationToken cancellationToken)
    {
        if (hooks is not null)
        {
            await hooks.Forget(part, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> IsInHistoryAsync(string peerId, string textHash, DateTimeOffset sentAt, CancellationToken cancellationToken)
    {
        try
        {
            var history = await api.GetChatHistoryAsync(peerId, cancellationToken).ConfigureAwait(false);
            return history.Any(message => message.IsSentBy(account.UserId)
                                          && message.Text is { } text
                                          && ChatText.Hash(text) == textHash
                                          && message.SentAt >= sentAt - TimeSpan.FromMinutes(1));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogHistoryCheckFailed(exception);
            return false;
        }
    }

    private static Error Describe(PartFailure failure, int index, int count)
    {
        if (failure.Unconfirmed)
        {
            var message = count == 1
                ? "GeoGuessr didn't confirm this message, so it may not have arrived."
                : $"GeoGuessr confirmed {index} of the {count} messages this was split into. Message {index + 1} may not have arrived"
                  + (index + 1 < count ? ", and the rest weren't sent." : ".");
            return new Error(ErrorKind.Unavailable, "chat.unconfirmed", message);
        }

        if (index == 0)
        {
            return failure.Error!;
        }

        return new Error(
            ErrorKind.Unavailable,
            "chat.partial",
            $"Only the first {index} of the {count} messages this was split into were sent. The rest weren't: {failure.Error!.Message}");
    }

    private sealed record PartFailure(Error? Error, bool Unconfirmed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GeoGuessr didn't echo a message sent to {Room}, so sending stopped")]
    private partial void LogEchoMissing(string room);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not check the history for an unconfirmed message")]
    private partial void LogHistoryCheckFailed(Exception exception);
}
