// SPDX-License-Identifier: GPL-2.0-or-later

namespace GeoGuessrAccountShadowBot.Infrastructure.GeoGuessr.Http;

// Only the fields the bot uses are declared. Responses also carry things it must never hold on to,
// such as club join tokens and the account's device token.

internal sealed record ProfileResponse(ProfileUser User);

internal sealed record ProfileUser(string Id);

internal sealed record FriendshipsResponse(
    List<string> FriendIds,
    List<string> ReceivedFriendRequests,
    List<string> SentFriendRequests);

internal sealed record NotificationDto(string Id, int Type, NotificationSenderDto? SentBy, DateTimeOffset SentAt);

internal sealed record NotificationSenderDto(string? Id, string? Nick);

internal sealed record FriendsSummaryResponse(bool HasMore, List<ChatRoomDto>? FriendChatRooms);

internal sealed record ChatRoomDto(string? RoomId, int MessageCount, List<ChatMessageDto>? Messages);

internal sealed record ChatMessageDto(
    string Id,
    string? PayloadType,
    string? TextPayload,
    string? SourceType,
    string SourceId,
    string RecipientId,
    DateTimeOffset SentAt,
    string RoomId);

internal sealed record PlayerIdentityResponse(PlayerIdentityDto? Player);

internal sealed record PlayerIdentityDto(string? Nick);

internal sealed record MyClubResponse(string? ClubId);

internal sealed record ClubMemberDto(ClubMemberUserDto User, int Role);

internal sealed record ClubMemberUserDto(string UserId, string Nick);

internal sealed record RankedProgressDto(int? DivisionNumber, string? DivisionName, int? Rating, List<bool>? LatestGames = null);

internal sealed record RankedPeakRatingDto(int? PeakOverallRating);

internal sealed record UserDto(
    string Id,
    string Nick,
    DateTimeOffset? Created,
    bool IsProUser,
    string? Type,
    string? CustomImage,
    UserPinDto? Pin,
    string? CountryCode,
    bool IsBanned,
    bool ChatBan,
    DateTimeOffset? SuspendedUntil,
    UserProgressDto? Progress,
    UserClubDto? Club);

internal sealed record UserPinDto(string? Url);

internal sealed record UserProgressDto(int? Level);

internal sealed record UserClubDto(string ClubId, string Tag, int Level);

internal sealed record ClubDto(string? Name);

internal sealed record SeasonPassDto(string? SeasonId);

/// <summary>
/// The site merges this list with invitations, so entries carry their kind. The token asks for the
/// next page, and is missing on the last.
/// </summary>
internal sealed record ClubApplicationsResponse(List<ClubApplicationDto>? Items, string? PaginationToken = null);

/// <summary><c>clubUserType</c> is 3 for an application and 2 for an invitation.</summary>
internal sealed record ClubApplicationDto(string UserId, string? Nick, int ClubUserType);

internal sealed record ClubApplicationAnswer(string UserId);
