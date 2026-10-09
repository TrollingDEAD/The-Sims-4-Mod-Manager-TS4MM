using System.Text;
using Sims4ModManager.Core.Backup;
using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.Core.Health;

/// <summary>
/// Checks the Mods folder against the rules the game and the community troubleshooting guides
/// agree on: script mods at most one folder deep, packages at most five, no Sims 2/3 content,
/// no broken or half-downloaded files, a valid Resource.cfg. Clutter and broken files are moved to
/// a sibling folder "Mods (aussortiert)" instead of being deleted.
/// </summary>
public static class ModFolderHealth
{
    public const string SortedOutFolderName = "Mods (aussortiert)";
    public const int MaxScriptDepth = 1;
    public const int MaxPackageDepth = 5;
    public const int MaxPathLength = 259;

    /// <summary>The default Resource.cfg the game creates (packages up to five folders deep).</summary>
    public static readonly string[] StandardResourceCfgLines =
    {
        "Priority 500",
        "PackedFile *.package",
        "PackedFile */*.package",
        "PackedFile */*/*.package",
        "PackedFile */*/*/*.package",
        "PackedFile */*/*/*/*.package",
        "PackedFile */*/*/*/*/*.package",
    };

    private static readonly HashSet<string> ClutterExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".rtf", ".pdf", ".doc", ".docx", ".odt", ".md",
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".url", ".htm", ".html", ".lnk"
    };

    private static readonly HashSet<string> ClutterNames = new(StringComparer.OrdinalIgnoreCase) { "Thumbs.db", "desktop.ini", ".DS_Store" };

    private static readonly HashSet<string> IncompleteDownloadExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload", ".part", ".partial", ".download", ".opdownload"
    };

    private static readonly HashSet<string> OtherGameExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".sims3pack", ".sims2pack", ".s3pe", ".s2pe"
    };

    /// <summary>Other people's disable conventions ("Mod.packageOFF", "Mod.package.off" ...).</summary>
    private static readonly string[] ForeignDisabledSuffixes = { ".packageoff", ".package.off", ".package.bak", ".ts4scriptoff", ".ts4script.off" };

    public static IReadOnlyList<HealthIssue> Inspect(string modsPath)
    {
        var issues = new List<HealthIssue>();
        if (!Directory.Exists(modsPath))
            return issues;

        string sortedOut = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(modsPath).TrimEnd('\\', '/'))!, SortedOutFolderName);
        var files = SafeFiles(modsPath);

        var wrongGame = new List<string>();
        var broken = new List<string>();
        var empty = new List<string>();
        var incomplete = new List<string>();
        var scriptTooDeep = new List<string>();
        var packageTooDeep = new List<string>();
        var longPaths = new List<string>();
        var clutter = new List<string>();
        var foreignDisabled = new List<string>();
        var specialChars = new List<string>();

        foreach (string file in files)
        {
            string name = Path.GetFileName(file);
            string lower = name.ToLowerInvariant();
            string ext = Path.GetExtension(name);
            var kind = ModFileNaming.ClassifyKind(name);
            int depth = Depth(modsPath, file);

            if (file.Length > MaxPathLength)
                longPaths.Add(file);
            if (Path.GetRelativePath(modsPath, file).Any(c => c > 127))
                specialChars.Add(file);

            if (OtherGameExtensions.Contains(ext)) { wrongGame.Add(file); continue; }
            if (IncompleteDownloadExtensions.Contains(ext)) { incomplete.Add(file); continue; }
            if (ForeignDisabledSuffixes.Any(s => lower.EndsWith(s, StringComparison.Ordinal))) { foreignDisabled.Add(file); continue; }
            if (ClutterNames.Contains(name) || ClutterExtensions.Contains(ext)) { clutter.Add(file); continue; }

            if (kind == Models.ModFileKind.Other)
                continue;

            long length = SafeLength(file);
            if (length == 0) { empty.Add(file); continue; }

            if (kind == Models.ModFileKind.Package)
            {
                switch (ClassifyPackage(file))
                {
                    case PackageGame.Sims2:
                    case PackageGame.Sims3:
                        wrongGame.Add(file);
                        continue;
                    case PackageGame.NotAPackage:
                        broken.Add(file);
                        continue;
                }
                if (depth > MaxPackageDepth)
                    packageTooDeep.Add(file);
            }
            else if (kind == Models.ModFileKind.Script && depth > MaxScriptDepth)
            {
                scriptTooDeep.Add(file);
            }
        }

        if (wrongGame.Count > 0)
            issues.Add(MoveOutIssue("wrong-game", HealthSeverity.Error, L.T("Content for The Sims 2/3"),
                L.F("{0} file(s) are for The Sims 2 or 3 (different package format or .sims3pack). ", wrongGame.Count) +
                L.T("Such files often make The Sims 4 crash before the main menu."), wrongGame, modsPath, sortedOut, bulk: true));

        if (broken.Count > 0)
            issues.Add(MoveOutIssue("broken-package", HealthSeverity.Error, L.T("Damaged packages"),
                L.F("{0} file(s) end in .package but are not valid packages (damaged, wrongly renamed or incomplete).", broken.Count),
                broken, modsPath, sortedOut, bulk: true));

        if (empty.Count > 0)
            issues.Add(MoveOutIssue("empty-file", HealthSeverity.Error, L.T("Empty mod files"),
                L.F("{0} mod file(s) have 0 bytes – the download failed. Please download again.", empty.Count),
                empty, modsPath, sortedOut, bulk: true));

        if (incomplete.Count > 0)
            issues.Add(MoveOutIssue("incomplete-download", HealthSeverity.Warning, L.T("Interrupted downloads"),
                L.F("{0} incomplete download file(s) (.crdownload, .part …) are in the Mods folder. The download has to be repeated.", incomplete.Count),
                incomplete, modsPath, sortedOut, bulk: true));

        if (scriptTooDeep.Count > 0)
            issues.Add(new HealthIssue
            {
                Id = "script-too-deep",
                Category = L.T("Folder structure"),
                Severity = HealthSeverity.Error,
                Title = L.T("Script mods nested too deeply"),
                Description = L.F("{0} .ts4script file(s) are deeper than {1} subfolder in the Mods folder – ", scriptTooDeep.Count, MaxScriptDepth) +
                              L.T("the game does not load them there. They are moved to their top-level subfolder."),
                Paths = scriptTooDeep,
                FixLabel = L.T("Move up"),
                IsSafeToFixInBulk = true,
                Fix = r => MoveUp(scriptTooDeep, modsPath, MaxScriptDepth, r)
            });

        if (packageTooDeep.Count > 0)
            issues.Add(new HealthIssue
            {
                Id = "package-too-deep",
                Category = L.T("Folder structure"),
                Severity = HealthSeverity.Error,
                Title = L.T("Packages nested too deeply"),
                Description = L.F("{0} .package file(s) are deeper than {1} subfolders – the game does not load them.", packageTooDeep.Count, MaxPackageDepth),
                Paths = packageTooDeep,
                FixLabel = L.T("Move up"),
                IsSafeToFixInBulk = true,
                Fix = r => MoveUp(packageTooDeep, modsPath, MaxPackageDepth, r)
            });

        if (longPaths.Count > 0)
            issues.Add(new HealthIssue
            {
                Id = "path-too-long",
                Category = L.T("Folder structure"),
                Severity = HealthSeverity.Warning,
                Title = L.T("File paths too long"),
                Description = L.F("{0} path(s) are longer than {1} characters. Windows and the game often cannot open such files – ", longPaths.Count, MaxPathLength) +
                              L.T("Shorten folder or file names."),
                Paths = longPaths
            });

        if (foreignDisabled.Count > 0)
            issues.Add(new HealthIssue
            {
                Id = "foreign-disabled",
                Category = L.T("Files"),
                Severity = HealthSeverity.Info,
                Title = L.T("Mods disabled another way"),
                Description = L.F("{0} mod(s) were disabled by hand (e.g. “.packageOFF”). Rename to “.disabled” ", foreignDisabled.Count) +
                              L.T("so that they appear in the list here and can be enabled again with a check mark."),
                Paths = foreignDisabled,
                FixLabel = L.T("Add to list"),
                IsSafeToFixInBulk = true,
                Fix = r => AdoptForeignDisabled(foreignDisabled, r)
            });

        if (clutter.Count > 0)
            issues.Add(MoveOutIssue("clutter", HealthSeverity.Info, L.T("Unneeded files in the Mods folder"),
                L.F("{0} file(s) such as readmes, images or shortcuts are not needed by the game. ", clutter.Count) +
                L.T("They are moved to “Mods (aussortiert)” (not deleted)."), clutter, modsPath, sortedOut, bulk: true));

        var emptyDirs = EmptyDirectories(modsPath);
        if (emptyDirs.Count > 0)
            issues.Add(new HealthIssue
            {
                Id = "empty-folders",
                Category = L.T("Folder structure"),
                Severity = HealthSeverity.Info,
                Title = L.T("Empty folders"),
                Description = L.F("{0} empty folders in the Mods folder (leftovers of deleted mods).", emptyDirs.Count),
                Paths = emptyDirs,
                FixLabel = L.T("Remove"),
                IsSafeToFixInBulk = true,
                Fix = r =>
                {
                    foreach (string dir in emptyDirs.OrderByDescending(d => d.Length))
                        r.DeleteEmptyDirectory(dir);
                    return HealthFixResult.From(emptyDirs.Count, new List<string>());
                }
            });

        if (specialChars.Count > 0)
            issues.Add(new HealthIssue
            {
                Id = "special-characters",
                Category = L.T("Files"),
                Severity = HealthSeverity.Info,
                Title = L.T("Special characters in names"),
                Description = L.F("{0} path(s) contain special characters (e.g. ♡, accented letters). Usually harmless – ", specialChars.Count) +
                              L.T("if individual mods don't load, renaming is worth a try."),
                Paths = specialChars
            });

        issues.AddRange(CheckResourceCfg(modsPath));
        return issues;
    }

    // --- Resource.cfg ---------------------------------------------------------------------------

    private static IEnumerable<HealthIssue> CheckResourceCfg(string modsPath)
    {
        string path = Path.Combine(modsPath, "Resource.cfg");
        if (!File.Exists(path))
        {
            yield return new HealthIssue
            {
                Id = "resource-cfg-missing",
                Category = L.T("Game"),
                Severity = HealthSeverity.Error,
                Title = L.T("Resource.cfg missing"),
                Description = L.T("Without Resource.cfg the game loads no packages from subfolders. It will be recreated with the default content."),
                Paths = new[] { path },
                FixLabel = L.T("Create"),
                IsSafeToFixInBulk = true,
                Fix = r => WriteResourceCfg(path, StandardResourceCfgLines, r)
            };
            yield break;
        }

        var lines = File.ReadAllLines(path).Select(l => l.Trim()).ToList();
        var missing = StandardResourceCfgLines.Skip(1)
            .Where(req => !lines.Any(l => string.Equals(l, req, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (missing.Count > 0)
            yield return new HealthIssue
            {
                Id = "resource-cfg-incomplete",
                Category = L.T("Game"),
                Severity = HealthSeverity.Warning,
                Title = L.T("Resource.cfg incomplete"),
                Description = L.F("{0} line(s) are missing in Resource.cfg – packages on some subfolder levels are not loaded. ", missing.Count) +
                              L.T("The missing lines are added, your own lines are kept."),
                Paths = new[] { path },
                FixLabel = L.T("Complete"),
                IsSafeToFixInBulk = true,
                Fix = r => WriteResourceCfg(path, File.ReadAllLines(path).Concat(missing).ToArray(), r)
            };
    }

    private static HealthFixResult WriteResourceCfg(string path, string[] lines, ChangeRecorder recorder)
    {
        string content = string.Join("\r\n", lines) + "\r\n";
        if (File.Exists(path))
        {
            recorder.Replace(path, temp => File.WriteAllText(temp, content, new UTF8Encoding(false)));
        }
        else
        {
            string temp = Path.Combine(Path.GetTempPath(), "s4mm-resource-" + Guid.NewGuid().ToString("N") + ".cfg");
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            try { recorder.CopyIn(temp, path); }
            finally { File.Delete(temp); }
        }
        return HealthFixResult.From(1, new List<string>());
    }

    // --- Fix helpers ------------------------------------------------------------------------------

    private static HealthIssue MoveOutIssue(string id, HealthSeverity severity, string title, string description,
        List<string> paths, string modsPath, string sortedOut, bool bulk) => new()
    {
        Id = id,
        Category = L.T("Files"),
        Severity = severity,
        Title = title,
        Description = description,
        Paths = paths,
        FixLabel = L.T("Sort out"),
        IsSafeToFixInBulk = bulk,
        Fix = r => MoveOut(paths, modsPath, sortedOut, r)
    };

    /// <summary>Moves files out of Mods, keeping their relative folder structure under <paramref name="sortedOut"/>.</summary>
    private static HealthFixResult MoveOut(IEnumerable<string> paths, string modsPath, string sortedOut, ChangeRecorder recorder)
    {
        int count = 0;
        var errors = new List<string>();
        foreach (string file in paths.Where(File.Exists))
        {
            string target = Tray.TrayHousekeeping.UniquePath(Path.Combine(sortedOut, Path.GetRelativePath(modsPath, file)));
            try { recorder.Move(file, target); count++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
        return HealthFixResult.From(count, errors);
    }

    /// <summary>Moves files up so they are at most <paramref name="maxDepth"/> folders deep (keeping the top-level folders).</summary>
    private static HealthFixResult MoveUp(IEnumerable<string> paths, string modsPath, int maxDepth, ChangeRecorder recorder)
    {
        int count = 0;
        var errors = new List<string>();
        foreach (string file in paths.Where(File.Exists))
        {
            var segments = Path.GetRelativePath(modsPath, Path.GetDirectoryName(file)!).Split(Path.DirectorySeparatorChar);
            string targetDir = Path.Combine(new[] { modsPath }.Concat(segments.Take(maxDepth)).ToArray());
            string target = Path.Combine(targetDir, Path.GetFileName(file));
            if (File.Exists(target))
            {
                errors.Add(L.F("{0}: a file with this name already exists in the target folder.", Path.GetFileName(file)));
                continue;
            }
            try { recorder.Move(file, target); count++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
        return HealthFixResult.From(count, errors);
    }

    private static HealthFixResult AdoptForeignDisabled(IEnumerable<string> paths, ChangeRecorder recorder)
    {
        int count = 0;
        var errors = new List<string>();
        foreach (string file in paths.Where(File.Exists))
        {
            string lower = file.ToLowerInvariant();
            string suffix = ForeignDisabledSuffixes.First(s => lower.EndsWith(s, StringComparison.Ordinal));
            string real = suffix.Contains("ts4script") ? ModFileNaming.ScriptExtension : ModFileNaming.PackageExtension;
            string target = file[..^suffix.Length] + real + ModFileNaming.DisabledSuffix;
            if (File.Exists(target))
            {
                errors.Add(L.F("{0}: {1} already exists.", Path.GetFileName(file), Path.GetFileName(target)));
                continue;
            }
            try { recorder.Move(file, target); count++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }
        return HealthFixResult.From(count, errors);
    }

    // --- Detection helpers ------------------------------------------------------------------------

    internal enum PackageGame { Sims4, Sims3, Sims2, NotAPackage }

    /// <summary>DBPF 1.x = Sims 2, 2.0 = Sims 3, 2.1 = Sims 4.</summary>
    internal static PackageGame ClassifyPackage(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var header = new byte[12];
            if (stream.Read(header, 0, 12) < 12 || Encoding.ASCII.GetString(header, 0, 4) != "DBPF")
                return PackageGame.NotAPackage;
            uint major = BitConverter.ToUInt32(header, 4);
            uint minor = BitConverter.ToUInt32(header, 8);
            return (major, minor) switch
            {
                (1, _) => PackageGame.Sims2,
                (2, 0) => PackageGame.Sims3,
                (2, _) => PackageGame.Sims4,
                _ => PackageGame.NotAPackage
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return PackageGame.Sims4; // locked (game running): not our business here
        }
    }

    private static int Depth(string modsPath, string file) =>
        Path.GetRelativePath(modsPath, Path.GetDirectoryName(file)!)
            .Split(Path.DirectorySeparatorChar)
            .Count(s => s.Length > 0 && s != ".");

    private static List<string> EmptyDirectories(string root)
    {
        var result = new List<string>();
        try
        {
            foreach (string dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
            {
                if (!Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any())
                    result.Add(dir);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // partial result is fine
        }
        return result;
    }

    private static string[] SafeFiles(string dir)
    {
        try { return Directory.GetFiles(dir, "*", SearchOption.AllDirectories); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (IOException) { return -1; }
    }
}
