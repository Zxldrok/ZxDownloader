using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using ZxDownloader.Core;

namespace ZxDownloader.Persistence;

/// <summary>
/// Store de paramètres application persistés dans SQLite (table Settings,
/// clé/valeur). Survit aux redémarrages.
/// </summary>
public sealed class SqliteSettingsStore : ISettingsStore
{
    private readonly string _connectionString;
    private readonly ILogger<SqliteSettingsStore> _logger;
    private readonly object _gate = new();

    public SqliteSettingsStore(string databasePath, ILogger<SqliteSettingsStore> logger)
    {
        _logger = logger;
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();

        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS Settings (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);";
        cmd.ExecuteNonQuery();
    }

    public string GetValue(string key, string? defaultValue = null)
    {
        lock (_gate)
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Value FROM Settings WHERE Key = $k;";
            cmd.Parameters.AddWithValue("$k", key);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? reader.GetString(0) : defaultValue ?? string.Empty;
        }
    }

    public void SetValue(string key, string value)
    {
        lock (_gate)
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "INSERT INTO Settings (Key, Value) VALUES ($k, $v) ON CONFLICT(Key) DO UPDATE SET Value = $v;";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyDictionary<string, string> GetAll()
    {
        lock (_gate)
        {
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT Key, Value FROM Settings;";
            using var reader = cmd.ExecuteReader();
            var dict = new Dictionary<string, string>();
            while (reader.Read())
                dict[reader.GetString(0)] = reader.GetString(1);
            return dict;
        }
    }
}
