using Microsoft.Data.Sqlite;

namespace XOS.Core.Data;

public sealed class XosDatabase
{
    public const int CurrentSchemaVersion = 1;
    private readonly string _databasePath;

    public XosDatabase(string databasePath) => _databasePath = Path.GetFullPath(databasePath);

    public async Task InitializeNewAsync(CancellationToken cancellationToken = default)
    {
        if (File.Exists(_databasePath))
            throw new InvalidOperationException("The XOS database already exists. It will not be overwritten during first-run setup.");
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        await using var connection = await OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        await ExecuteAsync(connection, transaction, """
            CREATE TABLE profiles (
                id TEXT NOT NULL PRIMARY KEY,
                display_name TEXT NOT NULL,
                created_utc TEXT NOT NULL
            );
            CREATE TABLE app_state (
                key TEXT NOT NULL PRIMARY KEY,
                value TEXT NOT NULL
            );
            CREATE TABLE categories (
                id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            );
            CREATE TABLE applications (
                id TEXT NOT NULL PRIMARY KEY,
                profile_id TEXT NOT NULL,
                display_name TEXT NOT NULL,
                executable_path TEXT NOT NULL,
                arguments TEXT NOT NULL DEFAULT '',
                working_directory TEXT NOT NULL DEFAULT '',
                icon_path TEXT NOT NULL DEFAULT '',
                category_id INTEGER NULL,
                portable_mode TEXT NOT NULL DEFAULT 'standardWindows',
                compatibility_json TEXT NOT NULL DEFAULT '{}',
                is_pinned INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL,
                FOREIGN KEY(profile_id) REFERENCES profiles(id) ON DELETE CASCADE,
                FOREIGN KEY(category_id) REFERENCES categories(id) ON DELETE SET NULL
            );
            CREATE TABLE recent_applications (
                profile_id TEXT NOT NULL,
                application_id TEXT NOT NULL,
                last_opened_utc TEXT NOT NULL,
                open_count INTEGER NOT NULL DEFAULT 1,
                PRIMARY KEY(profile_id, application_id),
                FOREIGN KEY(profile_id) REFERENCES profiles(id) ON DELETE CASCADE
            );
            CREATE TABLE recent_files (
                id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                profile_id TEXT NOT NULL,
                path TEXT NOT NULL,
                last_opened_utc TEXT NOT NULL,
                FOREIGN KEY(profile_id) REFERENCES profiles(id) ON DELETE CASCADE
            );
            CREATE TABLE window_preferences (
                profile_id TEXT NOT NULL,
                window_key TEXT NOT NULL,
                json TEXT NOT NULL,
                PRIMARY KEY(profile_id, window_key),
                FOREIGN KEY(profile_id) REFERENCES profiles(id) ON DELETE CASCADE
            );
            CREATE TABLE bookmarks (
                id TEXT NOT NULL PRIMARY KEY,
                profile_id TEXT NOT NULL,
                title TEXT NOT NULL,
                url TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                FOREIGN KEY(profile_id) REFERENCES profiles(id) ON DELETE CASCADE
            );
            CREATE INDEX ix_apps_profile ON applications(profile_id);
            CREATE INDEX ix_recent_files_profile ON recent_files(profile_id, last_opened_utc DESC);
            INSERT INTO profiles(id, display_name, created_utc) VALUES ('default', 'Default', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));
            INSERT INTO app_state(key, value) VALUES ('active_profile_id', 'default');
            PRAGMA user_version = 1;
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<int> GetSchemaVersionAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
    }

    public async Task UpgradeAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_databasePath))
            throw new FileNotFoundException("The XOS database is missing. Existing profiles are not recreated automatically.", _databasePath);

        await using var connection = await OpenAsync(cancellationToken);
        var version = await ReadVersionAsync(connection, cancellationToken);
        if (version == 0)
            throw new InvalidDataException("The XOS database has no schema version and may be incomplete. Restore it from Backups before continuing.");
        if (version > CurrentSchemaVersion)
            throw new InvalidDataException($"This XOS release cannot read database schema {version}. Update XOS to a compatible release.");
        if (version == CurrentSchemaVersion)
            return;

        var backupPath = _databasePath + $".schema-{version}-backup-{DateTime.UtcNow:yyyyMMddHHmmss}.db";
        await using (var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backupPath, Mode = SqliteOpenMode.ReadWriteCreate }.ToString()))
        {
            await backup.OpenAsync(cancellationToken);
            connection.BackupDatabase(backup);
        }

        // Future migrations are added as explicit, transactional version steps.
        throw new NotSupportedException($"A migration from database schema {version} has not been implemented. A backup was created at '{Path.GetFileName(backupPath)}'.");
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        return string.Equals(Convert.ToString(await command.ExecuteScalarAsync(cancellationToken)), "ok", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 10
        }.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 10000; PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL;";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task<int> ReadVersionAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
    }

    private static async Task ExecuteAsync(SqliteConnection connection, SqliteTransaction transaction, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
