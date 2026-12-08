using Npgsql;

namespace Omnichannel.Infrastructure.Persistence;

/// <summary>
/// Normalizes a libpq-style Postgres URI (what Render's "fromDatabase" and Neon hand out) into
/// the keyword=value form Npgsql expects. Providers use different query-parameter spellings, so
/// the small set of libpq parameters we care about is mapped explicitly rather than passed through.
/// Keyword=value strings are returned untouched — callers can always set Npgsql options directly.
/// </summary>
public static class PostgresConnectionString
{
    // libpq URI parameter -> Npgsql connection-string keyword. Deliberately an allowlist: unknown
    // parameters are ignored instead of being forwarded to Npgsql, where a typo would fail startup.
    private static readonly Dictionary<string, string> QueryParameterKeywords =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sslmode"] = "SSL Mode",
            ["channel_binding"] = "Channel Binding",
            ["application_name"] = "Application Name",
            ["connect_timeout"] = "Timeout",
            ["options"] = "Options",
            ["target_session_attrs"] = "Target Session Attributes",
            ["encoding"] = "Client Encoding",
        };

    public static string? Normalize(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)
            || (!connectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
                && !connectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)))
        {
            return connectionString;
        }

        var uri = new Uri(connectionString);
        var userInfo = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port == -1 ? 5432 : uri.Port,
            Database = uri.AbsolutePath.TrimStart('/'),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty,
        };

        foreach (var parameter in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = parameter.Split('=', 2);
            if (pair.Length != 2)
            {
                continue;
            }

            var name = Uri.UnescapeDataString(pair[0]);
            if (QueryParameterKeywords.TryGetValue(name, out var keyword))
            {
                // Values are already URL-decoded; NpgsqlConnectionStringBuilder quotes/validates them.
                builder[keyword] = Uri.UnescapeDataString(pair[1]);
            }
        }

        return builder.ConnectionString;
    }
}
