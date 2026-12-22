using System.Globalization;

namespace ChoirLauncher.Core;

/// <summary>Songs of Syx launcher and mod-folder behavior that changed between 0.71 patches.</summary>
internal static class GameVersionRules
{
    private const string LegacyJvmArgumentsKey = "JVM_ARGS2";
    private const string CurrentJvmArgumentsKey = "JVM_ARGS3";

    // The folder rule arrived in 0.71.81.
    private static readonly SongsOfSyxGameVersion MinorVersionFolders = new(71, 81);
    // The key was renamed after 0.71.44 and no later than 0.71.79, the oldest patch with a published source diff.
    private static readonly SongsOfSyxGameVersion RenamedJvmArguments = new(71, 79);

    public static SongsOfSyxGameVersion? Parse(string? gameVersion)
    {
        var parts = (gameVersion ?? string.Empty).Split('.');
        return parts.Length == 3 && TryNumber(parts[1], out var major) && TryNumber(parts[2], out var minor) ? new(major, minor) : null;
    }

    public static bool UsesMinorVersionFolders(SongsOfSyxGameVersion? version) => IsAtLeast(version, MinorVersionFolders);

    /// <summary>The settings array the installed game reads its JVM arguments from.</summary>
    public static string JvmArgumentsKey(LauncherSettingsDocument settings, string gameVersion) =>
        IsAtLeast(Parse(gameVersion), RenamedJvmArguments) || settings.ReadStringArray(CurrentJvmArgumentsKey).Count > 0
            ? CurrentJvmArgumentsKey
            : LegacyJvmArgumentsKey;

    /// <summary>Reads V71 as 71.0 and V71_94 as 71.94, as the game does.</summary>
    public static SongsOfSyxGameVersion? ParseFolder(string folderName)
    {
        if (!folderName.StartsWith('V')) return null;
        var parts = folderName[1..].Split('_');
        if (!TryNumber(parts[0], out var major)) return null;
        if (parts.Length == 1) return new(major, 0);
        return TryNumber(parts[1], out var minor) ? new(major, minor) : null;
    }

    private static bool IsAtLeast(SongsOfSyxGameVersion? version, SongsOfSyxGameVersion minimum) =>
        version is not null && (version.Major, version.Minor).CompareTo((minimum.Major, minimum.Minor)) >= 0;

    private static bool TryNumber(string value, out int number) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number);
}
