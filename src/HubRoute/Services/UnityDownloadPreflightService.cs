using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using HubRoute.Models;

namespace HubRoute.Services;

/// <summary>Checks whether Unity Hub will receive an international editor installer response.</summary>
public sealed class UnityDownloadPreflightService
{
    private const string FallbackVersion = "6000.5.8f1";
    private const int MaxRedirects = 4;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FeedTimeout = TimeSpan.FromSeconds(6);
    private static readonly HashSet<string> AllowedDownloadHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "download.unity3d.com",
        "beta.unity3d.com",
        "builds.unity3d.com"
    };

    internal static readonly Uri FallbackProbeUri = new(
        "https://download.unity3d.com/download_unity/5cb7df797b7d/Windows64EditorInstaller/UnitySetup64-6000.5.8f1.exe");

    internal const long FallbackExpectedLength = 4063082688;

    private static readonly ProbeTarget FallbackTarget = new(
        FallbackProbeUri,
        FallbackExpectedLength,
        FallbackVersion);

    /// <summary>Resolves the current release and checks its installer URL through the selected route.</summary>
    public async Task<DownloadPreflightResult> CheckAsync(
        Uri? proxyUri,
        CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        var target = FallbackTarget;
        using var handler = CreateHttpHandler(proxyUri);
        using var client = new HttpClient(handler, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("HubRoute/0.2.3");
        client.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);

        try
        {
            target = await ResolveTargetAsync(client, cancellationToken);
            return await ProbeAsync(client, target, started, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NetworkFailure(
                target.Uri,
                $"请求超时（{RequestTimeout.TotalSeconds:0} 秒）",
                target.Version,
                started);
        }
        catch (HttpRequestException exception)
        {
            return NetworkFailure(
                target.Uri,
                DescribeNetworkFailure(exception),
                target.Version,
                started);
        }
        catch (Exception exception) when (exception is IOException or System.Security.Authentication.AuthenticationException)
        {
            return NetworkFailure(
                target.Uri,
                "TLS 握手或网络流被中断",
                target.Version,
                started);
        }
    }

    /// <summary>Creates a handler that follows the selected proxy without inheriting system proxy settings.</summary>
    internal static SocketsHttpHandler CreateHttpHandler(Uri? proxyUri)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = proxyUri is not null,
            ConnectTimeout = TimeSpan.FromSeconds(8)
        };
        if (proxyUri is not null)
        {
            handler.Proxy = CreateProxy(proxyUri);
        }

        return handler;
    }

    /// <summary>Builds a credential-aware proxy without leaving user information in the address.</summary>
    internal static WebProxy CreateProxy(Uri proxyUri)
    {
        var address = new Uri(
            proxyUri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped),
            UriKind.Absolute);
        var proxy = new WebProxy(address)
        {
            BypassProxyOnLocal = false
        };
        if (!string.IsNullOrEmpty(proxyUri.UserInfo))
        {
            var parts = proxyUri.UserInfo.Split(':', 2);
            proxy.Credentials = new NetworkCredential(
                Uri.UnescapeDataString(parts[0]),
                parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty);
        }

        return proxy;
    }

    /// <summary>Returns the platform-specific editor release feed used to choose a live test URL.</summary>
    internal static Uri GetReleasesFeedUri()
    {
        var platform = OperatingSystem.IsWindows()
            ? "win32"
            : OperatingSystem.IsMacOS()
                ? "darwin"
                : "linux";
        return new Uri(
            $"https://public-cdn.cloud.unity3d.com/hub/prod/releases-{platform}.json",
            UriKind.Absolute);
    }

    /// <summary>Extracts the first official editor installer from Unity's release feed.</summary>
    internal static bool TryReadCurrentRelease(
        JsonDocument document,
        out Uri downloadUri,
        out long? downloadSize,
        out string? version)
    {
        downloadUri = FallbackProbeUri;
        downloadSize = null;
        version = null;
        if (!document.RootElement.TryGetProperty("official", out var official)
            || official.ValueKind != JsonValueKind.Array
            || official.GetArrayLength() == 0)
        {
            return false;
        }

        var release = official[0];
        if (!release.TryGetProperty("downloadUrl", out var urlElement)
            || urlElement.ValueKind != JsonValueKind.String
            || !Uri.TryCreate(urlElement.GetString(), UriKind.Absolute, out var parsedUri)
            || parsedUri.Scheme != Uri.UriSchemeHttps
            || !AllowedDownloadHosts.Contains(parsedUri.Host))
        {
            return false;
        }

        if (release.TryGetProperty("downloadSize", out var sizeElement)
            && sizeElement.TryGetInt64(out var parsedSize)
            && parsedSize > 0)
        {
            downloadSize = parsedSize;
        }

        if (release.TryGetProperty("version", out var versionElement)
            && versionElement.ValueKind == JsonValueKind.String)
        {
            version = versionElement.GetString();
        }

        downloadUri = parsedUri;
        return true;
    }

    /// <summary>Classifies a response so redirect, proxy, and content failures stay distinguishable.</summary>
    internal static DownloadPreflightResult EvaluateResponse(
        Uri requestUri,
        HttpStatusCode statusCode,
        Uri? redirectUri,
        long? responseContentLength,
        long? expectedContentLength,
        string? unityVersion,
        TimeSpan elapsed,
        string? responseMediaType = null)
    {
        if (IsRedirect(statusCode))
        {
            if (redirectUri is null || redirectUri.Scheme != Uri.UriSchemeHttps)
            {
                return new DownloadPreflightResult(
                    DownloadPreflightStatus.UnexpectedRedirect,
                    requestUri,
                    (int)statusCode,
                    redirectUri,
                    unityVersion,
                    elapsed,
                    "重定向响应缺少有效的 HTTPS 目标");
            }

            if (IsChinaMirrorHost(redirectUri.Host))
            {
                return new DownloadPreflightResult(
                    DownloadPreflightStatus.ChinaMirrorRedirect,
                    requestUri,
                    (int)statusCode,
                    redirectUri,
                    unityVersion,
                    elapsed);
            }

            if (!AllowedDownloadHosts.Contains(redirectUri.Host))
            {
                return new DownloadPreflightResult(
                    DownloadPreflightStatus.UnexpectedRedirect,
                    requestUri,
                    (int)statusCode,
                    redirectUri,
                    unityVersion,
                    elapsed);
            }

            return new DownloadPreflightResult(
                DownloadPreflightStatus.Redirect,
                requestUri,
                (int)statusCode,
                redirectUri,
                unityVersion,
                elapsed);
        }

        if (statusCode == HttpStatusCode.ProxyAuthenticationRequired)
        {
            return new DownloadPreflightResult(
                DownloadPreflightStatus.ProxyAuthenticationRequired,
                requestUri,
                (int)statusCode,
                null,
                unityVersion,
                elapsed);
        }

        if (statusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent)
        {
            if (responseMediaType?.StartsWith("text/", StringComparison.OrdinalIgnoreCase) == true
                || responseMediaType?.Equals("application/json", StringComparison.OrdinalIgnoreCase) == true)
            {
                return new DownloadPreflightResult(
                    DownloadPreflightStatus.UnexpectedResponse,
                    requestUri,
                    (int)statusCode,
                    null,
                    unityVersion,
                    elapsed,
                    $"返回内容类型为 {responseMediaType}（预期二进制安装包）");
            }

            var sizeDifference = expectedContentLength is > 0
                                 && responseContentLength is not null
                ? responseContentLength - expectedContentLength
                : null;
            return new DownloadPreflightResult(
                DownloadPreflightStatus.Passed,
                requestUri,
                (int)statusCode,
                null,
                unityVersion,
                elapsed,
                sizeDifference is not null and not 0
                    ? $"发布源大小元数据与 CDN 相差 {Math.Abs(sizeDifference.Value)} 字节（仅提示）"
                    : null);
        }

        return new DownloadPreflightResult(
            DownloadPreflightStatus.HttpError,
            requestUri,
            (int)statusCode,
            null,
            unityVersion,
            elapsed);
    }

    /// <summary>Recognizes Unity's mainland mirror hosts without matching lookalike domains.</summary>
    internal static bool IsChinaMirrorHost(string host)
    {
        return host.Equals("unitychina.cn", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".unitychina.cn", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Produces a localized, credential-safe explanation for transport failures.</summary>
    internal static string DescribeNetworkFailure(HttpRequestException exception)
    {
        return exception.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => "无法解析下载源或代理地址（DNS）",
            HttpRequestError.SecureConnectionError => "TLS 握手或证书验证失败",
            HttpRequestError.ProxyTunnelError => "代理 CONNECT 隧道建立失败",
            HttpRequestError.UserAuthenticationError => "代理或下载源要求认证",
            HttpRequestError.ConnectionError => "无法建立网络连接",
            HttpRequestError.InvalidResponse => "下载源返回了无效响应",
            HttpRequestError.HttpProtocolError => "HTTP 协议响应异常",
            HttpRequestError.ResponseEnded => "连接在响应完成前被关闭",
            _ => "网络请求失败"
        };
    }

    /// <summary>Resolves a live installer URL and falls back to a pinned URL if the feed is unavailable.</summary>
    private static async Task<ProbeTarget> ResolveTargetAsync(
        HttpClient client,
        CancellationToken cancellationToken)
    {
        using var feedTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        feedTimeout.CancelAfter(FeedTimeout);
        try
        {
            using var response = await client.GetAsync(
                GetReleasesFeedUri(),
                HttpCompletionOption.ResponseHeadersRead,
                feedTimeout.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return FallbackTarget;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(feedTimeout.Token);
            using var document = await JsonDocument.ParseAsync(
                stream,
                new JsonDocumentOptions { AllowTrailingCommas = true },
                feedTimeout.Token);
            return TryReadCurrentRelease(document, out var downloadUri, out var downloadSize, out var version)
                ? new ProbeTarget(downloadUri, downloadSize, version)
                : FallbackTarget;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return FallbackTarget;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException)
        {
            return FallbackTarget;
        }
    }

    /// <summary>Performs HEAD requests while allowing only Unity's known HTTPS download hosts.</summary>
    private static async Task<DownloadPreflightResult> ProbeAsync(
        HttpClient client,
        ProbeTarget target,
        long started,
        CancellationToken cancellationToken)
    {
        var currentUri = target.Uri;
        var lastStatusCode = (int?)null;
        for (var redirect = 0; redirect <= MaxRedirects; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, currentUri);
            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            lastStatusCode = (int)response.StatusCode;
            var redirectUri = ResolveRedirect(currentUri, response.Headers.Location);
            var result = EvaluateResponse(
                currentUri,
                response.StatusCode,
                redirectUri,
                response.Content.Headers.ContentLength,
                target.ExpectedLength,
                target.Version,
                Stopwatch.GetElapsedTime(started),
                response.Content.Headers.ContentType?.MediaType);
            if (result.Status != DownloadPreflightStatus.Redirect || redirectUri is null)
            {
                return result;
            }

            currentUri = redirectUri;
        }

        return new DownloadPreflightResult(
            DownloadPreflightStatus.UnexpectedRedirect,
            currentUri,
            lastStatusCode,
            null,
            target.Version,
            Stopwatch.GetElapsedTime(started),
            "重定向次数超过限制");
    }

    /// <summary>Combines an absolute or relative Location header with the request URI.</summary>
    private static Uri? ResolveRedirect(Uri requestUri, Uri? location)
    {
        if (location is null)
        {
            return null;
        }

        return location.IsAbsoluteUri
            ? location
            : Uri.TryCreate(requestUri, location, out var combined)
                ? combined
                : null;
    }

    /// <summary>Returns whether an HTTP status represents a redirect that requires inspection.</summary>
    private static bool IsRedirect(HttpStatusCode statusCode)
    {
        return statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;
    }

    /// <summary>Builds a transport failure tied to the URL that was being checked.</summary>
    private static DownloadPreflightResult NetworkFailure(
        Uri requestUri,
        string detail,
        string? version,
        long started)
    {
        return new DownloadPreflightResult(
            DownloadPreflightStatus.NetworkError,
            requestUri,
            null,
            null,
            version,
            Stopwatch.GetElapsedTime(started),
            detail);
    }

    private sealed record ProbeTarget(Uri Uri, long? ExpectedLength, string? Version);
}
