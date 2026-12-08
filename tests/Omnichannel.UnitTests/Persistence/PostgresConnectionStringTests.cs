using Npgsql;
using Omnichannel.Infrastructure.Persistence;

namespace Omnichannel.UnitTests.Persistence;

public class PostgresConnectionStringTests
{
    [Fact]
    public void Normalize_KeywordValueString_ReturnsUnchanged()
    {
        const string input = "Host=localhost;Port=5432;Database=omnichannel;Username=dev;SSL Mode=Require";

        Assert.Equal(input, PostgresConnectionString.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_MissingConnectionString_ReturnsUnchanged(string? input)
    {
        Assert.Equal(input, PostgresConnectionString.Normalize(input));
    }

    [Fact]
    public void Normalize_PostgresUri_ConvertsPartsAndPreservesOptions()
    {
        const string input =
            "postgresql://omnichannel:p%40ss%3Aword@ep-abc.us-west-2.aws.neon.tech:5432/neondb"
            + "?sslmode=require&channel_binding=require&connect_timeout=10"
            + "&application_name=omnichannel&unknown_option=ignored";

        var normalized = PostgresConnectionString.Normalize(input)!;
        var parsed = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal("ep-abc.us-west-2.aws.neon.tech", parsed.Host);
        Assert.Equal(5432, parsed.Port);
        Assert.Equal("neondb", parsed.Database);
        Assert.Equal("omnichannel", parsed.Username);
        Assert.Equal("p@ss:word", parsed.Password);
        Assert.Equal(SslMode.Require, parsed.SslMode);
        Assert.Equal(ChannelBinding.Require, parsed.ChannelBinding);
        Assert.Equal(10, parsed.Timeout);
        Assert.Equal("omnichannel", parsed.ApplicationName);
    }

    [Fact]
    public void Normalize_UriWithoutOptions_UsesDefaultPortAndNpgsqlDefaults()
    {
        const string input = "postgres://user@db-host/omnichannel";

        var parsed = new NpgsqlConnectionStringBuilder(PostgresConnectionString.Normalize(input)!);

        Assert.Equal("db-host", parsed.Host);
        Assert.Equal(5432, parsed.Port);
        Assert.Equal("omnichannel", parsed.Database);
        Assert.Equal("user", parsed.Username);
        Assert.True(string.IsNullOrEmpty(parsed.Password));
        Assert.Equal(SslMode.Prefer, parsed.SslMode);
    }
}
