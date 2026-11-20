using SkiaSharp;
namespace DaisyOS.Shell.Apps.Photos;

// A single immutable source and a small history of edit recipes keep undo lossless.
public sealed record PhotoEdits(int Rotation = 0, bool Flip = false, float Exposure = 0,
    float Contrast = 0, float Saturation = 0, float Warmth = 0,
    float CropLeft = 0, float CropTop = 0, float CropRight = 1, float CropBottom = 1);

public sealed class PhotoDocument : IDisposable
{
    private readonly object _renderGate = new();
    private bool _disposed;
    private readonly SKBitmap _source;
    private readonly string _sourcePath;
    private readonly Stack<PhotoEdits> _undo = new(), _redo = new();
    public PhotoEdits Edits { get; private set; } = new();
    private PhotoEdits _savedEdits = new();
    private PhotoEdits? _previewBase;
    public bool HasUnsavedChanges => Edits != _savedEdits;
    public void MarkSaved() { CommitPreview(); _savedEdits = Edits; }
    public bool IsEdited => Edits != new PhotoEdits();
    public bool CanUndo => _undo.Count > 0 || (_previewBase is not null && _previewBase != Edits);
    public bool CanRedo => _redo.Count > 0 && (_previewBase is null || _previewBase == Edits);
    public int Width => _source.Width;
    public int Height => _source.Height;
    public PhotoDocument(string path)
    {
        _sourcePath = Path.GetFullPath(path);
        using var codec = SKCodec.Create(path) ?? throw new InvalidDataException("This image format could not be decoded.");
        if ((long)codec.Info.Width * codec.Info.Height > 100_000_000) throw new InvalidDataException("Images larger than 100 megapixels are not supported.");
        var decoded = SKBitmap.Decode(codec, new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul)) ?? throw new InvalidDataException("The image is damaged or unsupported.");
        if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft) _source = decoded;
        else { using (decoded) _source = Orient(decoded, codec.EncodedOrigin); }
    }
    public static SKBitmap DecodePreview(string path, int maximumDimension)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidDataException("Unsupported image.");
        if ((long)codec.Info.Width * codec.Info.Height > 100_000_000) throw new InvalidDataException("Image exceeds 100 megapixels.");
        var dimensions = codec.GetScaledDimensions(Math.Min(1f, (float)maximumDimension / Math.Max(codec.Info.Width, codec.Info.Height)));
        var info = new SKImageInfo(dimensions.Width, dimensions.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var decoded = SKBitmap.Decode(codec, info) ?? throw new InvalidDataException("Damaged image.");
        var oriented = decoded;
        if (codec.EncodedOrigin != SKEncodedOrigin.TopLeft) { using (decoded) oriented = Orient(decoded, codec.EncodedOrigin); }
        var ratio = Math.Min(1d, (double)maximumDimension / Math.Max(oriented.Width, oriented.Height));
        if (ratio >= 1) return oriented;
        var resized = oriented.Resize(new SKImageInfo(Math.Max(1, (int)(oriented.Width * ratio)), Math.Max(1, (int)(oriented.Height * ratio)), SKColorType.Bgra8888, SKAlphaType.Premul), new SKSamplingOptions(SKFilterMode.Linear))!;
        oriented.Dispose(); return resized;
    }
    private static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        bool swap = (int)origin >= 5;
        var result = new SKBitmap(swap ? source.Height : source.Width, swap ? source.Width : source.Height);
        using var canvas = new SKCanvas(result);
        switch (origin)
        {
            case SKEncodedOrigin.TopRight: canvas.Translate(source.Width, 0); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.BottomRight: canvas.Translate(source.Width, source.Height); canvas.RotateDegrees(180); break;
            case SKEncodedOrigin.BottomLeft: canvas.Translate(0, source.Height); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftTop: canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.RightTop: canvas.Translate(source.Height, 0); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightBottom: canvas.Translate(source.Height, source.Width); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.LeftBottom: canvas.Translate(0, source.Width); canvas.RotateDegrees(-90); break;
        }
        canvas.DrawBitmap(source, 0, 0);
        return result;
    }
    private static void Validate(PhotoEdits edits)
    {
        if (edits.Rotation % 90 != 0 || edits.Rotation is < 0 or >= 360 ||
            !float.IsFinite(edits.Exposure) || edits.Exposure is < -1 or > 1 ||
            !float.IsFinite(edits.Contrast) || edits.Contrast is < -1 or > 1 ||
            !float.IsFinite(edits.Saturation) || edits.Saturation is < -1 or > 1 ||
            !float.IsFinite(edits.Warmth) || edits.Warmth is < -1 or > 1 ||
            !float.IsFinite(edits.CropLeft + edits.CropTop + edits.CropRight + edits.CropBottom) ||
            edits.CropLeft < 0 || edits.CropTop < 0 || edits.CropRight > 1 || edits.CropBottom > 1 ||
            edits.CropRight <= edits.CropLeft || edits.CropBottom <= edits.CropTop)
            throw new ArgumentOutOfRangeException(nameof(edits), "Invalid photo adjustments or crop bounds.");
    }
    public void Preview(PhotoEdits edits)
    {
        Validate(edits);
        if (edits == Edits) return;
        _previewBase ??= Edits;
        Edits = edits;
    }
    public void CommitPreview()
    {
        if (_previewBase is { } start && start != Edits) { _undo.Push(start); _redo.Clear(); }
        _previewBase = null;
    }
    public void Apply(PhotoEdits edits)
    {
        Validate(edits); CommitPreview();
        if (edits == Edits) return;
        _undo.Push(Edits); _redo.Clear(); Edits = edits;
    }
    public void Undo() { CommitPreview(); if (_undo.TryPop(out var value)) { _redo.Push(Edits); Edits = value; } }
    public void Redo() { CommitPreview(); if (_redo.TryPop(out var value)) { _undo.Push(Edits); Edits = value; } }
    public SKBitmap Render(int maximumDimension = 0)
    {
        lock (_renderGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return RenderCore(maximumDimension);
        }
    }
    public SKBitmap RenderOriginal(int maximumDimension = 0)
    {
        lock (_renderGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return RenderCore(maximumDimension, new PhotoEdits());
        }
    }
    private SKBitmap RenderCore(int maximumDimension, PhotoEdits? recipe = null)
    {
        var e = recipe ?? Edits;
        if (e == new PhotoEdits())
        {
            var ratio = maximumDimension > 0 ? Math.Min(1d, (double)maximumDimension / Math.Max(Width, Height)) : 1;
            return ratio >= 1 ? _source.Copy() : _source.Resize(new SKImageInfo(Math.Max(1, (int)Math.Round(Width * ratio)), Math.Max(1, (int)Math.Round(Height * ratio)), SKColorType.Bgra8888, SKAlphaType.Premul), new SKSamplingOptions(SKFilterMode.Linear))!;
        }
        var crop = new SKRect(e.CropLeft * Width, e.CropTop * Height, e.CropRight * Width, e.CropBottom * Height);
        var rotated = e.Rotation % 180 != 0;
        float w = rotated ? crop.Height : crop.Width, h = rotated ? crop.Width : crop.Height;
        var scale = maximumDimension > 0 ? Math.Min(1, maximumDimension / Math.Max(w, h)) : 1;
        var output = new SKBitmap(new SKImageInfo(Math.Max(1, (int)MathF.Round(w * scale)), Math.Max(1, (int)MathF.Round(h * scale)), SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(output);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(scale); canvas.Translate(w / 2, h / 2); canvas.RotateDegrees(e.Rotation);
        canvas.Scale(e.Flip ? -1 : 1, 1);
        float c = 1 + e.Contrast, s = 1 + e.Saturation;
        // Exposure is applied in linear light before perceptual contrast/color adjustments.
        float r = .2126f * (1 - s), g = .7152f * (1 - s), b = .0722f * (1 - s);
        // Skia color-filter offsets use normalized color units, not byte values.
        float offset = .5f * (1 - c);
        using var filter = SKColorFilter.CreateColorMatrix(new[] {
            c*(r+s), c*g, c*b, 0, offset+e.Warmth*.08f,
            c*r, c*(g+s), c*b, 0, offset,
            c*r, c*g, c*(b+s), 0, offset-e.Warmth*.08f,
            0f,0f,0f,1f,0f });
        using var exposure = Math.Abs(e.Exposure) > .000001f ? ExposureFilter(e.Exposure * 2) : null;
        using var composed = exposure is not null ? SKColorFilter.CreateCompose(filter, exposure) : null;
        using var paint = new SKPaint { ColorFilter = composed ?? filter, IsAntialias = true };
        canvas.DrawBitmap(_source, crop, new SKRect(-crop.Width / 2, -crop.Height / 2, crop.Width / 2, crop.Height / 2), paint);
        return output;
    }
    private static SKColorFilter ExposureFilter(float stops)
    {
        var gain = MathF.Pow(2, stops);
        using var toLinear = SKColorFilter.CreateSrgbToLinearGamma();
        using var multiply = SKColorFilter.CreateColorMatrix(new[] {
            gain,0f,0f,0f,0f, 0f,gain,0f,0f,0f, 0f,0f,gain,0f,0f, 0f,0f,0f,1f,0f });
        using var exposed = SKColorFilter.CreateCompose(multiply, toLinear);
        using var toSrgb = SKColorFilter.CreateLinearToSrgbGamma();
        return SKColorFilter.CreateCompose(toSrgb, exposed);
    }
    public void Export(string path, int? width = null, int? height = null)
    {
        if (Path.GetFullPath(path) == _sourcePath) throw new IOException("Save a copy to preserve the original image.");
        if (width.HasValue != height.HasValue || width is < 1 or > 30000 || height is < 1 or > 30000 || (long)(width ?? 1) * (height ?? 1) > 100_000_000)
            throw new ArgumentOutOfRangeException(nameof(width), "Export dimensions must be positive and at most 100 megapixels.");
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg")) throw new ArgumentException("Choose a PNG or JPEG filename.", nameof(path));
        using var rendered = Render();
        using var resized = width.HasValue && height.HasValue ? rendered.Resize(new SKImageInfo(width.Value, height.Value), new SKSamplingOptions(SKFilterMode.Linear)) : null;
        if (width.HasValue && resized is null) throw new IOException("Couldn’t resize this image to the requested dimensions.");
        using var image = SKImage.FromBitmap(resized ?? rendered);
        using var data = image.Encode(Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 95);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { using (var stream = File.Create(temporary)) data.SaveTo(stream); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public void Dispose() { lock (_renderGate) { if (_disposed) return; _disposed = true; _source.Dispose(); } }
}
