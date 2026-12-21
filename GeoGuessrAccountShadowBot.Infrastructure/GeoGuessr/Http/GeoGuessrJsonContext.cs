// SPDX-License-Identifier: GPL-2.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;

namespace GeoGuessrAccountShadowBot.Infrastructure.GeoGuessr.Http;

/// <summary>
/// The JSON metadata Refit needs to work without reflection. Every type that
/// <see cref="IGeoGuessrRestApi"/> sends or returns has to be listed. The web defaults also accept
/// numbers in quotes, which Refit's own defaults don't.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ProfileResponse))]
[JsonSerializable(typeof(FriendshipsResponse))]
[JsonSerializable(typeof(List<NotificationDto>))]
[JsonSerializable(typeof(FriendsSummaryResponse))]
[JsonSerializable(typeof(Dictionary<string, ChatRoomDto>))]
[JsonSerializable(typeof(ChatRoomDto))]
[JsonSerializable(typeof(PlayerIdentityResponse))]
[JsonSerializable(typeof(UserDto))]
[JsonSerializable(typeof(RankedPeakRatingDto))]
[JsonSerializable(typeof(ClubDto))]
[JsonSerializable(typeof(MyClubResponse))]
[JsonSerializable(typeof(List<ClubMemberDto>))]
[JsonSerializable(typeof(RankedProgressDto))]
[JsonSerializable(typeof(SeasonPassDto))]
[JsonSerializable(typeof(ClubApplicationsResponse))]
[JsonSerializable(typeof(ClubApplicationAnswer))]
internal sealed partial class GeoGuessrJsonContext : JsonSerializerContext;
