using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Owos.Api.V1;

namespace Owosd.Storage;

/// <summary>
/// Keeps settings on disk in a small SQLite file, so they survive an owosd restart.
/// Each value is stored as its protobuf bytes, so new value types can be added later
/// without changing the table.
/// </summary>
public sealed class SettingsStore
{
    private readonly string _connectionString;

    public SettingsStore(string databasePath)
    {
        DatabasePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();

        using var db = Open();
        using var create = db.CreateCommand();
        create.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS settings (
                owner      TEXT    NOT NULL,
                name       TEXT    NOT NULL,
                kind       INTEGER NOT NULL,
                value      BLOB    NOT NULL,
                updated_at TEXT    NOT NULL,
                PRIMARY KEY (owner, name)
            );
            """;
        create.ExecuteNonQuery();
    }

    /// <summary>The database file this store uses.</summary>
    public string DatabasePath { get; }

    /// <summary>The value of one setting, or null if it has none.</summary>
    public SettingValue? Get(SettingAddress address)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE owner = $owner AND name = $name";
        cmd.Parameters.AddWithValue("$owner", address.Owner);
        cmd.Parameters.AddWithValue("$name", address.Name);

        return cmd.ExecuteScalar() is byte[] bytes
            ? SettingValue.Parser.ParseFrom(bytes)
            : null;
    }

    /// <summary>Writes one setting, adding it or replacing its old value.</summary>
    public void Put(SettingAddress address, SettingValue value)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings (owner, name, kind, value, updated_at)
            VALUES ($owner, $name, $kind, $value, $updated)
            ON CONFLICT (owner, name) DO UPDATE SET
                kind = excluded.kind,
                value = excluded.value,
                updated_at = excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$owner", address.Owner);
        cmd.Parameters.AddWithValue("$name", address.Name);
        cmd.Parameters.AddWithValue("$kind", (int)value.KindCase);
        cmd.Parameters.AddWithValue("$value", value.ToByteArray());
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Removes one setting. Returns false if it had no value.</summary>
    public bool Delete(SettingAddress address)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM settings WHERE owner = $owner AND name = $name";
        cmd.Parameters.AddWithValue("$owner", address.Owner);
        cmd.Parameters.AddWithValue("$name", address.Name);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>Every setting of one owner whose name starts with the prefix, sorted by name.</summary>
    public List<(string Name, SettingValue Value)> List(string owner, string namePrefix)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT name, value FROM settings
            WHERE owner = $owner AND substr(name, 1, length($prefix)) = $prefix
            ORDER BY name
            """;
        cmd.Parameters.AddWithValue("$owner", owner);
        cmd.Parameters.AddWithValue("$prefix", namePrefix);

        var results = new List<(string, SettingValue)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var bytes = (byte[])reader["value"];
            results.Add((reader.GetString(0), SettingValue.Parser.ParseFrom(bytes)));
        }

        return results;
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        db.Open();
        return db;
    }
}