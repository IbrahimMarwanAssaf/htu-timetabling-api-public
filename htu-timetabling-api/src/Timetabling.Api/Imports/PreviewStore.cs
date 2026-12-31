using System.Collections.Concurrent;
using System.Security.Cryptography;
using Timetabling.Infrastructure.Import.Upload;

namespace Timetabling.Api.Imports;

/// <summary>One previewed file, waiting for the confirmation of the person who uploaded it (FR-061, D-83).</summary>
public sealed record StoredPreview(Guid Id, string FileName, ImportKind Kind, int TermId, string User, string DataFingerprint, bool CanImport,
    DateTimeOffset ExpiresAt, string Path, byte[] Hash);

/// <summary>
/// Keeps previewed files until they are confirmed: in a private temporary folder of this process, under a random name (the
/// uploaded name is never part of a path), for 30 minutes. A file is deleted after its import, when it expires and when the
/// server stops; what a crashed server left behind is deleted by the next one.
/// </summary>
public sealed class PreviewStore : IDisposable
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    /// <summary>More waiting files than anyone needs; the oldest makes room.</summary>
    private const int MaxPreviews = 10;
    private const string LockFile = ".lock";

    private readonly ConcurrentDictionary<Guid, StoredPreview> _previews = new();
    private readonly TimeProvider _time;
    private readonly string _root;
    private readonly FileStream _lock;   // shows other servers on this computer that the folder is in use

    /// <param name="root">Null = the temporary folder of the server's account; tests give their own.</param>
    public PreviewStore(TimeProvider time, string? root = null)
    {
        _time = time;
        _root = root ?? Path.Combine(Path.GetTempPath(), "htu-timetabling-imports");
        Folder = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        CreatePrivate(_root);
        CreatePrivate(Folder);
        _lock = new FileStream(Path.Combine(Folder, LockFile), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>The folder of this process.</summary>
    public string Folder { get; }

    /// <summary>On Windows the temporary folder is already the account's own; on Linux it is shared, so only the owner gets access.</summary>
    private static void CreatePrivate(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public async Task<StoredPreview> AddAsync(string fileName, ImportKind kind, int termId, string user, string fingerprint, bool canImport, byte[] content)
    {
        Sweep();
        foreach (var old in _previews.Values.OrderBy(p => p.ExpiresAt).SkipLast(MaxPreviews - 1)) Remove(old.Id);
        var id = Guid.NewGuid();
        var preview = new StoredPreview(id, fileName, kind, termId, user, fingerprint, canImport, _time.GetUtcNow() + Lifetime,
            Path.Combine(Folder, $"{id:N}.xlsx"), SHA256.HashData(content));
        if (canImport) await File.WriteAllBytesAsync(preview.Path, content);   // a file with errors is not kept
        _previews[id] = preview;
        return preview;
    }

    /// <summary>The preview, or null when it never existed, expired, was imported or belongs to someone else.</summary>
    public StoredPreview? Find(Guid id, string user) =>
        _previews.TryGetValue(id, out var p) && p.User == user && p.ExpiresAt > _time.GetUtcNow() ? p : null;

    /// <summary>The previewed bytes; null when the file is gone or is not the previewed file any more.</summary>
    public static async Task<byte[]?> ReadAsync(StoredPreview preview, CancellationToken ct)
    {
        try
        {
            var content = await File.ReadAllBytesAsync(preview.Path, ct);
            return SHA256.HashData(content).AsSpan().SequenceEqual(preview.Hash) ? content : null;
        }
        catch (IOException) { return null; }
    }

    public void Remove(Guid id)
    {
        if (!_previews.TryGetValue(id, out var p)) return;
        try
        {
            File.Delete(p.Path);
            _previews.TryRemove(id, out _);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // still being read: the next sweep tries again
    }

    /// <summary>Deletes expired files, and the folders of servers that no longer run.</summary>
    public void Sweep()
    {
        foreach (var p in _previews.Values.Where(p => p.ExpiresAt <= _time.GetUtcNow())) Remove(p.Id);
        foreach (var other in Directory.EnumerateDirectories(_root).Where(d => Path.GetFileName(d) != Path.GetFileName(Folder)))
        {
            try
            {
                // A new server creates its lock just after its folder. The age leaves it time for that.
                if (_time.GetUtcNow() - Directory.GetCreationTimeUtc(other) < TimeSpan.FromMinutes(1)) continue;
                var file = Path.Combine(other, LockFile);
                if (File.Exists(file)) new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();   // fails while its server runs
                Directory.Delete(other, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // in use
        }
    }

    public void Dispose()
    {
        _lock.Dispose();
        try { Directory.Delete(Folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // the next server deletes it
    }
}

/// <summary>Deletes expired uploads every minute, also when nobody uses the page.</summary>
public sealed class PreviewCleaner(PreviewStore store, ILogger<PreviewCleaner> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do
            {
                try { store.Sweep(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning(e, "Could not clean the upload folder"); }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { }   // the server stops
    }
}

/// <summary>One import at a time (D-83). A second one is refused instead of waiting.</summary>
public sealed class ImportGate
{
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>Null when another import is busy; dispose the result to let the next one in.</summary>
    public IDisposable? TryEnter() => _one.Wait(0) ? new Exit(_one) : null;

    private sealed class Exit(SemaphoreSlim one) : IDisposable
    {
        private int _left;
        public void Dispose() { if (Interlocked.Exchange(ref _left, 1) == 0) one.Release(); }
    }
}
