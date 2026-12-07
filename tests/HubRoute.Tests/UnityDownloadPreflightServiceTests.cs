using System.Net;
using System.Text.Json;
using HubRoute.Models;
using HubRoute.Services;

namespace HubRoute.Tests;

public sealed class UnityDownloadPreflightServiceTests
{
    private static readonly Uri InstallerUri = new(
        "https://download.unity3d.com/download_unity/test/Windows64EditorInstaller/UnitySetup64.exe");

    /// <summary>Treats a redirect to Unity China as a failed international-source check.</summary>
    [Fact]
    public void EvaluateResponse_ChinaMirrorRedirect_ReturnsChinaMirrorStatus()
    {
        var redirectUri = new Uri("https://download.unitychina.cn/download_unity/installer.exe");

        var result = UnityDownloadPreflightService.EvaluateResponse(
            InstallerUri,
            HttpStatusCode.Found,
            redirectUri,
            null,
            null,
            "6000.5.8f1",
            TimeSpan.FromMilliseconds(120));

        Assert.Equal(DownloadPreflightStatus.ChinaMirrorRedirect, result.Status);
        Assert.Equal("请求被分流到中国镜像", result.Summary);
        Assert.Contains("download.unitychina.cn", result.Detail);
        Assert.False(result.IsSuccess);
    }

    /// <summary>Rejects redirects to hosts outside Unity's known international download hosts.</summary>
    [Fact]
    public void EvaluateResponse_UnknownRedirectHost_ReturnsUnexpectedRedirect()
    {
        var result = UnityDownloadPreflightService.EvaluateResponse(
            InstallerUri,
            HttpStatusCode.TemporaryRedirect,
            new Uri("https://example.com/installer.exe"),
            null,
            null,
            "6000.5.8f1",
            TimeSpan.FromMilliseconds(120));

        Assert.Equal(DownloadPreflightStatus.UnexpectedRedirect, result.Status);
        Assert.Contains("example.com", result.Detail);
    }

    /// <summary>Returns a followable redirect marker for an allowed Unity download host.</summary>
    [Fact]
    public void EvaluateResponse_AllowedRedirect_ReturnsRedirect()
    {
        var result = UnityDownloadPreflightService.EvaluateResponse(
            InstallerUri,
            HttpStatusCode.Found,
            new Uri("https://beta.unity3d.com/installer.exe"),
            null,
            null,
            "6000.5.8f1",
            TimeSpan.FromMilliseconds(120));

        Assert.Equal(DownloadPreflightStatus.Redirect, result.Status);
        Assert.Equal("beta.unity3d.com", result.RedirectUri?.Host);
        Assert.False(result.IsSuccess);
    }

    /// <summary>Rejects HTTPS redirect responses that do not provide a usable location.</summary>
    [Fact]
    public void EvaluateResponse_MissingRedirectTarget_ReturnsUnexpectedRedirect()
    {
        var result = UnityDownloadPreflightService.EvaluateResponse(
            InstallerUri,
            HttpStatusCode.Found,
            null,
            null,
            null,
            "6000.5.8f1",
            TimeSpan.FromMilliseconds(120));

        Assert.Equal(DownloadPreflightStatus.UnexpectedRedirect, result.Status);
        Assert.Contains("缺少有效", result.Detail);
    }

    /// <summary>Accepts a matching successful installer response.</summary>
    [Fact]
    public void EvaluateResponse_MatchingInstallerLength_ReturnsPassed()
    {
        var result = UnityDownloadPreflightService.EvaluateResponse(
            InstallerUri,
            HttpStatusCode.OK,
            null,
            4_063_082_688,
            4_063_082_688,
            "6000.5.8f1",
            TimeSpan.FromMilliseconds(240));

        Assert.Equal(DownloadPreflightStatus.Passed, result.Status);
        Assert.True(result.IsSuccess);
        Assert.Equal("国际下载源可用", result.Summary);
        Assert.Contains("6000.5.8f1", result.Detail);
    }

    /// <summary>Keeps small size differences in Unity's metadata as diagnostics instead of false failures.</summary>
    [Fact]
    public void EvaluateResponse_ContentLengthMismatch_ReturnsPassedWithDiagnostic()
    {
        var result = UnityDownloadPreflightService.EvaluateResponse(
            InstallerUri,
            HttpStatusCode.OK,
            null,
            100,
            99,
            "6000.5.8f1",
            TimeSpan.FromMilliseconds(240),
            "application/octet-stream");

        Assert.Equal(DownloadPreflightStatus.Passed, result.Status);
        Assert.True(result.IsSuccess);
        Assert.Contains("相差 1 字节", result.Detail);
    }

    /// <summary>Rejects a captive portal or proxy page masquerading as a successful installer response.</summary>
    [Fact]
    public void EvaluateResponse_HtmlSuccessResponse_ReturnsUnexpectedResponse()
    {
        var result = UnityDownloadPreflightService.EvaluateResponse(
            InstallerUri,
            HttpStatusCode.OK,
            null,
            1024,
            null,
            "6000.5.8f1",
            TimeSpan.FromMilliseconds(240),
            "text/html");

        Assert.Equal(DownloadPreflightStatus.UnexpectedResponse, result.Status);
        Assert.Contains("text/html", result.Detail);
    }

