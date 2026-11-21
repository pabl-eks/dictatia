using YamlDotNet.RepresentationModel;
using Xunit;

namespace Dictatia.ContractTests;

public sealed class CalendarContractTests
{
    [Fact]
    public void Calendar_contract_is_read_only_bounded_authorized_and_minimal()
    {
        var document = LoadContract();
        var paths = Mapping(document, "paths");
        var calendar = Mapping(Mapping(paths, "/api/v1/calendar/activities"), "get");
        Assert.Equal("listCalendarActivities", Scalar(calendar, "operationId"));
        Assert.Contains(Sequence(calendar, "security").Children,
            item => item.ToString().Contains("cookieAuth", StringComparison.Ordinal));
        Assert.Contains(Sequence(calendar, "security").Children,
            item => item.ToString().Contains("bearerAuth", StringComparison.Ordinal));

        var parameters = Sequence(calendar, "parameters").Children.Cast<YamlMappingNode>().ToArray();
        Assert.Contains(parameters, item => Scalar(item, "name") == "fromUtc" && Scalar(item, "required") == "true");
        Assert.Contains(parameters, item => Scalar(item, "name") == "toUtc" && Scalar(item, "required") == "true");
        Assert.Contains(parameters, item => Scalar(item, "name") == "responsibleUserId");
        var limit = Assert.Single(parameters, item => Scalar(item, "name") == "limit");
        Assert.Equal("100", Scalar(Mapping(limit, "schema"), "maximum"));
        var cursor = Assert.Single(parameters, item => Scalar(item, "name") == "cursor");
        Assert.Equal("2048", Scalar(Mapping(cursor, "schema"), "maxLength"));

        var response = Mapping(calendar, "responses");
        var success = Mapping(response, "200");
        Assert.Equal("no-store", Sequence(Mapping(Mapping(Mapping(success, "headers"), "Cache-Control"), "schema"), "enum")
            .Children.Single().ToString());
        var schema = Mapping(Mapping(document, "components"), "schemas");
        var itemProperties = Mapping(Mapping(schema, "CalendarActivityItem"), "properties");
        foreach (var property in new[] { "notes", "summary", "contactIds", "privateNoteId", "aiJobId" })
            Assert.DoesNotContain(property, itemProperties.Children.Keys.Select(key => key.ToString()), StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Calendar_commitment_contract_is_date_bounded_and_uses_the_commitments_read_scope()
    {
        var document = LoadContract();
        var paths = Mapping(document, "paths");
        var calendar = Mapping(Mapping(paths, "/api/v1/calendar/commitments"), "get");
        Assert.Equal("listCalendarCommitments", Scalar(calendar, "operationId"));
        Assert.Contains("commitments.read", Scalar(calendar, "description"), StringComparison.Ordinal);
        Assert.Contains(Sequence(calendar, "security").Children,
            item => item.ToString().Contains("cookieAuth", StringComparison.Ordinal));
        Assert.Contains(Sequence(calendar, "security").Children,
            item => item.ToString().Contains("bearerAuth", StringComparison.Ordinal));

        var parameters = Sequence(calendar, "parameters").Children.Cast<YamlMappingNode>().ToArray();
        Assert.Contains(parameters, item => Scalar(item, "name") == "fromDate" && Scalar(item, "required") == "true");
        Assert.Contains(parameters, item => Scalar(item, "name") == "toDate" && Scalar(item, "required") == "true");
        Assert.Contains(parameters, item => Scalar(item, "name") == "assignedUserId");
        var limit = Assert.Single(parameters, item => Scalar(item, "name") == "limit");
        Assert.Equal("100", Scalar(Mapping(limit, "schema"), "maximum"));
        var cursor = Assert.Single(parameters, item => Scalar(item, "name") == "cursor");
        Assert.Equal("2048", Scalar(Mapping(cursor, "schema"), "maxLength"));

        var response = Mapping(calendar, "responses");
        var success = Mapping(response, "200");
        Assert.Equal("no-store", Sequence(Mapping(Mapping(Mapping(success, "headers"), "Cache-Control"), "schema"), "enum")
            .Children.Single().ToString());
        var schema = Mapping(Mapping(document, "components"), "schemas");
        var itemProperties = Mapping(Mapping(schema, "CalendarCommitmentItem"), "properties");
        Assert.Contains("dueDate", itemProperties.Children.Keys.Select(key => key.ToString()), StringComparer.Ordinal);
        foreach (var property in new[] { "privateNoteId", "recordingId", "aiJobId", "proposalId" })
            Assert.DoesNotContain(property, itemProperties.Children.Keys.Select(key => key.ToString()), StringComparer.OrdinalIgnoreCase);
    }

    private static YamlMappingNode LoadContract()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "Dictatia.slnx"))) current = current.Parent;
        var path = Path.Combine(current?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found."),
            "contracts", "openapi", "dictatia-v1.yaml");
        using var reader = new StreamReader(path);
        var yaml = new YamlStream();
        yaml.Load(reader);
        return Assert.IsType<YamlMappingNode>(yaml.Documents.Single().RootNode);
    }

    private static YamlMappingNode Mapping(YamlMappingNode parent, string key) =>
        Assert.IsType<YamlMappingNode>(parent[new YamlScalarNode(key)]);

    private static YamlSequenceNode Sequence(YamlMappingNode parent, string key) =>
        Assert.IsType<YamlSequenceNode>(parent[new YamlScalarNode(key)]);

    private static string? Scalar(YamlMappingNode parent, string key) =>
        parent.Children.FirstOrDefault(pair => pair.Key.ToString() == key).Value?.ToString();
}
