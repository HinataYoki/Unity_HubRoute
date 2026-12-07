namespace HubRoute.Models;

/// <summary>Classifies the result of checking Unity's international download source.</summary>
public enum DownloadPreflightStatus
{
    Passed,
    Redirect,
    ChinaMirrorRedirect,
    UnexpectedRedirect,
    HttpError,
    ProxyAuthenticationRequired,
    NetworkError,
    UnexpectedResponse
}

/// <summary>Describes one download-source check without exposing proxy credentials.</summary>
public sealed record DownloadPreflightResult(
    DownloadPreflightStatus Status,
    Uri RequestUri,
    int? StatusCode,
    Uri? RedirectUri,
    string? UnityVersion,
    TimeSpan Elapsed,
    string? ErrorDetail = null)
{
    /// <summary>Gets whether Unity's international CDN returned a usable installer response.</summary>
    public bool IsSuccess => Status == DownloadPreflightStatus.Passed;

    /// <summary>Gets a concise status suitable for the main window and launch warning.</summary>
    public string Summary => Status switch
    {
        DownloadPreflightStatus.Passed => "国际下载源可用",
        DownloadPreflightStatus.Redirect => "下载源正在重定向",
        DownloadPreflightStatus.ChinaMirrorRedirect => "请求被分流到中国镜像",
        DownloadPreflightStatus.UnexpectedRedirect => "下载被重定向到未知主机",
        DownloadPreflightStatus.HttpError when StatusCode is not null => $"下载源返回 HTTP {StatusCode}",
        DownloadPreflightStatus.HttpError => "下载源返回错误",
        DownloadPreflightStatus.ProxyAuthenticationRequired => "代理要求认证",
        DownloadPreflightStatus.NetworkError => "无法连接下载源",
        DownloadPreflightStatus.UnexpectedResponse => "下载源响应异常",
        _ => "下载源预检未通过"
    };

    /// <summary>Gets diagnostic detail while keeping the status readable in the narrow UI.</summary>
    public string Detail => Status switch
    {
        DownloadPreflightStatus.Passed =>
            $"{UnityVersion ?? "Unity"} · HTTP {StatusCode} · {Elapsed.TotalMilliseconds:0} ms"
            + (string.IsNullOrWhiteSpace(ErrorDetail) ? string.Empty : $" · {ErrorDetail}"),
        DownloadPreflightStatus.Redirect =>
            $"HTTP {StatusCode} → {RedirectUri?.Host ?? "未知地址"}",
        DownloadPreflightStatus.ChinaMirrorRedirect =>
            $"HTTP {StatusCode} → {RedirectUri?.Host ?? "download.unitychina.cn"}",
        DownloadPreflightStatus.UnexpectedRedirect =>
            RedirectUri is null
                ? "重定向响应缺少有效的 HTTPS 目标"
                : $"HTTP {StatusCode} → {RedirectUri.Host}",
        DownloadPreflightStatus.HttpError =>
            $"{RequestUri.Host} · HTTP {StatusCode}",
        DownloadPreflightStatus.ProxyAuthenticationRequired =>
            "当前代理拒绝请求或需要重新认证",
        DownloadPreflightStatus.NetworkError =>
            ErrorDetail ?? "网络请求未完成",
        DownloadPreflightStatus.UnexpectedResponse =>
            ErrorDetail ?? "返回内容与 Unity 发布源不匹配",
        _ => RequestUri.Host
    };

    /// <summary>Gets the next action that best matches the observed failure.</summary>
    public string Guidance => Status switch
    {
        DownloadPreflightStatus.Passed =>
            "当前连接可以访问 Unity 国际下载 CDN。",
        DownloadPreflightStatus.ChinaMirrorRedirect =>
            "当前代理出口被 Unity 识别为中国镜像。请更换为美国、日本或新加坡等 IP，并确认未命中 DIRECT 规则后再次测试。",
        DownloadPreflightStatus.UnexpectedRedirect =>
            "请检查代理规则，或更换其他出口 IP，确保下载仍指向 Unity 官方国际域名后再次测试。",
        DownloadPreflightStatus.HttpError =>
            "当前节点或 Unity 发布源返回异常；请更换其他代理 IP 后再次测试连接。",
        DownloadPreflightStatus.ProxyAuthenticationRequired =>
            "请更新代理认证信息，或更换其他代理 IP 后再次测试连接。",
        DownloadPreflightStatus.NetworkError =>
            "请检查 TLS、DNS 和节点状态，并更换其他代理 IP 后再次测试连接。",
        DownloadPreflightStatus.UnexpectedResponse =>
            "返回内容不像 Unity 官方安装包；请更换其他代理 IP 后再次测试连接。",
        _ => "请更换代理 IP 后再次测试连接。"
    };
}
