using System.ComponentModel;
using System.Diagnostics;
using HubRoute.Models;

namespace HubRoute.Services;

/// <summary>Starts Unity Hub with proxy variables scoped only to its child process tree.</summary>
public sealed class HubLauncher(UnityHubLocator locator)
{
    private static readonly TimeSpan HubShutdownTimeout = TimeSpan.FromSeconds(8);
    private const string WindowsAppExecutionAlias = "unityhub.exe";
    private const string WindowsAppsDirectory = "WindowsApps";

    /// <summary>
    /// Proxy variables applied to the Hub process tree. Hub 3.x reads the HTTP(S)_PROXY pair, while
    /// Hub 4.x prefers the Unity Editor variables (UNITY_PROXYSERVER) and falls back to the former.
    /// </summary>
    private static readonly string[] ProxyEnvironmentVariables =
    [
        "HTTP_PROXY",
        "HTTPS_PROXY",
        "http_proxy",
        "https_proxy",
        "UNITY_PROXYSERVER",
        "unity_proxyserver"
    ];

    /// <summary>
    /// Bypass variables that Hub 4.x honours before any proxy variable. An inherited
    /// UNITY_NOPROXY entry makes the Hub skip the proxy even when the variables above are set,
    /// so it is always cleared for both proxy and direct mode.
    /// </summary>
    private static readonly string[] ProxyBypassEnvironmentVariables =
    [
        "UNITY_NOPROXY",
        "unity_noproxy"
    ];

    /// <summary>Stops existing Hub instances, starts a proxy-scoped replacement, and returns its process identifier.</summary>
    public async Task<LaunchResult> LaunchAsync(
        string hubPath,
        Uri? proxyUri,
        CancellationToken cancellationToken = default)
    {
        var validatedPath = locator.ValidatePath(hubPath);
        var launchTarget = ResolveLaunchTarget(validatedPath);
        var stoppedProcessCount = await StopRunningInstancesAsync(validatedPath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = BuildStartInfo(launchTarget, proxyUri);
        using var process = Process.Start(startInfo)
                            ?? throw new InvalidOperationException("无法创建 Unity Hub 进程。");
        return new LaunchResult(
            process.Id,
            proxyUri is null ? "直连模式" : $"代理 {UriSanitizer.Redact(proxyUri)}",
            stoppedProcessCount);
    }

    /// <summary>Builds the cross-platform process start configuration without changing global state.</summary>
    internal static ProcessStartInfo BuildStartInfo(string hubPath, Uri? proxyUri)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = hubPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = GetLaunchWorkingDirectory(hubPath)
        };

        foreach (var key in ProxyBypassEnvironmentVariables)
        {
            startInfo.Environment.Remove(key);
        }

        if (proxyUri is null)
        {
            foreach (var key in ProxyEnvironmentVariables)
            {
                startInfo.Environment.Remove(key);
            }
        }
        else
        {
            var value = proxyUri.GetLeftPart(UriPartial.Authority);
            foreach (var key in ProxyEnvironmentVariables)
            {
                startInfo.Environment[key] = value;
            }
        }

