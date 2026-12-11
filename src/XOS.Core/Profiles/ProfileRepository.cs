using Microsoft.Data.Sqlite;
using XOS.Core.Configuration;
using XOS.Core.Data;
using XOS.Core.Storage;

namespace XOS.Core.Profiles;

public sealed record XosProfile(string Id, string DisplayName, DateTime CreatedUtc);

public sealed class ProfileRepository(XosDatabase database, PortableLayout layout)
{
    public async Task<XosProfile> CreateProfileAsync(string displayName, CancellationToken cancellationToken = default)
    {
        var name = ValidateDisplayName(displayName);
        var id = "profile-" + Guid.NewGuid().ToString("N")[..12];
        layout.EnsureProfileDirectories(id);
        var config = new JsonConfigStore();
        await config.SaveAsync(layout.GetProfilePath(id, "Settings", "general.json"), new GeneralSettings { ProfileName = name }, cancellationToken);
        await config.SaveAsync(layout.GetProfilePath(id, "Settings", "desktop.json"), new DesktopSettings(), cancellationToken);

        var profile = new XosProfile(id, name, DateTime.UtcNow);
        await using var connection = await database.OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO profiles(id, display_name, created_utc) VALUES ($id, $name, $created);";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$created", profile.CreatedUtc.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return profile;
    }

    public async Task<XosProfile> CreateFirstProfileAsync(string displayName = "Default", CancellationToken cancellationToken = default)
    {
        var id = "default";
        PortableLayout.ValidateProfileId(id);
        var profile = new XosProfile(id, ValidateDisplayName(displayName), DateTime.UtcNow);
        await using var connection = await database.OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO profiles(id, display_name, created_utc) VALUES ($id, $name, $created); INSERT INTO app_state(key, value) VALUES ('active_profile_id', $id);";
            insert.Parameters.AddWithValue("$id", profile.Id);
            insert.Parameters.AddWithValue("$name", profile.DisplayName);
            insert.Parameters.AddWithValue("$created", profile.CreatedUtc.ToString("O"));
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return profile;
    }

