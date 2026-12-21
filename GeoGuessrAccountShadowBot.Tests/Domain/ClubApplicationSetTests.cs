// SPDX-License-Identifier: GPL-2.0-or-later

using System.Text.Json;
using AwesomeAssertions;
using GeoGuessrAccountShadowBot.Domain.Model;

namespace GeoGuessrAccountShadowBot.Tests.Domain;

public sealed class ClubApplicationSetTests
{
    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static ClubApplicationSet Fetched(params string[] ids) =>
        ClubApplicationSet.From(ids.Select(id => new ClubApplicant(id, id)));

    [Fact]
    public void FirstSeen_IsKept_WhileAnApplicationStaysPending()
    {
        var first = Fetched("a").WithFirstSeen(null, Start);
        var second = Fetched("a", "b").WithFirstSeen(first, Start.AddDays(2));

        second.Pending["a"].FirstSeenAt.Should().Be(Start);
        second.Pending["b"].FirstSeenAt.Should().Be(Start.AddDays(2));
    }

    [Fact]
    public void FirstSeen_StartsOver_WhenSomeoneAppliesAgain()
    {
        var first = Fetched("a").WithFirstSeen(null, Start);
        var withdrawn = Fetched().WithFirstSeen(first, Start.AddDays(1));
        var again = Fetched("a").WithFirstSeen(withdrawn, Start.AddDays(2));

        again.Pending["a"].FirstSeenAt.Should().Be(Start.AddDays(2));
    }

    [Fact]
    public void SnapshotsStoredBeforeTheTimeWasRecorded_StillLoad_AndCountFromNow()
    {
        var stored = JsonSerializer.Deserialize<ClubApplicationSet>("""{"Pending":{"a":{"UserId":"a","Nick":"A"}}}""")!;

        var current = Fetched("a").WithFirstSeen(stored, Start);

        current.Pending["a"].FirstSeenAt.Should().Be(Start);
        current.NewSince(stored).Should().BeEmpty();
    }
}
