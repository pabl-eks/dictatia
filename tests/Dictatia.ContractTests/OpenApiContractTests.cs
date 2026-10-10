using YamlDotNet.RepresentationModel;
using Xunit;

namespace Dictatia.ContractTests;

public sealed class OpenApiContractTests
{
    [Fact]
    public void Authoritative_contract_is_valid_and_contains_mvp002_authentication_operations()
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
        foreach (var path in new[]
                 {
                     "/api/v1/auth/bootstrap/status",
                     "/api/v1/auth/csrf",
                     "/api/v1/auth/bootstrap",
                     "/api/v1/auth/login",
                     "/api/v1/auth/logout",
                     "/api/v1/auth/me"
                 })
        {
            Assert.Contains(paths.Children.Keys, candidate => candidate.ToString() == path);
        }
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
