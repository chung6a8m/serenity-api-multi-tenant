using Microsoft.Data.SqlClient;

namespace SerenityApi.Multitenancy;

internal sealed class TenantDatabaseException(string code, Exception? cause = null) : Exception(code, cause)
{
    internal string Code { get; } = code;
}

internal sealed class TenantDatabaseMap(IConfiguration configuration)
{
    internal string Resolve(string key)
    {
        if (!IsValidKey(key) ||
            configuration.GetSection("MultiTenancy:Databases").GetChildren()
                .SingleOrDefault(entry => string.Equals(entry.Key, key, StringComparison.Ordinal))?.Value is not { } target)
            throw new TenantDatabaseException("TenantDatabaseMappingMissing");
        return Parse(target).ConnectionString;
    }

    internal static bool IsValidKey(string key) => key.Length is > 0 and <= 128 &&
        key.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    internal static SqlConnectionStringBuilder Parse(string target)
    {
        try
        {
            var parsed = new SqlConnectionStringBuilder(target);
            if (string.IsNullOrWhiteSpace(parsed.DataSource) || string.IsNullOrWhiteSpace(parsed.InitialCatalog) ||
                parsed.AttachDBFilename.Length != 0 ||
                new[] { "master", "model", "msdb", "tempdb" }.Contains(parsed.InitialCatalog.Trim(), StringComparer.OrdinalIgnoreCase))
                throw new TenantDatabaseException("TenantDatabaseMappingInvalid");
            return parsed;
        }
        catch (ArgumentException)
        {
            throw new TenantDatabaseException("TenantDatabaseMappingInvalid");
        }
    }
}