    public async Task<XosProfile?> GetActiveAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.id, p.display_name, p.created_utc
            FROM profiles p JOIN app_state s ON s.value = p.id
            WHERE s.key = 'active_profile_id' LIMIT 1;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new XosProfile(reader.GetString(0), reader.GetString(1), DateTime.Parse(reader.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind))
            : null;
    }

    public async Task<IReadOnlyList<XosProfile>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var items = new List<XosProfile>();
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, display_name, created_utc FROM profiles ORDER BY created_utc;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            items.Add(new XosProfile(reader.GetString(0), reader.GetString(1), DateTime.Parse(reader.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind)));
        return items;
    }

    public async Task SetActiveAsync(string profileId, CancellationToken cancellationToken = default)
    {
        PortableLayout.ValidateProfileId(profileId);
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE app_state SET value = $id WHERE key = 'active_profile_id' AND EXISTS (SELECT 1 FROM profiles WHERE id = $id);";
        command.Parameters.AddWithValue("$id", profileId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The selected XOS profile does not exist.");
    }

    public async Task UpdateDisplayNameAsync(string profileId, string displayName, CancellationToken cancellationToken = default)
    {
        PortableLayout.ValidateProfileId(profileId);
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE profiles SET display_name = $name WHERE id = $id;";
        command.Parameters.AddWithValue("$id", profileId);
        command.Parameters.AddWithValue("$name", ValidateDisplayName(displayName));
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("The selected XOS profile does not exist.");
    }

    public async Task<IReadOnlyList<PortableApplication>> GetApplicationsAsync(string profileId, CancellationToken cancellationToken = default)
    {
        PortableLayout.ValidateProfileId(profileId);
        var items = new List<PortableApplication>();
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT a.id, a.display_name, a.executable_path, a.arguments, a.working_directory, a.icon_path, a.portable_mode, a.compatibility_json, a.is_pinned, COALESCE(c.name, 'General') FROM applications a LEFT JOIN categories c ON c.id = a.category_id WHERE a.profile_id = $id ORDER BY a.display_name COLLATE NOCASE;";
        command.Parameters.AddWithValue("$id", profileId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            items.Add(new PortableApplication(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetInt64(8) != 0, reader.GetString(9)));
        return items;
    }

    public async Task SaveApplicationAsync(string profileId, PortableApplication application, CancellationToken cancellationToken = default)
    {
        PortableLayout.ValidateProfileId(profileId);
        if (string.IsNullOrWhiteSpace(application.DisplayName)) throw new ArgumentException("An application display name is required.");
        var executablePath = PortablePathReference.Resolve(layout, application.ExecutablePath);
        if (!File.Exists(executablePath)) throw new FileNotFoundException("The selected application executable was not found.", executablePath);
        var executableReference = PortablePathReference.Store(layout, executablePath);
        var workingDirectory = string.IsNullOrWhiteSpace(application.WorkingDirectory) ? Path.GetDirectoryName(executablePath)! : PortablePathReference.Resolve(layout, application.WorkingDirectory);
        var workingDirectoryReference = PortablePathReference.Store(layout, workingDirectory);
        await using var connection = await database.OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        await using var categoryCommand = connection.CreateCommand();
        categoryCommand.Transaction = transaction;
        categoryCommand.CommandText = "INSERT INTO categories(name) VALUES ($category) ON CONFLICT(name) DO NOTHING;";
        categoryCommand.Parameters.AddWithValue("$category", string.IsNullOrWhiteSpace(application.Category) ? "General" : application.Category.Trim());
        await categoryCommand.ExecuteNonQueryAsync(cancellationToken);
        await using var findCategory = connection.CreateCommand();
        findCategory.Transaction = transaction;
        findCategory.CommandText = "SELECT id FROM categories WHERE name = $category;";
        findCategory.Parameters.AddWithValue("$category", string.IsNullOrWhiteSpace(application.Category) ? "General" : application.Category.Trim());
        var categoryId = Convert.ToInt64(await findCategory.ExecuteScalarAsync(cancellationToken));
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO applications(id, profile_id, display_name, executable_path, arguments, working_directory, icon_path, category_id, portable_mode, compatibility_json, is_pinned, created_utc)
            VALUES ($id, $profile, $name, $exe, $args, $work, $icon, $category, $mode, $compat, $pinned, $created)
            ON CONFLICT(id) DO UPDATE SET display_name=excluded.display_name, executable_path=excluded.executable_path,
              arguments=excluded.arguments, working_directory=excluded.working_directory, icon_path=excluded.icon_path, category_id=excluded.category_id,
              portable_mode=excluded.portable_mode, compatibility_json=excluded.compatibility_json, is_pinned=excluded.is_pinned
            WHERE applications.profile_id = excluded.profile_id;
            """;
        command.Parameters.AddWithValue("$id", application.Id);
        command.Parameters.AddWithValue("$profile", profileId);
        command.Parameters.AddWithValue("$name", application.DisplayName.Trim());
        command.Parameters.AddWithValue("$exe", executableReference);
        command.Parameters.AddWithValue("$args", application.Arguments);
        command.Parameters.AddWithValue("$work", workingDirectoryReference);
        command.Parameters.AddWithValue("$icon", string.IsNullOrWhiteSpace(application.IconPath) ? string.Empty : PortablePathReference.Store(layout, PortablePathReference.Resolve(layout, application.IconPath)));
        command.Parameters.AddWithValue("$category", categoryId);
        command.Parameters.AddWithValue("$mode", application.PortableMode);
        command.Parameters.AddWithValue("$compat", application.CompatibilityJson);
        command.Parameters.AddWithValue("$pinned", application.IsPinned ? 1 : 0);
        command.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task RemoveApplicationAsync(string profileId, string applicationId, CancellationToken cancellationToken = default)
    {
        PortableLayout.ValidateProfileId(profileId);
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM applications WHERE profile_id = $profile AND id = $id;";
        command.Parameters.AddWithValue("$profile", profileId);
        command.Parameters.AddWithValue("$id", applicationId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task RecordApplicationLaunchAsync(string profileId, string applicationId, CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO recent_applications(profile_id, application_id, last_opened_utc) VALUES($profile, $app, $now) ON CONFLICT(profile_id, application_id) DO UPDATE SET last_opened_utc=excluded.last_opened_utc, open_count=open_count+1;";
        command.Parameters.AddWithValue("$profile", profileId);
        command.Parameters.AddWithValue("$app", applicationId);
        command.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BrowserBookmark>> GetBookmarksAsync(string profileId, CancellationToken cancellationToken = default)
    {
        PortableLayout.ValidateProfileId(profileId);
        var items = new List<BrowserBookmark>();
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, title, url FROM bookmarks WHERE profile_id = $id ORDER BY title COLLATE NOCASE;";
        command.Parameters.AddWithValue("$id", profileId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) items.Add(new BrowserBookmark(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return items;
    }

    public async Task AddBookmarkAsync(string profileId, string title, string url, CancellationToken cancellationToken = default)
    {
        PortableLayout.ValidateProfileId(profileId);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("Bookmarks must use an http or https address.", nameof(url));
        if (string.IsNullOrWhiteSpace(title) || title.Length > 200) throw new ArgumentException("Enter a bookmark title from 1 to 200 characters.", nameof(title));
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO bookmarks(id, profile_id, title, url, created_utc) VALUES ($id, $profile, $title, $url, $now);";
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("$profile", profileId);
        command.Parameters.AddWithValue("$title", title.Trim());
        command.Parameters.AddWithValue("$url", uri.AbsoluteUri);
        command.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task RemoveBookmarkAsync(string profileId, string bookmarkId, CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM bookmarks WHERE profile_id = $profile AND id = $id;";
        command.Parameters.AddWithValue("$profile", profileId);
        command.Parameters.AddWithValue("$id", bookmarkId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PortableApplication>> GetRecentApplicationsAsync(string profileId, int limit = 8, CancellationToken cancellationToken = default)
    {
        PortableLayout.ValidateProfileId(profileId);
        var items = new List<PortableApplication>();
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT a.id, a.display_name, a.executable_path, a.arguments, a.working_directory, a.icon_path, a.portable_mode, a.compatibility_json, a.is_pinned, COALESCE(c.name, 'General') FROM recent_applications r JOIN applications a ON a.id = r.application_id AND a.profile_id = r.profile_id LEFT JOIN categories c ON c.id = a.category_id WHERE r.profile_id = $id ORDER BY r.last_opened_utc DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$id", profileId);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 50));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            items.Add(new PortableApplication(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetInt64(8) != 0, reader.GetString(9)));
        return items;
    }

    public async Task RecordFileOpenAsync(string profileId, string path, CancellationToken cancellationToken = default)
    {
        PortableLayout.ValidateProfileId(profileId);
        var normalized = Path.GetFullPath(path);
        await using var connection = await database.OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        await using var delete = connection.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText = "DELETE FROM recent_files WHERE profile_id = $profile AND path = $path;";
        delete.Parameters.AddWithValue("$profile", profileId);
        delete.Parameters.AddWithValue("$path", normalized);
        await delete.ExecuteNonQueryAsync(cancellationToken);
        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO recent_files(profile_id, path, last_opened_utc) VALUES ($profile, $path, $now);";
        insert.Parameters.AddWithValue("$profile", profileId);
        insert.Parameters.AddWithValue("$path", normalized);
        insert.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
        await insert.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<RecentFile>> GetRecentFilesAsync(string profileId, int limit = 8, CancellationToken cancellationToken = default)
    {
        PortableLayout.ValidateProfileId(profileId);
        var items = new List<RecentFile>();
        await using var connection = await database.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, last_opened_utc FROM recent_files WHERE profile_id = $id ORDER BY last_opened_utc DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$id", profileId);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 50));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) items.Add(new RecentFile(reader.GetString(0), DateTime.Parse(reader.GetString(1), null, System.Globalization.DateTimeStyles.RoundtripKind)));
        return items;
    }

    private static string ValidateDisplayName(string name)
    {
        var value = name.Trim();
        if (value.Length is < 1 or > 64 || value.Any(char.IsControl)) throw new ArgumentException("Profile names must be 1–64 visible characters.", nameof(name));
        return value;
    }
}

public sealed record PortableApplication(
    string Id,
    string DisplayName,
    string ExecutablePath,
    string Arguments = "",
    string WorkingDirectory = "",
    string IconPath = "",
    string PortableMode = "standardWindows",
    string CompatibilityJson = "{}",
    bool IsPinned = false,
    string Category = "General");

public sealed record BrowserBookmark(string Id, string Title, string Url);
public sealed record RecentFile(string Path, DateTime LastOpenedUtc);
