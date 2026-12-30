using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text;

namespace DeckPilot.Windows;

internal static class FeedbackDiagnostics
{
    internal const int MaxReportLength = 8000;
    private static readonly object Sync = new();
    private static readonly Queue<string> RecentEvents = new();
    private static readonly Regex WebhookUrl = new(
        @"https?://(?:(?:canary|ptb)\.)?discord(?:app)?\.com/api/(?:v\d+/)?webhooks/\d+/[^\s""<>]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Shared by the stable and beta builds, local to this Windows profile.
    private static string IdentityPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DeckPilot", "installation-id.txt");

    internal static Guid? GetInstallationId()
    {
        try
        {
            string path = IdentityPath;
            if (File.Exists(path) && Guid.TryParse(File.ReadAllText(path), out var existing) && existing != Guid.Empty)
                return existing;

            string directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var id = Guid.NewGuid();
            string temporary = Path.Combine(directory, $"installation-id-{id:N}.tmp");
            try
            {
                File.WriteAllText(temporary, id.ToString("D"));
                try { File.Move(temporary, path); }
                catch (IOException) when (File.Exists(path))
                {
                    if (Guid.TryParse(File.ReadAllText(path), out existing) && existing != Guid.Empty)
                        return existing;

                    File.Move(temporary, path, overwrite: true);
                }
                return id;
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static void RecordError(string message) => RecordEvent("Erreur", message);

    internal static void RecordEvent(string category, string message)
    {
        string entry = $"{DateTimeOffset.UtcNow:u} [{category}] {Tail(Redact(message), 140)}";
        lock (Sync)
        {
            if (RecentEvents.Count == 20)
                RecentEvents.Dequeue();
            RecentEvents.Enqueue(entry);
        }
    }

    internal static string CreateReport(string? applicationState)
    {
        string[] events;
        lock (Sync)
            events = RecentEvents.ToArray();

        var report = new StringBuilder()
            .AppendLine($"{BetaEnvironment.DisplayName} {UpdateService.DisplayVersion}")
            .AppendLine($"Windows {Environment.OSVersion.Version} ({RuntimeInformation.OSArchitecture})")
            .AppendLine($"Runtime : {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})")
            .AppendLine($"Rapport généré le {DateTimeOffset.UtcNow:u}");

        if (applicationState != null)
            report.AppendLine().AppendLine("État au moment du rapport").AppendLine(applicationState);

        report.AppendLine()
            .AppendLine("Événements récents de cette session")
            .AppendLine(events.Length == 0 ? "(aucun)" : string.Join(Environment.NewLine, events));

        AppendLog(report, "Dernière erreur de démarrage", Path.Combine(BetaEnvironment.LocalData, "startup-error.log"));
        AppendLog(report, "Dernier téléversement du firmware", Path.Combine(BetaEnvironment.LocalData, "Firmware", "last-flash.log"));

        string result = report.ToString().TrimEnd();
        const string omitted = "\n[rapport tronqué]";
        return result.Length <= MaxReportLength ? result : result[..(MaxReportLength - omitted.Length)] + omitted;
    }

    private static void AppendLog(StringBuilder report, string title, string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            const int maxBytes = 1800;
            bool truncated = stream.Length > maxBytes;
            stream.Seek(Math.Max(0, stream.Length - maxBytes), SeekOrigin.Begin);
            using var text = new StreamReader(stream);
            var excerpt = new char[maxBytes];
            int length = text.ReadBlock(excerpt, 0, excerpt.Length);
            if (length > 0)
                report.AppendLine().AppendLine($"{title} ({File.GetLastWriteTimeUtc(path):u})")
                    .AppendLine((truncated ? "[fin du journal] " : "") + Redact(new string(excerpt, 0, length)));
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.AppendLine().AppendLine($"{title} : journal inaccessible.");
        }
    }

    private static string Redact(string value)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string redacted = WebhookUrl.Replace(value, "[webhook masqué]");
        return profile.Length == 0 ? redacted : redacted.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    private static string Tail(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[^maxLength..];
}
