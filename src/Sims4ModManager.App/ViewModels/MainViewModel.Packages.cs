using System.IO;
using CommunityToolkit.Mvvm.Input;
using Sims4ModManager.Core;
using Sims4ModManager.Core.Dbpf;
using Sims4ModManager.Core.Localization;
using Sims4ModManager.Core.Models;

namespace Sims4ModManager.App.ViewModels;

/// <summary>Package tools: merge, unmerge, optimize - every change goes through the journal.</summary>
public partial class MainViewModel
{
    [RelayCommand]
    private void OpenMerge()
    {
        if (ModsPath is null)
            return;
        var window = new MergeWindow(new MergeViewModel(this, _dialogs)) { Owner = System.Windows.Application.Current.MainWindow };
        window.ShowDialog();
    }

    /// <summary>Removes duplicate index entries and compresses uncompressed resources of one package.</summary>
    public async Task OptimizePackageAsync(ModFileInfo file)
    {
        if (!await EnsureGameClosedAsync())
            return;
        try
        {
            var result = await Task.Run(() =>
            {
                OptimizeResult? r = null;
                using var recorder = Journal.Begin(L.F("Package optimized: {0}", Path.GetFileName(file.AbsolutePath)));
                recorder.Replace(file.AbsolutePath, temp => r = PackageTools.Optimize(file.AbsolutePath, temp));
                return r!;
            });
            StatusMessage = L.F("{0} optimized: {1} duplicate entries removed, {2} resources compressed, {3} saved.",
                Path.GetFileName(file.AbsolutePath), result.DuplicatesRemoved, result.Compressed, Formatting.Size(result.Saved)) + " " + UndoHint;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            StatusMessage = L.F("Optimizing failed: {0}", ex.Message);
        }
        AfterChange();
    }

