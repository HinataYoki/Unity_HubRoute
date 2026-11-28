using Avalonia.Styling;
using HubRoute.Models;
using HubRoute.Services;

namespace HubRoute.Tests;

public sealed class AppSettingsStoreTests
{
    /// <summary>Restores the theme choice written by an earlier session.</summary>
    [Fact]
    public void SaveAndLoad_ThemeVariant_RoundTrips()
    {
        using var directory = new TemporaryDirectory();
        var store = new AppSettingsStore(Path.Combine(directory.Path, "nested", "settings.json"));

        Assert.True(store.Save(new AppSettings { ThemeVariant = "Dark" }));
        Assert.Equal("Dark", store.Load().ThemeVariant);
    }

    /// <summary>Restores every persisted route and window preference after a restart.</summary>
    [Fact]
    public void SaveAndLoad_UserPreferences_RoundTrips()
    {
        using var directory = new TemporaryDirectory();
        var store = new AppSettingsStore(Path.Combine(directory.Path, "settings.json"));
        var expectedHubPath = Path.Combine(directory.Path, "Applications", "Unity Hub");

        Assert.True(store.Save(new AppSettings
        {
            ProxyMode = "Manual",
            ManualProxyAddress = "http://127.0.0.1:7890",
            ExitAfterLaunch = false,
            HubPath = expectedHubPath
        }));

        var loaded = store.Load();
        Assert.Equal("Manual", loaded.ProxyMode);
        Assert.Equal("http://127.0.0.1:7890", loaded.ManualProxyAddress);
        Assert.False(loaded.ExitAfterLaunch);
        Assert.Equal(expectedHubPath, loaded.HubPath);
    }

    /// <summary>Falls back to defaults when no settings file exists yet.</summary>
    [Fact]
    public void Load_MissingFile_ReturnsDefaultSettings()
    {
        using var directory = new TemporaryDirectory();
        var store = new AppSettingsStore(Path.Combine(directory.Path, "settings.json"));

        var loaded = store.Load();
        Assert.Null(loaded.ThemeVariant);
        Assert.Equal("Auto", loaded.ProxyMode);
        Assert.Null(loaded.ManualProxyAddress);
        Assert.True(loaded.ExitAfterLaunch);
        Assert.Null(loaded.HubPath);
    }

    /// <summary>Upgrades files created by the theme-only settings format without losing defaults.</summary>
    [Fact]
    public void Load_LegacySettings_UsesNewPropertyDefaults()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "settings.json");
        File.WriteAllText(path, """{"ThemeVariant":"Dark"}""");

        var loaded = new AppSettingsStore(path).Load();
        Assert.Equal("Dark", loaded.ThemeVariant);
        Assert.Equal("Auto", loaded.ProxyMode);
        Assert.Null(loaded.ManualProxyAddress);
        Assert.True(loaded.ExitAfterLaunch);
        Assert.Null(loaded.HubPath);
    }

    /// <summary>Ignores a corrupt settings file instead of failing the window startup.</summary>
    [Fact]
    public void Load_CorruptJson_ReturnsDefaultSettings()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "settings.json");
        File.WriteAllText(path, "{ not json");

        var loaded = new AppSettingsStore(path).Load();
        Assert.Null(loaded.ThemeVariant);
        Assert.Equal("Auto", loaded.ProxyMode);
        Assert.True(loaded.ExitAfterLaunch);
    }

    /// <summary>Maps persisted names to theme variants and treats anything unknown as the system default.</summary>
    [Theory]
    [InlineData("Dark", true, false)]
    [InlineData("dark", true, false)]
    [InlineData("Light", false, true)]
    [InlineData("light", false, true)]
    [InlineData("", false, false)]
    [InlineData(null, false, false)]
    [InlineData("Solarized", false, false)]
    public void ParseThemeVariant_StoredValues_ReturnExpectedVariant(
        string? stored,
        bool expectDark,
        bool expectLight)
    {
        var variant = AppSettingsStore.ParseThemeVariant(stored);

        Assert.Equal(expectDark, variant == ThemeVariant.Dark);
        Assert.Equal(expectLight, variant == ThemeVariant.Light);
    }

    /// <summary>Writes the variant names that ParseThemeVariant understands.</summary>
    [Fact]
    public void ToSettingValue_ThemeVariants_ReturnStoredNames()
    {
        Assert.Equal("Dark", AppSettingsStore.ToSettingValue(ThemeVariant.Dark));
        Assert.Equal("Light", AppSettingsStore.ToSettingValue(ThemeVariant.Light));
    }

    /// <summary>Canonicalizes supported proxy modes and safely falls back to automatic discovery.</summary>
    [Theory]
    [InlineData("Auto", "Auto")]
    [InlineData("manual", "Manual")]
    [InlineData(" DIRECT ", "Direct")]
    [InlineData("", "Auto")]
    [InlineData(null, "Auto")]
    [InlineData("Unknown", "Auto")]
    public void NormalizeProxyMode_StoredValues_ReturnsCanonicalName(string? stored, string expected)
    {
        Assert.Equal(expected, AppSettingsStore.NormalizeProxyMode(stored));
    }

    /// <summary>Persists only a validated proxy authority and never writes embedded credentials.</summary>
    [Fact]
    public void Save_ManualProxyWithCredentials_StripsCredentialsFromDisk()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "settings.json");
        var store = new AppSettingsStore(path);
        var settings = new AppSettings
        {
            ProxyMode = "Manual",
            ManualProxyAddress = $"http://alice:{new string('x', 12)}@127.0.0.1:7890/"
        };

        Assert.True(store.Save(settings));
        Assert.Equal("http://127.0.0.1:7890", settings.ManualProxyAddress);
        Assert.Equal("http://127.0.0.1:7890", store.Load().ManualProxyAddress);

        var json = File.ReadAllText(path);
        Assert.DoesNotContain("alice", json, StringComparison.Ordinal);
    }

    /// <summary>Rejects an invalid or empty manual proxy before it reaches the settings file.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a proxy")]
    [InlineData("socks5://127.0.0.1:1080")]
    public void NormalizeManualProxyAddress_InvalidValues_ReturnNull(string? stored)
    {
        Assert.Null(AppSettingsStore.NormalizeManualProxyAddress(stored));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = Directory.CreateTempSubdirectory("hubroute-settings").FullName;
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, true);
            }
            catch (IOException)
            {
                // Temporary leftovers are harmless for the test result.
            }
        }
    }
}
