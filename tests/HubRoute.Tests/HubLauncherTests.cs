using HubRoute.Services;

namespace HubRoute.Tests;

public sealed class HubLauncherTests
{
    private const string WindowsAppsDirectory = "WindowsApps";

    /// <summary>Sets upper and lower case proxy variables for cross-platform child processes.</summary>
    [Fact]
    public void BuildStartInfo_WithProxy_SetsProcessScopedVariables()
    {
        var result = HubLauncher.BuildStartInfo(
            Path.Combine(Path.GetTempPath(), "Unity Hub.exe"),
            new Uri("http://127.0.0.1:7890"));

        Assert.Equal("http://127.0.0.1:7890", result.Environment["HTTP_PROXY"]);
        Assert.Equal("http://127.0.0.1:7890", result.Environment["HTTPS_PROXY"]);
        Assert.Equal("http://127.0.0.1:7890", result.Environment["http_proxy"]);
        Assert.Equal("http://127.0.0.1:7890", result.Environment["https_proxy"]);
        Assert.False(result.UseShellExecute);
    }

    /// <summary>Sets the Unity Editor proxy variables that Hub 4.x reads before the HTTP(S)_PROXY pair.</summary>
    [Fact]
    public void BuildStartInfo_WithProxy_SetsUnityProxyServerVariables()
    {
        var result = HubLauncher.BuildStartInfo(
            Path.Combine(Path.GetTempPath(), "Unity Hub.exe"),
            new Uri("http://127.0.0.1:7890"));

        Assert.Equal("http://127.0.0.1:7890", result.Environment["UNITY_PROXYSERVER"]);
        Assert.Equal("http://127.0.0.1:7890", result.Environment["unity_proxyserver"]);
    }

    /// <summary>Removes inherited proxy variables when direct mode is selected.</summary>
    [Fact]
    public void BuildStartInfo_WithoutProxy_RemovesInheritedVariables()
    {
        var result = HubLauncher.BuildStartInfo(
            Path.Combine(Path.GetTempPath(), "Unity Hub.exe"),
            null);

        Assert.DoesNotContain("HTTP_PROXY", result.Environment.Keys);
        Assert.DoesNotContain("HTTPS_PROXY", result.Environment.Keys);
        Assert.DoesNotContain("http_proxy", result.Environment.Keys);
        Assert.DoesNotContain("https_proxy", result.Environment.Keys);
        Assert.DoesNotContain("UNITY_PROXYSERVER", result.Environment.Keys);
        Assert.DoesNotContain("unity_proxyserver", result.Environment.Keys);
        Assert.DoesNotContain("UNITY_NOPROXY", result.Environment.Keys);
    }