    /// <summary>Preserves an HTTP status such as 404 so the user can distinguish it from a proxy failure.</summary>
    [Fact]
    public void EvaluateResponse_NotFound_ReturnsHttpError()
    {
        var result = UnityDownloadPreflightService.EvaluateResponse(
            InstallerUri,
            HttpStatusCode.NotFound,
            null,
            null,
            null,
            "6000.5.8f1",
            TimeSpan.FromMilliseconds(80));

        Assert.Equal(DownloadPreflightStatus.HttpError, result.Status);
        Assert.Equal("下载源返回 HTTP 404", result.Summary);
    }

    /// <summary>Classifies a proxy authentication challenge separately from an upstream HTTP failure.</summary>
    [Fact]
    public void EvaluateResponse_ProxyAuthenticationRequired_ReturnsProxyStatus()
    {
        var result = UnityDownloadPreflightService.EvaluateResponse(
            InstallerUri,
            HttpStatusCode.ProxyAuthenticationRequired,
            null,
            null,
            null,
            "6000.5.8f1",
            TimeSpan.FromMilliseconds(80));

        Assert.Equal(DownloadPreflightStatus.ProxyAuthenticationRequired, result.Status);
        Assert.Contains("代理", result.Guidance);
    }

    /// <summary>Extracts the first official editor version, URL, and trusted size from the release feed.</summary>
    [Fact]
    public void TryReadCurrentRelease_ValidFeed_ReturnsFirstOfficialRelease()
    {
        using var document = JsonDocument.Parse(
            """
            {
              "official": [
                {
                  "version": "6000.5.8f1",
                  "downloadUrl": "https://download.unity3d.com/download_unity/current/UnitySetup64.exe",
                  "downloadSize": 4063082688
                },
                {
                  "version": "6000.4.0f1",
                  "downloadUrl": "https://download.unity3d.com/download_unity/older/UnitySetup64.exe",
                  "downloadSize": 3000000000
                }
              ]
            }
            """);

        var parsed = UnityDownloadPreflightService.TryReadCurrentRelease(
            document,
            out var downloadUri,
            out var downloadSize,
            out var version);

        Assert.True(parsed);
        Assert.Equal("6000.5.8f1", version);
        Assert.Equal(4_063_082_688, downloadSize);
        Assert.Equal(
            "https://download.unity3d.com/download_unity/current/UnitySetup64.exe",
            downloadUri.AbsoluteUri);
    }

    /// <summary>Rejects release entries that would turn the preflight into an arbitrary URL request.</summary>
    [Theory]
    [InlineData("""{"official":[]}""")]
    [InlineData("""{"official":[{"downloadUrl":"http://download.unity3d.com/installer.exe"}]}""")]
    [InlineData("""{"official":[{"downloadUrl":"https://example.com/installer.exe"}]}""")]
    [InlineData("""{"official":[{"downloadUrl":"not-a-url"}]}""")]
    [InlineData("""{"releases":[]}""")]
    public void TryReadCurrentRelease_InvalidFeed_ReturnsFalse(string json)
    {
        using var document = JsonDocument.Parse(json);

        var parsed = UnityDownloadPreflightService.TryReadCurrentRelease(
            document,
            out _,
            out _,
            out _);

        Assert.False(parsed);
    }

    /// <summary>Recognizes only Unity China itself and its subdomains.</summary>
    [Theory]
    [InlineData("unitychina.cn", true)]
    [InlineData("download.unitychina.cn", true)]
    [InlineData("DOWNLOAD.UNITYCHINA.CN", true)]
    [InlineData("download.unity3d.com", false)]
    [InlineData("evilunitychina.cn", false)]
    [InlineData("unitychina.cn.example.com", false)]
    [InlineData("download.unitychina.cn.example.com", false)]
    public void IsChinaMirrorHost_ReturnsExpectedResult(string host, bool expected)
    {
        Assert.Equal(expected, UnityDownloadPreflightService.IsChinaMirrorHost(host));
    }

    /// <summary>Keeps proxy user information out of the WebProxy address while retaining credentials.</summary>
    [Fact]
    public void CreateProxy_WithCredentials_KeepsUserInfoOutOfAddress()
    {
        var proxyUri = new UriBuilder("http", "127.0.0.1", 7890)
        {
            UserName = "proxy-user",
            Password = "proxy-pass"
        }.Uri;

        var proxy = UnityDownloadPreflightService.CreateProxy(proxyUri);

        Assert.NotNull(proxy.Address);
        Assert.DoesNotContain("proxy-user", proxy.Address.OriginalString);
        Assert.DoesNotContain("proxy-pass", proxy.Address.OriginalString);
        var credential = proxy.Credentials!.GetCredential(
            new Uri("https://download.unity3d.com"),
            "Basic");
        Assert.NotNull(credential);
        Assert.Equal("proxy-user", credential.UserName);
        Assert.Equal("proxy-pass", credential.Password);
    }
}
