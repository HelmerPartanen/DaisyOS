using System.Diagnostics;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace DaisyOS.Shell.Apps.Photos;

public sealed record PhotoFileEntry(string Path, long Length, long ModifiedTicks)
{
    public static PhotoFileEntry? Read(string path)
    {
        try { var file = new FileInfo(path); return file.Exists ? new(path, file.Length, file.LastWriteTimeUtc.Ticks) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>Coalesced, bounded image decoding with fingerprinted persistent thumbnails and leased bitmap ownership.</summary>
public sealed class PhotoImageCache : IDisposable
{
    private sealed class Entry(string key, string path, int size, Bitmap bitmap)
    {
        public readonly string Key = key, Path = path;
        public readonly int Size = size;
        public Bitmap? Bitmap = bitmap;
        public readonly long Bytes = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
        public int References;
        public long Access;
    }
    public sealed class Lease : IDisposable
    {
        private Action? _release;
        public Bitmap Bitmap { get; }
        public string Key { get; }
        internal Lease(Bitmap bitmap, string key, Action release) { Bitmap = bitmap; Key = key; _release = release; }
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _memory = [];
    private sealed class Request(CancellationTokenSource stop)
    {
        public readonly CancellationTokenSource Stop = stop;
        public Task<Entry> Task = null!;
        public int Waiters;
    }
    private readonly Dictionary<string, Request> _pending = [];
    private readonly ConcurrentDictionary<string, PhotoFileEntry> _catalog = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _thumbnailSlots = new(2), _viewerSlots = new(1);
    private readonly CancellationTokenSource _stop = new();
    private const long MemoryLimit = 64 * 1024 * 1024;
    private long _bytes, _clock, _decodes, _diskHits;
    private bool _disposed;
    public string Root { get; }
    public long SourceDecodes => Interlocked.Read(ref _decodes);
    public long DiskHits => Interlocked.Read(ref _diskHits);
    public long MemoryBytes { get { lock (_gate) return _bytes; } }

    public PhotoImageCache()
    {
        var root = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (string.IsNullOrEmpty(root) || !global::System.IO.Path.IsPathFullyQualified(root))
            root = global::System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        Root = global::System.IO.Path.Combine(root, "daisyos/photos");
        try { Directory.CreateDirectory(global::System.IO.Path.Combine(Root, "thumbnails")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _ = Task.Run(PruneDisk);
    }
    private void PruneDisk()
    {
        try
        {
            var files = new DirectoryInfo(global::System.IO.Path.Combine(Root, "thumbnails")).EnumerateFiles("*.webp").OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
            long bytes = 0;
            foreach (var file in files)
            {
                bytes += file.Length;
                if (bytes > 512L * 1024 * 1024) { try { file.Delete(); } catch (IOException) { } }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    public void Register(IEnumerable<PhotoFileEntry> entries) { foreach (var entry in entries) _catalog[entry.Path] = entry; }
    public PhotoFileEntry? Known(string path) => _catalog.TryGetValue(path, out var entry) ? entry : null;
    public string Identity(string path, int pixels)
    {
        var entry = Known(path);
        return entry is null ? "" : Key(entry, Bucket(pixels));
    }
    public static int Bucket(int pixels) => pixels <= 64 ? 64 : pixels <= 128 ? 128 : pixels <= 256 ? 256 : pixels <= 512 ? 512 : 2048;
    private static string Key(PhotoFileEntry entry, int size) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"v2\0{entry.Path}\0{entry.Length}\0{entry.ModifiedTicks}\0{size}")));
    private string DiskPath(string key) => global::System.IO.Path.Combine(Root, "thumbnails", key + ".webp");

    public Lease? TryAcquire(string path, int pixels, bool allowSmaller = false)
    {
        var metadata = Known(path);
        if (metadata is null) return null;
        var bucket = Bucket(pixels);
        lock (_gate)
        {
            if (_disposed) return null;
            foreach (var size in allowSmaller ? new[] { bucket, 2048, 512, 256, 128, 64 }.Distinct() : new[] { bucket })
                if (_memory.TryGetValue(Key(metadata, size), out var entry) && entry.Bitmap is not null)
                    return Retain(entry);
        }
        return null;
    }
    private Lease Retain(Entry entry)
    {
        entry.References++; entry.Access = ++_clock;
        return new Lease(entry.Bitmap!, entry.Key, () =>
        {
            lock (_gate)
            {
                entry.References--;
                if (!_memory.ContainsKey(entry.Key) && entry.References == 0) { entry.Bitmap?.Dispose(); entry.Bitmap = null; }
                Trim();
            }
        });
    }
    public async Task<Lease> AcquireAsync(string path, int pixels, CancellationToken cancellationToken = default)
    {
        var metadata = Known(path) ?? PhotoFileEntry.Read(path) ?? throw new FileNotFoundException("Photo is unavailable.", path);
        _catalog.TryAdd(path, metadata);
        var size = Bucket(pixels); var key = Key(metadata, size);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Request request;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_memory.TryGetValue(key, out var cached) && cached.Bitmap is not null) return Retain(cached);
                if (!_pending.TryGetValue(key, out request!))
                {
                    request = new Request(CancellationTokenSource.CreateLinkedTokenSource(_stop.Token));
                    var created = request;
                    created.Task = Task.Run(() => LoadAsync(metadata, size, key, created.Stop.Token));
                    _pending.Add(key, created);
                    _ = created.Task.ContinueWith(task =>
                    {
                        _ = task.Exception;
                        lock (_gate) { if (_pending.TryGetValue(key, out var current) && current == created) _pending.Remove(key); }
                        created.Stop.Dispose();
                    }, TaskScheduler.Default);
                }
                request.Waiters++;
            }
            Entry entry;
            try { entry = await request.Task.WaitAsync(cancellationToken).ConfigureAwait(false); }
            finally
            {
                lock (_gate)
                {
                    request.Waiters--;
                    if (request.Waiters == 0 && !request.Task.IsCompleted)
                    {
                        if (_pending.TryGetValue(key, out var current) && current == request) _pending.Remove(key);
                        request.Stop.Cancel();
                    }
                }
            }
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (entry.Bitmap is not null) return Retain(entry);
            }
        }
    }
    private async Task<Entry> LoadAsync(PhotoFileEntry metadata, int size, string key, CancellationToken cancellationToken)
    {
        var slots = size > 512 ? _viewerSlots : _thumbnailSlots;
        await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Bitmap bitmap;
            var disk = DiskPath(key);
            if (size <= 512 && File.Exists(disk))
            {
                try { bitmap = new Bitmap(disk); Interlocked.Increment(ref _diskHits); return Store(key, metadata.Path, size, bitmap); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
                { try { File.Delete(disk); } catch (IOException) { } }
            }
            using var decoded = PhotoDocument.DecodePreview(metadata.Path, size);
            Interlocked.Increment(ref _decodes);
            cancellationToken.ThrowIfCancellationRequested();
            bitmap = FromPixels(decoded);
            if (size <= 512)
            {
                try
                {
                    using var image = SKImage.FromBitmap(decoded); using var data = image.Encode(SKEncodedImageFormat.Webp, 84);
                    var temp = disk + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try { using (var stream = File.Create(temp)) data.SaveTo(stream); File.Move(temp, disk, true); }
                    finally { if (File.Exists(temp)) File.Delete(temp); }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return Store(key, metadata.Path, size, bitmap);
        }
        finally { slots.Release(); }
    }
    private Entry Store(string key, string path, int size, Bitmap bitmap)
    {
        lock (_gate)
        {
            if (_disposed) { bitmap.Dispose(); throw new OperationCanceledException(); }
            if (_memory.TryGetValue(key, out var existing) && existing.Bitmap is not null) { bitmap.Dispose(); return existing; }
            var entry = new Entry(key, path, size, bitmap) { Access = ++_clock };
            _memory[key] = entry; _bytes += entry.Bytes; Trim(entry);
            return entry;
        }
    }
    private void Trim(Entry? keep = null)
    {
        while (_bytes > MemoryLimit)
        {
            var oldest = _memory.Values.Where(e => e.References == 0 && e != keep).MinBy(e => e.Access);
            if (oldest is null) break;
            _memory.Remove(oldest.Key); _bytes -= oldest.Bytes;
            oldest.Bitmap?.Dispose(); oldest.Bitmap = null;
        }
    }
    public void PrimeDisk(IEnumerable<PhotoFileEntry> entries, int pixels, int maximum = 96)
    {
        var timer = Stopwatch.StartNew();
        foreach (var entry in entries.Take(maximum))
        {
            if (timer.ElapsedMilliseconds > 45) break;
            foreach (var size in new[] { Bucket(pixels), 128, 256, 512, 64 }.Distinct())
            {
                var key = Key(entry, size); var disk = DiskPath(key);
                if (!File.Exists(disk)) continue;
                try { using var lease = TryAcquire(entry.Path, size); if (lease is null) { Store(key, entry.Path, size, new Bitmap(disk)); Interlocked.Increment(ref _diskHits); } }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException) { }
                break;
            }
        }
    }
    public static Bitmap FromPixels(SKBitmap bitmap) => new(Avalonia.Platform.PixelFormat.Bgra8888,
        Avalonia.Platform.AlphaFormat.Premul, bitmap.GetPixels(), new PixelSize(bitmap.Width, bitmap.Height), new Vector(96, 96), bitmap.RowBytes);
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true; _stop.Cancel();
            foreach (var entry in _memory.Values)
                if (entry.References == 0) { entry.Bitmap?.Dispose(); entry.Bitmap = null; }
            _memory.Clear(); _bytes = 0;
        }
    }
}