        return startInfo;
    }

    /// <summary>
    /// Replaces an MSIX package executable with its Windows app execution alias. WindowsApps is
    /// protected by design and direct CreateProcess calls against package binaries fail with access
    /// denied; the alias performs the supported package activation and still inherits child
    /// environment variables.
    /// </summary>
    internal static string ResolveLaunchTarget(string hubPath)
    {
        if (!OperatingSystem.IsWindows()
            || !IsWindowsAppsPath(hubPath)
            || IsWindowsAppExecutionAliasPath(hubPath))
        {
            return hubPath;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var alias = ResolveWindowsLaunchTarget(hubPath, localAppData);
        if (alias is not null)
        {
            return alias;
        }

        throw new InvalidOperationException(
            "检测到 Unity Hub 4.x 的 MSIX 安装，但未找到 Windows 应用执行别名 unityhub.exe。"
            + "请先从开始菜单启动一次 Unity Hub，或在“设置 > 应用 > 高级应用设置 > 应用执行别名”中启用 Unity Hub 后重试。");
    }

    /// <summary>
    /// Resolves the stable package-specific alias first, then the regular PATH alias. The stable
    /// alias is unaffected by the per-user app execution alias toggle.
    /// </summary>
    internal static string? ResolveWindowsLaunchTarget(string hubPath, string localAppData)
    {
        if (!IsWindowsAppsPath(hubPath) || IsWindowsAppExecutionAliasPath(hubPath))
        {
            return hubPath;
        }

        var packageFamilyName = GetWindowsPackageFamilyName(hubPath);
        if (string.IsNullOrWhiteSpace(packageFamilyName) || string.IsNullOrWhiteSpace(localAppData))
        {
            return null;
        }

        var windowsApps = Path.Combine(localAppData, "Microsoft", WindowsAppsDirectory);
        var stableAlias = Path.Combine(windowsApps, packageFamilyName, WindowsAppExecutionAlias);
        if (File.Exists(stableAlias))
        {
            return stableAlias;
        }

        var pathAlias = Path.Combine(windowsApps, WindowsAppExecutionAlias);
        return File.Exists(pathAlias) ? pathAlias : null;
    }

    /// <summary>Derives the package family name from a full MSIX package directory name.</summary>
    internal static string? GetWindowsPackageFamilyName(string packagedExecutablePath)
    {
        var segments = Path.GetFullPath(packagedExecutablePath)
            .Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var windowsAppsIndex = Array.FindIndex(
            segments,
            segment => segment.Equals(WindowsAppsDirectory, StringComparison.OrdinalIgnoreCase));
        if (windowsAppsIndex < 0 || windowsAppsIndex + 1 >= segments.Length)
        {
            return null;
        }

        var packageFullName = segments[windowsAppsIndex + 1];
        var firstSeparator = packageFullName.IndexOf('_');
        var lastSeparator = packageFullName.LastIndexOf('_');
        if (firstSeparator <= 0 || lastSeparator <= firstSeparator || lastSeparator == packageFullName.Length - 1)
        {
            return null;
        }

        return string.Concat(
            packageFullName.AsSpan(0, firstSeparator),
            "_",
            packageFullName.AsSpan(lastSeparator + 1));
    }

    /// <summary>Recognizes the per-user execution alias files that Windows exposes for MSIX apps.</summary>
    internal static bool IsWindowsAppExecutionAliasPath(string path)
    {
        var fileName = path
            .Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault();
        return fileName?.Equals(
            WindowsAppExecutionAlias,
            StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>
    /// MSIX executables live under the protected WindowsApps directory. Passing that directory as
    /// the child process working directory makes CreateProcess fail with access denied, so use the
    /// user temp directory while keeping normal installs in their own executable directory.
    /// </summary>
    internal static string GetLaunchWorkingDirectory(string hubPath)
    {
        var executableDirectory = Path.GetDirectoryName(hubPath);
        if (string.IsNullOrWhiteSpace(executableDirectory))
        {
            return Path.GetTempPath();
        }

        return IsWindowsAppsPath(executableDirectory)
            ? Path.GetTempPath()
            : executableDirectory;
    }

    /// <summary>Detects the protected Windows package directory across drive letters and path separators.</summary>
    internal static bool IsWindowsAppsPath(string path)
    {
        return Path.GetFullPath(path)
            .Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Counts running Unity Editor processes without changing or terminating them.</summary>
    public static int CountRunningUnityEditors()
    {
        var count = 0;
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (IsUnityEditorProcessName(process.ProcessName))
                {
                    count++;
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
            {
                // The process exited or became inaccessible while taking the snapshot.
            }
            finally
            {
                process.Dispose();
            }
        }

        return count;
    }

    /// <summary>Terminates only Unity Hub and its Electron helpers, then waits until no matching process remains.</summary>
    private static async Task<int> StopRunningInstancesAsync(
        string hubPath,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HubShutdownTimeout);
        var stoppedProcessIds = new HashSet<int>();

        try
        {
            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                var processes = FindRunningInstances(hubPath);
                if (processes.Count == 0)
                {
                    return stoppedProcessIds.Count;
                }

                try
                {
                    foreach (var process in processes)
                    {
                        try
                        {
                            if (process.HasExited)
                            {
                                continue;
                            }

                            process.Kill();
                            stoppedProcessIds.Add(process.Id);
                        }
                        catch (InvalidOperationException)
                        {
                            // The process exited between discovery and termination.
                        }
                        catch (Win32Exception exception)
                        {
                            throw new InvalidOperationException(
                                $"无法关闭正在运行的 Unity Hub（PID {process.Id}），请手动退出后重试。",
                                exception);
                        }
                    }

                    foreach (var process in processes)
                    {
                        try
                        {
                            if (!process.HasExited)
                            {
                                await process.WaitForExitAsync(timeout.Token);
                            }
                        }
                        catch (InvalidOperationException)
                        {
                            // The process already exited and no longer has a wait handle.
                        }
                    }
                }
                finally
                {
                    foreach (var process in processes)
                    {
                        process.Dispose();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Unity Hub 未能在 8 秒内完全退出，请手动退出后重试。");
        }
    }

    /// <summary>Returns a disposable snapshot of running processes whose names identify Unity Hub components.</summary>
    private static IReadOnlyList<Process> FindRunningInstances(string hubPath)
    {
        var matches = new List<Process>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (IsUnityHubProcessName(process.ProcessName, hubPath))
                {
                    matches.Add(process);
                }
                else
                {
                    process.Dispose();
                }
            }
            catch (InvalidOperationException)
            {
                process.Dispose();
            }
        }

        return matches;
    }

    /// <summary>Matches canonical Windows, macOS, Linux, AppImage, and Electron helper process names.</summary>
    internal static bool IsUnityHubProcessName(string processName, string hubPath)
    {
        var selectedName = Path.GetFileNameWithoutExtension(hubPath);
        return processName.Equals(selectedName, StringComparison.OrdinalIgnoreCase)
               || processName.Equals("Unity Hub", StringComparison.OrdinalIgnoreCase)
               || processName.Equals("UnityHub", StringComparison.OrdinalIgnoreCase)
               || processName.Equals("unityhub", StringComparison.OrdinalIgnoreCase)
               || processName.StartsWith("Unity Hub Helper", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Matches the cross-platform Unity Editor executable without including its helper processes.</summary>
    internal static bool IsUnityEditorProcessName(string processName)
    {
        return processName.Equals("Unity", StringComparison.OrdinalIgnoreCase);
    }
}
