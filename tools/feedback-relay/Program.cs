using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

const int maxDiagnosticsLength = 8000;
var builder = WebApplication.CreateBuilder(args);
var webhookSetting = builder.Configuration["DECKPILOT_DISCORD_WEBHOOK"];
if (!Uri.TryCreate(webhookSetting, UriKind.Absolute, out var webhook)
    || webhook.Scheme != Uri.UriSchemeHttps
    || !webhook.Host.Equals("discord.com", StringComparison.OrdinalIgnoreCase)
    || !webhook.IsDefaultPort || webhook.UserInfo.Length != 0
    || !Regex.IsMatch(webhook.AbsolutePath, @"\A/api/webhooks/[0-9]+/[A-Za-z0-9_-]+\z", RegexOptions.CultureInvariant))
{
    throw new InvalidOperationException("Configurez DECKPILOT_DISCORD_WEBHOOK avec une URL de webhook Discord.");
}

var query = QueryHelpers.ParseQuery(webhook.Query);
string threadId = query["thread_id"].ToString();
var destination = new UriBuilder(webhook)
{
    Query = ulong.TryParse(threadId, NumberStyles.None, CultureInfo.InvariantCulture, out _)
        ? $"wait=true&thread_id={threadId}"
        : "wait=true",
    Fragment = ""
}.Uri;

// JSON escapes can use six bytes per UTF-16 code unit.
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 64 * 1024);
builder.Services.AddSingleton(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
{
    Timeout = TimeSpan.FromSeconds(12)
});
builder.Services.AddSingleton(PartitionedRateLimiter.Create<Guid, Guid>(id =>
    RateLimitPartition.GetFixedWindowLimiter(id, _ => Limit(4, TimeSpan.FromMinutes(10)))));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, _) =>
    {
        SetRetryAfter(context.HttpContext.Response, context.Lease);
        return ValueTask.CompletedTask;
    };
    options.AddPolicy("feedback", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => Limit(20, TimeSpan.FromMinutes(1))));
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>() == null
            ? RateLimitPartition.GetNoLimiter("unlimited")
            : RateLimitPartition.GetFixedWindowLimiter("feedback", _ => Limit(60, TimeSpan.FromMinutes(1))));
});

var app = builder.Build();
app.UseRateLimiter();
app.MapGet("/health", () => Results.NoContent());
app.MapPost("/feedback", async (Feedback feedback, HttpContext context, HttpClient discord,
    PartitionedRateLimiter<Guid> installations, CancellationToken cancellationToken) =>
{
    var category = feedback.Type switch
    {
        "bug" => "Bug",
        "feature" => "Demande de fonctionnalité",
        _ => null
    };
    var title = feedback.Title?.Trim();
    var description = feedback.Description?.Trim();
    if (category is null || feedback.InstallationId is not Guid installationId || installationId == Guid.Empty
        || title is not { Length: > 0 and <= 120 } || description is not { Length: > 0 and <= 1700 }
        || feedback.Diagnostics?.Length > maxDiagnosticsLength)
    {
        return Results.BadRequest();
    }

    using var lease = installations.AttemptAcquire(installationId);
    if (!lease.IsAcquired)
    {
        SetRetryAfter(context.Response, lease);
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }

    var report = string.IsNullOrWhiteSpace(feedback.Diagnostics) ? null : feedback.Diagnostics;
    var message = new
    {
        allowed_mentions = new { parse = Array.Empty<string>() },
        embeds = new[]
        {
            new
            {
                title,
                description,
                color = feedback.Type == "bug" ? 0xD97757 : 0x9B8CFF,
                fields = new[]
                {
                    new { name = "Type", value = category, inline = true },
                    new { name = "Installation", value = installationId.ToString("D"), inline = false }
                },
                timestamp = DateTimeOffset.UtcNow
            }
        },
        attachments = report == null ? Array.Empty<object>() : new object[]
        {
            new { id = 0, filename = "deckpilot-diagnostic.txt", description = "Rapport de diagnostic DeckPilot" }
        }
    };

    using HttpContent payload = report == null
        ? JsonContent.Create(message)
        : CreateMultipart(JsonContent.Create(message), report);

    try
    {
        await payload.LoadIntoBufferAsync(64 * 1024);
        using var response = await discord.PostAsync(destination, payload, cancellationToken);
        if (response.IsSuccessStatusCode)
            return Results.NoContent();

        app.Logger.LogWarning("Discord a refusé un retour (HTTP {StatusCode}).", (int)response.StatusCode);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            if (response.Headers.RetryAfter is { } retryAfter)
                context.Response.Headers.RetryAfter = retryAfter.ToString();
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }
    }
    catch (HttpRequestException ex)
    {
        app.Logger.LogWarning("Échec de la connexion à Discord ({Error}).", ex.HttpRequestError);
        return Results.StatusCode(StatusCodes.Status502BadGateway);
    }
    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
        app.Logger.LogWarning("Discord n’a pas répondu dans le délai imparti.");
        return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
    }

    return Results.StatusCode(StatusCodes.Status502BadGateway);
}).RequireRateLimiting("feedback");

app.Run();

static FixedWindowRateLimiterOptions Limit(int count, TimeSpan window) =>
    new() { PermitLimit = count, Window = window };

static void SetRetryAfter(HttpResponse response, RateLimitLease lease)
{
    if (lease.TryGetMetadata(MetadataName.RetryAfter, out var delay))
        response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(delay.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
}

static MultipartFormDataContent CreateMultipart(HttpContent json, string report)
{
    var form = new MultipartFormDataContent();
    form.Add(json, "payload_json");
    form.Add(new StringContent(report, Encoding.UTF8, "text/plain"), "files[0]", "deckpilot-diagnostic.txt");
    return form;
}

record Feedback(string? Type, string? Title, string? Description, Guid? InstallationId, string? Diagnostics);
