using System.IO.Compression;
using Sims4ModManager.Core.Localization;
using Sims4ModManager.Core.Saves;

namespace Sims4ModManager.Core.Backup;

/// <summary>Outcome of a backup check. <see cref="Error"/> is a user-readable message when <see cref="Ok"/> is false.</summary>
public sealed record BackupVerifyResult(bool Ok, string? Error, int EntriesChecked)
{
    public static BackupVerifyResult Success(int checkedEntries) => new(true, null, checkedEntries);
    public static BackupVerifyResult Failure(string error, int checkedEntries = 0) => new(false, error, checkedEntries);
}

/// <summary>
/// Backup integrity check: a backup nobody ever read back is only a hope. Reads backups through to the end so a
/// truncated, damaged or quarantined backup is found while the original data still exists.
/// </summary>
public static class BackupVerifier
{
    /// <summary>Archives with more entries than this are sampled (first, last and evenly spaced ones) instead of read completely.</summary>
    public const int MaxFullEntries = 200;

    /// <summary>Archives larger than this (uncompressed) are sampled as well.</summary>
    public const long MaxFullBytes = 512L * 1024 * 1024;

    /// <summary>How often the periodic check of the newest backup runs.</summary>
    public static readonly TimeSpan PeriodicInterval = TimeSpan.FromDays(7);

    /// <summary>
    /// Opens the ZIP, enumerates every entry and decompresses entries to the end (all of them for small archives, a sample for big
    /// ones). Corrupt compressed data and entries whose decompressed size differs from the directory are detected.
    /// </summary>
    public static BackupVerifyResult VerifyZip(string zipPath)
    {
        string name = Path.GetFileName(zipPath);
        if (!File.Exists(zipPath))
            return BackupVerifyResult.Failure(L.F("Backup {0} does not exist.", name));
        int count = 0;
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var entries = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
            long total = entries.Sum(e => e.Length);
            var toRead = entries.Count <= MaxFullEntries && total <= MaxFullBytes ? entries : Sample(entries);
            var buffer = new byte[81920];
            foreach (var entry in toRead)
            {
                long read = 0;
                using var stream = entry.Open();
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                    read += n;
                if (read != entry.Length)
                    return BackupVerifyResult.Failure(L.F("Backup {0}: {1} is damaged (size mismatch).", name, entry.FullName), count);
                count++;
            }
            return BackupVerifyResult.Success(count);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            return BackupVerifyResult.Failure(L.F("Backup {0} is not readable: {1}", name, ex.Message), count);
        }
    }

    /// <summary>Reads every file of a backup folder to the end; the folder must contain a .save file and no empty file.</summary>
    public static BackupVerifyResult VerifyFolder(string folder)
    {
        string name = Path.GetFileName(folder);
        if (!Directory.Exists(folder))
            return BackupVerifyResult.Failure(L.F("Backup {0} does not exist.", name));
        int count = 0;
        try
        {
            var files = Directory.GetFiles(folder, "Slot_*");
            if (!files.Any(f => f.EndsWith(".save", StringComparison.OrdinalIgnoreCase)))
                return BackupVerifyResult.Failure(L.F("Backup {0} contains no save file.", name));
            var buffer = new byte[81920];
            foreach (string file in files)
            {
                long expected = new FileInfo(file).Length;
                long read = 0;
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    int n;
                    while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                        read += n;
                }
                if (read != expected || expected == 0)
                    return BackupVerifyResult.Failure(L.F("Backup {0}: {1} is damaged or empty.", name, Path.GetFileName(file)), count);
                count++;
            }
            return BackupVerifyResult.Success(count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BackupVerifyResult.Failure(L.F("Backup {0} is not readable: {1}", name, ex.Message), count);
        }
    }

    /// <summary>Verifies the most recent save backup (any kind). Succeeds trivially when there is none yet.</summary>
    public static BackupVerifyResult VerifyLatest(SaveBackups backups)
    {
        var latest = backups.List().FirstOrDefault();
        return latest is null ? BackupVerifyResult.Success(0) : VerifyFolder(latest.Folder);
    }

    /// <summary>True when the periodic check is due (never ran, or the last run is older than <see cref="PeriodicInterval"/>).</summary>
    public static bool IsPeriodicCheckDue(DateTime? lastVerifiedUtc, DateTime nowUtc) =>
        lastVerifiedUtc is null || nowUtc - lastVerifiedUtc.Value >= PeriodicInterval;

    private static List<ZipArchiveEntry> Sample(List<ZipArchiveEntry> entries)
    {
        const int sample = 50;
        if (entries.Count <= sample)
            return entries;
        var result = new List<ZipArchiveEntry>(sample + 1);
        double step = (entries.Count - 1) / (double)(sample - 1);
        for (int i = 0; i < sample; i++)
            result.Add(entries[(int)Math.Round(i * step)]);
        return result.Distinct().ToList();
    }
}
