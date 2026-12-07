using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using HubRoute.Models;
using HubRoute.Services;
using TKCode.Arc;
using TKCode.Arc.Icons.Lucide;

namespace HubRoute;

/// <summary>Coordinates the single-window proxy discovery and Unity Hub launch workflow.</summary>
public partial class MainWindow : Window
{
    private readonly ProxyDiscoveryService _proxyDiscovery = new();
    private readonly UnityHubLocator _hubLocator = new();
    private readonly HubLauncher _hubLauncher;
    private readonly UnityDownloadPreflightService _downloadPreflightService = new();
    private readonly AppSettingsStore _settingsStore = new();
    private readonly AppSettings _settings;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private EnvironmentSnapshot? _snapshot;
    private ProxyMode _proxyMode = ProxyMode.Auto;
    private int _logCount;
    private bool _isBusy;
    private bool _restoringSettings;
    private bool _settingsSaveWarningLogged;

    /// <summary>Initializes platform services and loads the window resources.</summary>
    public MainWindow()
    {
        _hubLauncher = new HubLauncher(_hubLocator);
        _settings = _settingsStore.Load();
        RestoreSavedTheme();
        _restoringSettings = true;
        try
        {
            InitializeComponent();
            RestoreSavedPreferences();
        }
        finally
        {
            _restoringSettings = false;
        }

        PlatformLabel.Text = GetPlatformName();
        ConfigureHubInstaller();
        UpdateModePanels();
        UpdateLaunchState();
    }

    /// <summary>Releases any in-flight platform queries when the window closes.</summary>
    protected override void OnClosed(EventArgs e)
    {
        _lifetimeCancellation.Cancel();
        _lifetimeCancellation.Dispose();
        base.OnClosed(e);
    }

