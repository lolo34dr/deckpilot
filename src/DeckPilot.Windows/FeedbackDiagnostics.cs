using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DeckPilot.Windows;

internal static class FeedbackDiagnostics
{
    internal const int MaxReportLength = 8000;
    private static readonly object Sync = new();
    private static readonly Queue<string> RecentErrors = new();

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

    internal static void RecordError(string message)
    {
        string entry = $"{DateTimeOffset.UtcNow:u} {Tail(RemoveProfilePath(message), 220)}";
        lock (Sync)
        {
            if (RecentErrors.Count == 10)
                RecentErrors.Dequeue();
            RecentErrors.Enqueue(entry);
        }
    }

    internal static string CreateReport()
    {
        string[] errors;
        lock (Sync)
            errors = RecentErrors.ToArray();

        var report = new StringBuilder()
            .AppendLine($"{BetaEnvironment.DisplayName} {UpdateService.DisplayVersion}")
            .AppendLine($"Windows {Environment.OSVersion.Version} ({System.Runtime.InteropServices.RuntimeInformation.OSArchitecture})")
            .AppendLine($"Rapport généré le {DateTimeOffset.UtcNow:u}")
            .AppendLine()
            .AppendLine("Erreurs signalées depuis le lancement")
            .AppendLine(errors.Length == 0 ? "(aucune)" : string.Join(Environment.NewLine, errors));

        AppendLog(report, "Dernière erreur de démarrage", Path.Combine(BetaEnvironment.LocalData, "startup-error.log"));
        AppendLog(report, "Dernier téléversement du firmware", Path.Combine(BetaEnvironment.LocalData, "Firmware", "last-flash.log"));

        string result = report.ToString().TrimEnd();
        return result.Length <= MaxReportLength ? result : result[..MaxReportLength];
    }

    private static void AppendLog(StringBuilder report, string title, string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            const int maxBytes = 2300;
            stream.Seek(Math.Max(0, stream.Length - maxBytes), SeekOrigin.Begin);
            using var text = new StreamReader(stream);
            var excerpt = new char[maxBytes];
            int length = text.ReadBlock(excerpt, 0, excerpt.Length);
            if (length > 0)
                report.AppendLine().AppendLine($"{title} ({File.GetLastWriteTimeUtc(path):u})")
                    .AppendLine(RemoveProfilePath(new string(excerpt, 0, length)));
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report.AppendLine().AppendLine($"{title} : journal inaccessible.");
        }
    }

    private static string RemoveProfilePath(string value)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return profile.Length == 0 ? value : value.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    private static string Tail(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[^maxLength..];
}
