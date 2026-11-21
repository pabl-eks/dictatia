using Dictatia.Api.Maps.Application;
using Dictatia.Api.Shared.Domain;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class Wgs84CoordinatePairTests
{
    [Fact]
    public void Wgs84_bounds_and_zero_are_valid()
    {
        Assert.True(Wgs84CoordinatePair.TryCreate(-90m, -180m, out var southwest));
        Assert.Equal(-90m, southwest.Latitude);
        Assert.Equal(-180m, southwest.Longitude);
        Assert.True(Wgs84CoordinatePair.TryCreate(90m, 180m, out var northeast));
        Assert.Equal(90m, northeast.Latitude);
        Assert.Equal(180m, northeast.Longitude);
        Assert.True(Wgs84CoordinatePair.TryCreate(0m, 0m, out var zero));
        Assert.Equal(0m, zero.Latitude);
        Assert.Equal(0m, zero.Longitude);
    }

    [Fact]
    public void Coordinates_are_rounded_to_six_decimals_after_range_validation()
    {
        Assert.True(Wgs84CoordinatePair.TryCreate(40.4168005m, -3.7037995m, out var coordinates));
        Assert.Equal(40.416801m, coordinates.Latitude);
        Assert.Equal(-3.703800m, coordinates.Longitude);
        Assert.False(Wgs84CoordinatePair.TryCreate(90.0000001m, 0, out _));
        Assert.False(Wgs84CoordinatePair.TryCreate(0, -180.0000001m, out _));
    }

    [Fact]
    public void Map_viewport_accepts_antimeridian_crossing_but_rejects_degenerate_ranges()
    {
        Assert.True(new MapViewport(170, -20, -170, 20).IsValid);
        Assert.True(new MapViewport(-180, -90, 180, 90).IsValid);
        Assert.False(new MapViewport(10, -20, 10, 20).IsValid);
        Assert.False(new MapViewport(-10, 20, 10, -20).IsValid);
        Assert.False(new MapViewport(-181, -20, 10, 20).IsValid);
    }
}
