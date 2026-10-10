using YamlDotNet.RepresentationModel;
using Xunit;

namespace Dictatia.ContractTests;

public sealed class OpenApiContractTests
{
    [Fact]
    public void Authoritative_contract_is_valid_and_contains_only_mvp001_operations()
    {
        var root = FindRepositoryRoot();
        var contractPath = Path.Combine(root, "contracts", "openapi", "dictatia-v1.yaml");
        using var reader = new StreamReader(contractPath);
        var yaml = new YamlStream();
        yaml.Load(reader);
        var document = Assert.IsType<YamlMappingNode>(yaml.Documents.Single().RootNode);
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);

        Assert.Equal("3.1.0", document[new YamlScalarNode("openapi")]?.ToString());
        var info = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("info")]);
        Assert.Equal("Dictatia API", info[new YamlScalarNode("title")]?.ToString());
        Assert.Equal("1.0.0", info[new YamlScalarNode("version")]?.ToString());
        Assert.Contains(paths.Children.Keys, path => path.ToString() == "/health/live");
        Assert.Contains(paths.Children.Keys, path => path.ToString() == "/health/ready");
        Assert.DoesNotContain(paths.Children.Keys, path => path.ToString().StartsWith("/api/v1/", StringComparison.Ordinal));
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "Dictatia.slnx")))
        {
            current = current.Parent;
        }

        return current?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
