// SPDX-License-Identifier: GPL-2.0-or-later

using GeoGuessrAccountShadowBot.Application.Handlers;
using GeoGuessrAccountShadowBot.Domain.Model;

namespace GeoGuessrAccountShadowBot.Application.Chat;

/// <summary>Where a chat message goes: a direct chat with a player, or a club's chat.</summary>
public readonly record struct ChatRoom(bool IsClub, string Id)
{
    public static ChatRoom Direct(string peerId) => new(false, peerId);

    public static ChatRoom Club(string clubId) => new(true, clubId);

    public override string ToString() => IsClub ? $"club:{Id}" : $"dm:{Id}";
}

/// <summary>
/// Lets a sender wait for its message to come back, which is GeoGuessr's only confirmation. Echoes
/// are offered from the socket as soon as they arrive, and again when the event is handled, which
/// also covers messages that only came back through catch-up. A message is matched once, so the
/// second offer can't confirm a later part with the same text.
/// </summary>
public sealed class ChatEchoes
{
    private const int RememberedMessages = 256;

    private readonly Lock _lock = new();
    private readonly List<Expectation> _expected = [];
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenOrder = new();

    /// <summary>Starts waiting for a message. Call it before sending, because the echo can beat the send's return.</summary>
    public Expectation Expect(ChatRoom room, string text)
    {
        var expectation = new Expectation(this, room, ChatText.Hash(text));
        lock (_lock)
        {
            _expected.Add(expectation);
        }

        return expectation;
    }

    /// <summary>Whether someone is still waiting for this message, so it mustn't be settled elsewhere.</summary>
    public bool IsAwaited(ChatRoom room, string textHash)
    {
        lock (_lock)
        {
            return _expected.Exists(expectation => expectation.Room == room && expectation.TextHash == textHash);
        }
    }

    /// <summary>Hands over a message the account sent.</summary>
    public void Offer(ChatRoom room, ChatMessage message)
    {
        if (message.Text is not { } text)
        {
            return;
        }

        var hash = ChatText.Hash(text);
        Expectation? match;
        lock (_lock)
        {
            if (!_seen.Add($"{room}:{message.RoomId}:{message.Id}"))
            {
                return;
            }

            _seenOrder.Enqueue($"{room}:{message.RoomId}:{message.Id}");
            if (_seenOrder.Count > RememberedMessages)
            {
                _seen.Remove(_seenOrder.Dequeue());
            }

            match = _expected.Find(expectation => expectation.Room == room && expectation.TextHash == hash);
            if (match is not null)
            {
                _expected.Remove(match);
            }
        }

        match?.Confirm();
    }

    private void Forget(Expectation expectation)
    {
        lock (_lock)
        {
            _expected.Remove(expectation);
        }
    }

    /// <summary>One message being waited for. Disposing it stops the wait.</summary>
    public sealed class Expectation : IDisposable
    {
        private readonly ChatEchoes _owner;
        private readonly TaskCompletionSource _echoed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Expectation(ChatEchoes owner, ChatRoom room, string textHash)
        {
            _owner = owner;
            Room = room;
            TextHash = textHash;
        }

        public ChatRoom Room { get; }

        public string TextHash { get; }

        /// <summary>Completes when the message came back.</summary>
        public Task Echoed => _echoed.Task;

        internal void Confirm() => _echoed.TrySetResult();

        public void Dispose() => _owner.Forget(this);
    }
}
