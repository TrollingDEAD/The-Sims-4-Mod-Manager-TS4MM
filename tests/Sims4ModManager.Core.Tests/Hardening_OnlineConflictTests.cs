using System.Net;
using System.Net.Http;
using Sims4ModManager.Core.Catalog;
using Sims4ModManager.Core.Conflicts;
using Sims4ModManager.Core.Models;
using Sims4ModManager.Core.Online;

namespace Sims4ModManager.Core.Tests;

public class Hardening_OnlineConflictTests : IDisposable
{
    private const uint CasPart = 0x034AEECB;

    private readonly string _root;

    public Hardening_OnlineConflictTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "S4MM_HardOnline_" + Guid.NewGuid());
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    /// <summary>Serves fixed bytes for every request and records whether an API key header was sent.</summary>
    private sealed class CdnHandler : HttpMessageHandler
    {
        public byte[] Body { get; set; } = Array.Empty<byte>();
        public int Calls;
        public bool SawApiKey;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            SawApiKey |= request.Headers.Contains("x-api-key");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) });
        }
    }

    private static CurseForgeFile Meta(byte[] data) => new()
    {
        FileLength = data.Length,
        FileFingerprint = CurseForgeFingerprint.Compute(data)
    };

    private static readonly byte[] Payload = System.Text.Encoding.ASCII.GetBytes("some mod file content 12345 \r\n with whitespace");

    [Fact]
    public async Task DownloadWithMatchingLengthAndFingerprintSucceedsWithoutApiKey()
    {
        var handler = new CdnHandler { Body = Payload };
        var client = new CurseForgeClient("secret", handler);
        string dest = Path.Combine(_root, "ok.bin");

        await client.DownloadAsync("https://edge.forgecdn.net/x.zip", dest, expected: Meta(Payload));

        Assert.Equal(Payload, File.ReadAllBytes(dest));
        Assert.False(handler.SawApiKey);
    }

    [Fact]
    public async Task DownloadWithWrongFingerprintDeletesTheFileAndFails()
    {
        var handler = new CdnHandler { Body = Payload };
        var client = new CurseForgeClient("secret", handler);
        var meta = Meta(Payload);
        meta.FileFingerprint ^= 0xFFFF;
        string dest = Path.Combine(_root, "bad-fp.bin");

        await Assert.ThrowsAsync<CurseForgeException>(() => client.DownloadAsync("https://cdn/x", dest, expected: meta));

        Assert.False(File.Exists(dest));
    }

    [Fact]
    public async Task DownloadWithWrongLengthDeletesTheFileAndFails()
    {
        var handler = new CdnHandler { Body = Payload };
        var client = new CurseForgeClient("secret", handler);
        var meta = Meta(Payload);
        meta.FileLength = Payload.Length - 5; // announced smaller than delivered
        string dest = Path.Combine(_root, "bad-len.bin");

        await Assert.ThrowsAsync<CurseForgeException>(() => client.DownloadAsync("https://cdn/x", dest, expected: meta));
        Assert.False(File.Exists(dest));

        meta.FileLength = Payload.Length + 5; // delivered smaller than announced
        await Assert.ThrowsAsync<CurseForgeException>(() => client.DownloadAsync("https://cdn/x", dest, expected: meta));
        Assert.False(File.Exists(dest));
    }

    [Fact]
    public async Task DownloadRejectsNonHttpsWithoutRequest()
    {
        var handler = new CdnHandler { Body = Payload };
        var client = new CurseForgeClient("secret", handler);
        string dest = Path.Combine(_root, "http.bin");

        await Assert.ThrowsAsync<CurseForgeException>(() => client.DownloadAsync("http://cdn/x", dest));
        await Assert.ThrowsAsync<CurseForgeException>(() => client.DownloadAsync("file:///C:/x", dest));

        Assert.Equal(0, handler.Calls);
        Assert.False(File.Exists(dest));
    }

    [Fact]
    public async Task CancelledDownloadLeavesNoPartialFile()
    {
        var handler = new CdnHandler { Body = Payload };
        var client = new CurseForgeClient("secret", handler);
        string dest = Path.Combine(_root, "cancel.bin");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.DownloadAsync("https://cdn/x", dest, cts.Token));

        Assert.False(File.Exists(dest));
    }

    [Fact]
    public void VerifyDownloadIgnoresMetadataThatIsNotProvided()
    {
        string path = Path.Combine(_root, "v.bin");
        File.WriteAllBytes(path, Payload);

        Assert.Null(CurseForgeClient.VerifyDownload(path, new CurseForgeFile()));
        Assert.Null(CurseForgeClient.VerifyDownload(path, Meta(Payload)));
        Assert.NotNull(CurseForgeClient.VerifyDownload(path, new CurseForgeFile { FileLength = 1 }));
    }

    [Fact]
    public async Task ApiKeyWithInvalidCharactersGivesACurseForgeExceptionNotAFormatException()
    {
        var fake = new FakeCurseForge();
        var client = new CurseForgeClient("bad\r\nkey \u00fc", fake);

        await Assert.ThrowsAsync<CurseForgeException>(() =>
            client.SearchModsAsync("x", null, null, CurseForgeClient.SortField.Name, 0, 10));
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task ApiKeyIsSentPerRequest()
    {
        var fake = new FakeCurseForge { Respond = _ => "{\"data\":[],\"pagination\":{\"totalCount\":0}}" };
        var client = new CurseForgeClient("  my-key  ", fake);

        await client.SearchModsAsync("x", null, null, CurseForgeClient.SortField.Name, 0, 10);

        Assert.Contains("key=my-key", Assert.Single(fake.Requests));
    }

    // --- Conflict resolver: only cross-mod pairs, same results ------------------------------

    private string Package(string relative, params ulong[] instances)
    {
        string path = Path.Combine(_root, "Mods", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var entries = instances.Select(i => new TestDbpfBuilder.Entry(CasPart, 0, i, BitConverter.GetBytes(i * 31 + (ulong)relative.Length))).ToList();
        File.WriteAllBytes(path, TestDbpfBuilder.Build(entries));
        return path;
    }

    [Fact]
    public void ResolverNeverPairsFilesOfTheSameModAndKeepsSupersetDetection()
    {
        // Two folder mods; every file of A shares resource 1 with every file of B (N x M), within a mod it is no conflict.
        Package(Path.Combine("ModA", "a1.package"), 1, 2);
        Package(Path.Combine("ModA", "a2.package"), 1, 3);
        Package(Path.Combine("ModA", "a3.package"), 1, 4);
        Package(Path.Combine("ModB", "b1.package"), 1, 5);
        Package(Path.Combine("ModB", "b2.package"), 1, 6);
        // A merged superset of a small single file (contained-in detection must still work with cached key sets).
        Package("small.package", 100, 101);
        Package("zz merged.package", 100, 101, 102, 103);

        var mods = ModScanner.Scan(Path.Combine(_root, "Mods"));
        var report = ConflictDetector.FindConflicts(mods);
        var proposals = ConflictResolver.ProposeAll(report);

        foreach (var p in proposals)
            Assert.False(ReferenceEquals(p.Keep.Mod, p.Change.Mod));
        var contained = Assert.Single(proposals, p => p.Kind == ResolutionKind.ContainedInOtherFile);
        Assert.EndsWith("small.package", contained.Change.File.AbsolutePath);
        Assert.True(proposals.Count(p => p.Kind == ResolutionKind.Override) <= 4);
    }

    [Fact]
    public void ConflictDetectorHonoursACancelledToken()
    {
        Package("one.package", 1, 2);
        Package("two.package", 1, 3);
        var mods = ModScanner.Scan(Path.Combine(_root, "Mods"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => ConflictDetector.FindConflicts(mods, null, cts.Token));
    }

    // --- Catalog scanner --------------------------------------------------------------------

    [Fact]
    public void CatalogScannerSavesTheCacheEvenWhenCancelled()
    {
        Package("cat.package", 1, 2);
        var mods = ModScanner.Scan(Path.Combine(_root, "Mods"));
        string cacheRoot = Path.Combine(_root, "cache");
        var scanner = new CatalogScanner(cacheRoot);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => scanner.Scan(mods, null, cts.Token));

        Assert.True(File.Exists(Path.Combine(cacheRoot, "catalog.json")));
        var result = new CatalogScanner(cacheRoot).Scan(mods);
        Assert.Equal(mods.SelectMany(m => m.Files).Count(), result.Count);
    }
}
