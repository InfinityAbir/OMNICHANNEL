using Microsoft.Extensions.Configuration;

namespace Omnichannel.Infrastructure.Persistence;

/// <summary>
/// Loads Neon's .env.local and maps its variables onto the app's own connection-string keys.
/// Explicitly configured values (environment variables, Render secrets, command-line args)
/// always win, so a Neon pull never overwrites a deliberate override.
/// </summary>
public static class NeonConnectionStrings
{
    /// <summary>Loads the nearest .env.local, walking up from the current directory.</summary>
    public static void LoadEnvFile(IConfiguration configuration)
    {
        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, ".env.local");
            if (File.Exists(candidate))
            {
                LoadEnvFile(configuration, candidate);
                return;
            }

            directory = directory.Parent;
        }
    }

    /// <summary>Loads a specific env file. Each line is KEY=VALUE; # starts a comment.</summary>
    public static void LoadEnvFile(IConfiguration configuration, string path)
    {
        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (value.Length >= 2
                && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1];
            }

            if (!string.IsNullOrWhiteSpace(key) && string.IsNullOrWhiteSpace(configuration[key]))
            {
                configuration[key] = value;
            }
        }
    }

    public static void Apply(IConfiguration configuration)
    {
        // Pooled endpoint for normal application traffic (Npgsql pools on top of it).
        MapIfMissing(configuration, "Default", "DATABASE_URL");
        // Direct endpoint: EF migrations need session-level operations PgBouncer can't provide.
        MapIfMissing(configuration, "Migrations", "DATABASE_URL_UNPOOLED");
    }

    private static void MapIfMissing(IConfiguration configuration, string target, string source)
    {
        var targetKey = $"ConnectionStrings:{target}";
        if (!string.IsNullOrWhiteSpace(configuration[targetKey]))
        {
            return;
        }

        var value = configuration[source];
        if (!string.IsNullOrWhiteSpace(value))
        {
            configuration[targetKey] = value;
        }
    }
}
