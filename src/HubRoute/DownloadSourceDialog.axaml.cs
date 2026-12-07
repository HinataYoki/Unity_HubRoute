using Avalonia.Controls;
using Avalonia.Interactivity;
using HubRoute.Models;

namespace HubRoute;

/// <summary>Explains a failed Unity download-source preflight before Hub launches.</summary>
public partial class DownloadSourceDialog : Window
{
    /// <summary>Initializes the dialog for the Avalonia runtime loader and design tools.</summary>
    public DownloadSourceDialog()
    {
        InitializeComponent();
    }

    /// <summary>Initializes the dialog with the classified preflight result.</summary>
    public DownloadSourceDialog(DownloadPreflightResult result) : this()
    {
        StatusText.Text = result.Summary;
        DetailText.Text = result.Detail;
        GuidanceText.Text = result.Guidance;
    }

    /// <summary>Moves keyboard focus to the safe cancellation action when the dialog opens.</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        CancelButton.Focus();
    }

    /// <summary>Closes the dialog without launching Unity Hub.</summary>
    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }

    /// <summary>Confirms that Unity Hub should launch despite the failed preflight.</summary>
    private void OnContinueClick(object? sender, RoutedEventArgs e)
    {
        Close(true);
    }
}
