using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Styling;
using HubRoute.Models;

namespace HubRoute.Services;

/// <summary>
/// Stores user preferences in the per-user configuration directory so window state and proxy
/// choices survive application restarts.
/// </summary>
public sealed class AppSettingsStore
{
    internal const string AutoProxyMode = "Auto";
    internal const string ManualProxyMode = "Manual";
    internal const string DirectProxyMode = "Direct";

    private const string DirectoryName = "HubRoute";
    private const string FileName = "settings.json";

    private readonly string _settingsPath;

    /// <summary>Initializes a store for the default per-user settings file.</summary>
    public AppSettingsStore()
        : this(GetDefaultSettingsPath())
    {
    }

    /// <summary>Initializes a store for an explicit path, used by tests and future portable builds.</summary>
    internal AppSettingsStore(string settingsPath)
    {
        _settingsPath = settingsPath;
    }

    /// <summary>Returns the settings file inside the per-user application data directory.</summary>
    internal static string GetDefaultSettingsPath()
    {
        // ApplicationData maps to %APPDATA% on Windows and to $XDG_CONFIG_HOME on Linux.
        var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(root))
        {
            root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".config");
        }

        return Path.Combine(root, DirectoryName, FileName);
    }

    /// <summary>Loads the stored settings, falling back to defaults when the file is missing or unreadable.</summary>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(_settingsPath);
            var settings = JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings)
                           ?? new AppSettings();
            Normalize(settings);
            return settings;
        }
        catch (Exception exception) when (exception is IOException
                                          or UnauthorizedAccessException
                                          or JsonException
                                          or NotSupportedException)
        {
            // A corrupt or unreadable settings file must never prevent the window from opening.
            return new AppSettings();
        }
    }

    /// <summary>Writes the settings and reports whether the file could be updated.</summary>
    public bool Save(AppSettings settings)
    {
        try
        {
            Normalize(settings);
            var directory = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(
                _settingsPath,
                JsonSerializer.Serialize(settings, AppSettingsJsonContext.Default.AppSettings));
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                          or UnauthorizedAccessException
                                          or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Converts a stored value into a theme variant, returning null for the system default.</summary>
    internal static ThemeVariant? ParseThemeVariant(string? value)
    {
        return value?.Trim() switch
        {
            var name when string.Equals(name, nameof(ThemeVariant.Dark), StringComparison.OrdinalIgnoreCase)
                => ThemeVariant.Dark,
            var name when string.Equals(name, nameof(ThemeVariant.Light), StringComparison.OrdinalIgnoreCase)
                => ThemeVariant.Light,
            _ => null
        };
    }

    /// <summary>Converts the active theme variant into the value written to disk.</summary>
    internal static string ToSettingValue(ThemeVariant variant)
    {
        return variant == ThemeVariant.Dark ? nameof(ThemeVariant.Dark) : nameof(ThemeVariant.Light);
    }

    /// <summary>Maps a persisted proxy mode to a supported name, falling back to automatic discovery.</summary>
    internal static string NormalizeProxyMode(string? value)
    {
        return value?.Trim() switch
        {
            var mode when string.Equals(mode, ManualProxyMode, StringComparison.OrdinalIgnoreCase)
                => ManualProxyMode,
            var mode when string.Equals(mode, DirectProxyMode, StringComparison.OrdinalIgnoreCase)
                => DirectProxyMode,
            _ => AutoProxyMode
        };
    }

    /// <summary>Validates a manual proxy and removes credentials before it can be persisted.</summary>
    internal static string? NormalizeManualProxyAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return UriSanitizer.Redact(ProxyDiscoveryService.ParseProxyUri(value));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Canonicalizes persisted values before they are returned or written to disk.</summary>
    private static void Normalize(AppSettings settings)
    {
        settings.ProxyMode = NormalizeProxyMode(settings.ProxyMode);
        settings.ManualProxyAddress = NormalizeManualProxyAddress(settings.ManualProxyAddress);
        settings.HubPath = string.IsNullOrWhiteSpace(settings.HubPath) ? null : settings.HubPath.Trim();
    }
}

/// <summary>Source-generated JSON metadata keeps settings load and save compatible with NativeAOT.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext
{
}
