using System.Data;
using System.IO;
using Microsoft.EntityFrameworkCore;

namespace MovieManager.Infrastructure.Data;

public sealed record DatabaseHealthReport(
    bool IsHealthy,
    string IntegrityResult,
    IReadOnlyList<string> ForeignKeyViolations,
    string DatabasePath)
{
    public string Summary => IsHealthy
        ? "SQLite integrity and foreign-key checks passed."
        : $"SQLite check failed: {IntegrityResult}; foreign-key violations: {ForeignKeyViolations.Count}.";
}

/// <summary>
/// Read-only SQLite integrity checks intended for startup diagnostics and support reports.
/// </summary>
public static class DatabaseDiagnostics
{
    public static async Task<DatabaseHealthReport> CheckAsync(CancellationToken ct = default)
    {
        await using var db = DatabaseBootstrapper.CreateContext();
        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync(ct);

        string integrity;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA quick_check;";
            var result = await command.ExecuteScalarAsync(ct);
            integrity = Convert.ToString(result) ?? "No result";
        }

        var violations = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA foreign_key_check;";
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (violations.Count >= 50) break;
                var table = reader.IsDBNull(0) ? "unknown" : reader.GetString(0);
                var rowId = reader.IsDBNull(1) ? "unknown" : Convert.ToString(reader.GetValue(1));
                var parent = reader.IsDBNull(2) ? "unknown" : reader.GetString(2);
                violations.Add($"{table} row {rowId} references missing {parent}");
            }
        }

        var healthy = string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase) &&
                      violations.Count == 0;
        return new DatabaseHealthReport(healthy, integrity, violations, DatabaseBootstrapper.DatabasePath);
    }
}
