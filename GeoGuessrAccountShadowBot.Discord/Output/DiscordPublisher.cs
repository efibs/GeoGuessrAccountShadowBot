// SPDX-License-Identifier: GPL-2.0-or-later

using System.Net;
using Discord;
using Discord.Net;
using Discord.WebSocket;
using GeoGuessrAccountShadowBot.Application.Automation;
using GeoGuessrAccountShadowBot.Application.Notifications;
using GeoGuessrAccountShadowBot.Application.Options;
using GeoGuessrAccountShadowBot.Application.Ports;
using GeoGuessrAccountShadowBot.Discord.Rendering;
using GeoGuessrAccountShadowBot.Domain.Events;
using GeoGuessrAccountShadowBot.Domain.Model;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GeoGuessrAccountShadowBot.Discord.Output;

/// <summary>
/// The one path from the bot to Discord. The dispatcher runs deliveries one at a time, so two
/// messages from a new partner can't create two forum posts.
/// </summary>
internal sealed partial class DiscordPublisher(
    DiscordSocketClient client,
    IShadowStore store,
    IAutomationStore automations,
    PlayerDirectory players,
    ForumPostMaintenance postMaintenance,
    IOptions<ShadowOptions> options,
    TimeProvider timeProvider,
    ILogger<DiscordPublisher> logger) : IDiscordPublisher
{
    private const ThreadArchiveDuration ArchiveAfter = ThreadArchiveDuration.OneWeek;

    /// <summary>Discord.Net has no name for this error code.</summary>
    private const DiscordErrorCode ThreadIsLocked = (DiscordErrorCode)160005;

    private ShadowOptions Settings => options.Value;

    public async Task<DeliveryResult> PublishAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        try
        {
            await (message switch
            {
                EventCard card => PublishCardAsync(card, cancellationToken),
                ChatLine line => PublishChatLineAsync(line, cancellationToken),
                FriendRequestCard request => PublishFriendRequestAsync(request, cancellationToken),
                FriendRequestOutcome outcome => PublishFriendRequestOutcomeAsync(outcome, cancellationToken),
                StatusMessage status => PublishStatusAsync(status),
                ReplyFeedback feedback => PublishReplyFeedbackAsync(feedback),
                AutomationPost post => PublishAutomationPostAsync(post),
                AutomationForumNote note => PublishToPartnerAsync(note.PartnerUserId, AutomationRenderer.RenderForumNote(note), cancellationToken),
                AutomationReport report => PublishAutomationReportAsync(report, cancellationToken),
                AutomationApprovalRequest request => PublishApprovalRequestAsync(request, cancellationToken),
                AutomationApprovalOutcome outcome => PublishApprovalOutcomeAsync(outcome, cancellationToken),
                _ => throw new InvalidOperationException($"Unknown outbox message {message.GetType().Name}.")
            }).ConfigureAwait(false);

            return DeliveryResult.Delivered;
        }
        catch (HttpException exception)
        {
            return Classify(exception);
        }
        catch (TimeoutException exception)
        {
            return new DeliveryResult(DeliveryStatus.Transient, exception.Message);
        }
        catch (MissingChannelException exception)
        {
            return new DeliveryResult(DeliveryStatus.Permanent, exception.Message);
        }
    }

    private async Task PublishCardAsync(EventCard card, CancellationToken cancellationToken)
    {
        var settings = Settings.Events.GetValueOrDefault(card.EventKey);
        var channel = await RequireChannelAsync<IMessageChannel>(settings?.ChannelId ?? Settings.Discord.DefaultChannelId).ConfigureAwait(false);
        var nick = card.ActorUserId is { } actor ? await players.GetNickAsync(actor, cancellationToken).ConfigureAwait(false) : (UntrustedText?)null;
        var roles = (IReadOnlyCollection<ulong>?)settings?.PingRoleIds ?? [];

        await channel.SendMessageAsync(
            MentionPolicy.PingLine(roles),
            embed: CardRenderer.Render(card, nick).ToEmbed(),
            allowedMentions: MentionPolicy.Roles(roles)).ConfigureAwait(false);
    }

    private async Task PublishChatLineAsync(ChatLine line, CancellationToken cancellationToken)
    {
        var nick = await players.GetNickAsync(line.PartnerUserId, cancellationToken).ConfigureAwait(false);
        await PublishToPartnerAsync(line.PartnerUserId, CardRenderer.RenderChatLine(line, nick, timeProvider.GetUtcNow()), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Posts in the partner's forum post, creating it if there is none.</summary>
    private async Task PublishToPartnerAsync(string partnerUserId, string content, CancellationToken cancellationToken)
    {
        var nick = await players.GetNickAsync(partnerUserId, cancellationToken).ConfigureAwait(false);
        var chunks = MessageChunker.Chunk(content);

        var mapped = await store.FindPartnerThreadAsync(partnerUserId, cancellationToken).ConfigureAwait(false);
        if (mapped is not null && await TrySendToThreadAsync(mapped, chunks, nick, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await CreatePostAsync(partnerUserId, nick, chunks, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends to an existing post, and returns false if that post no longer exists.</summary>
    private async Task<bool> TrySendToThreadAsync(PartnerThread mapped, IReadOnlyList<string> chunks, UntrustedText nick, CancellationToken cancellationToken)
    {
        var thread = await FindChannelAsync<IThreadChannel>(mapped.ThreadId).ConfigureAwait(false);
        if (thread is null)
        {
            return false;
        }

        try
        {
            await SendChunksAsync(thread, chunks).ConfigureAwait(false);
        }
        catch (HttpException exception) when (exception.DiscordCode == DiscordErrorCode.UnknownChannel)
        {
            return false;
        }
        catch (HttpException exception) when (exception.DiscordCode == ThreadIsLocked)
        {
            await thread.ModifyAsync(properties =>
            {
                properties.Locked = false;
                properties.Archived = false;
            }).ConfigureAwait(false);
            await SendChunksAsync(thread, chunks).ConfigureAwait(false);
        }

        await postMaintenance.RefreshIfDueAsync(thread, mapped, nick, client.CurrentUser.Id, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task CreatePostAsync(string partnerUserId, UntrustedText nick, IReadOnlyList<string> chunks, CancellationToken cancellationToken)
    {
        var forumId = Settings.Forum.ChannelId ?? throw new MissingChannelException("No forum channel is configured.");
        var forum = await RequireChannelAsync<IForumChannel>(forumId).ConfigureAwait(false);
        var title = ForumTitle.Create(nick, partnerUserId);

        var post = await forum.CreatePostAsync(
            title,
            ArchiveAfter,
            text: CardRenderer.WithProfileLink(chunks[0], partnerUserId),
            allowedMentions: MentionPolicy.Nobody(),
            flags: MessageFlags.SuppressEmbeds).ConfigureAwait(false);

        await store.SavePartnerThreadAsync(new PartnerThread(partnerUserId, post.Id, title, timeProvider.GetUtcNow()), cancellationToken).ConfigureAwait(false);
        await SendChunksAsync(post, chunks.Skip(1)).ConfigureAwait(false);
    }

    private static async Task SendChunksAsync(IMessageChannel channel, IEnumerable<string> chunks)
    {
        foreach (var chunk in chunks)
        {
            await channel.SendMessageAsync(chunk, allowedMentions: MentionPolicy.Nobody(), flags: MessageFlags.SuppressEmbeds).ConfigureAwait(false);
        }
    }

    private async Task PublishFriendRequestAsync(FriendRequestCard request, CancellationToken cancellationToken)
    {
        var settings = Settings.Events.GetValueOrDefault(EventKeys.FriendRequestReceived);
        var channel = await RequireChannelAsync<IMessageChannel>(settings?.ChannelId ?? Settings.Discord.DefaultChannelId).ConfigureAwait(false);
        var card = await RenderFriendRequestAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        var roles = (IReadOnlyCollection<ulong>?)settings?.PingRoleIds ?? [];

        var components = Settings.Control.FriendRequestButtons.Enabled
            ? new ComponentBuilder()
                .WithButton("Accept", FriendRequestButtonIds.Accept(request.UserId), ButtonStyle.Success)
                .WithButton("Decline", FriendRequestButtonIds.Decline(request.UserId), ButtonStyle.Danger)
                .Build()
            : null;

        var message = await channel.SendMessageAsync(
            MentionPolicy.PingLine(roles),
            embed: card.ToEmbed(),
            components: components,
            allowedMentions: MentionPolicy.Roles(roles)).ConfigureAwait(false);

        await store.SaveFriendRequestCardAsync(new FriendRequestCardLocation(request.UserId, channel.Id, message.Id), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Falls back to the name alone, because the request matters more than the details.</summary>
    private async Task<RenderedCard> RenderFriendRequestAsync(string userId, CancellationToken cancellationToken)
    {
        if (await players.GetProfileAsync(userId, cancellationToken).ConfigureAwait(false) is { } profile)
        {
            return CardRenderer.RenderFriendRequest(profile, timeProvider.GetUtcNow());
        }

        return CardRenderer.RenderFriendRequest(await players.GetNickAsync(userId, cancellationToken).ConfigureAwait(false));
    }

    private async Task PublishFriendRequestOutcomeAsync(FriendRequestOutcome outcome, CancellationToken cancellationToken)
    {
        var card = await store.FindFriendRequestCardAsync(outcome.UserId, cancellationToken).ConfigureAwait(false);
        if (card is null)
        {
            return;
        }

        await store.RemoveFriendRequestCardAsync(outcome.UserId, cancellationToken).ConfigureAwait(false);

        var channel = await FindChannelAsync<IMessageChannel>(card.ChannelId).ConfigureAwait(false);
        if (channel is null || await channel.GetMessageAsync(card.MessageId).ConfigureAwait(false) is not IUserMessage message)
        {
            return;
        }

        // Cards from before profile details have no author line, so they get replaced as a whole.
        var embed = message.Embeds.FirstOrDefault() is { Author: not null } existing
            ? CardRenderer.CloseFriendRequest(existing, outcome.BecameFriend)
            : CardRenderer.RenderFriendRequestOutcome(await players.GetNickAsync(outcome.UserId, cancellationToken).ConfigureAwait(false), outcome.BecameFriend).ToEmbed();

        await message.ModifyAsync(properties =>
        {
            properties.Embed = embed;
            properties.Components = new ComponentBuilder().Build();
            properties.AllowedMentions = MentionPolicy.Nobody();
        }).ConfigureAwait(false);
    }

    private async Task PublishStatusAsync(StatusMessage status)
    {
        var discord = Settings.Discord;
        var channel = await RequireChannelAsync<IMessageChannel>(discord.StatusChannelId ?? discord.DefaultChannelId).ConfigureAwait(false);
        IReadOnlyCollection<ulong> roles = status.Ping ? discord.StatusPingRoleIds : [];

        await channel.SendMessageAsync(
            MentionPolicy.PingLine(roles),
            embed: CardRenderer.RenderStatus(status).ToEmbed(),
            allowedMentions: MentionPolicy.Roles(roles)).ConfigureAwait(false);
    }

    /// <summary>
    /// Feedback must reach the author even when the bot lacks a permission, so only the reason is
    /// required, and it falls back to a plain message. Reacting to a message and replying to it both
    /// need Read Message History, and reacting also needs Add Reactions (issue #31).
    /// </summary>
    private async Task PublishReplyFeedbackAsync(ReplyFeedback feedback)
    {
        var channel = await FindChannelAsync<IMessageChannel>(feedback.ThreadId).ConfigureAwait(false);
        if (channel is null)
        {
            return;
        }

        IMessage? message;
        try
        {
            message = await channel.GetMessageAsync(feedback.MessageId).ConfigureAwait(false);
            if (message is null)
            {
                return;
            }
        }
        catch (HttpException exception) when (exception.HttpCode == HttpStatusCode.Forbidden)
        {
            LogFeedbackDegraded("read the reply", feedback.ThreadId, (int)exception.HttpCode, exception.DiscordCode);
            message = null;
        }

        if (feedback.Reason is { } reason)
        {
            await PostReasonAsync(channel, feedback, reason, canReply: message is not null).ConfigureAwait(false);
        }

        if (message is null)
        {
            return;
        }

        var reaction = feedback.Kind switch
        {
            ReplyFeedbackKind.Delivered => "✅",
            ReplyFeedbackKind.Unconfirmed => "⚠️",
            ReplyFeedbackKind.NotSent => "❌",
            _ => "🚫"
        };

        try
        {
            await message.AddReactionAsync(new Emoji(reaction)).ConfigureAwait(false);
        }
        catch (HttpException exception) when (exception.HttpCode == HttpStatusCode.Forbidden || feedback.Reason is not null)
        {
            // A missing permission won't fix itself, and once the reason is posted a retry would post it twice.
            LogFeedbackDegraded("react to the reply", feedback.ThreadId, (int)exception.HttpCode, exception.DiscordCode);
        }
    }

    private async Task PostReasonAsync(IMessageChannel channel, ReplyFeedback feedback, string reason, bool canReply)
    {
        if (canReply)
        {
            try
            {
                await channel.SendMessageAsync(
                    reason,
                    messageReference: new MessageReference(feedback.MessageId),
                    allowedMentions: MentionPolicy.Nobody()).ConfigureAwait(false);
                return;
            }
            catch (HttpException exception) when (exception.HttpCode == HttpStatusCode.Forbidden)
            {
                LogFeedbackDegraded("reply to the reply", feedback.ThreadId, (int)exception.HttpCode, exception.DiscordCode);
            }
        }

        await channel.SendMessageAsync(reason, allowedMentions: MentionPolicy.Nobody()).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not {Action} in forum post {ThreadId}: Discord answered {HttpCode} ({DiscordCode}). Feedback on replies needs Read Message History and Add Reactions in the forum")]
    private partial void LogFeedbackDegraded(string action, ulong threadId, int httpCode, DiscordErrorCode? discordCode);

    /// <summary>A rule's channel, else the automation report channel, else the status channel.</summary>
    private ulong AutomationChannel(ulong? channelId) =>
        channelId ?? Settings.Control.Automation.ReportChannelId ?? Settings.Discord.StatusChannelId ?? Settings.Discord.DefaultChannelId;

    private async Task PublishAutomationPostAsync(AutomationPost post)
    {
        var channel = await RequireChannelAsync<IMessageChannel>(AutomationChannel(post.ChannelId)).ConfigureAwait(false);
        await channel.SendMessageAsync(
            MentionPolicy.PingLine(post.PingRoleIds),
            embed: AutomationRenderer.RenderPost(post).ToEmbed(),
            allowedMentions: MentionPolicy.Roles(post.PingRoleIds)).ConfigureAwait(false);
    }

    private async Task PublishAutomationReportAsync(AutomationReport report, CancellationToken cancellationToken)
    {
        var channel = await RequireChannelAsync<IMessageChannel>(AutomationChannel(report.ChannelId)).ConfigureAwait(false);
        var nick = report.SubjectUserId is { } subject ? await players.GetNickAsync(subject, cancellationToken).ConfigureAwait(false) : (UntrustedText?)null;
        await channel.SendMessageAsync(
            embed: AutomationRenderer.RenderReport(report, nick).ToEmbed(),
            allowedMentions: MentionPolicy.Nobody()).ConfigureAwait(false);
    }

    private async Task PublishApprovalRequestAsync(AutomationApprovalRequest request, CancellationToken cancellationToken)
    {
        var channel = await RequireChannelAsync<IMessageChannel>(AutomationChannel(request.ChannelId)).ConfigureAwait(false);
        var nick = request.SubjectUserId is { } subject ? await players.GetNickAsync(subject, cancellationToken).ConfigureAwait(false) : (UntrustedText?)null;
        var buttons = new ComponentBuilder()
            .WithButton("Approve", AutomationButtonIds.Approve(request.RunId), ButtonStyle.Success)
            .WithButton("Reject", AutomationButtonIds.Reject(request.RunId), ButtonStyle.Danger)
            .Build();

        var message = await channel.SendMessageAsync(
            embed: AutomationRenderer.RenderApproval(request, nick).ToEmbed(),
            components: buttons,
            allowedMentions: MentionPolicy.Nobody()).ConfigureAwait(false);

        await automations.SetApprovalMessageAsync(request.RunId, channel.Id, message.Id, cancellationToken).ConfigureAwait(false);
    }

    private async Task PublishApprovalOutcomeAsync(AutomationApprovalOutcome outcome, CancellationToken cancellationToken)
    {
        if (await automations.FindRunAsync(outcome.RunId, cancellationToken).ConfigureAwait(false) is not { ApprovalChannelId: { } channelId, ApprovalMessageId: { } messageId })
        {
            return;
        }

        var channel = await FindChannelAsync<IMessageChannel>(channelId).ConfigureAwait(false);
        if (channel is null || await channel.GetMessageAsync(messageId).ConfigureAwait(false) is not IUserMessage message)
        {
            return;
        }

        var decision = AutomationRenderer.DescribeDecision(outcome);
        await message.ModifyAsync(properties =>
        {
            properties.Content = decision;
            properties.Components = new ComponentBuilder().Build();
            properties.AllowedMentions = MentionPolicy.Nobody();
        }).ConfigureAwait(false);
    }

    private async Task<T> RequireChannelAsync<T>(ulong channelId) where T : class, IChannel =>
        await FindChannelAsync<T>(channelId).ConfigureAwait(false)
        ?? throw new MissingChannelException($"Channel {channelId} doesn't exist or isn't a {typeof(T).Name}.");

    /// <summary>Asks the REST API if the cache misses, which is the normal case for archived posts.</summary>
    private async Task<T?> FindChannelAsync<T>(ulong channelId) where T : class, IChannel
    {
        if (client.GetChannel(channelId) is T cached)
        {
            return cached;
        }

        try
        {
            return await client.Rest.GetChannelAsync(channelId).ConfigureAwait(false) as T;
        }
        catch (HttpException exception) when (exception.DiscordCode == DiscordErrorCode.UnknownChannel)
        {
            return null;
        }
    }

    private static DeliveryResult Classify(HttpException exception)
    {
        var isTransient = exception.HttpCode == HttpStatusCode.TooManyRequests || (int)exception.HttpCode >= 500;
        return new DeliveryResult(
            isTransient ? DeliveryStatus.Transient : DeliveryStatus.Permanent,
            $"Discord answered {(int)exception.HttpCode} ({exception.DiscordCode})");
    }

    private sealed class MissingChannelException(string message) : Exception(message);
}
