using XOS.Core.Configuration;
using XOS.Core.Data;
using XOS.Core.Profiles;

namespace XOS.Core.Storage;

public sealed class StorageSession
{
    private StorageSession(PortableLayout layout, XosDatabase database, XosProfile profile, GeneralSettings general, DesktopSettings desktop)
    {
        Layout = layout;
        Database = database;
        Profile = profile;
        GeneralSettings = general;
        DesktopSettings = desktop;
        Profiles = new ProfileRepository(database, layout);
        Configuration = new JsonConfigStore();
    }

    public PortableLayout Layout { get; }
    public XosDatabase Database { get; }
    public XosProfile Profile { get; }
    public GeneralSettings GeneralSettings { get; private set; }
    public DesktopSettings DesktopSettings { get; private set; }
    public ProfileRepository Profiles { get; }
    public JsonConfigStore Configuration { get; }
    public string GeneralSettingsPath => Layout.GetProfilePath(Profile.Id, "Settings", "general.json");
    public string DesktopSettingsPath => Layout.GetProfilePath(Profile.Id, "Settings", "desktop.json");

    public async Task SaveGeneralSettingsAsync(GeneralSettings settings, CancellationToken cancellationToken = default)
    {
        ValidateSettings(settings);
        await Configuration.SaveAsync(GeneralSettingsPath, settings, cancellationToken);
        GeneralSettings = settings;
    }

    public async Task SaveDesktopSettingsAsync(DesktopSettings settings, CancellationToken cancellationToken = default)
    {
        if (settings.IconSize is < 32 or > 160) throw new ArgumentOutOfRangeException(nameof(settings), "Desktop icon size must be from 32 to 160 pixels.");
        if (settings.SortBy is not ("Name" or "Type" or "RecentlyModified")) throw new ArgumentOutOfRangeException(nameof(settings), "Desktop icon sorting mode is not supported.");
        await Configuration.SaveAsync(DesktopSettingsPath, settings, cancellationToken);
        DesktopSettings = settings;
    }

    public static async Task<StorageSession> OpenAsync(string portableRoot, CancellationToken cancellationToken = default)
    {
        var layout = new PortableLayout(portableRoot);
        layout.EnsureSystemDirectories();
        Directory.CreateDirectory(layout.GetRootPath("PersonalFiles"));
        var databaseExisted = File.Exists(layout.DatabasePath);
        var database = new XosDatabase(layout.DatabasePath);
        if (databaseExisted)
        {
            await database.UpgradeAsync(cancellationToken);
            if (!await database.IsHealthyAsync(cancellationToken))
                throw new InvalidDataException("The XOS profile database failed its integrity check. Your files were not changed; restore a database backup from Backups.");
        }
        else
        {
            await database.InitializeNewAsync(cancellationToken);
        }

        var profiles = new ProfileRepository(database, layout);
        var profile = await profiles.GetActiveAsync(cancellationToken)
            ?? throw new InvalidDataException("The XOS database has no active profile. XOS will not create an empty replacement profile. Restore the database from Backups.");
        var profileRoot = layout.GetProfilePath(profile.Id);
        if (databaseExisted && !Directory.Exists(profileRoot))
            throw new DirectoryNotFoundException($"The existing XOS profile folder '{profile.Id}' is missing. XOS will not replace it with an empty profile.");

        layout.EnsureProfileDirectories(profile.Id);
        var configuration = new JsonConfigStore();
        var settingsPath = layout.GetProfilePath(profile.Id, "Settings", "general.json");
        var general = await configuration.LoadAsync(settingsPath, new GeneralSettings { ProfileName = profile.DisplayName }, cancellationToken);
        var desktopPath = layout.GetProfilePath(profile.Id, "Settings", "desktop.json");
        var desktop = await configuration.LoadAsync(desktopPath, new DesktopSettings(), cancellationToken);
        ValidateSettings(general);
        if (desktop.IconSize is < 32 or > 160) throw new InvalidDataException("The saved desktop icon size is outside the supported range.");
        if (desktop.SortBy is not ("Name" or "Type" or "RecentlyModified")) throw new InvalidDataException("The saved desktop icon sorting mode is not supported.");
        return new StorageSession(layout, database, profile, general, desktop);
    }

    private static void ValidateSettings(GeneralSettings settings)
    {
        if (settings.ProfileName.Length is < 1 or > 64) throw new InvalidDataException("The saved profile name is outside the supported range.");
        if (settings.TaskbarIconSize is < 20 or > 96) throw new InvalidDataException("The saved taskbar icon size is outside the supported range.");
        if (settings.TaskbarOpacity is < 0.3 or > 1) throw new InvalidDataException("The saved taskbar transparency is outside the supported range.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(settings.AccentColor, "^#[0-9A-Fa-f]{6}$")) throw new InvalidDataException("The saved accent color is invalid.");
        if (!Enum.IsDefined(settings.Theme) || !Enum.IsDefined(settings.WallpaperStyle)) throw new InvalidDataException("The saved appearance mode is invalid.");
        if (settings.FontSize is < 10 or > 24) throw new InvalidDataException("The saved interface font size is outside the supported range.");
        if (settings.FontFamily is not ("Segoe UI" or "Arial" or "Calibri" or "Consolas" or "Georgia")) throw new InvalidDataException("The saved interface font family is not supported.");
    }
}