    /// <summary>Runs the first environment scan after all platform services are attached.</summary>
    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        await RefreshEnvironmentAsync();
    }

    /// <summary>Hides the status rail and applies compact page padding in narrow windows.</summary>
    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var isCompact = e.NewSize.Width < 860;
        Classes.Set("compact", isCompact);
        StatusRail.IsVisible = !isCompact;
        MainContent.Margin = GetResource<Thickness>(isCompact ? "PagePaddingCompact" : "PagePadding");
    }

    /// <summary>Starts a fresh proxy and Unity Hub discovery pass.</summary>
    private async void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        await RefreshEnvironmentAsync();
    }

    /// <summary>Applies the proxy mode selected in the Arc segmented control.</summary>
    private void OnModeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_restoringSettings)
        {
            return;
        }

        _proxyMode = ModeSelector.SelectedValue switch
        {
            "Manual" => ProxyMode.Manual,
            "Direct" => ProxyMode.Direct,
            "Auto" => ProxyMode.Auto,
            _ => _proxyMode
        };
        UpdateModePanels();
        SetConnectionBadge(BadgeState.Idle, "待测试");
        ResetDownloadPreflightState();
        UpdateLaunchState();
        PersistSettings();
    }

    /// <summary>Revalidates launch readiness when the manual proxy text changes.</summary>
    private void OnManualProxyTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_restoringSettings)
        {
            return;
        }

        SetConnectionBadge(BadgeState.Idle, "待测试");
        ResetDownloadPreflightState();
        UpdateLaunchState();
        PersistSettings();
    }

    /// <summary>Revalidates launch readiness when the Unity Hub path changes.</summary>
    private void OnHubPathTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_restoringSettings)
        {
            return;
        }

        var path = HubPathTextBox.Text;
        CopyHubPathButton.IsEnabled = !string.IsNullOrWhiteSpace(path);
        ToolTip.SetTip(HubPathTextBox, string.IsNullOrWhiteSpace(path) ? null : path);
        UpdateHubPathStatus();
        UpdateLaunchState();
        PersistHubPath(path);
        PersistSettings();
    }

    /// <summary>Saves the launch-after-exit preference as soon as the checkbox changes.</summary>
    private void OnExitAfterLaunchChanged(object? sender, RoutedEventArgs e)
    {
        if (!_restoringSettings)
        {
            PersistSettings();
        }
    }

    /// <summary>Copies the complete Unity Hub path so clipped values remain recoverable.</summary>
    private async void OnCopyHubPathClick(object? sender, RoutedEventArgs e)
    {
        var path = HubPathTextBox.Text;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                            ?? throw new InvalidOperationException("当前平台没有剪贴板服务。");
            await clipboard.SetTextAsync(path);
            AddLog("已复制 Unity Hub 程序路径", LogTone.Success);
        }
        catch (Exception exception)
        {
            AddLog($"无法复制 Unity Hub 路径：{GetErrorMessage(exception)}", LogTone.Error);
        }
    }

    /// <summary>Tests the selected route and checks Unity's international download source.</summary>
    private async void OnTestConnectionClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var proxy = GetActiveProxyUri();
            if (_proxyMode != ProxyMode.Direct && proxy is null)
            {
                throw new InvalidOperationException("当前模式没有可测试的代理地址。");
            }

            SetBusy(true);
            if (proxy is not null)
            {
                SetConnectionBadge(BadgeState.Idle, "检测代理");
                var available = await ProxyDiscoveryService.IsAvailableAsync(
                    proxy,
                    _lifetimeCancellation.Token);
                if (!available)
                {
                    SetConnectionBadge(BadgeState.Warning, "代理无响应");
                    ResetDownloadPreflightState();
                    AddLog(
                        $"代理测试：{UriSanitizer.Redact(proxy)} 无响应，已跳过下载源预检",
                        LogTone.Warning);
                    return;
                }

                AddLog($"代理测试：{UriSanitizer.Redact(proxy)} 可连接", LogTone.Success);
            }

            SetConnectionBadge(BadgeState.Idle, "预检下载源");
            var preflight = await CheckDownloadSourceAsync(proxy);
            UpdateConnectionBadgeFromPreflight(preflight);
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            SetConnectionBadge(BadgeState.Error, "地址无效");
            ResetDownloadPreflightState();
            AddLog($"连接测试失败：{GetErrorMessage(exception)}", LogTone.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Opens a native picker suitable for the current platform's Unity Hub package.</summary>
    private async void OnBrowseHubClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            string? selectedPath;
            if (OperatingSystem.IsMacOS())
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "选择 Unity Hub.app",
                    AllowMultiple = false
                });
                selectedPath = folders.Count > 0 ? folders[0].Path.LocalPath : null;
            }
            else
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "选择 Unity Hub",
                    AllowMultiple = false,
                    FileTypeFilter =
                    [
                        new FilePickerFileType("Unity Hub")
                        {
                            Patterns = OperatingSystem.IsWindows()
                                // Hub 3.x ships "Unity Hub.exe"; Hub 4.x MSIX exposes the "unityhub.exe" alias.
                                ? ["Unity Hub.exe", "unityhub.exe"]
                                : ["unityhub", "*.AppImage"]
                        },
                        FilePickerFileTypes.All
                    ]
                });
                selectedPath = files.Count > 0 ? files[0].Path.LocalPath : null;
            }

            if (selectedPath is null)
            {
                return;
            }

            HubPathTextBox.Text = UnityHubLocator.ResolveSelectedPath(selectedPath);
            AddLog($"已选择 Unity Hub：{HubPathTextBox.Text}");
        }
        catch (Exception exception)
        {
            AddLog($"无法选择 Unity Hub：{GetErrorMessage(exception)}", LogTone.Error);
        }
    }

    /// <summary>Opens the official Unity Hub installer URL in the default browser.</summary>
    private async void OnOpenHubDownloadClick(object? sender, RoutedEventArgs e)
    {
        var installer = UnityHubInstallerCatalog.GetCurrentPlatform();
        if (installer is null)
        {
            await OpenHubInstallationDocsAsync();
            return;
        }

        try
        {
            var opened = await Launcher.LaunchUriAsync(installer.DownloadUri);
            AddLog(
                opened
                    ? $"已在浏览器中打开 Unity Hub {installer.PlatformLabel} 下载"
                    : "无法打开 Unity Hub 下载地址。",
                opened ? LogTone.Success : LogTone.Warning);
        }
        catch (Exception exception)
        {
            AddLog($"无法打开 Unity Hub 下载地址：{GetErrorMessage(exception)}", LogTone.Error);
        }
    }

    /// <summary>Launches Unity Hub with the selected process-scoped proxy configuration.</summary>
    private async void OnLaunchHubClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var proxy = GetActiveProxyUri();
            var runningEditorCount = HubLauncher.CountRunningUnityEditors();
            if (runningEditorCount > 0)
            {
                var continueLaunch = await new EditorRunningDialog(runningEditorCount).ShowDialog<bool>(this);
                if (!continueLaunch)
                {
                    AddLog("检测到正在运行的 Unity Editor，已取消启动 Unity Hub", LogTone.Warning);
                    return;
                }

                AddLog(
                    "现有 Unity Editor 不会继承新代理；请保存并从重新启动的 Hub 再打开项目",
                    LogTone.Warning);
            }

            SetBusy(true);
            var preflight = await CheckDownloadSourceAsync(proxy);
            UpdateConnectionBadgeFromPreflight(preflight);
            if (!preflight.IsSuccess)
            {
                var continueLaunch = await new DownloadSourceDialog(preflight).ShowDialog<bool>(this);
                if (!continueLaunch)
                {
                    AddLog("下载源预检未通过，已取消启动 Unity Hub", LogTone.Warning);
                    return;
                }

                AddLog("下载源预检未通过；已选择仍然启动 Unity Hub", LogTone.Warning);
            }

            SetBusy(true, launching: true);
            var result = await _hubLauncher.LaunchAsync(
                HubPathTextBox.Text ?? string.Empty,
                proxy,
                _lifetimeCancellation.Token);
            if (result.StoppedProcessCount > 0)
            {
                AddLog(
                    $"检测到已运行的 Unity Hub，已关闭 {result.StoppedProcessCount} 个相关进程",
                    LogTone.Warning);
            }

            AddLog(
                $"Unity Hub 已启动（PID {result.ProcessId}，{result.RouteDescription}）",
                LogTone.Success);
            if (ExitAfterLaunchCheckBox.IsChecked == true)
            {
                Close();
            }
        }
        catch (Exception exception)
        {
            AddLog($"启动失败：{GetErrorMessage(exception)}", LogTone.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Opens Unity's official proxy command-file documentation.</summary>
    private async void OnOpenDocsClick(object? sender, RoutedEventArgs e)
    {
        var opened = await Launcher.LaunchUriAsync(
            new Uri("https://docs.unity3d.com/cn/current/Manual/ent-proxy-cmd-file.html"));
        if (!opened)
        {
            AddLog("无法打开 Unity 官方代理文档。", LogTone.Warning);
        }
    }

    /// <summary>Opens Unity's official installation instructions for unsupported platforms.</summary>
    private async Task OpenHubInstallationDocsAsync()
    {
        var documentationUri = OperatingSystem.IsLinux()
            ? new Uri("https://docs.unity.com/en-us/hub/install-hub-linux")
            : new Uri("https://docs.unity.com/en-us/hub/install-hub-win-mac");
        var opened = await Launcher.LaunchUriAsync(
            documentationUri);
        if (!opened)
        {
            AddLog("无法打开 Unity Hub 安装文档。", LogTone.Warning);
        }
    }

    /// <summary>Persists the appearance Arc is about to apply.</summary>
    private void OnThemeChangeRequested(object? sender, ThemeSwitcherChangeRequestedEventArgs e)
    {
        _settings.ThemeVariant = e.Next == ThemeSwitcherAppearance.Dark
            ? nameof(ThemeVariant.Dark)
            : nameof(ThemeVariant.Light);
        PersistSettings();
    }

    /// <summary>Restores the saved route, proxy, Hub path, and post-launch behavior.</summary>
    private void RestoreSavedPreferences()
    {
        _proxyMode = _settings.ProxyMode switch
        {
            AppSettingsStore.ManualProxyMode => ProxyMode.Manual,
            AppSettingsStore.DirectProxyMode => ProxyMode.Direct,
            _ => ProxyMode.Auto
        };
        ModeSelector.SelectedValue = _proxyMode switch
        {
            ProxyMode.Manual => AppSettingsStore.ManualProxyMode,
            ProxyMode.Direct => AppSettingsStore.DirectProxyMode,
            _ => AppSettingsStore.AutoProxyMode
        };
        ManualProxyTextBox.Text = _settings.ManualProxyAddress ?? string.Empty;
        ExitAfterLaunchCheckBox.IsChecked = _settings.ExitAfterLaunch;

        if (!string.IsNullOrWhiteSpace(_settings.HubPath))
        {
            try
            {
                HubPathTextBox.Text = _hubLocator.ValidatePath(_settings.HubPath);
            }
            catch (ArgumentException)
            {
                _settings.HubPath = null;
                HubPathTextBox.Text = string.Empty;
            }
        }

        UpdateModePanels();
        UpdateHubPathStatus();
        UpdateLaunchState();
    }

    /// <summary>Updates the saved Hub path only when the current text resolves to a real executable.</summary>
    private void PersistHubPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            _settings.HubPath = null;
            return;
        }

        try
        {
            _settings.HubPath = _hubLocator.ValidatePath(value);
        }
        catch (ArgumentException)
        {
            // Keep the last valid path while the user is still typing or choosing a new one.
        }
    }

    /// <summary>Writes the current route and post-launch preferences without persisting credentials.</summary>
    private void PersistSettings()
    {
        if (_restoringSettings)
        {
            return;
        }

        _settings.ProxyMode = _proxyMode switch
        {
            ProxyMode.Manual => AppSettingsStore.ManualProxyMode,
            ProxyMode.Direct => AppSettingsStore.DirectProxyMode,
            _ => AppSettingsStore.AutoProxyMode
        };
        _settings.ManualProxyAddress =
            AppSettingsStore.NormalizeManualProxyAddress(ManualProxyTextBox.Text);
        _settings.ExitAfterLaunch = ExitAfterLaunchCheckBox.IsChecked == true;

        if (_settingsStore.Save(_settings))
        {
            _settingsSaveWarningLogged = false;
        }
        else if (!_settingsSaveWarningLogged)
        {
            _settingsSaveWarningLogged = true;
            AddLog("无法保存设置，下次启动可能恢复默认值", LogTone.Warning);
        }
    }

    /// <summary>
    /// Applies the theme saved by an earlier session before the window is built. Without a saved
    /// choice the application keeps following the operating system.
    /// </summary>
    private void RestoreSavedTheme()
    {
        if (Application.Current is null
            || AppSettingsStore.ParseThemeVariant(_settings.ThemeVariant) is not { } variant)
        {
            return;
        }

        ArcTheme.Apply(theme => theme.Appearance(
            variant == ThemeVariant.Dark
                ? ArcAppearance.Dark
                : ArcAppearance.Light));
    }

    /// <summary>Runs proxy and Unity Hub discovery concurrently and applies one coherent snapshot.</summary>
    private async Task RefreshEnvironmentAsync()
    {
        try
        {
            SetBusy(true);
            var proxyTask = _proxyDiscovery.DetectAsync(_lifetimeCancellation.Token);
            var hubTask = _hubLocator.FindAsync(_lifetimeCancellation.Token);
            await Task.WhenAll(proxyTask, hubTask);
            var proxyResult = await proxyTask;
            _snapshot = new EnvironmentSnapshot(
                proxyResult.Preferred,
                proxyResult.System,
                await hubTask,
                GetPlatformName());

            ApplySnapshot(_snapshot);
            var proxySummary = _snapshot.Proxy is null
                ? "未发现可用代理"
                : $"{_snapshot.Proxy.DisplayUrl} · {(_snapshot.Proxy.IsAvailable ? "端口响应正常" : "端口无响应")}";
            AddLog(
                $"环境检测完成：{proxySummary}",
                _snapshot.Proxy?.IsAvailable == true ? LogTone.Success : LogTone.Warning);
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            AddLog($"环境检测失败：{GetErrorMessage(exception)}", LogTone.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>Updates all environment status controls from an immutable discovery result.</summary>
    private void ApplySnapshot(EnvironmentSnapshot snapshot)
    {
        SystemProxyValue.Text = snapshot.SystemProxy?.DisplayUrl ?? "未启用";
        SystemProxySource.Text = snapshot.SystemProxy?.Source ?? snapshot.Platform;
        ToolTip.SetTip(SystemProxyValue, SystemProxyValue.Text);

        DetectedProxyValue.Text = snapshot.Proxy?.DisplayUrl ?? "未检测到代理";
        DetectedProxySource.Text = snapshot.Proxy?.Source ?? "请启动本地代理后重新检测";
        ToolTip.SetTip(DetectedProxyValue, DetectedProxyValue.Text);

        if (snapshot.Proxy is not null && string.IsNullOrWhiteSpace(ManualProxyTextBox.Text))
        {
            ManualProxyTextBox.Text = snapshot.Proxy.Uri.GetLeftPart(UriPartial.Authority);
        }

        HubStatusValue.Text = snapshot.Hub is null ? "需要选择" : "已定位";
        // The source distinguishes a 3.x install from the 4.x MSIX package, so keep it visible with the version.
        HubStatusSource.Text = snapshot.Hub switch
        {
            null => "未找到安装记录",
            { Version: not null } hub => $"{hub.Source} · {hub.Version}",
            var hub => hub.Source
        };
        ToolTip.SetTip(HubStatusValue, snapshot.Hub?.Path);
        ToolTip.SetTip(HubStatusSource, snapshot.Hub?.Path);
        if (snapshot.Hub is not null && string.IsNullOrWhiteSpace(HubPathTextBox.Text))
        {
            HubPathTextBox.Text = snapshot.Hub.Path;
        }

        UpdateHubPathStatus();
        SetConnectionBadge(BadgeState.Idle, "待测试");
        ResetDownloadPreflightState();
        UpdateLaunchState();
    }

    /// <summary>Shows only the panel associated with the active proxy mode.</summary>
    private void UpdateModePanels()
    {
        AutoProxyPanel.IsVisible = _proxyMode == ProxyMode.Auto;
        ManualProxyPanel.IsVisible = _proxyMode == ProxyMode.Manual;
        DirectProxyPanel.IsVisible = _proxyMode == ProxyMode.Direct;
    }

    /// <summary>Validates the selected path and updates its text-and-icon status.</summary>
    private void UpdateHubPathStatus()
    {
        try
        {
            _hubLocator.ValidatePath(HubPathTextBox.Text ?? string.Empty);
            HubPathBadge.Tone = BadgeTone.Success;
            HubPathBadge.Content = "路径已就绪";
            HubPathBadgeIcon.Kind = LucideIconKind.Check;
        }
        catch (ArgumentException)
        {
            HubPathBadge.Tone = BadgeTone.Warning;
            HubPathBadge.Content = string.IsNullOrWhiteSpace(HubPathTextBox.Text) ? "需要选择" : "路径无效";
            HubPathBadgeIcon.Kind = LucideIconKind.CircleAlert;
        }
    }

    /// <summary>Updates the connection badge using both color and explicit text.</summary>
    private void SetConnectionBadge(BadgeState state, string text)
    {
        ConnectionBadge.Tone = state switch
        {
            BadgeState.Success => BadgeTone.Success,
            BadgeState.Warning => BadgeTone.Warning,
            BadgeState.Error => BadgeTone.Danger,
            _ => BadgeTone.Info
        };
        ConnectionBadge.Content = text;
        ConnectionBadgeIcon.Kind = state switch
        {
            BadgeState.Success => LucideIconKind.Check,
            BadgeState.Warning => LucideIconKind.CircleAlert,
            BadgeState.Error => LucideIconKind.CircleAlert,
            _ => LucideIconKind.SquareActivity
        };
    }

    /// <summary>Resolves the selected mode into a validated proxy URI or direct connection.</summary>
    private Uri? GetActiveProxyUri()
    {
        return _proxyMode switch
        {
            ProxyMode.Direct => null,
            ProxyMode.Auto => _snapshot?.Proxy?.Uri,
            ProxyMode.Manual => ProxyDiscoveryService.ParseProxyUri(ManualProxyTextBox.Text ?? string.Empty),
            _ => null
        };
    }

    /// <summary>Runs one preflight check and mirrors its result in the main window and activity log.</summary>
    private async Task<DownloadPreflightResult> CheckDownloadSourceAsync(Uri? proxy)
    {
        SetDownloadPreflightCheckingState();
        DownloadPreflightResult result;
        try
        {
            result = await _downloadPreflightService.CheckAsync(
                proxy,
                _lifetimeCancellation.Token);
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            result = new DownloadPreflightResult(
                DownloadPreflightStatus.NetworkError,
                UnityDownloadPreflightService.FallbackProbeUri,
                null,
                null,
                null,
                TimeSpan.Zero,
                $"预检请求未能完成（{exception.GetType().Name}）");
        }

        ApplyDownloadPreflightResult(result);
        AddLog(
            $"下载源预检：{result.Summary} · {result.Detail}",
            result.IsSuccess
                ? LogTone.Success
                : result.Status == DownloadPreflightStatus.ChinaMirrorRedirect
                    ? LogTone.Warning
                    : LogTone.Error);
        return result;
    }

    /// <summary>Clears a result that belonged to a different selected route.</summary>
    private void ResetDownloadPreflightState()
    {
        DownloadPreflightBadge.Tone = BadgeTone.Info;
        DownloadPreflightBadge.Content = "未检查";
        DownloadPreflightValue.Text = "点击“测试连接”检查 Unity 国际下载源";
        DownloadPreflightDetail.Text = "失败通常与代理出口 IP 有关；请更换节点后再次测试。";
        DownloadPreflightGuidance.IsVisible = false;
        DownloadPreflightGuidance.Text = string.Empty;
        DownloadPreflightIcon.Kind = LucideIconKind.ShieldCheck;
        DownloadPreflightIcon.Foreground = GetResource<IBrush>("TextMutedBrush");
        DownloadPreflightCard.Background = GetResource<IBrush>("SurfaceSubtleBrush");
        DownloadPreflightCard.BorderBrush = GetResource<IBrush>("BorderBrush");
        ToolTip.SetTip(DownloadPreflightDetail, null);
    }

    /// <summary>Shows an in-progress state while the selected route is being checked.</summary>
    private void SetDownloadPreflightCheckingState()
    {
        DownloadPreflightBadge.Tone = BadgeTone.Info;
        DownloadPreflightBadge.Content = "检查中";
        DownloadPreflightValue.Text = "正在检查 Unity 国际下载源";
        DownloadPreflightDetail.Text = "正在通过当前连接请求 Unity 官方安装包地址。";
        DownloadPreflightGuidance.IsVisible = false;
        DownloadPreflightGuidance.Text = string.Empty;
        DownloadPreflightIcon.Kind = LucideIconKind.LoaderCircle;
        DownloadPreflightIcon.Foreground = GetResource<IBrush>("AccentBrush");
        DownloadPreflightCard.Background = GetResource<IBrush>("AccentSubtleBrush");
        DownloadPreflightCard.BorderBrush = GetResource<IBrush>("AccentBrush");
        ToolTip.SetTip(DownloadPreflightDetail, null);
    }

    /// <summary>Applies a completed preflight result with an accessible color and concise guidance.</summary>
    private void ApplyDownloadPreflightResult(DownloadPreflightResult result)
    {
        var isMirror = result.Status == DownloadPreflightStatus.ChinaMirrorRedirect;
        var toneKey = result.IsSuccess
            ? "SuccessBrush"
            : isMirror
                ? "WarningBrush"
                : "DangerBrush";
        var backgroundKey = result.IsSuccess
            ? "AccentSubtleBrush"
            : isMirror
                ? "WarningSubtleBrush"
                : "DangerSubtleBrush";

        DownloadPreflightBadge.Tone = result.IsSuccess
            ? BadgeTone.Success
            : isMirror
                ? BadgeTone.Warning
                : BadgeTone.Danger;
        DownloadPreflightBadge.Content = result.IsSuccess ? "已通过" : "未通过";
        DownloadPreflightValue.Text = result.Summary;
        DownloadPreflightDetail.Text = result.Detail;
        DownloadPreflightGuidance.Text = result.Guidance;
        DownloadPreflightGuidance.IsVisible = !result.IsSuccess;
        DownloadPreflightIcon.Kind = result.IsSuccess
            ? LucideIconKind.Check
            : LucideIconKind.CircleAlert;
        DownloadPreflightIcon.Foreground = GetResource<IBrush>(toneKey);
        DownloadPreflightCard.Background = GetResource<IBrush>(backgroundKey);
        DownloadPreflightCard.BorderBrush = GetResource<IBrush>(toneKey);
        DownloadPreflightGuidance.Foreground = GetResource<IBrush>(toneKey);
        ToolTip.SetTip(DownloadPreflightDetail, result.Guidance);
    }

    /// <summary>Combines the download-source result with the selected connection mode.</summary>
    private void UpdateConnectionBadgeFromPreflight(DownloadPreflightResult result)
    {
        var direct = _proxyMode == ProxyMode.Direct;
        SetConnectionBadge(
            result.IsSuccess ? BadgeState.Success : BadgeState.Warning,
            result.IsSuccess
                ? direct
                    ? "直连可用"
                    : "连接正常"
                : direct
                    ? "直连受限"
                    : "下载受限");
    }

    /// <summary>Updates launch and route-test availability from the current path and connection mode.</summary>
    private void UpdateLaunchState()
    {
        var hasPath = !string.IsNullOrWhiteSpace(HubPathTextBox.Text);
        var hasRoute = _proxyMode == ProxyMode.Direct
                       || (_proxyMode == ProxyMode.Auto && _snapshot?.Proxy is not null)
                       || (_proxyMode == ProxyMode.Manual && !string.IsNullOrWhiteSpace(ManualProxyTextBox.Text));
        LaunchButton.IsEnabled = !_isBusy && hasPath && hasRoute;
        TestConnectionButton.IsEnabled = !_isBusy && hasRoute;

        LaunchSummaryText.Text = _proxyMode switch
        {
            ProxyMode.Direct => "直连模式",
            ProxyMode.Auto => _snapshot?.Proxy?.DisplayUrl ?? "等待代理配置",
            ProxyMode.Manual => RedactManualProxy(ManualProxyTextBox.Text),
            _ => "等待代理配置"
        };
        ToolTip.SetTip(LaunchSummaryText, LaunchSummaryText.Text);
    }

    /// <summary>Configures the platform-specific browser download and documentation fallback.</summary>
    private void ConfigureHubInstaller()
    {
        var installer = UnityHubInstallerCatalog.GetCurrentPlatform();
        if (installer is null)
        {
            HubDownloadDescription.Text = OperatingSystem.IsLinux()
                ? "Linux 版通过 Unity 官方软件源安装"
                : "当前系统架构没有可用的安装包";
            DownloadHubButtonText.Text = "安装说明";
            return;
        }

        HubDownloadDescription.Text = OperatingSystem.IsWindows()
            ? "获取 Unity Hub 4.x MSIX，由 Windows 托管更新"
            : $"在浏览器中获取 {installer.PlatformLabel} 安装包";
        ToolTip.SetTip(HubDownloadDescription, installer.DownloadUri.ToString());
    }

    /// <summary>Disables conflicting commands during native platform work.</summary>
    private void SetBusy(bool isBusy, bool launching = false)
    {
        _isBusy = isBusy;
        RefreshButton.IsEnabled = !isBusy;
        ModeSelector.IsEnabled = !isBusy;
        ManualProxyTextBox.IsEnabled = !isBusy;
        RefreshIcon.Opacity = isBusy ? 0.45 : 1;
        LaunchButtonText.Text = launching ? "正在启动" : "启动 Unity Hub";
        UpdateLaunchState();
    }

    /// <summary>Adds one bounded, screen-reader-visible activity row.</summary>
    private void AddLog(string message, LogTone tone = LogTone.Neutral)
    {
        if (EmptyLogRow.Parent is Panel parent)
        {
            parent.Children.Remove(EmptyLogRow);
        }

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("54,8,*"),
            MinHeight = 31,
            ColumnSpacing = 8
        };
        var time = new TextBlock
        {
            Text = DateTime.Now.ToString("HH:mm:ss"),
            Classes = { "muted", "mono" },
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        var dot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Classes = { tone switch
            {
                LogTone.Success => "logSuccess",
                LogTone.Warning => "logWarning",
                LogTone.Error => "logError",
                _ => "logNeutral"
            } },
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        var text = new TextBlock
        {
            Text = message,
            FontSize = GetResource<double>("FontSizeXs"),
            Foreground = GetResource<IBrush>(tone == LogTone.Error ? "DangerBrush" : "TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        Grid.SetColumn(dot, 1);
        Grid.SetColumn(text, 2);
        row.Children.Add(time);
        row.Children.Add(dot);
        row.Children.Add(text);

        var container = new Border
        {
            BorderBrush = GetResource<IBrush>("BorderBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = row
        };
        ActivityLogPanel.Children.Insert(0, container);
        while (ActivityLogPanel.Children.Count > 8)
        {
            ActivityLogPanel.Children.RemoveAt(ActivityLogPanel.Children.Count - 1);
        }

        _logCount++;
        LogCountText.Text = $"{Math.Min(_logCount, 8)} 条";
    }

    /// <summary>Redacts credentials from a manual proxy without throwing during text entry.</summary>
    private static string RedactManualProxy(string? value)
    {
        try
        {
            return string.IsNullOrWhiteSpace(value)
                ? "等待代理配置"
                : UriSanitizer.Redact(ProxyDiscoveryService.ParseProxyUri(value));
        }
        catch (ArgumentException)
        {
            return value ?? "等待代理配置";
        }
    }

    /// <summary>Resolves a typed design token for the window's active theme.</summary>
    private T GetResource<T>(string key)
    {
        if (Application.Current?.TryGetResource(key, ActualThemeVariant, out var value) == true
            && value is T typed)
        {
            return typed;
        }

        throw new InvalidOperationException($"缺少界面资源：{key}");
    }

    /// <summary>Returns the current desktop platform name for status and diagnostics.</summary>
    private static string GetPlatformName()
    {
        if (OperatingSystem.IsWindows())
        {
            return "Windows";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "macOS";
        }

        return OperatingSystem.IsLinux() ? "Linux" : "Desktop";
    }

    /// <summary>Produces a concise message for exceptions crossing the platform boundary.</summary>
    private static string GetErrorMessage(Exception exception)
    {
        return exception.Message.Trim().TrimEnd('.');
    }

    private enum ProxyMode
    {
        Auto,
        Manual,
        Direct
    }

    private enum BadgeState
    {
        Idle,
        Success,
        Warning,
        Error
    }

    private enum LogTone
    {
        Neutral,
        Success,
        Warning,
        Error
    }
}
