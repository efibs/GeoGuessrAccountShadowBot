// SPDX-License-Identifier: GPL-2.0-or-later

using System.Reflection;
using System.Text.Json;
using AwesomeAssertions;
using GeoGuessrAccountShadowBot.Infrastructure.GeoGuessr.Http;
using Refit;

namespace GeoGuessrAccountShadowBot.Tests.Infrastructure;

/// <summary>A type missing from the context compiles, and only fails once its endpoint is called.</summary>
public sealed class GeoGuessrJsonContextTests
{
    [Fact]
    public void EveryTypeOfTheRestApi_IsRegistered()
    {
        var methods = typeof(IGeoGuessrRestApi).GetMethods();
        var responses = methods
            .Select(method => method.ReturnType.GetGenericArguments().Single())
            .Where(type => type != typeof(IApiResponse))
            .Select(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IApiResponse<>) ? type.GetGenericArguments().Single() : type);
        var bodies = methods
            .SelectMany(method => method.GetParameters())
            .Where(parameter => parameter.GetCustomAttribute<BodyAttribute>() is not null)
            .Select(parameter => parameter.ParameterType);

        var types = responses.Concat(bodies).Distinct().ToArray();

        types.Should().NotBeEmpty();
        types.Where(type => GeoGuessrJsonContext.Default.GetTypeInfo(type) is null).Should().BeEmpty();
    }

    [Fact]
    public void NumbersInQuotes_AreAccepted()
    {
        var peak = JsonSerializer.Deserialize("""{"peakOverallRating":"1200"}""", GeoGuessrJsonContext.Default.RankedPeakRatingDto);

        peak!.PeakOverallRating.Should().Be(1200);
    }
}
