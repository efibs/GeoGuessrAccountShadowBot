// SPDX-License-Identifier: GPL-2.0-or-later

using System.Collections.Immutable;

namespace GeoGuessrAccountShadowBot.Domain.Model;

/// <summary>
/// Someone waiting for the club to answer their application.
/// </summary>
/// <param name="FirstSeenAt">When the bot first saw the application, since GeoGuessr sends no date.
/// Null until <see cref="ClubApplicationSet.WithFirstSeen"/> fills it in.</param>
public sealed record ClubApplicant(string UserId, string Nick, DateTimeOffset? FirstSeenAt = null);

/// <summary>
/// The pending applications to the club at one moment. GeoGuessr sends no frame for a new
/// application, so comparing two of these is how the bot learns about one.
/// </summary>
public sealed record ClubApplicationSet(ImmutableSortedDictionary<string, ClubApplicant> Pending)
{
    public static ClubApplicationSet From(IEnumerable<ClubApplicant> applicants) =>
        new(applicants.DistinctBy(applicant => applicant.UserId).ToImmutableSortedDictionary(applicant => applicant.UserId, applicant => applicant));

    /// <summary>
    /// Carries over when each application was first seen. New ones get <paramref name="now"/>, and so
    /// do those stored before the time was recorded.
    /// </summary>
    public ClubApplicationSet WithFirstSeen(ClubApplicationSet? previous, DateTimeOffset now) =>
        From(Pending.Values.Select(applicant => applicant with
        {
            FirstSeenAt = previous?.Pending.GetValueOrDefault(applicant.UserId)?.FirstSeenAt ?? now
        }));

    /// <summary>The applications that weren't pending in the earlier snapshot.</summary>
    public IReadOnlyList<ClubApplicant> NewSince(ClubApplicationSet previous) =>
        Pending.Values.Where(applicant => !previous.Pending.ContainsKey(applicant.UserId)).ToArray();
}
