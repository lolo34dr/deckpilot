using System;
using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace DeckPilot.Windows;

public partial class FeedbackWindow : Window
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private const string DefaultFeedbackEndpoint = "https://deckpilot-feedback.louis-marley-nono.workers.dev/feedback";
    private readonly Uri? endpoint;
    private readonly Guid? installationId;
    private bool reportPrepared;
    private bool sending;
    private bool sent;

    public FeedbackWindow()
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        installationId = FeedbackDiagnostics.GetInstallationId();
        InstallationLabel.Text = installationId?.ToString("D") ?? "indisponible";

        string configuredEndpoint = Environment.GetEnvironmentVariable("DECKPILOT_FEEDBACK_URL")
            ?? DefaultFeedbackEndpoint;
        if (Uri.TryCreate(configuredEndpoint, UriKind.Absolute, out var url)
            && (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)))
        {
            endpoint = url;
        }

        SendButton.IsEnabled = endpoint != null && installationId != null;
        if (endpoint == null)
            StatusText.Text = "L’adresse du service de retours n’est pas valide.";
        else if (installationId == null)
            StatusText.Text = "L’identifiant d’installation n’a pas pu être enregistré.";
    }

    private void ShowDiagnostics(object sender, RoutedEventArgs e)
    {
        if (!reportPrepared)
        {
            DiagnosticsText.Text = FeedbackDiagnostics.CreateReport();
            reportPrepared = true;
        }

        DiagnosticsPreview.Visibility = Visibility.Visible;
    }

    private void HideDiagnostics(object sender, RoutedEventArgs e)
    {
        DiagnosticsPreview.Visibility = Visibility.Collapsed;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (sending)
            e.Cancel = true;
    }

    private async void SendClick(object sender, RoutedEventArgs e)
    {
        if (endpoint == null || installationId == null || sending || sent)
            return;

        var title = FeedbackTitle.Text.Trim();
        var description = FeedbackDescription.Text.Trim();
        if (title.Length == 0 || description.Length == 0)
        {
            StatusText.Text = "Renseignez le titre et la description.";
            (title.Length == 0 ? FeedbackTitle : FeedbackDescription).Focus();
            return;
        }

        string type = (string)((ComboBoxItem)FeedbackType.SelectedItem).Tag;
        string? diagnostics = IncludeDiagnostics.IsChecked == true ? DiagnosticsText.Text.Trim() : null;
        if (diagnostics?.Length > FeedbackDiagnostics.MaxReportLength)
        {
            StatusText.Text = "Le rapport dépasse la taille maximale. Raccourcissez-le avant de l’envoyer.";
            return;
        }

        sending = true;
        SetFormEnabled(false);
        CloseButton.IsEnabled = false;
        SendProgress.Visibility = Visibility.Visible;
        StatusText.Text = "Envoi en cours…";

        try
        {
            using var response = await Client.PostAsJsonAsync(endpoint, new { type, title, description, installationId, diagnostics });
            sent = response.StatusCode == HttpStatusCode.NoContent;
            StatusText.Text = response.StatusCode switch
            {
                HttpStatusCode.NoContent => "Merci, votre retour a été envoyé.",
                HttpStatusCode.TooManyRequests => RateLimitMessage(response),
                HttpStatusCode.BadRequest => "Le relais a refusé le formulaire. Vérifiez le contenu avant de réessayer.",
                HttpStatusCode.BadGateway => "Le relais n’a pas pu transmettre le retour à Discord.",
                HttpStatusCode.GatewayTimeout => "Discord n’a pas confirmé l’envoi à temps.",
                _ => "Le retour n’a pas pu être envoyé. Réessayez dans un instant."
            };
        }
        catch (HttpRequestException)
        {
            StatusText.Text = "Impossible de joindre le service de retours. Vérifiez votre connexion.";
        }
        catch (TaskCanceledException)
        {
            StatusText.Text = "Le service n’a pas confirmé l’envoi à temps.";
        }
        finally
        {
            sending = false;
            SendProgress.Visibility = Visibility.Collapsed;
            CloseButton.IsEnabled = true;
            if (!sent)
                SetFormEnabled(true);
        }
    }

    private static string RateLimitMessage(HttpResponseMessage response)
    {
        var delay = response.Headers.RetryAfter?.Delta;
        return delay is { TotalSeconds: > 0 }
            ? $"Trop de retours ont été envoyés. Réessayez dans {Math.Ceiling(delay.Value.TotalSeconds)} s."
            : "Trop de retours ont été envoyés. Réessayez dans quelques minutes.";
    }

    private void SetFormEnabled(bool enabled)
    {
        FormFields.IsEnabled = enabled;
        SendButton.IsEnabled = enabled;
    }
}
