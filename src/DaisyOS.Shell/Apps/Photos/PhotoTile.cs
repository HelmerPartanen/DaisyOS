using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DaisyOS.Shell.Controls;

namespace DaisyOS.Shell.Apps.Photos;

/// <summary>A consistently sized library tile with explicit loading, failure and favorite states.</summary>
internal sealed class PhotoTile : Button
{
    private const double Inset = 4, CaptionHeight = 18, CaptionGap = 5;
    private readonly Border _previewFrame;
    private readonly Image _image;
    private readonly DaisyIcon _placeholderIcon;
    private readonly StackPanel _placeholder;
    private readonly TextBlock _placeholderLabel;
    private readonly Border _favorite;

    protected override Type StyleKeyOverride => typeof(Button);

    public PhotoTile(string path, double size, bool favorite)
    {
        Tag = path;
        Classes.Add("PhotoTile");
        Padding = new Thickness(Inset);
        Avalonia.Automation.AutomationProperties.SetName(this, Path.GetFileName(path));
        ToolTip.SetTip(this, path);
        _image = new Image { Stretch = Stretch.UniformToFill, IsVisible = false };
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
        _placeholderIcon = new DaisyIcon { Icon = "image", Size = 24, HorizontalAlignment = HorizontalAlignment.Center };
        _placeholderIcon.Bind(DaisyIcon.ForegroundProperty, this.GetResourceObservable("ContentSecondaryBrush"));
        _placeholderLabel = new TextBlock { Text = "No preview", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, Classes = { "Caption", "Muted" } };
        _placeholder = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 6, Children = { _placeholderIcon, _placeholderLabel }
        };
        var heart = new DaisyIcon { Icon = "heart", Size = 12 };
        heart.Bind(DaisyIcon.ForegroundProperty, this.GetResourceObservable("ActionPrimaryBrush"));
        _favorite = new Border
        {
            Child = heart, CornerRadius = new CornerRadius(12), Padding = new Thickness(4),
            Margin = new Thickness(5), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top, IsVisible = favorite
        };
        _favorite.Bind(Border.BackgroundProperty, this.GetResourceObservable("SurfaceBaseSolidBrush"));
        _previewFrame = new Border
        {
            CornerRadius = new CornerRadius(8), ClipToBounds = true,
            Child = new Grid { Children = { _image, _placeholder, _favorite } }
        };
        _previewFrame.Bind(Border.BackgroundProperty, this.GetResourceObservable("SurfaceSunkenBrush"));
        Content = new StackPanel
        {
            Spacing = CaptionGap,
            Children =
            {
                _previewFrame,
                new TextBlock
                {
                    Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis,
                    Height = CaptionHeight, Margin = new Thickness(2, 0), Classes = { "Caption" }
                }
            }
        };
        SetSize(new Size(size, HeightForSize(size)));
    }

    private PhotoImageCache? _cache;
    private PhotoImageCache.Lease? _lease;
    private CancellationTokenSource? _load;
    private string _identity = "";
    private const double TileChromeHeight = 2 * Inset + CaptionGap + CaptionHeight;
    public static double HeightForSize(double width) => Math.Max(0, width - 2 * Inset) * .75 + TileChromeHeight;
    public void ConfigurePreview(PhotoImageCache cache) { _cache = cache; RefreshPreview(); }
    public async void RefreshPreview()
    {
        if (_cache is null) return;
        var path = (string)Tag!;
        var pixels = (int)Math.Ceiling(Width * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));
        var identity = _cache.Identity(path, pixels);
        if (identity == _identity && _load is not null) return;
        _identity = identity; _load?.Cancel(); _load?.Dispose();
        var token = (_load = new CancellationTokenSource()).Token;
        var cached = _cache.TryAcquire(path, pixels, true);
        if (cached is not null) { SetPreview(cached.Bitmap); _lease?.Dispose(); _lease = cached; }
        try
        {
            var lease = await _cache.AcquireAsync(path, pixels, token);
            if (token.IsCancellationRequested) { lease.Dispose(); return; }
            SetPreview(lease.Bitmap); _lease?.Dispose(); _lease = lease;
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { if (!token.IsCancellationRequested) SetPreview(null); }
    }
    public void ReleasePreview()
    {
        _load?.Cancel(); _load?.Dispose(); _load = null; _identity = "";
        _image.Source = null; _lease?.Dispose(); _lease = null;
    }
    public void SetSize(Size size)
    {
        Width = size.Width;
        Height = size.Height;
        _previewFrame.Height = size.Height - TileChromeHeight;
        UpdatePlaceholderLabel();
        RefreshPreview();
    }

    public void SetPreview(Bitmap? bitmap)
    {
        _image.Source = bitmap;
        _image.IsVisible = bitmap is not null;
        _placeholder.IsVisible = bitmap is null;
        _placeholderIcon.Icon = bitmap is null ? "image-not-found-01" : "image";
        UpdatePlaceholderLabel();
    }

    private void UpdatePlaceholderLabel() => _placeholderLabel.IsVisible =
        _placeholderIcon.Icon == "image-not-found-01" && Width >= 76;

    public void SetFavorite(bool favorite) => _favorite.IsVisible = favorite;
}
