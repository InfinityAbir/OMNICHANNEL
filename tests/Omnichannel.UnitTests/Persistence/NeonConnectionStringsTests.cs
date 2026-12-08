using Microsoft.Extensions.Configuration;
using Omnichannel.Infrastructure.Persistence;

namespace Omnichannel.UnitTests.Persistence;

public class NeonConnectionStringsTests
{
    [Fact]
    public void Apply_MapsNeonPooledAndDirectStrings()
    {
        var configuration = Build(new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = "postgres://user@pooled-host/neondb",
            ["DATABASE_URL_UNPOOLED"] = "postgres://user@direct-host/neondb",
        });

        NeonConnectionStrings.Apply(configuration);

        Assert.Equal("postgres://user@pooled-host/neondb", configuration.GetConnectionString("Default"));
        Assert.Equal("postgres://user@direct-host/neondb", configuration.GetConnectionString("Migrations"));
    }

    [Fact]
    public void Apply_DoesNotOverwriteExplicitlyConfiguredStrings()
    {
        var configuration = Build(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = "Host=custom",
            ["ConnectionStrings:Migrations"] = "Host=custom-direct",
            ["DATABASE_URL"] = "postgres://user@pooled-host/neondb",
            ["DATABASE_URL_UNPOOLED"] = "postgres://user@direct-host/neondb",
        });

        NeonConnectionStrings.Apply(configuration);

        Assert.Equal("Host=custom", configuration.GetConnectionString("Default"));
        Assert.Equal("Host=custom-direct", configuration.GetConnectionString("Migrations"));
    }

    [Fact]
    public void Apply_WithoutNeonVariables_LeavesConfigurationUnchanged()
    {
        var configuration = Build(new Dictionary<string, string?>());

        NeonConnectionStrings.Apply(configuration);

        Assert.Null(configuration.GetConnectionString("Default"));
        Assert.Null(configuration.GetConnectionString("Migrations"));
    }

    [Fact]
    public void LoadEnvFile_ReadsNeonKeysWithoutOverridingExistingValues()
    {
        var path = Path.Combine(Path.GetTempPath(), $"omnichannel-env-{Guid.NewGuid():N}.local");
        try
        {
            File.WriteAllLines(path,
            [
                "# Neon variables",
                "DATABASE_URL=\"postgres://user@pooled/neondb\"",
                "DATABASE_URL_UNPOOLED='postgres://user@direct/neondb'",
                "CUSTOM_KEY=existing-wins",
                "EMPTY_KEY=",
                "MALFORMED_LINE",
            ]);
            var configuration = Build(new Dictionary<string, string?> { ["CUSTOM_KEY"] = "real-env" });

            NeonConnectionStrings.LoadEnvFile(configuration, path);
            NeonConnectionStrings.Apply(configuration);

            Assert.Equal("real-env", configuration["CUSTOM_KEY"]);
            Assert.Equal("postgres://user@pooled/neondb", configuration.GetConnectionString("Default"));
            Assert.Equal("postgres://user@direct/neondb", configuration.GetConnectionString("Migrations"));
            Assert.Equal(string.Empty, configuration["EMPTY_KEY"]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static IConfiguration Build(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
