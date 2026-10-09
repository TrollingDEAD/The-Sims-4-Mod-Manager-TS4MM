using Sims4ModManager.Core.Dbpf;
using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.Core;

/// <summary>Thrown when a file operation reported success but the filesystem does not show the expected result.</summary>
public sealed class FileVerificationException : IOException
{
    public FileVerificationException(string message) : base(message) { }
}

/// <summary>
/// Verify-after-write: re-checks the filesystem after a move/copy/write so silent failures (locked file,
/// disk full, antivirus quarantine) are caught instead of reported as success. Only stat calls and package
/// header/index reads - never a full hash. Every Check* returns null when fine, otherwise a user-readable error.
/// </summary>
public static class FileOperationVerifier
{
    /// <summary>After a move: the target exists with the expected size and the source is gone.</summary>
    public static string? CheckMoved(string source, string target, long expectedLength)
    {
        string name = Path.GetFileName(target);
        if (!File.Exists(target))
            return L.F("Verification failed: {0} is missing after the move.", name);
        long length = new FileInfo(target).Length;
        if (length != expectedLength)
            return L.F("Verification failed: {0} has {1} bytes instead of {2}.", name, length, expectedLength);
        if (File.Exists(source))
            return L.F("Verification failed: {0} is still at its old location.", Path.GetFileName(source));
        return null;
    }

    /// <summary>
    /// After writing/copying a file: it exists and matches <paramref name="expectedLength"/> (if given); with <paramref name="parsePackage"/> a package's header and index are re-read as well.
    /// </summary>
    public static string? CheckWritten(string path, long? expectedLength = null, bool parsePackage = false, string? displayName = null)
    {
        string name = displayName ?? Path.GetFileName(path);
        if (!File.Exists(path))
            return L.F("Verification failed: {0} was not written.", name);
        long length = new FileInfo(path).Length;
        if (expectedLength is { } expected && length != expected)
            return L.F("Verification failed: {0} has {1} bytes instead of {2}.", name, length, expected);
        return parsePackage ? CheckPackage(path, name) : null;
    }

    /// <summary>The file starts with a valid DBPF header and its resource index can be read.</summary>
    public static string? CheckPackage(string path, string? displayName = null) =>
        DbpfReader.TryReadIndex(path) is null
            ? L.F("Verification failed: {0} is not a readable package after writing.", displayName ?? Path.GetFileName(path))
            : null;

    /// <summary>After removing/moving away a file: nothing is left at <paramref name="path"/>.</summary>
    public static string? CheckRemoved(string path) =>
        File.Exists(path) ? L.F("Verification failed: {0} is still there.", Path.GetFileName(path)) : null;

    /// <summary>True for files whose content the app writes itself and can re-parse (.package, also when disabled).</summary>
    public static bool IsPackage(string path) =>
        ModFileNaming.ClassifyKind(path) == Models.ModFileKind.Package;

    public static void ThrowIfFailed(string? error)
    {
        if (error is not null)
            throw new FileVerificationException(error);
    }
}
