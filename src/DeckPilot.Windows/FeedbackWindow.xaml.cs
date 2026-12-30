using System;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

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
    private byte[]? screenshotJpeg;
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
            DiagnosticsText.Text = FeedbackDiagnostics.CreateReport((Owner as MainWindow)?.CreateFeedbackSnapshot());
            reportPrepared = true;
        }

        DiagnosticsPreview.Visibility = Visibility.Visible;
    }

    private void HideDiagnostics(object sender, RoutedEventArgs e)
    {
        DiagnosticsPreview.Visibility = Visibility.Collapsed;
    }

    private void CaptureScreenshot(object sender, RoutedEventArgs e)
    {
        if (Owner?.Content is not FrameworkElement content || content.ActualWidth < 1 || content.ActualHeight < 1)
        {
            ScreenshotStatus.Text = "La fenêtre DeckPilot est indisponible.";
            return;
        }

        try
        {
            double scale = Math.Min(1, Math.Min(1280 / content.ActualWidth, 900 / content.ActualHeight));
            int width = Math.Max(1, (int)Math.Round(content.ActualWidth * scale));
            int height = Math.Max(1, (int)Math.Round(content.ActualHeight * scale));
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
                context.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, width, height));

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);

            using var stream = new MemoryStream();
            var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(stream);
            if (stream.Length > 512 * 1024)
            {
                ScreenshotStatus.Text = "La nouvelle capture dépasse 512 Kio. Réduisez la fenêtre et réessayez.";
                return;
            }

            stream.Position = 0;
            ScreenshotPreview.Source = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            screenshotJpeg = stream.ToArray();
            ScreenshotPreview.Visibility = Visibility.Visible;
            RemoveScreenshotButton.Visibility = Visibility.Visible;
            ScreenshotStatus.Text = "Cet aperçu sera joint au retour.";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException)
        {
            ScreenshotStatus.Text = "Impossible de capturer la fenêtre DeckPilot.";
        }
    }

    private void RemoveScreenshot(object sender, RoutedEventArgs e)
    {
        screenshotJpeg = null;
        ScreenshotPreview.Source = null;
        ScreenshotPreview.Visibility = Visibility.Collapsed;
        RemoveScreenshotButton.Visibility = Visibility.Collapsed;
        ScreenshotStatus.Text = "Capture retirée.";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (sending)
            e.Cancel = true;
    }

    private string ComposeDescription(string description)
    {
        if (FeedbackType.SelectedIndex != 0)
            return description;

        string expected = ExpectedResult.Text.Trim();
        if (expected.Length > 0)
            description += $"\n\nRésultat attendu : {expected}";
        if (ReproductionFrequency.SelectedIndex > 0 && ReproductionFrequency.SelectedItem is ComboBoxItem frequency)
            description += $"\n\nFréquence : {frequency.Content}";
        return description;
    }

    private void CopyFeedback(object sender, RoutedEventArgs e)
    {
        string type = ((ComboBoxItem)FeedbackType.SelectedItem).Content.ToString()!;
        string text = $"{type}\n{FeedbackTitle.Text.Trim()}\n\n{ComposeDescription(FeedbackDescription.Text.Trim())}";
        if (installationId.HasValue)
            text += $"\n\nInstallation : {installationId:D}";
        if (IncludeDiagnostics.IsChecked == true && !string.IsNullOrWhiteSpace(DiagnosticsText.Text))
            text += $"\n\nDiagnostic\n{DiagnosticsText.Text.Trim()}";

        try
        {
            Clipboard.SetText(text);
            if (!sending)
                StatusText.Text = "Texte du retour copié.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            if (!sending)
                StatusText.Text = "Le presse-papiers est indisponible. Réessayez.";
        }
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

        description = ComposeDescription(description);
        if (description.Length > 1700)
        {
            StatusText.Text = "La description, le résultat attendu et la fréquence doivent tenir en 1 700 caractères.";
            FeedbackDescription.Focus();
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
            // The separate route prevents an older relay from silently dropping the attachment.
            var destination = screenshotJpeg == null ? endpoint : new UriBuilder(endpoint)
            {
                Path = endpoint.AbsolutePath.TrimEnd('/') + "/screenshot"
            }.Uri;
            using var response = await Client.PostAsJsonAsync(destination,
                new { type, title, description, installationId, diagnostics, screenshotJpeg });
            sent = response.StatusCode == HttpStatusCode.NoContent;
            StatusText.Text = response.StatusCode switch
            {
                HttpStatusCode.NoContent => "Merci, votre retour a été envoyé.",
                HttpStatusCode.TooManyRequests => RateLimitMessage(response),
                HttpStatusCode.NotFound when screenshotJpeg != null =>
                    "Le relais ne prend pas encore en charge les captures. Retirez la capture pour envoyer le texte.",
                HttpStatusCode.RequestEntityTooLarge => "Le retour dépasse la taille maximale. Retirez la capture ou raccourcissez le rapport.",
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
