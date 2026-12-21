using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using ZxDownloader.Core;
using ZxDownloader.Core.Models;

namespace ZxDownloader.Persistence;

/// <summary>
/// Dépôt SQLite : historique des téléchargements et paramètres
/// application. Survit aux redémarrages de l'application.
/// </summary>
public sealed class SqliteRepository : IDownloadRepository
{
    private readonly string _connectionString;
    private readonly ILogger<SqliteRepository> _logger;

    public SqliteRepository(string databasePath, ILogger<SqliteRepository> logger)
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

        try
        {
            // Quarantaine préventive : un fichier dont la signature n'est pas
            // celle de SQLite (corruption, contenu non-SQLite…) est renommé
            // AVANT toute ouverture — aucun handle n'est alors tenu sur lui et
            // le renommage ne peut pas échouer sur un verrou.
            if (!SqliteFileRecovery.HasValidSqliteHeader(databasePath))
                SqliteFileRecovery.Quarantine(databasePath);

            Initialize();
        }
        catch (SqliteException ex)
        {
            // Signature valide mais base illisible (page endommagée…) : sans
            // récupération, l'application refusait de démarrer au boot. On met
            // le fichier en quarantaine (renommage horodaté, copie conservée
            // pour l'utilisateur) puis on recrée une base vierge — l'historique
            // est perdu mais l'app reste utilisable. Un échec de récupération
            // (verrou persistant, disque inaccessible) est propagé : dans ce
            // cas, aucune récupération locale n'est possible.
            _logger.LogError(ex, "Base de données illisible ou corrompue : quarantaine puis recréation d'une base vierge.");
            SqliteFileRecovery.Quarantine(databasePath);
            Initialize();
        }
    }

    private void Initialize()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Downloads (
                Id TEXT PRIMARY KEY,
                SourceUrl TEXT NOT NULL,
                Title TEXT,
                ThumbnailUrl TEXT,
                Kind INTEGER NOT NULL,
                Status INTEGER NOT NULL,
                SelectedFormatLabel TEXT,
                SelectedFormatId TEXT,
                OutputContainer TEXT,
                OutputFilePath TEXT,
                DestinationFolder TEXT,
                ProgressPercent REAL,
                DownloadedBytes INTEGER,
                TotalBytes INTEGER,
                SpeedBytesPerSecond REAL,
                EtaSeconds REAL,
                CreatedAtUtc TEXT NOT NULL,
                StartedAtUtc TEXT,
                CompletedAtUtc TEXT,
                ErrorMessage TEXT,
                RetryCount INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS idx_downloads_created ON Downloads(CreatedAtUtc DESC);
            """;
        cmd.ExecuteNonQuery();
        _logger.LogInformation("Base de données initialisée : {Path}", _connectionString);
    }

    public async Task SaveAsync(DownloadTask task)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO Downloads (
                Id, SourceUrl, Title, ThumbnailUrl, Kind, Status,
                SelectedFormatLabel, SelectedFormatId, OutputContainer,
                OutputFilePath, DestinationFolder, ProgressPercent,
                DownloadedBytes, TotalBytes, SpeedBytesPerSecond, EtaSeconds,
                CreatedAtUtc, StartedAtUtc, CompletedAtUtc, ErrorMessage, RetryCount)
            VALUES (
                $id, $url, $title, $thumb, $kind, $status,
                $fmtLabel, $fmtId, $container,
                $filePath, $destFolder, $percent,
                $downloaded, $total, $speed, $eta,
                $created, $started, $completed, $error, $retries);
            """;
        Bind(cmd, task);
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    public async Task UpdateAsync(DownloadTask task) => await SaveAsync(task).ConfigureAwait(false);

    /// <summary>Retirer un media : supprime l'enregistrement de l'historique.
    /// Sans cette suppression, la ligne réapparaîtrait au prochain chargement.</summary>
    public async Task<bool> DeleteAsync(Guid id)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM Downloads WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        var affected = await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        return affected > 0;
    }

    public async Task<IReadOnlyList<DownloadTask>> GetAllAsync()
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM Downloads ORDER BY CreatedAtUtc DESC;";
        using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
        var results = new List<DownloadTask>();
        while (await reader.ReadAsync().ConfigureAwait(false))
            results.Add(ReadTask(reader));
        return results;
    }

    public async Task<IReadOnlyList<DownloadTask>> SearchAsync(string query)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT * FROM Downloads
            WHERE Title LIKE $q OR SourceUrl LIKE $q OR OutputFilePath LIKE $q
            ORDER BY CreatedAtUtc DESC;
            """;
        cmd.Parameters.AddWithValue("$q", $"%{query}%");
        using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
        var results = new List<DownloadTask>();
        while (await reader.ReadAsync().ConfigureAwait(false))
            results.Add(ReadTask(reader));
        return results;
    }

    public async Task<DownloadTask?> GetAsync(Guid id)
    {
        using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM Downloads WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id.ToString());
        using var reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
        return await reader.ReadAsync().ConfigureAwait(false) ? ReadTask(reader) : null;
    }

    private static void Bind(SqliteCommand cmd, DownloadTask task)
    {
        cmd.Parameters.AddWithValue("$id", task.Id.ToString());
        cmd.Parameters.AddWithValue("$url", task.SourceUrl);
        cmd.Parameters.AddWithValue("$title", (object?)task.Title ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$thumb", (object?)task.ThumbnailUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$kind", (int)task.Kind);
        cmd.Parameters.AddWithValue("$status", (int)task.Status);
        cmd.Parameters.AddWithValue("$fmtLabel", (object?)task.SelectedFormatLabel ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$fmtId", (object?)task.SelectedFormatId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$container", (object?)task.OutputContainer ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$filePath", (object?)task.OutputFilePath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$destFolder", (object?)task.DestinationFolder ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$percent", (object?)task.ProgressPercent ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$downloaded", (object?)task.DownloadedBytes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$total", (object?)task.TotalBytes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$speed", (object?)task.SpeedBytesPerSecond ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$eta", (object?)task.EtaSeconds ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", task.CreatedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$started", task.StartedAtUtc is null ? DBNull.Value : task.StartedAtUtc.Value.ToString("O"));
        cmd.Parameters.AddWithValue("$completed", task.CompletedAtUtc is null ? DBNull.Value : task.CompletedAtUtc.Value.ToString("O"));
        cmd.Parameters.AddWithValue("$error", (object?)task.ErrorMessage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$retries", task.RetryCount);
    }

    private static DownloadTask ReadTask(SqliteDataReader reader)
    {
        var task = new DownloadTask
        {
            Id = Guid.Parse(reader.GetString(0)),
            SourceUrl = reader.GetString(1),
            Title = NullableString(reader, 2),
            ThumbnailUrl = NullableString(reader, 3),
            Kind = (TaskKind)reader.GetInt32(4),
            Status = (DownloadStatus)reader.GetInt32(5),
            SelectedFormatLabel = NullableString(reader, 6),
            SelectedFormatId = NullableString(reader, 7),
            OutputContainer = NullableString(reader, 8),
            OutputFilePath = NullableString(reader, 9),
            DestinationFolder = NullableString(reader, 10),
            ProgressPercent = NullableDouble(reader, 11),
            DownloadedBytes = NullableLong(reader, 12),
            TotalBytes = NullableLong(reader, 13),
            SpeedBytesPerSecond = NullableDouble(reader, 14),
            EtaSeconds = NullableDouble(reader, 15),
            CreatedAtUtc = DateTime.Parse(reader.GetString(16), null, DateTimeStyles.RoundtripKind),
            StartedAtUtc = ParseNullableDate(reader, 17),
            CompletedAtUtc = ParseNullableDate(reader, 18),
            ErrorMessage = NullableString(reader, 19),
            RetryCount = reader.GetInt32(20),
        };
        return task;
    }

    private static string? NullableString(SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetString(index);

    private static double? NullableDouble(SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetDouble(index);

    private static long? NullableLong(SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetInt64(index);

    private static DateTime? ParseNullableDate(SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : DateTime.Parse(reader.GetString(index), null, DateTimeStyles.RoundtripKind);
}
