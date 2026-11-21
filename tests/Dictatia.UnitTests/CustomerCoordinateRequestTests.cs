using System.Text.Json;
using System.Text.Json.Serialization;
using Dictatia.Api.Customers.Api;
using Xunit;

namespace Dictatia.UnitTests;

public sealed class CustomerCoordinateRequestTests
{
    [Fact]
    public void Create_customer_request_accepts_documented_coordinate_pair_shape()
    {
        const string json = """{"legalName":"Fictional customer","addresses":[{"label":"Office","addressLine1":"1 Example Road","coordinates":{"latitude":90.000001,"longitude":0}}]}""";
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        var request = JsonSerializer.Deserialize<CreateCustomerRequest>(json, options);
        var coordinates = Assert.Single(request!.Addresses!).Coordinates;

        Assert.Equal(90.000001m, coordinates!.Latitude);
        Assert.Equal(0m, coordinates.Longitude);
    }
}