    /// <summary>Splits a merged package into its original files, in a folder next to it.</summary>
    public async Task UnmergePackageAsync(ModFileInfo file)
    {
        var parts = PackageMerger.PlanUnmerge(file.AbsolutePath);
        if (parts is null || parts.Count == 0)
        {
            StatusMessage = L.T("This package has no list of its original files and cannot be split.");
            return;
        }
        string name = Path.GetFileNameWithoutExtension(ModFileNaming.ToEnabledPath(file.AbsolutePath));
        string targetDir = Path.Combine(Path.GetDirectoryName(file.AbsolutePath)!, name);
        if (!await EnsureGameClosedAsync() || !await _dialogs.ConfirmAsync(L.T("Split package"),
                L.F("“{0}” will be split into {1} original files. They go into the folder “{2}”, the merged package is removed.", name, parts.Count, targetDir) +
                Environment.NewLine + UndoHint, L.T("Split")))
            return;

        bool disabled = !file.IsEnabled;
        var errors = new List<string>();
        await Task.Run(() =>
        {
            using var recorder = Journal.Begin(L.F("Split: {0} ({1} files)", name, parts.Count));
            foreach (var part in parts)
            {
                string target = Path.Combine(targetDir, part.FileName);
                if (disabled)
                    target = ModFileNaming.ToDisabledPath(target);
                try { recorder.Create(target, temp => PackageMerger.WritePart(file.AbsolutePath, part, temp)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { errors.Add($"{part.FileName}: {ex.Message}"); }
            }
            if (errors.Count == 0)
                recorder.Delete(file.AbsolutePath);
        });
        StatusMessage = errors.Count == 0
            ? L.F("“{0}” split into {1} files.", name, parts.Count) + " " + UndoHint
            : L.F("Splitting incomplete ({0} error(s): {1}) – the original is kept.", errors.Count, string.Join("; ", errors.Take(2)));
        AfterChange();
    }

    /// <summary>Compresses every enabled package that stores larger resources uncompressed ("Storage" tab).</summary>
    public async Task CompressAllAsync()
    {
        var candidates = CurrentMods.SelectMany(m => m.Files)
            .Where(f => f.Kind == ModFileKind.Package && f.IsEnabled)
            .Select(f => (File: f, Inspection: PackageTools.Inspect(f.Resources)))
            .Where(x => x.Inspection.UncompressedBytes >= 64 * 1024 || x.Inspection.DuplicateEntries > 0)
            .ToList();
        if (candidates.Count == 0)
        {
            StatusMessage = L.T("No packages with a noteworthy amount of uncompressed data found.");
            return;
        }
        long bytes = candidates.Sum(c => c.Inspection.UncompressedBytes);
        if (!await EnsureGameClosedAsync() || !await _dialogs.ConfirmAsync(L.T("Compress packages"),
                L.F("{0} packages contain {1} of uncompressed data. They will be compressed losslessly (like “Batch Fix → Compress” in Sims 4 Studio); the content in the game stays the same.", candidates.Count, Formatting.Size(bytes)) + " " +
                L.T("This saves disk space only; it has a negligible effect on load time or FPS.") +
                Environment.NewLine + Environment.NewLine +
                L.T("The originals go into the backup (“History” tab) – the space is only freed once that backup is deleted.") + Environment.NewLine + UndoHint,
                L.T("Compress")))
            return;

        long saved = 0;
        int done = 0;
        var errors = new List<string>();
        await Task.Run(() =>
        {
            using var recorder = Journal.Begin(L.F("{0} packages compressed", candidates.Count));
            foreach (var (file, _) in candidates)
            {
                try
                {
                    recorder.Replace(file.AbsolutePath, temp => saved += PackageTools.Optimize(file.AbsolutePath, temp).Saved);
                    done++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    errors.Add($"{Path.GetFileName(file.AbsolutePath)}: {ex.Message}");
                }
            }
        });
        StatusMessage = L.F("{0} packages compressed, {1} saved.", done, Formatting.Size(saved)) +
                        (errors.Count > 0 ? " " + L.F("{0} error(s): {1}", errors.Count, string.Join("; ", errors.Take(2))) : "") + " " + UndoHint;
        AfterChange();
    }

    /// <summary>
    /// Downscales every enabled package's oversized CAS/object textures (larger than
    /// <see cref="TextureTools.RecommendedMaxDimension"/> on either axis) to a box-filtered, mip-
    /// complete copy at the recommended size - many CC creators ship 4K textures the game never
    /// resolves at typical camera distances. Resources whose compression BCnEncoder.Net doesn't
    /// recognize are left untouched rather than guessed at ("Storage" tab).
    /// </summary>
    public async Task DownscaleTexturesAsync()
    {
        var candidates = CurrentMods.SelectMany(m => m.Files)
            .Where(f => f.Kind == ModFileKind.Package && f.IsEnabled)
            .Select(f => (File: f, Textures: TextureTools.Inspect(f.AbsolutePath, f.Resources, TextureTools.RecommendedMaxDimension)))
            .Where(x => x.Textures.Count > 0)
            .ToList();
        if (candidates.Count == 0)
        {
            StatusMessage = L.T("No oversized textures found.");
            return;
        }

        int textureCount = candidates.Sum(c => c.Textures.Count);
        if (!await EnsureGameClosedAsync() || !await _dialogs.ConfirmAsync(L.T("Downscale textures"),
                L.F("{0} textures larger than {1}×{1} pixels in {2} packages will be downscaled to the nearest suitable power of two (new mip chain, same compression format). ", textureCount, TextureTools.RecommendedMaxDimension, candidates.Count) +
                L.T("The game does not resolve more detail than that at a typical camera distance anyway; image quality up close may visibly drop. Unrecognized formats stay unchanged.") +
                Environment.NewLine + Environment.NewLine +
                L.T("The originals go into the backup (“History” tab) – the space is only freed once that backup is deleted.") + Environment.NewLine + UndoHint,
                L.T("Downscale"), destructive: true))
            return;

        long saved = 0;
        int downscaled = 0, skipped = 0;
        var errors = new List<string>();
        await Task.Run(() =>
        {
            using var recorder = Journal.Begin(L.F("{0} textures downscaled", textureCount));
            foreach (var (file, textures) in candidates)
            {
                try
                {
                    var keys = textures.Select(t => t.Key).ToHashSet();
                    recorder.Replace(file.AbsolutePath, temp =>
                    {
                        var result = TextureTools.Downscale(file.AbsolutePath, temp, keys, TextureTools.RecommendedMaxDimension);
                        saved += result.Saved;
                        downscaled += result.Downscaled;
                        skipped += result.Skipped;
                    });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    errors.Add($"{Path.GetFileName(file.AbsolutePath)}: {ex.Message}");
                }
            }
        });
        StatusMessage = L.F("{0} texture(s) downscaled, {1} saved.", downscaled, Formatting.Size(saved)) +
                        (skipped > 0 ? " " + L.F("{0} unsupported format(s) skipped.", skipped) : "") +
                        (errors.Count > 0 ? " " + L.F("{0} error(s): {1}", errors.Count, string.Join("; ", errors.Take(2))) : "") + " " + UndoHint;
        AfterChange();
    }

    /// <summary>
    /// Downscales every enabled package's oversized catalog thumbnails (larger than
    /// <see cref="ThumbnailTools.RecommendedMaxDimension"/> on either axis) - some creators embed
    /// unnecessarily large preview images. Thumbnails that carry the undocumented "ALFA" transparency
    /// segment are left untouched, since this codebase can only decode that scheme, not safely rebuild
    /// it ("Storage" tab).
    /// </summary>
    public async Task DownscaleThumbnailsAsync()
    {
        var candidates = CurrentMods.SelectMany(m => m.Files)
            .Where(f => f.Kind == ModFileKind.Package && f.IsEnabled)
            .Select(f => (File: f, Thumbnails: ThumbnailTools.Inspect(f.AbsolutePath, f.Resources, ThumbnailTools.RecommendedMaxDimension)))
            .Where(x => x.Thumbnails.Count > 0)
            .ToList();
        if (candidates.Count == 0)
        {
            StatusMessage = L.T("No oversized thumbnails found.");
            return;
        }

        int thumbnailCount = candidates.Sum(c => c.Thumbnails.Count);
        if (!await EnsureGameClosedAsync() || !await _dialogs.ConfirmAsync(L.T("Downscale thumbnails"),
                L.F("{0} catalog thumbnails larger than {1}×{1} pixels in {2} packages will be downscaled. ", thumbnailCount, ThumbnailTools.RecommendedMaxDimension, candidates.Count) +
                L.T("The game only shows them very small in the catalog anyway; only thumbnails without transparency (e.g. most Build/Buy objects) are touched.") +
                Environment.NewLine + Environment.NewLine +
                L.T("The originals go into the backup (“History” tab) – the space is only freed once that backup is deleted.") + Environment.NewLine + UndoHint,
                L.T("Downscale")))
            return;

        long saved = 0;
        int downscaled = 0, skipped = 0;
        var errors = new List<string>();
        await Task.Run(() =>
        {
            using var recorder = Journal.Begin(L.F("{0} thumbnails downscaled", thumbnailCount));
            foreach (var (file, thumbnails) in candidates)
            {
                try
                {
                    var keys = thumbnails.Select(t => t.Key).ToHashSet();
                    recorder.Replace(file.AbsolutePath, temp =>
                    {
                        var result = ThumbnailTools.Downscale(file.AbsolutePath, temp, keys, ThumbnailTools.RecommendedMaxDimension);
                        saved += result.Saved;
                        downscaled += result.Downscaled;
                        skipped += result.Skipped;
                    });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    errors.Add($"{Path.GetFileName(file.AbsolutePath)}: {ex.Message}");
                }
            }
        });
        StatusMessage = L.F("{0} thumbnail(s) downscaled, {1} saved.", downscaled, Formatting.Size(saved)) +
                        (skipped > 0 ? " " + L.F("{0} with transparency skipped.", skipped) : "") +
                        (errors.Count > 0 ? " " + L.F("{0} error(s): {1}", errors.Count, string.Join("; ", errors.Take(2))) : "") + " " + UndoHint;
        AfterChange();
    }
}
