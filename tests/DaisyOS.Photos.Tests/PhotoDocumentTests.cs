using DaisyOS.Shell.Apps.Photos;
using SkiaSharp;
using Xunit;
namespace DaisyOS.Photos.Tests;
public sealed class PhotoDocumentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(_root, "source.png");
    public PhotoDocumentTests()
    {
        Directory.CreateDirectory(_root);
        using var bitmap = new SKBitmap(100, 60); using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Blue); using var paint = new SKPaint { Color = SKColors.Red }; canvas.DrawRect(0, 0, 50, 60, paint);
        using var image = SKImage.FromBitmap(bitmap); using var data = image.Encode(SKEncodedImageFormat.Png, 100); using var stream = File.Create(Source); data.SaveTo(stream);
    }
    [Fact] public void ExposureAndContrastChangeMidtonesWithoutClippingEverything()
    {
        var path = Path.Combine(_root,"tones.png");
        using (var pixels = new SKBitmap(3,1))
        {
            pixels.SetPixel(0,0,new SKColor(64,64,64)); pixels.SetPixel(1,0,new SKColor(128,128,128)); pixels.SetPixel(2,0,new SKColor(192,192,192));
            using var image = SKImage.FromBitmap(pixels); using var data = image.Encode(SKEncodedImageFormat.Png,100); using var stream = File.Create(path); data.SaveTo(stream);
        }
        using var doc = new PhotoDocument(path);
        doc.Apply(new PhotoEdits(Exposure:.25f)); using var brighter = doc.Render();
        Assert.InRange((int)brighter.GetPixel(1,0).Red,145,220);
        doc.Apply(new PhotoEdits(Exposure:1)); using var twoStops = doc.Render();
        Assert.InRange((int)twoStops.GetPixel(1,0).Red,235,245); // Linear-light +2 EV preserves this midtone.
        var output=Path.Combine(_root,"exposed.png"); doc.Export(output);
        using var exported=SKBitmap.Decode(output); Assert.Equal(twoStops.GetPixel(1,0),exported.GetPixel(1,0));
        doc.Apply(new PhotoEdits(Contrast:.5f)); using var contrast = doc.Render();
        Assert.InRange((int)contrast.GetPixel(0,0).Red,1,63);
        Assert.InRange((int)contrast.GetPixel(1,0).Red,120,136);
        Assert.InRange((int)contrast.GetPixel(2,0).Red,193,254);
    }
    [Fact] public void ContinuousAdjustmentIsOneUndoStep()
    {
        using var doc = new PhotoDocument(Source);
        for (var i=1;i<=50;i++) doc.Preview(new PhotoEdits(Exposure:i/100f,Contrast:i/200f));
        Assert.True(doc.CanUndo); Assert.False(doc.CanRedo);
        doc.CommitPreview(); doc.Undo();
        Assert.Equal(new PhotoEdits(),doc.Edits); Assert.False(doc.CanUndo);
        doc.Redo(); Assert.Equal(.5f,doc.Edits.Exposure); Assert.Equal(.25f,doc.Edits.Contrast);
    }
    [Fact] public void DraggingBackToNeutralDoesNotCreateHistory()
    {
        using var doc = new PhotoDocument(Source);
        doc.Preview(new PhotoEdits(Contrast:.6f)); doc.Preview(new PhotoEdits()); doc.CommitPreview();
        Assert.False(doc.CanUndo); Assert.False(doc.HasUnsavedChanges);
    }
    [Fact] public void OriginalAndUndoArePixelExact()
    {
        using var doc = new PhotoDocument(Source); using var before = doc.Render();
        doc.Apply(new PhotoEdits(Rotation: 90, Exposure: .5f)); Assert.True(doc.HasUnsavedChanges);
        doc.Undo(); using var after = doc.Render(); Assert.Equal(before.Bytes, after.Bytes); Assert.False(doc.HasUnsavedChanges);
        doc.Redo(); Assert.Equal(90, doc.Edits.Rotation); doc.MarkSaved(); Assert.False(doc.HasUnsavedChanges);
        doc.Undo(); Assert.True(doc.HasUnsavedChanges);
    }
    [Fact] public void RotationCropAndFlipHaveCorrectGeometry()
    {
        using var doc = new PhotoDocument(Source);
        doc.Apply(new PhotoEdits(Flip: true)); using var flipped = doc.Render(); Assert.Equal(SKColors.Blue, flipped.GetPixel(10, 10));
        doc.Apply(new PhotoEdits(Rotation: 90, CropRight: .5f)); using var cropped = doc.Render();
        Assert.Equal(60, cropped.Width); Assert.Equal(50, cropped.Height); Assert.Equal(SKColors.Red, cropped.GetPixel(30, 25));
    }
    [Fact] public void ExportResizesWithoutModifyingSource()
    {
        var original = File.ReadAllBytes(Source); using var doc = new PhotoDocument(Source);
        doc.Apply(new PhotoEdits(Saturation: -1)); var output = Path.Combine(_root, "edited.jpg"); doc.Export(output, 20, 12);
        using var result = SKBitmap.Decode(output); Assert.Equal(20, result.Width); Assert.Equal(12, result.Height);
        var pixel = result.GetPixel(4, 4); Assert.InRange(Math.Abs(pixel.Red - pixel.Green), 0, 2); Assert.Equal(original, File.ReadAllBytes(Source));
        Assert.Single(Directory.GetFiles(_root, "*.jpg")); Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }
    [Fact] public void NewEditAfterUndoClearsRedo()
    {
        using var doc = new PhotoDocument(Source); doc.Apply(new PhotoEdits(Rotation: 90)); doc.Undo(); doc.Apply(new PhotoEdits(Flip: true)); Assert.False(doc.CanRedo);
    }
    [Fact] public void OriginalComparisonPreservesEditsAndHistory()
    {
        using var doc = new PhotoDocument(Source);
        using var original = doc.Render();
        doc.Apply(new PhotoEdits(Rotation: 90, Exposure: .5f, CropRight: .5f));
        var edits = doc.Edits;
        using var comparison = doc.RenderOriginal();
        Assert.Equal(original.Bytes, comparison.Bytes);
        Assert.Equal(edits, doc.Edits);
        Assert.True(doc.CanUndo);
        Assert.True(doc.HasUnsavedChanges);
    }
    [Fact] public void InvalidEditsAndDestructiveExportsAreRejected()
    {
        using var doc = new PhotoDocument(Source);
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.Apply(new PhotoEdits(CropLeft: .8f, CropRight: .2f)));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.Apply(new PhotoEdits(Exposure: float.NaN)));
        Assert.Throws<IOException>(() => doc.Export(Source));
        Assert.Throws<ArgumentOutOfRangeException>(() => doc.Export(Path.Combine(_root,"bad.png"), 30000, 30000));
        Assert.Throws<ArgumentException>(() => doc.Export(Path.Combine(_root,"bad.webp")));
    }
    [Theory]
    [InlineData(1,100,60,true)] [InlineData(2,100,60,false)]
    [InlineData(3,100,60,false)] [InlineData(4,100,60,true)]
    [InlineData(5,60,100,true)] [InlineData(6,60,100,true)]
    [InlineData(7,60,100,false)] [InlineData(8,60,100,false)]
    public void ExifOrientationIsAppliedToViewingAndExport(int orientation, int width, int height, bool firstIsRed)
    {
        using var source = SKBitmap.Decode(Source); using var image = SKImage.FromBitmap(source);
        using var encoded = image.Encode(SKEncodedImageFormat.Jpeg,100); var jpeg = encoded.ToArray();
        // Minimal EXIF/TIFF IFD with the orientation tag (0x0112).
        byte[] exif = { 0xff,0xe1,0,34, 69,120,105,102,0,0, 73,73,42,0,8,0,0,0, 1,0,18,1,3,0,1,0,0,0,(byte)orientation,0,0,0,0,0,0,0 };
        var path = Path.Combine(_root,"oriented.jpg");
        File.WriteAllBytes(path, jpeg.Take(2).Concat(exif).Concat(jpeg.Skip(2)).ToArray());
        using var doc = new PhotoDocument(path); using var rendered = doc.Render();
        Assert.Equal(width, rendered.Width); Assert.Equal(height, rendered.Height);
        var pixel = rendered.GetPixel(10,10); Assert.Equal(firstIsRed, pixel.Red > pixel.Blue);
        using var preview = PhotoDocument.DecodePreview(path, 40);
        Assert.InRange(Math.Max(preview.Width, preview.Height), 30, 40);
        Assert.Equal(firstIsRed, preview.GetPixel(4,4).Red > preview.GetPixel(4,4).Blue);
        Assert.Equal(SKColorType.Bgra8888, preview.ColorType);
        var output = Path.Combine(_root,"oriented-export.png"); doc.Export(output);
        using var exported = SKBitmap.Decode(output); Assert.Equal(width, exported.Width); Assert.Equal(height, exported.Height);
    }
    public void Dispose() => Directory.Delete(_root, true);
}