    /// <summary>Clears inherited Unity bypass variables so a stale UNITY_NOPROXY cannot disable the proxy.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BuildStartInfo_AlwaysRemovesUnityNoProxy(bool useProxy)
    {
        const string key = "UNITY_NOPROXY";
        var previous = Environment.GetEnvironmentVariable(key);
        try
        {
            Environment.SetEnvironmentVariable(key, "*");

            var result = HubLauncher.BuildStartInfo(
                Path.Combine(Path.GetTempPath(), "Unity Hub.exe"),
                useProxy ? new Uri("http://127.0.0.1:7890") : null);

            Assert.DoesNotContain("UNITY_NOPROXY", result.Environment.Keys);
            Assert.DoesNotContain("unity_noproxy", result.Environment.Keys);
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, previous);
        }
    }

    /// <summary>Uses an accessible working directory for executables inside the protected MSIX package store.</summary>
    [Fact]
    public void BuildStartInfo_PackagedHub_UsesWritableWorkingDirectory()
    {
        var packageRoot = Path.Combine(
            Path.GetTempPath(),
            "WindowsApps",
            "UnityTechnologies.UnityHub_4.0.2.65535_x64__2vrhnee42bhxm");
        var packagedHub = Path.Combine(packageRoot, "app", "Unity Hub.exe");

        var result = HubLauncher.BuildStartInfo(packagedHub, null);

        Assert.Equal(Path.GetTempPath(), result.WorkingDirectory);
        Assert.NotEqual(Path.GetDirectoryName(packagedHub), result.WorkingDirectory);
    }

    /// <summary>Keeps the executable directory as the working directory for regular Hub installs.</summary>
    [Fact]
    public void BuildStartInfo_RegularHub_UsesExecutableDirectory()
    {
        var installDirectory = Path.Combine(Path.GetTempPath(), "Unity Hub");
        var hubPath = Path.Combine(installDirectory, "Unity Hub.exe");

        var result = HubLauncher.BuildStartInfo(hubPath, null);

        Assert.Equal(installDirectory, result.WorkingDirectory);
    }

    /// <summary>Derives the package family name used by the stable MSIX execution alias directory.</summary>
    [Fact]
    public void GetWindowsPackageFamilyName_PackagesPath_ReturnsFamilyName()
    {
        const string hubPath =
            @"C:\Program Files\WindowsApps\UnityTechnologies.UnityHub_4.0.2.65535_x64__2vrhnee42bhxm\app\Unity Hub.exe";

        var result = HubLauncher.GetWindowsPackageFamilyName(hubPath);

        Assert.Equal("UnityTechnologies.UnityHub_2vrhnee42bhxm", result);
    }

    /// <summary>Prefers the package-specific alias that remains available when the PATH alias is disabled.</summary>
    [Fact]
    public void ResolveWindowsLaunchTarget_PackagedHub_PrefersStableAlias()
    {
        var directory = Directory.CreateTempSubdirectory("hubroute-alias");
        try
        {
            var packageRoot = Path.Combine(
                directory.FullName,
                WindowsAppsDirectory,
                "UnityTechnologies.UnityHub_4.0.2.65535_x64__2vrhnee42bhxm");
            var packagedHub = Path.Combine(packageRoot, "app", "Unity Hub.exe");
            var localAppData = Path.Combine(directory.FullName, "LocalAppData");
            var stableAlias = Path.Combine(
                localAppData,
                "Microsoft",
                WindowsAppsDirectory,
                "UnityTechnologies.UnityHub_2vrhnee42bhxm",
                "unityhub.exe");
            var pathAlias = Path.Combine(
                localAppData,
                "Microsoft",
                WindowsAppsDirectory,
                "unityhub.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(stableAlias)!);
            File.WriteAllText(stableAlias, string.Empty);
            Directory.CreateDirectory(Path.GetDirectoryName(pathAlias)!);
            File.WriteAllText(pathAlias, string.Empty);

            var result = HubLauncher.ResolveWindowsLaunchTarget(packagedHub, localAppData);

            Assert.Equal(stableAlias, result);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    /// <summary>Falls back to the regular PATH alias for package layouts without a stable alias directory.</summary>
    [Fact]
    public void ResolveWindowsLaunchTarget_PackagedHub_FallsBackToPathAlias()
    {
        var directory = Directory.CreateTempSubdirectory("hubroute-alias-fallback");
        try
        {
            var packageRoot = Path.Combine(
                directory.FullName,
                WindowsAppsDirectory,
                "UnityTechnologies.UnityHub_4.0.2.65535_x64__2vrhnee42bhxm");
            var packagedHub = Path.Combine(packageRoot, "app", "Unity Hub.exe");
            var localAppData = Path.Combine(directory.FullName, "LocalAppData");
            var pathAlias = Path.Combine(
                localAppData,
                "Microsoft",
                WindowsAppsDirectory,
                "unityhub.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(pathAlias)!);
            File.WriteAllText(pathAlias, string.Empty);

            var result = HubLauncher.ResolveWindowsLaunchTarget(packagedHub, localAppData);

            Assert.Equal(pathAlias, result);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    /// <summary>Leaves regular installations and execution aliases unchanged.</summary>
    [Theory]
    [InlineData(@"C:\Program Files\Unity Hub\Unity Hub.exe")]
    [InlineData(@"C:\Users\example\AppData\Local\Microsoft\WindowsApps\unityhub.exe")]
    [InlineData(@"C:\Users\example\AppData\Local\Microsoft\WindowsApps\UnityTechnologies.UnityHub_2vrhnee42bhxm\unityhub.exe")]
    public void ResolveWindowsLaunchTarget_NonPackageExecutable_ReturnsOriginalPath(string hubPath)
    {
        var result = HubLauncher.ResolveWindowsLaunchTarget(
            hubPath,
            @"C:\Users\example\AppData\Local");

        Assert.Equal(hubPath, result);
    }

    /// <summary>Returns null instead of attempting to start a protected package binary directly.</summary>
    [Fact]
    public void ResolveWindowsLaunchTarget_PackagedHubWithoutAlias_ReturnsNull()
    {
        const string hubPath =
            @"C:\Program Files\WindowsApps\UnityTechnologies.UnityHub_4.0.2.65535_x64__2vrhnee42bhxm\app\Unity Hub.exe";

        var result = HubLauncher.ResolveWindowsLaunchTarget(
            hubPath,
            @"C:\Users\example\AppData\Local");

        Assert.Null(result);
    }

    /// <summary>Recognizes both slash styles in package paths used by Windows metadata.</summary>
    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\UnityTechnologies.UnityHub_4.0.2_x64__2vrhnee42bhxm\app", true)]
    [InlineData(@"C:/Program Files/WindowsApps/UnityTechnologies.UnityHub_4.0.2_x64__2vrhnee42bhxm/app", true)]
    [InlineData(@"C:\Program Files\Unity Hub", false)]
    [InlineData(@"C:\Users\example\WindowsAppsBackup\Unity Hub", false)]
    public void IsWindowsAppsPath_WindowsPackagePaths_ReturnExpectedResult(
        string path,
        bool expected)
    {
        Assert.Equal(expected, HubLauncher.IsWindowsAppsPath(path));
    }

    /// <summary>Recognizes both the stable package alias and the regular PATH alias.</summary>
    [Theory]
    [InlineData("unityhub.exe", true)]
    [InlineData("UnityHub.EXE", true)]
    [InlineData("Unity Hub.exe", false)]
    public void IsWindowsAppExecutionAliasPath_KnownNames_ReturnExpectedResult(
        string fileName,
        bool expected)
    {
        Assert.Equal(expected, HubLauncher.IsWindowsAppExecutionAliasPath(fileName));
    }

    /// <summary>Recognizes Hub executables and Electron helpers without matching Unity Editor processes.</summary>
    [Theory]
    [InlineData("Unity Hub", true)]
    [InlineData("UnityHub", true)]
    [InlineData("unityhub", true)]
    [InlineData("Unity Hub Helper", true)]
    [InlineData("Unity Hub Helper (Renderer)", true)]
    [InlineData("Unity", false)]
    [InlineData("UnityPackageManager", false)]
    [InlineData("Unity Hub Project", false)]
    public void IsUnityHubProcessName_KnownNames_ReturnExpectedResult(
        string processName,
        bool expected)
    {
        var result = HubLauncher.IsUnityHubProcessName(
            processName,
            Path.Combine(Path.GetTempPath(), "Unity Hub.exe"));

        Assert.Equal(expected, result);
    }

    /// <summary>Recognizes only the Unity Editor executable and excludes related support processes.</summary>
    [Theory]
    [InlineData("Unity", true)]
    [InlineData("unity", true)]
    [InlineData("Unity.exe", false)]
    [InlineData("Unity Hub", false)]
    [InlineData("UnityPackageManager", false)]
    [InlineData("UnityCrashHandler64", false)]
    public void IsUnityEditorProcessName_KnownNames_ReturnExpectedResult(
        string processName,
        bool expected)
    {
        Assert.Equal(expected, HubLauncher.IsUnityEditorProcessName(processName));
    }
}
