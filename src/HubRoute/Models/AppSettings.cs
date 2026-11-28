namespace HubRoute.Models;

/// <summary>Persisted user preferences that survive application restarts.</summary>
public sealed class AppSettings
{
    /// <summary>Gets or sets the saved theme variant name, or null while following the operating system.</summary>
    public string? ThemeVariant { get; set; }

    /// <summary>Gets or sets the saved proxy mode: Auto, Manual, or Direct.</summary>
    public string ProxyMode { get; set; } = "Auto";

    /// <summary>Gets or sets the credential-free manual proxy address.</summary>
    public string? ManualProxyAddress { get; set; }

    /// <summary>Gets or sets whether HubRoute closes after Unity Hub starts successfully.</summary>
    public bool ExitAfterLaunch { get; set; } = true;

    /// <summary>Gets or sets the last valid Unity Hub executable path.</summary>
    public string? HubPath { get; set; }
}
