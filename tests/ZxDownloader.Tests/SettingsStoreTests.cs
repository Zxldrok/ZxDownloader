using Microsoft.Extensions.Logging.Abstractions;
using ZxDownloader.Persistence;
using Xunit;

namespace ZxDownloader.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly string _dbPath;
    private readonly SqliteSettingsStore _store;

    public SettingsStoreTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"zxsettings_{Guid.NewGuid():N}.db");
        _store = new SqliteSettingsStore(_dbPath, NullLogger<SqliteSettingsStore>.Instance);
    }

    [Fact]
    public void SetValue_GetValue_RoundTrips()
    {
        _store.SetValue("downloads.destination", @"C:\Users\Test\Downloads");
        Assert.Equal(@"C:\Users\Test\Downloads", _store.GetValue("downloads.destination"));
    }

    [Fact]
    public void GetValue_MissingKey_ReturnsDefault()
    {
        Assert.Equal("fallback", _store.GetValue("inconnu", "fallback"));
        Assert.Equal(string.Empty, _store.GetValue("inconnu"));
    }

    [Fact]
    public void Settings_SurviveReopen()
    {
        _store.SetValue("theme", "sombre");
        var reopened = new SqliteSettingsStore(_dbPath, NullLogger<SqliteSettingsStore>.Instance);
        Assert.Equal("sombre", reopened.GetValue("theme"));
    }

    [Fact]
    public void SetValue_Overwrites()
    {
        _store.SetValue("langue", "fr");
        _store.SetValue("langue", "en");
        Assert.Equal("en", _store.GetValue("langue"));
        Assert.Single(_store.GetAll());
    }

    [Fact]
    public void CorruptedSettingsDatabase_IsQuarantinedAndRecreated()
    {
        var corruptPath = Path.Combine(Path.GetTempPath(), $"zxsettings_corrupt_{Guid.NewGuid():N}.db");
        File.WriteAllBytes(corruptPath, Enumerable.Repeat((byte)0xCD, 4096).ToArray());

        try
        {
            var store = new SqliteSettingsStore(corruptPath, NullLogger<SqliteSettingsStore>.Instance);

            // Base vierge : les paramètres perdus retournent les valeurs par défaut.
            Assert.Equal(string.Empty, store.GetValue("downloads.destination"));
            store.SetValue("theme", "sombre");
            Assert.Equal("sombre", store.GetValue("theme"));

            var quarantined = Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(corruptPath) + ".corrupt-*");
            Assert.Single(quarantined);
        }
        finally
        {
            foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(corruptPath) + "*"))
            {
                try { File.Delete(f); } catch (IOException) { }
            }
        }
    }

    public void Dispose()
    {
        try { File.Delete(_dbPath); }
        catch (IOException) { }
    }
}
