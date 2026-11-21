namespace Dictatia.Api.Shared.Domain;

/// <summary>
/// A validated, six-decimal WGS84 coordinate pair. Inputs are range-checked
/// before normalization so rounding cannot turn an invalid value into a valid one.
/// </summary>
public readonly record struct Wgs84CoordinatePair
{
    private Wgs84CoordinatePair(decimal latitude, decimal longitude)
    {
        Latitude = latitude;
        Longitude = longitude;
    }

    public decimal Latitude { get; }
    public decimal Longitude { get; }

    public static bool TryCreate(decimal latitude, decimal longitude, out Wgs84CoordinatePair coordinates)
    {
        if (latitude is < -90m or > 90m || longitude is < -180m or > 180m)
        {
            coordinates = default;
            return false;
        }

        coordinates = new Wgs84CoordinatePair(
            decimal.Round(latitude, 6, MidpointRounding.AwayFromZero),
            decimal.Round(longitude, 6, MidpointRounding.AwayFromZero));
        return true;
    }

}
