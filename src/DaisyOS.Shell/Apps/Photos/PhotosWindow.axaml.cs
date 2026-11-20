using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DaisyOS.Shell.Controls;
using DaisyOS.Shell.Views.Dialogs;
using SkiaSharp;
using System.Diagnostics;

namespace DaisyOS.Shell.Apps.Photos;

public partial class PhotosWindow : Window
{
    private readonly PhotoImageCache _images = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private PhotoImageCache.Lease? _previewLease;
    private bool _ready, _menuOpen;
    private bool _atLibraryEnd = true, _adjustingLibraryScroll;
    private double? _pendingLibraryOffset;
    private Size _lastLibraryExtent, _lastLibraryViewport;
    private double _wheelSwipe;
    private readonly DaisyOS.Shell.Services.SwipeVelocityTracker _swipeVelocity = new();
    private int _swipeGeneration;
    private double _lastDragX;
    private bool _settling;
    private DateTime _lastSwipe;
    private readonly DispatcherTimer _swipeIdle = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly Avalonia.Media.TranslateTransform _neighborTransform = new();
    private PhotoImageCache.Lease? _neighborLease;
    private int _neighborIndex = -1;
    private readonly Avalonia.Media.TranslateTransform _swipeTransform = new();
    private readonly SystemAppWindowChrome _chrome;
    private readonly List<string> _paths = [];

    private readonly HashSet<string> _favorites = new(StringComparer.Ordinal);
    private readonly string _stateDirectory;
    private readonly DispatcherTimer _renderBusyTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _adjustTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DispatcherTimer _slideshow = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer _sizeTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".ico" };

    private string _folder = "", _path = "";
    private List<string> _filtered = [], _viewPaths = [];
    private PhotoDocument? _document;
    private Bitmap? _preview;
    private int _scanGeneration, _thumbnailGeneration, _openGeneration, _renderGeneration;
    private bool _livePreview, _previewDirty;
    private bool _favoritesOnly, _syncingZoom, _syncingResize, _syncing, _closed, _fit = true;
    private bool _saving, _opening, _discardOnClose, _confirming, _scanning, _loadingPreviews;
    private Point? _panStart, _zoomAnchor;
    private Vector _panOffset;
    private CancellationTokenSource? _ocr;

    public PhotosWindow()
    {
        InitializeComponent();
        _chrome = new SystemAppWindowChrome(this, TitleBar, MainPaneLayout, "Auto,*", "0,*");
        _stateDirectory = Path.Combine(Environment.GetEnvironmentVariable("XDG_DATA_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share"), "daisyos/photos");
        try
        {
            if (File.Exists(State("sort-v3")) && int.TryParse(File.ReadAllText(State("sort-v3")), out var sort)) SortBox.SelectedIndex = Math.Clamp(sort, 0, 2);
            if (File.Exists(State("favorites"))) _favorites.UnionWith(File.ReadAllLines(State("favorites")));
            _folder = File.Exists(State("folder")) ? File.ReadAllText(State("folder")) :
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (File.Exists(State("size-v2")) && double.TryParse(File.ReadAllText(State("size-v2")), out var size))
                SizeSlider.Value = Math.Clamp(size, 52, 168);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        Tiles.CreateTile = CreatePhotoTile;
        Tiles.RequestedSize = SizeSlider.Value;
        var launch = PhotoLibraryIndex.Read(_images.Root, _folder, SortBox.SelectedIndex + 10, true);
        _images.Register(launch.Entries); _images.PrimeDisk(launch.Entries, (int)SizeSlider.Value);
        _paths.AddRange(launch.Entries.Select(e => e.Path)); _filtered = [.. _paths]; Tiles.SetItems(_filtered);
        LibraryCount.Text = launch.Total.ToString("N0");
        CountLabel.Text = launch.Total == 1 ? "1 photo" : $"{launch.Total:N0} photos";
        FolderLabel.Text = Path.GetFileName(_folder.TrimEnd(Path.DirectorySeparatorChar));
        _ready = true;
        PhotoImage.RenderTransform = _swipeTransform; NeighborImage.RenderTransform = _neighborTransform;
        _swipeIdle.Tick += async (_, _) => { _swipeIdle.Stop(); await SettleSwipe(_wheelSwipe, _swipeVelocity.VelocityAt(_swipeVelocity.LastMotionTime)); _wheelSwipe = 0; };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); StatusToast.IsVisible = false; };
        LibraryScroll.ScrollChanged += (_, e) =>
        {
            Tiles.SetViewport(LibraryScroll.Offset, LibraryScroll.Viewport);
            if (!_adjustingLibraryScroll && e.OffsetDelta.Y != 0 && e.ExtentDelta == default && e.ViewportDelta == default)
                _atLibraryEnd = IsAtLibraryEnd();
        };
        LibraryScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.OffsetProperty && !_adjustingLibraryScroll && LibraryScroll.Extent == _lastLibraryExtent && LibraryScroll.Viewport == _lastLibraryViewport)
                _atLibraryEnd = IsAtLibraryEnd();
        };
        Tiles.OffsetAdjustmentRequested += offset => { if (!_atLibraryEnd) _pendingLibraryOffset = offset; };
        LibraryScroll.LayoutUpdated += (_, _) =>
        {
            if (_pendingLibraryOffset is { } offset && !_atLibraryEnd)
            {
                _pendingLibraryOffset = null; _adjustingLibraryScroll = true; LibraryScroll.Offset = new Vector(0, offset);
                Tiles.SetViewport(LibraryScroll.Offset, LibraryScroll.Viewport); _adjustingLibraryScroll = false;
            }
            PinLibraryEnd(); _lastLibraryExtent = LibraryScroll.Extent; _lastLibraryViewport = LibraryScroll.Viewport;
        };
        AddHandler(PointerPressedEvent, (_, e) => { if (e.Source is not Visual source || source != SearchBox && !source.GetVisualAncestors().Contains(SearchBox)) DismissSearchFocus(); }, RoutingStrategies.Tunnel);
        SortBox.AddHandler(PointerPressedEvent, (_, _) => DismissSearchFocus(), RoutingStrategies.Tunnel);
        LibraryScroll.AddHandler(Control.RequestBringIntoViewEvent, (_, e) => { if (_menuOpen) e.Handled = true; }, RoutingStrategies.Tunnel);
        SearchBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == SearchBar.TextProperty) { _searchTimer.Stop(); _searchTimer.Start(); }
        };
        _searchTimer.Tick += async (_, _) =>
        {
            _searchTimer.Stop(); _atLibraryEnd = true;
            await RefreshLibrary();
        };
        _sizeTimer.Tick += (_, _) => { _sizeTimer.Stop(); Persist("size-v2", SizeSlider.Value.ToString()); };
        _renderBusyTimer.Tick += (_, _) => { _renderBusyTimer.Stop(); if (!_closed) RenderProgress.IsVisible = true; };
        _adjustTimer.Tick += (_, _) => { _adjustTimer.Stop(); if (_previewDirty) { _previewDirty = false; Render(); } };
        _slideshow.Tick += async (_, _) =>
        {
            if (_saving || _opening) return;
            if (_document?.HasUnsavedChanges == true) { StopSlideshow(); return; }
            if (_viewPaths.Count > 1) await OpenPhoto(_viewPaths[(_viewPaths.IndexOf(_path) + 1) % _viewPaths.Count]);
        };
        LibraryScroll.SizeChanged += (_, _) => ResizeTiles();
        LibraryScroll.PropertyChanged += (_, e) => { if (e.Property == ScrollViewer.ViewportProperty) ResizeTiles(); };
        Status.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBlock.TextProperty) return;
            var text = Status.Text ?? "";
            StatusToast.IsVisible = text.StartsWith("Couldn’t") || text.StartsWith("Copied") || text.StartsWith("Saved") || text.StartsWith("Check") || text.StartsWith("No readable") || text.StartsWith("Text recognition") || text.StartsWith("The crop") || text.StartsWith("Enter");
            if (StatusToast.IsVisible) { _toastTimer.Stop(); _toastTimer.Start(); }
        };
        ImageScroll.SizeChanged += (_, _) => { if (_fit) Fit(); };
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) UpdateFullscreen(); };
        PhotoImage.PointerCaptureLost += (_, _) => { _panStart = null; PhotoImage.Cursor = null; _swipeTransform.X = 0; };
        KeyDown += OnKey;
        SearchBox.KeyDown += OnFloatingHeaderKeyDown;
        SortBox.KeyDown += OnFloatingHeaderKeyDown;
        Opened += async (_, _) => { if (string.IsNullOrEmpty(_path)) await LoadFolder(_folder); };
        Closing += OnClosing;
    }

    private string State(string name) => Path.Combine(_stateDirectory, name);

    private void Persist(string name, string value)
    {
        try
        {
            Directory.CreateDirectory(_stateDirectory);
            File.WriteAllText(State(name) + ".tmp", value);
            File.Move(State(name) + ".tmp", State(name), true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status.Text = "Couldn’t save your preferences. " + ex.Message;
        }
    }

    public async void OpenPaths(string[] paths)
    {
        var path = paths.FirstOrDefault(p => !p.StartsWith('-') && (File.Exists(p) || Directory.Exists(p)));
        if (path is null) return;
        if (Directory.Exists(path))
        {
            if (!await ReturnToLibrary()) return;
            await LoadFolder(path);
        }
        else await OpenExternalPhoto(Path.GetFullPath(path));
    }

    private async Task OpenExternalPhoto(string path)
    {
        await OpenPhoto(path);
        if (_path != path || !Viewer.IsVisible) return;
        await LoadFolder(Path.GetDirectoryName(path)!);
        _viewPaths = _filtered.Contains(path) ? [.. _filtered] : [path];
        UpdateViewerControls();
    }

    private async Task LoadFolder(string folder)
    {
        var generation = ++_scanGeneration;
        _scanning = true; UpdateLibraryLoading();
        EmptyState.IsVisible = false;
        Status.Text = "Looking for photos…";
        RefreshButton.IsEnabled = false;
        try
        {
            if (_folder != folder) { _paths.Clear(); _filtered.Clear(); Tiles.SetItems([]); _atLibraryEnd = true; }
            _folder = folder;
            var cached = await Task.Run(() => PhotoLibraryIndex.Read(_images.Root, folder));
            if (_closed || generation != _scanGeneration) return;
            if (cached.Entries.Length > 0)
            {
                _images.Register(cached.Entries); _paths.Clear(); _paths.AddRange(cached.Entries.Select(e => e.Path));
                await RefreshLibrary();
            }
            var entries = await Task.Run(() => Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden
                }).Where(p => !p.StartsWith(_images.Root + Path.DirectorySeparatorChar, StringComparison.Ordinal) && Extensions.Contains(Path.GetExtension(p)))
                  .Select(PhotoFileEntry.Read).OfType<PhotoFileEntry>().ToArray()
                : Array.Empty<PhotoFileEntry>());
            if (_closed || generation != _scanGeneration) return;
            _images.Register(entries);
            _paths.Clear(); _paths.AddRange(entries.Select(e => e.Path));
            _ = Task.Run(() => PhotoLibraryIndex.Save(_images.Root, folder, entries));
            FolderLabel.Text = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(FolderLabel.Text)) FolderLabel.Text = "Pictures";
            ToolTip.SetTip(FolderLabel, folder);
            Persist("folder", folder);
            await RefreshLibrary();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_closed && generation == _scanGeneration) Status.Text = "Couldn’t read this folder. " + ex.Message;
        }
        finally
        {
            if (!_closed && generation == _scanGeneration)
            {
                _scanning = false; UpdateLibraryLoading();
                RefreshButton.IsEnabled = true;
            }
        }
    }

    private static DateTime ModifiedAt(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
    }

    private async Task RefreshLibrary()
    {
        if (_closed || !_ready) return;
        var generation = ++_thumbnailGeneration;
        var offset = LibraryScroll.Offset;
        _loadingPreviews = true; UpdateLibraryLoading();
        var source = _favoritesOnly ? _favorites.ToArray() : _paths.ToArray();
        var favoritesOnly = _favoritesOnly;
        var query = SearchBox.Text ?? "";
        var sort = SortBox.SelectedIndex;
        var filtered = await Task.Run(() =>
        {
            var available = favoritesOnly ? source.Where(File.Exists) : source.AsEnumerable();
            var matches = available.Where(p => Path.GetFileName(p).Contains(query, StringComparison.OrdinalIgnoreCase));
            return sort switch
            {
                1 => matches.OrderByDescending(p => _images.Known(p)?.ModifiedTicks ?? ModifiedAt(p).Ticks).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(),
                2 => matches.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToList(),
                _ => matches.OrderBy(p => _images.Known(p)?.ModifiedTicks ?? ModifiedAt(p).Ticks).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList()
            };
        });
        if (_closed || generation != _thumbnailGeneration) return;
        _filtered = filtered;
        Tiles.SetItems(_filtered); Tiles.RefreshPreviews();
        if (_atLibraryEnd) { LibraryScroll.UpdateLayout(); PinLibraryEnd(); }
        else LibraryScroll.Offset = offset;
        UpdateCounts(); UpdateEmptyState();
        _loadingPreviews = false; UpdateLibraryLoading();
        if (!_favoritesOnly && string.IsNullOrWhiteSpace(query))
        {
            var entries = _filtered.TakeLast(128).Select(p => _images.Known(p)).OfType<PhotoFileEntry>().ToArray();
            var folder = _folder; var total = _filtered.Count;
            _ = Task.Run(() => PhotoLibraryIndex.Save(_images.Root, folder, entries, sort + 10, true, total));
        }
    }

    private PhotoTile CreatePhotoTile(string path, double size)
    {
        var tile = new PhotoTile(path, size, _favorites.Contains(path));
        tile.ConfigurePreview(_images);
        tile.Click += async (_, _) => { _viewPaths = [.. _filtered]; await OpenPhoto(path); };
        var favoriteItem = new MenuItem { Icon = new DaisyIcon { Icon = "heart", Size = 16 }, Header = _favorites.Contains(path) ? "Remove from favorites" : "Add to favorites" };
        favoriteItem.Click += async (_, _) =>
        {
            ToggleFavorite(path); tile.SetFavorite(_favorites.Contains(path));
            favoriteItem.Header = _favorites.Contains(path) ? "Remove from favorites" : "Add to favorites";
            if (_favoritesOnly) await RefreshLibrary();
        };
        var copyPath = new MenuItem { Icon = new DaisyIcon { Icon = "copy", Size = 16 }, Header = "Copy file path" };
        copyPath.Click += async (_, _) => { if (Clipboard is { } clipboard) await clipboard.SetTextAsync(path); };
        var menu = new ContextMenu { ItemsSource = new[] { favoriteItem, copyPath } };
        Vector menuOffset = default;
        void PreserveMenuOffset()
        {
            if (!_menuOpen) menuOffset = LibraryScroll.Offset;
            _menuOpen = true; LibraryScroll.BringIntoViewOnFocusChange = false;
        }
        menu.Opening += (_, _) => { PreserveMenuOffset(); tile.Focus(); };
        menu.Opened += (_, _) => PreserveMenuOffset();
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(() => { LibraryScroll.Offset = menuOffset; _menuOpen = false; LibraryScroll.BringIntoViewOnFocusChange = true; });
        tile.ContextMenu = menu;
        return tile;
    }

    private void UpdateLibraryLoading() => LoadingBar.IsVisible = _scanning || _loadingPreviews;

    private void UpdateCounts()
    {
        LibraryCount.Text = _paths.Count.ToString("N0");
        FavoriteCount.Text = _favorites.Count(File.Exists).ToString("N0");
        CountLabel.Text = _filtered.Count == 1 ? "1 photo" : $"{_filtered.Count:N0} photos";
        if (!string.IsNullOrWhiteSpace(SearchBox.Text)) CountLabel.Text += " found";
    }

    private void UpdateEmptyState()
    {
        EmptyState.IsVisible = _filtered.Count == 0;
        if (!string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            EmptyIcon.Icon = "magnifying-glass";
            EmptyTitle.Text = "No matching photos";
            EmptyDescription.Text = "Try a different filename or clear your search to see all photos.";
            EmptyAction.Content = "Clear search";
        }
        else if (_favoritesOnly)
        {
            EmptyIcon.Icon = "heart";
            EmptyTitle.Text = "No favorites yet";
            EmptyDescription.Text = "Mark a photo with the heart button to find it here.";
            EmptyAction.Content = "Go to library";
        }
        else
        {
            EmptyIcon.Icon = "image";
            EmptyTitle.Text = "No photos in this folder";
            EmptyDescription.Text = "Choose a folder containing photos, or open a photo from another location.";
            EmptyAction.Content = "Choose folder…";
        }
    }

    private async Task OpenPhoto(string path)
    {
        if (_saving || _opening) return;
        if (!CommitAdjustments(discardInvalidDraft: true)) return;
        FlushAdjustments();
        if (_document?.HasUnsavedChanges == true && !await ConfirmDiscard()) return;
        _ocr?.Cancel();
        var generation = ++_openGeneration;
        _opening = true;
        UpdateViewerControls();
        Status.Text = "Opening photo…";
        EditToggle.IsChecked = false; EditPanel.IsVisible = false;
        _images.Register(new[] { PhotoFileEntry.Read(path) }.OfType<PhotoFileEntry>());
        var cachedPreview = _images.TryAcquire(path, 2048, true);
        if (cachedPreview is not null)
        {
            ReleaseViewerPreview(); _previewLease = cachedPreview; _preview = cachedPreview.Bitmap;
            PhotoImage.Source = _preview; _fit = true; ShowViewer(true); FileTitle.Text = Path.GetFileName(path); Fit();
        }
        _ = LoadOpeningPreview(path, generation);
        try
        {
            var document = await Task.Run(() => new PhotoDocument(path));
            if (_closed || generation != _openGeneration) { document.Dispose(); return; }
            _renderGeneration++;
            _document?.Dispose(); _document = document; _path = path;
            if (cachedPreview is null) ReleaseViewerPreview();
            if (!_viewPaths.Contains(path)) _viewPaths = _filtered.Contains(path) ? [.. _filtered] : [path];
            CompareToggle.IsChecked = false;
            ShowViewer(true);
            FileTitle.Text = Path.GetFileName(path);
            ToolTip.SetTip(FileTitle, path);
            long bytes = new FileInfo(path).Length;
            var size = bytes >= 1024 * 1024 ? $"{bytes / (1024d * 1024):N1} MB" : $"{bytes / 1024d:N0} KB";
            Metadata.Text = $"{document.Width:N0} × {document.Height:N0} · {size} · {File.GetLastWriteTime(path):d}";
            _syncingResize = true; ResizeToggle.IsChecked = false; _syncingResize = false;
            _fit = true;
            UpdateFavorite(); SyncEdits(); Render();
            PrefetchNeighbors();
            Status.Text = "Scroll to zoom · Drag to pan · Double-click for actual size";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            Status.Text = "Couldn’t open this photo. " + ex.Message;
        }
        finally
        {
            _opening = false;
            if (!_closed) UpdateViewerControls();
        }
    }

    private async Task LoadOpeningPreview(string path, int generation)
    {
        try
        {
            var lease = await _images.AcquireAsync(path, 2048);
            if (_closed || generation != _openGeneration || !_opening) { lease.Dispose(); return; }
            ReleaseViewerPreview(); _previewLease = lease; _preview = lease.Bitmap;
            PhotoImage.Source = _preview; _fit = true; ShowViewer(true); FileTitle.Text = Path.GetFileName(path); Fit();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException or ObjectDisposedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }
    }

    private void ShowViewer(bool visible)
    {
        NavigationSidebar.IsVisible = !visible;
        RootLayout.ColumnDefinitions = new ColumnDefinitions(visible ? "0,*" : "224,*");
        LibraryWorkspace.IsVisible = !visible;
        Viewer.IsVisible = visible;
        ToolTip.SetTip(BackButton, _favoritesOnly ? "Back to favorites (Esc)" : "Back to library (Esc)");
    }

    private async Task<bool> ConfirmDiscard()
    {
        StopSlideshow();
        if (_confirming) return false;
        _confirming = true;
        try
        {
            return await new ConfirmationDialog("Unsaved edits", "Discard your changes?",
                "Save a copy first if you want to keep your edits. The original photo will stay unchanged.",
                "Discard changes", "Keep editing").ShowDialog<bool>(this);
        }
        finally { _confirming = false; }
    }

    private async void Render()
    {
        var document = _document;
        if (document is null) return;
        var generation = ++_renderGeneration;
        UpdateViewerControls();
        _renderBusyTimer.Stop(); RenderProgress.IsVisible = false;
        if (!_livePreview) _renderBusyTimer.Start();
        var original = CompareToggle.IsChecked == true;
        var previewLimit = _livePreview || _fit ? 2048 : 0;
        try
        {
            using var bitmap = await Task.Run(() => generation == Volatile.Read(ref _renderGeneration) ? (original ? document.RenderOriginal(previewLimit) : document.Render(previewLimit)) : null);
            if (bitmap is null || _closed || generation != _renderGeneration || _document != document) return;
            var next = ToBitmap(bitmap);
            ReleaseViewerPreview(); PhotoImage.Source = next; _preview = next;
            if (_fit) Fit(); else ApplyZoom();
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            if (!_closed && generation == _renderGeneration) Status.Text = "Couldn’t display this photo. " + ex.Message;
        }
        finally { if (!_closed && generation == _renderGeneration) { _renderBusyTimer.Stop(); RenderProgress.IsVisible = false; } }
    }

    private static Bitmap ToBitmap(SKBitmap bitmap) => new(Avalonia.Platform.PixelFormat.Bgra8888,
        Avalonia.Platform.AlphaFormat.Premul, bitmap.GetPixels(), new PixelSize(bitmap.Width, bitmap.Height), new Vector(96, 96), bitmap.RowBytes);

    private void Fit()
    {
        if (_preview is null) return;
        var size = ImageScroll.Bounds.Size;
        if (size.Width < 1 || size.Height < 1) return;
        var scale = Math.Min((size.Width - 32) / _preview.PixelSize.Width, (size.Height - 32) / _preview.PixelSize.Height);
        scale = Math.Max(.001, scale);
        var nativeScale = _document is null ? scale : Math.Min((size.Width - 32) / EditedSize().Width, (size.Height - 32) / EditedSize().Height);
        _syncingZoom = true; ZoomSlider.Value = Math.Clamp(nativeScale * 100, 10, 400); _syncingZoom = false;
        ZoomLabel.Text = $"{nativeScale * 100:0}%";
        FitButton.IsChecked = true;
        PhotoImage.Width = Math.Max(1, _preview.PixelSize.Width * scale);
        PhotoImage.Height = Math.Max(1, _preview.PixelSize.Height * scale);
    }

    private PixelSize EditedSize()
    {
        if (_document is null) return new PixelSize(1, 1);
        var e = _document.Edits;
        int width = Math.Max(1, (int)MathF.Round(_document.Width * (e.CropRight - e.CropLeft)));
        int height = Math.Max(1, (int)MathF.Round(_document.Height * (e.CropBottom - e.CropTop)));
        return e.Rotation % 180 == 0 ? new PixelSize(width, height) : new PixelSize(height, width);
    }

    private void ApplyZoom()
    {
        if (_document is null || _preview is null) return;
        var size = CompareToggle.IsChecked == true && _document is not null ? new PixelSize(_document.Width, _document.Height) : EditedSize();
        PhotoImage.Width = size.Width * ZoomSlider.Value / 100;
        PhotoImage.Height = size.Height * ZoomSlider.Value / 100;
        FitButton.IsChecked = false;
        ZoomLabel.Text = $"{ZoomSlider.Value:0}%";
    }

    private void UpdateViewerControls()
    {
        if (_document is null) return;
        var available = !_saving && !_opening;
        var edits = _document.Edits;
        var pending = (float)Exposure.Value != edits.Exposure || (float)Contrast.Value != edits.Contrast ||
            (float)Saturation.Value != edits.Saturation || (float)Warmth.Value != edits.Warmth;
        UndoButton.IsEnabled = available && (_document.CanUndo || pending);
        RedoButton.IsEnabled = available && _document.CanRedo && !pending;
        CompareToggle.IsEnabled = available && _document.IsEdited;
        var cropDraft = Math.Abs((double)(CropLeft.Value ?? 0)/100-edits.CropLeft) > .00001 ||
            Math.Abs((double)(CropTop.Value ?? 0)/100-edits.CropTop) > .00001 ||
            Math.Abs(1-(double)(CropRight.Value ?? 0)/100-edits.CropRight) > .00001 ||
            Math.Abs(1-(double)(CropBottom.Value ?? 0)/100-edits.CropBottom) > .00001;
        ResetButton.IsEnabled = available && (_document.IsEdited || pending || cropDraft || ResizeToggle.IsChecked == true);
        EditedBadge.IsVisible = _document.HasUnsavedChanges || pending;
        EditedBadge.Text = "Unsaved edits";
        var index = _viewPaths.IndexOf(_path);
        PositionLabel.Text = $"{Math.Max(1, index + 1)} of {Math.Max(1, _viewPaths.Count)}";
        PreviousPhotoButton.IsEnabled = available && index > 0;
        NextPhotoButton.IsEnabled = available && index >= 0 && index + 1 < _viewPaths.Count;
        SlideshowButton.IsEnabled = available && _viewPaths.Count > 1 && !_document.HasUnsavedChanges && !pending;
        SaveButton.IsEnabled = available;
        BackButton.IsEnabled = available;
        EditToggle.IsEnabled = available;
        EditPanel.IsEnabled = available;
    }

    private void SyncEdits()
    {
        if (_document is null) return;
        _syncing = true;
        var e = _document.Edits;
        Exposure.Value = e.Exposure; Contrast.Value = e.Contrast; Saturation.Value = e.Saturation; Warmth.Value = e.Warmth;
        CropLeft.Value = (decimal)(e.CropLeft * 100); CropTop.Value = (decimal)(e.CropTop * 100);
        CropRight.Value = (decimal)((1 - e.CropRight) * 100); CropBottom.Value = (decimal)((1 - e.CropBottom) * 100);
        CropPreset.SelectedIndex = 0;
        MonoButton.Classes.Set("Selected", e.Saturation <= -.99f);
        _syncing = false;
        UpdateExportDimensions();
        UpdateViewerControls();
    }

    private void Change(Func<PhotoEdits, PhotoEdits> edit)
    {
        if (_document is null || _saving) return;
        _adjustTimer.Stop(); _livePreview = false; _previewDirty = false;
        _document.CommitPreview();
        var next = edit(_document.Edits);
        if (next == _document.Edits) return;
        StopSlideshow();
        CompareToggle.IsChecked = false;
        _document.Apply(next); SyncEdits(); Render();
    }

    private void FlushAdjustments()
    {
        _adjustTimer.Stop(); _previewDirty = false; _livePreview = false;
        _document?.CommitPreview();
        UpdateViewerControls();
    }

    private void OnAdjustment(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _document is null || _saving) return;
        StopSlideshow();
        CompareToggle.IsChecked = false;
        _document.Preview(_document.Edits with { Exposure = (float)Exposure.Value, Contrast = (float)Contrast.Value,
            Saturation = (float)Saturation.Value, Warmth = (float)Warmth.Value });
        _livePreview = true; _previewDirty = true;
        if (!_adjustTimer.IsEnabled) _adjustTimer.Start();
        UpdateViewerControls();
    }

    private void OnAdjustmentCompleted(object? sender, EventArgs e)
    {
        if (_syncing || _document is null) return;
        var needsRefinement = _livePreview || _previewDirty;
        FlushAdjustments();
        if (needsRefinement) Render();
    }

    private void OnEditorSectionChanged(object? sender, EventArgs e)
    {
        if (AdjustTools is null || CropTools is null || ResizeTools is null) return;
        AdjustTools.IsVisible = EditorSections.SelectedIndex == 0;
        CropTools.IsVisible = EditorSections.SelectedIndex == 1;
        ResizeTools.IsVisible = EditorSections.SelectedIndex == 2;
        EditorScroll.Offset = default;
    }

    private bool CommitAdjustments(bool discardInvalidDraft = false)
    {
        foreach (var adjustment in new[] { Exposure, Contrast, Saturation, Warmth })
            if (!adjustment.CommitInput())
            {
                if (discardInvalidDraft) adjustment.CancelInput();
                else { EditToggle.IsChecked = true; EditorSections.SelectedIndex = 0; adjustment.FocusInput(); Status.Text = "Check the highlighted adjustment before continuing."; return false; }
            }
        return true;
    }

    private bool CommitFields(params DaisyNumberField[] fields)
    {
        foreach (var field in fields)
            if (!field.Commit()) { EditToggle.IsChecked = true; EditorSections.SelectedIndex = field == ExportWidth || field == ExportHeight ? 2 : 1; field.FocusInput(); Status.Text = "Check the highlighted number before continuing."; return false; }
        return true;
    }

    private void OnRotate(object? sender, RoutedEventArgs e) { FlushAdjustments(); Change(v => v with { Rotation = (v.Rotation + 90) % 360 }); }
    private void OnFlip(object? sender, RoutedEventArgs e)
    {
        FlushAdjustments();
        Change(v => v with { Flip = !v.Flip, Rotation = v.Rotation % 180 == 0 ? v.Rotation : (v.Rotation + 180) % 360 });
    }
    private void OnFlipVertical(object? sender, RoutedEventArgs e)
    {
        FlushAdjustments();
        Change(v => v with { Flip = !v.Flip, Rotation = v.Rotation % 180 != 0 ? v.Rotation : (v.Rotation + 180) % 360 });
    }
    private void OnCompareOriginal(object? sender, RoutedEventArgs e) { if (_document is not null) Render(); }
    private void OnMono(object? sender, RoutedEventArgs e) { FlushAdjustments(); Change(v => v with { Saturation = v.Saturation <= -.99f ? 0 : -1 }); }

    private void OnCropDraftChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!_syncing && _document is not null) UpdateViewerControls();
    }

    private void OnCrop(object? sender, RoutedEventArgs e)
    {
        if (!CommitFields(CropLeft, CropTop, CropRight, CropBottom)) return;
        var left = (float)(CropLeft.Value ?? 0) / 100;
        var top = (float)(CropTop.Value ?? 0) / 100;
        var right = 1 - (float)(CropRight.Value ?? 0) / 100;
        var bottom = 1 - (float)(CropBottom.Value ?? 0) / 100;
        if (_document is null || (right-left)*_document.Width < 1 || (bottom-top)*_document.Height < 1)
        {
            Status.Text = "The crop must leave at least one pixel in each direction.";
            return;
        }
        FlushAdjustments();
        Change(v => v with { CropLeft = left, CropTop = top, CropRight = right, CropBottom = bottom });
    }

    private void OnCropPreset(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _document is null || CropPreset.SelectedIndex <= 0) return;
        var selected = CropPreset.SelectedIndex;
        FlushAdjustments();
        var ratio = selected switch { 2 => 1d, 3 => 4d / 3, 4 => 16d / 9, 5 => 3d / 4, _ => 0d };
        if (ratio == 0) Change(v => v with { CropLeft = 0, CropTop = 0, CropRight = 1, CropBottom = 1 });
        else
        {
            if (_document.Edits.Rotation % 180 != 0) ratio = 1 / ratio;
            var sourceRatio = (double)_document.Width / _document.Height;
            var left = (float)Math.Min(.4999, Math.Max(0, (1 - ratio / sourceRatio) / 2));
            var top = (float)Math.Min(.4999, Math.Max(0, (1 - sourceRatio / ratio) / 2));
            Change(v => v with { CropLeft = left, CropTop = top, CropRight = 1 - left, CropBottom = 1 - top });
        }
        SyncEdits();
        _syncing = true; CropPreset.SelectedIndex = selected; _syncing = false;
    }

    private void OnEnhance(object? sender, RoutedEventArgs e)
    {
        if (_document is null) return;
        FlushAdjustments();
        using var sample = _document.Render(180);
        double total = 0;
        for (int y = 0; y < sample.Height; y++)
            for (int x = 0; x < sample.Width; x++)
            {
                var p = sample.GetPixel(x, y); total += .2126 * p.Red + .7152 * p.Green + .0722 * p.Blue;
            }
        var correction = (float)((120 - total / (sample.Width * sample.Height)) / 150);
        Change(v => v with { Exposure = Math.Clamp(v.Exposure + correction, -1, 1),
            Contrast = Math.Clamp(v.Contrast + .12f, -1, 1), Saturation = Math.Clamp(v.Saturation + .08f, -1, 1) });
    }

    private void OnReset(object? sender, RoutedEventArgs e)
    {
        _adjustTimer.Stop();
        CompareToggle.IsChecked = false;
        ResizeToggle.IsChecked = false;
        Change(_ => new PhotoEdits());
        SyncEdits();
    }

    private void OnUndo(object? sender, RoutedEventArgs e)
    {
        FlushAdjustments(); CompareToggle.IsChecked = false;
        _document?.Undo(); SyncEdits(); Render();
    }

    private void OnRedo(object? sender, RoutedEventArgs e)
    {
        FlushAdjustments(); CompareToggle.IsChecked = false;
        _document?.Redo(); SyncEdits(); Render();
    }

    private void OnEditToggle(object? sender, RoutedEventArgs e)
    {
        if (EditPanel is null) return;
        EditPanel.IsVisible = EditToggle.IsChecked == true;
        if (EditPanel.IsVisible) StopSlideshow();
    }

    private void UpdateExportDimensions()
    {
        if (_document is null || _syncingResize) return;
        var size = EditedSize();
        _syncingResize = true;
        if (ResizeToggle.IsChecked != true)
        {
            ExportWidth.Value = Math.Min(30000, size.Width);
            ExportHeight.Value = Math.Min(30000, size.Height);
        }
        else if (KeepAspectRatio.IsChecked == true && ExportWidth.Value is { } width)
            ExportHeight.Value = Math.Clamp((int)Math.Round((double)width * size.Height / size.Width), 1, 30000);
        _syncingResize = false;
    }

    private void OnResizeToggled(object? sender, RoutedEventArgs e)
    {
        if (ResizeFields is null) return;
        ResizeFields.IsEnabled = ResizeToggle.IsChecked == true;
        UpdateExportDimensions(); UpdateViewerControls();
    }

    private void OnAspectRatioChanged(object? sender, RoutedEventArgs e) => UpdateExportDimensions();

    private void OnExportSizeChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_syncingResize || _document is null || ResizeToggle.IsChecked != true || KeepAspectRatio.IsChecked != true || e.NewValue is null) return;
        var size = EditedSize();
        _syncingResize = true;
        if (sender == ExportWidth)
            ExportHeight.Value = Math.Clamp((int)Math.Round((double)e.NewValue * size.Height / size.Width), 1, 30000);
        else ExportWidth.Value = Math.Clamp((int)Math.Round((double)e.NewValue * size.Width / size.Height), 1, 30000);
        _syncingResize = false;
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_document is null || _saving || _opening) return;
        if (!CommitAdjustments()) return;
        if (ResizeToggle.IsChecked == true && !CommitFields(ExportWidth, ExportHeight)) return;
        FlushAdjustments();
        int? width = ResizeToggle.IsChecked == true && ExportWidth.Value is { } w ? (int)w : null;
        int? height = ResizeToggle.IsChecked == true && ExportHeight.Value is { } h ? (int)h : null;
        if (ResizeToggle.IsChecked == true && (!width.HasValue || !height.HasValue || (long)width * height > 100_000_000))
        {
            Status.Text = "Enter a width and height, up to 100 megapixels in total.";
            return;
        }
        StopSlideshow(); _saving = true; UpdateViewerControls();
        try
        {
            var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save photo copy", SuggestedFileName = Path.GetFileNameWithoutExtension(_path) + "-edited.png",
                DefaultExtension = "png", ShowOverwritePrompt = true,
                FileTypeChoices = new[] { new FilePickerFileType("PNG image") { Patterns = new[] { "*.png" } },
                    new FilePickerFileType("JPEG image") { Patterns = new[] { "*.jpg", "*.jpeg" } } }
            });
            if (target?.TryGetLocalPath() is not { } path) return;
            var document = _document;
            Status.Text = "Saving your photo…";
            await Task.Run(() => document.Export(path, width, height));
            document.MarkSaved();
            Status.Text = "Saved “" + Path.GetFileName(path) + "”";
            ToolTip.SetTip(Status, path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            Status.Text = "Couldn’t save this copy. " + ex.Message;
        }
        finally { _saving = false; UpdateViewerControls(); }
    }

    private async void OnCopyText(object? sender, RoutedEventArgs e)
    {
        if (_document is null || _ocr is not null) return;
        FlushAdjustments();
        var document = _document;
        var sourcePath = _path;
        var path = Path.Combine(Path.GetTempPath(), "daisy-ocr-" + Guid.NewGuid().ToString("N") + ".png");
        _ocr = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = _ocr.Token;
        OcrButton.IsEnabled = false;
        OcrLabel.Text = "Reading…";
        Status.Text = "Recognizing text on this device…";
        bool Current() => !_closed && _path == sourcePath && !token.IsCancellationRequested;
        try
        {
            await Task.Run(() =>
            {
                using var bitmap = document.Render(4000);
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                using var stream = File.Create(path);
                data.SaveTo(stream);
            }, token);
            using var process = new Process { StartInfo = new ProcessStartInfo("tesseract")
                { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false } };
            process.StartInfo.ArgumentList.Add(path); process.StartInfo.ArgumentList.Add("stdout");
            process.Start();
            using var registration = token.Register(() =>
            {
                try { process.Kill(true); }
                catch (Exception ex) when (ex is InvalidOperationException or global::System.ComponentModel.Win32Exception) { }
            });
            var output = process.StandardOutput.ReadToEndAsync(token);
            var error = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);
            var text = (await output).Trim(); await error;
            if (process.ExitCode != 0) throw new IOException("Text recognition failed. Check that English language data is installed.");
            if (Current())
            {
                if (text.Length == 0) Status.Text = "No readable text found in this photo.";
                else if (Clipboard is { } clipboard)
                {
                    await clipboard.SetTextAsync(text);
                    if (Current()) Status.Text = $"Copied {text.Length:N0} characters to the clipboard";
                }
                else Status.Text = "The clipboard is unavailable. Try again in a desktop session.";
            }
        }
        catch (global::System.ComponentModel.Win32Exception)
        {
            if (Current()) Status.Text = "Text recognition needs Tesseract with English language data installed.";
        }
        catch (OperationCanceledException)
        {
            if (!_closed && _path == sourcePath) Status.Text = "Text recognition timed out. Try a smaller crop.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            if (Current()) Status.Text = "Couldn’t recognize text. " + ex.Message;
        }
        finally
        {
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            _ocr?.Dispose(); _ocr = null;
            if (!_closed) { OcrButton.IsEnabled = true; OcrLabel.Text = "Copy text"; }
        }
    }

    private void ToggleFavorite(string path)
    {
        if (!_favorites.Add(path)) _favorites.Remove(path);
        Persist("favorites", string.Join('\n', _favorites.Order(StringComparer.Ordinal)));
        UpdateCounts();
    }

    private void UpdateFavorite()
    {
        var favorite = _favorites.Contains(_path);
        FavoriteButton.IsChecked = favorite;
        ToolTip.SetTip(FavoriteButton, favorite ? "Remove from favorites" : "Add to favorites");
        AutomationProperties.SetName(FavoriteButton, favorite ? "Remove from favorites" : "Add to favorites");
    }

    private void OnFavorite(object? sender, RoutedEventArgs e) { ToggleFavorite(_path); UpdateFavorite(); }

    private async Task<bool> ReturnToLibrary()
    {
        if (_saving || _opening) return false;
        if (!CommitAdjustments(discardInvalidDraft: true)) return false;
        FlushAdjustments();
        if (_document?.HasUnsavedChanges == true && !await ConfirmDiscard()) return false;
        StopSlideshow(); _ocr?.Cancel(); _openGeneration++; _renderGeneration++;
        _document?.Dispose(); _document = null;
        ReleaseViewerPreview();
        ShowViewer(false); _renderBusyTimer.Stop(); RenderProgress.IsVisible = false;
        return true;
    }

    private async void OnBack(object? sender, RoutedEventArgs e)
    {
        if (!await ReturnToLibrary()) return;
        await RefreshLibrary();

    }

    private async void OnLibrary(object? sender, RoutedEventArgs e)
    {
        _favoritesOnly = false; Heading.Text = "Library";
        LibraryButton.Classes.Set("Active", true); FavoritesButton.Classes.Set("Active", false);
        _atLibraryEnd = true;
        await RefreshLibrary();
    }

    private async void OnFavorites(object? sender, RoutedEventArgs e)
    {
        _favoritesOnly = true; Heading.Text = "Favorites";
        FavoritesButton.Classes.Set("Active", true); LibraryButton.Classes.Set("Active", false);
        _atLibraryEnd = true;
        await RefreshLibrary();
    }

    private void OnEmptyAction(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(SearchBox.Text)) SearchBox.Text = "";
        else if (_favoritesOnly) OnLibrary(sender, e);
        else OnFolder(sender, e);
    }

    private async void OnFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose photo folder", AllowMultiple = false });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder) await LoadFolder(folder);
    }

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (_saving || _opening) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open photo", AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("Photos") { Patterns = Extensions.Select(x => "*" + x).ToArray() } }
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) await OpenExternalPhoto(path);
    }

    private async void OnRefresh(object? sender, RoutedEventArgs e) => await LoadFolder(_folder);
    private async void OnSortChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (_stateDirectory is not null) Persist("sort-v3", SortBox.SelectedIndex.ToString());
        _atLibraryEnd = true;
        await RefreshLibrary();
    }

    private void OnTileSize(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready) return;
        var index = Tiles.FirstVisibleIndex;
        Tiles.RequestedSize = SizeSlider.Value;
        Tiles.UpdateLayout();
        if (_atLibraryEnd) PinLibraryEnd();
        else LibraryScroll.Offset = new Vector(0, Tiles.OffsetForIndex(index));
        ResizeTiles(); _sizeTimer.Stop(); _sizeTimer.Start();
    }
    private void DismissSearchFocus()
    {
        if (SearchBox.IsKeyboardFocusWithin) LibraryWorkspace.Focus();
    }
    private bool IsAtLibraryEnd() => LibraryScroll.Extent.Height - LibraryScroll.Viewport.Height - LibraryScroll.Offset.Y <= 2;
    private void PinLibraryEnd()
    {
        if (!_ready || !_atLibraryEnd || _closed || !LibraryWorkspace.IsVisible) return;
        _pendingLibraryOffset = null;
        var end = Math.Max(0, LibraryScroll.Extent.Height - LibraryScroll.Viewport.Height);
        if (Math.Abs(LibraryScroll.Offset.Y - end) < .1) return;
        _adjustingLibraryScroll = true;
        LibraryScroll.Offset = new Vector(0, end);
        Tiles.SetViewport(LibraryScroll.Offset, LibraryScroll.Viewport);
        _adjustingLibraryScroll = false;
    }
    private void ResizeTiles()
    {
        if (Tiles is null) return;
        Tiles.SetViewport(LibraryScroll.Offset, LibraryScroll.Viewport);
    }
    private void ReleaseViewerPreview()
    {
        PhotoImage.Source = null;
        if (_previewLease is not null) { _previewLease.Dispose(); _previewLease = null; }
        else _preview?.Dispose();
        _preview = null;
    }
    private void PrefetchNeighbors()
    {
        var index = _viewPaths.IndexOf(_path);
        foreach (var neighbor in new[] { index + 1, index - 1 })
            if (neighbor >= 0 && neighbor < _viewPaths.Count) _ = WarmPreview(_viewPaths[neighbor]);
    }
    private async Task WarmPreview(string path)
    {
        try { using var lease = await _images.AcquireAsync(path, 2048); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }
    }

    private async Task Navigate(int delta)
    {
        StopSlideshow();
        var next = _viewPaths.IndexOf(_path) + delta;
        if (next >= 0 && next < _viewPaths.Count) await OpenPhoto(_viewPaths[next]);
    }

    private async void OnPrevious(object? sender, RoutedEventArgs e) => await Navigate(-1);
    private async void OnNext(object? sender, RoutedEventArgs e) => await Navigate(1);
    private void OnFit(object? sender, RoutedEventArgs e) { _fit = true; Fit(); }
    private void OnActual(object? sender, RoutedEventArgs e) { _fit = false; ZoomSlider.Value = 100; ApplyZoom(); Render(); }
    private void OnZoom(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingZoom) return;
        var wasFit = _fit;
        _fit = false;
        if (wasFit) Render();
        if (PhotoImage is null || _preview is null) return;
        var point = _zoomAnchor ?? new Point(ImageScroll.Bounds.Width / 2, ImageScroll.Bounds.Height / 2);
        var origin = PhotoImage.TranslatePoint(default, ImageScroll) ?? default;
        var x = Math.Clamp((point.X - origin.X) / Math.Max(1, PhotoImage.Bounds.Width), 0, 1);
        var y = Math.Clamp((point.Y - origin.Y) / Math.Max(1, PhotoImage.Bounds.Height), 0, 1);
        ApplyZoom();
        ImageScroll.UpdateLayout();
        var nextOrigin = PhotoImage.TranslatePoint(default, ImageScroll) ?? default;
        ImageScroll.Offset += new Vector(nextOrigin.X + x * PhotoImage.Bounds.Width - point.X,
            nextOrigin.Y + y * PhotoImage.Bounds.Height - point.Y);
    }

    private void OnZoomWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_fit && (Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) || _wheelSwipe != 0 && e.IsScrollEnd))
        {
            e.Handled = true;
            if (_settling || _opening || _panStart is not null) return;
            if (e.IsPrecise)
            {
                var time = e.Timestamp > 0 ? (long)e.Timestamp : Environment.TickCount64;
                var delta = e.GetScrollDelta().X;
                if (_wheelSwipe == 0) _swipeVelocity.Reset();
                _swipeVelocity.Add(delta, time);
                _wheelSwipe = Math.Clamp(_wheelSwipe + delta, -ImageScroll.Viewport.Width, ImageScroll.Viewport.Width);
                RenderSwipe(_wheelSwipe); _swipeIdle.Stop(); _swipeIdle.Start();
                if (e.IsScrollEnd) { _swipeIdle.Stop(); var offset = _wheelSwipe; _wheelSwipe = 0; _ = SettleSwipe(offset, _swipeVelocity.VelocityAt(time)); }
            }
            else if ((DateTime.UtcNow - _lastSwipe).TotalMilliseconds > 450)
            {
                _lastSwipe = DateTime.UtcNow; _ = Navigate(e.Delta.X > 0 ? -1 : 1);
            }
            return;
        }
        if (e.Delta.Y == 0) return;
        _zoomAnchor = e.GetPosition(ImageScroll);
        try { ZoomSlider.Value = Math.Clamp(ZoomSlider.Value * (e.Delta.Y > 0 ? 1.15 : 1 / 1.15), 10, 400); }
        finally { _zoomAnchor = null; }
        e.Handled = true;
    }

    private void OnImageDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_fit) OnActual(sender, e); else OnFit(sender, e);
        e.Handled = true;
    }

    private void OnImagePressed(object? sender, PointerPressedEventArgs e)
    {
        if (_settling || _opening || !e.GetCurrentPoint(PhotoImage).Properties.IsLeftButtonPressed) return;
        PhotoImage.Focus();

        _swipeGeneration++; _lastDragX = 0; _swipeVelocity.Reset();
        _panStart = e.GetPosition(ImageScroll); _panOffset = ImageScroll.Offset;
        e.Pointer.Capture(PhotoImage);
        PhotoImage.Cursor = new Cursor(StandardCursorType.SizeAll);
    }

    private void OnImageMoved(object? sender, PointerEventArgs e)
    {
        if (_panStart is not { } point) return;
        var delta = e.GetPosition(ImageScroll) - point;
        _swipeVelocity.Add(delta.X - _lastDragX, Environment.TickCount64); _lastDragX = delta.X;
        if (_fit && Math.Abs(delta.X) > Math.Abs(delta.Y)) RenderSwipe(delta.X);
        else ImageScroll.Offset = _panOffset - delta;
    }

    private async void OnImageReleased(object? sender, PointerReleasedEventArgs e)
    {
        var delta = _panStart is { } start ? e.GetPosition(ImageScroll) - start : default;
        var velocity = _swipeVelocity.VelocityAt(Environment.TickCount64);
        _panStart = null; e.Pointer.Capture(null); PhotoImage.Cursor = null;
        if (_fit) await SettleSwipe(Math.Abs(delta.X) > Math.Abs(delta.Y) * 1.2 ? delta.X : 0, velocity);
    }
    private void RenderSwipe(double offset)
    {
        var direction = offset < 0 ? 1 : -1;
        var index = _viewPaths.IndexOf(_path) + direction;
        var valid = index >= 0 && index < _viewPaths.Count;
        if (index != _neighborIndex)
        {
            NeighborImage.Source = null; _neighborLease?.Dispose(); _neighborLease = null; _neighborIndex = index;
            if (valid) _neighborLease = _images.TryAcquire(_viewPaths[index], 2048, true);
            NeighborImage.Source = _neighborLease?.Bitmap;
        }
        var visible = valid ? offset : 80 * offset / (Math.Abs(offset) + 80);
        _swipeTransform.X = visible;
        _neighborTransform.X = visible + direction * ImageScroll.Viewport.Width;
        NeighborImage.IsVisible = valid && _neighborLease is not null;
    }
    private async Task SettleSwipe(double offset, double velocity)
    {
        if (_settling || _closed) return;
        _settling = true;
        var direction = offset < 0 ? 1 : -1;
        var index = _viewPaths.IndexOf(_path) + direction;
        var navigate = index >= 0 && index < _viewPaths.Count && !_opening &&
            DaisyOS.Shell.Services.LauncherSwipePhysics.ShouldCommit(offset, velocity, ImageScroll.Viewport.Width);
        try
        {
            RenderSwipe(offset);
            await AnimateSwipe(navigate ? -direction * ImageScroll.Viewport.Width : 0, 180);
            if (navigate) await Navigate(direction);
        }
        finally
        {
            _swipeTransform.X = 0; NeighborImage.IsVisible = false; NeighborImage.Source = null;
            _neighborLease?.Dispose(); _neighborLease = null; _neighborIndex = -1; _settling = false;
        }
    }
    private Task AnimateSwipe(double target, int milliseconds)
    {
        if (Application.Current is DaisyOS.Shell.App { ReduceMotionEnabled: true }) { RenderSwipe(target); return Task.CompletedTask; }
        var completion = new TaskCompletionSource();
        var generation = ++_swipeGeneration;
        var from = _swipeTransform.X; TimeSpan? start = null;
        void Frame(TimeSpan now)
        {
            if (_closed || generation != _swipeGeneration) { completion.TrySetResult(); return; }
            start ??= now;
            var t = Math.Clamp((now - start.Value).TotalMilliseconds / milliseconds, 0, 1);
            RenderSwipe(from + (target - from) * (1 - Math.Pow(1 - t, 3)));
            if (t >= 1) completion.TrySetResult(); else RequestAnimationFrame(Frame);
        }
        RequestAnimationFrame(Frame); return completion.Task;
    }

    private void StopSlideshow()
    {
        _slideshow.Stop();
        if (SlideshowButton is null) return;
        SlideshowButton.IsChecked = false; SlideshowIcon.Icon = "play";
        ToolTip.SetTip(SlideshowButton, "Start slideshow");
        AutomationProperties.SetName(SlideshowButton, "Start slideshow");
    }

    private void OnSlideshow(object? sender, RoutedEventArgs e)
    {
        if (_slideshow.IsEnabled) { StopSlideshow(); Status.Text = "Slideshow paused"; return; }
        FlushAdjustments();
        if (_document?.HasUnsavedChanges == true || _viewPaths.Count < 2) { StopSlideshow(); return; }
        _slideshow.Start(); SlideshowButton.IsChecked = true; SlideshowIcon.Icon = "pause";
        ToolTip.SetTip(SlideshowButton, "Pause slideshow");
        AutomationProperties.SetName(SlideshowButton, "Pause slideshow");
        Status.Text = "Slideshow · A photo every 4 seconds";
    }

    private void OnFullscreen(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;

    private void UpdateFullscreen()
    {
        if (FullscreenButton is null) return;
        var fullscreen = WindowState == WindowState.FullScreen;
        FullscreenButton.IsChecked = fullscreen;
        FullscreenIcon.Icon = fullscreen ? "arrow-shrink" : "full-screen";
        ToolTip.SetTip(FullscreenButton, fullscreen ? "Exit full screen (F11)" : "Full screen (F11)");
        AutomationProperties.SetName(FullscreenButton, fullscreen ? "Exit full screen" : "Full screen");
    }

    private void OnSidebarTitlePressed(object? sender, PointerPressedEventArgs e) => SystemAppWindowChrome.HandleTitleBarPress(this, e);

    private void OnFloatingHeaderKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control control || TopLevel.GetTopLevel(control) == this) return;
        var shortcut = e.Key == Key.F11 || (e.Key == Key.Escape && WindowState == WindowState.FullScreen) ||
            (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.O or Key.F);
        if (!shortcut) return;
        // Native popup surfaces have their own input root. Forward application shortcuts
        // through the owner so shared fullscreen chrome and restore state remain authoritative.
        var forwarded = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = e.Key, KeyModifiers = e.KeyModifiers };
        RaiseEvent(forwarded);
        e.Handled = forwarded.Handled;
    }

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        if (_saving || _opening) return;
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (control && e.Key == Key.O) { OnOpen(sender, e); e.Handled = true; return; }
        if (control && e.Key == Key.F && !Viewer.IsVisible) { SearchBox.FocusInput(); e.Handled = true; return; }
        if (!Viewer.IsVisible) return;
        if (control && e.Key == Key.S) { OnSave(sender, e); e.Handled = true; return; }
        if (e.Key == Key.Escape)
        {
            if (WindowState == WindowState.FullScreen) WindowState = WindowState.Normal;
            else OnBack(sender, e);
            e.Handled = true; return;
        }
        if (control && e.Key == Key.Z)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) OnRedo(sender, e); else OnUndo(sender, e);
            e.Handled = true; return;
        }
        if (control && e.Key == Key.Y) { OnRedo(sender, e); e.Handled = true; return; }
        if (e.Source is Visual visual && (visual is TextBox or Slider or DaisyNumberField or ComboBox ||
            visual.GetVisualAncestors().Any(v => v is TextBox or Slider or DaisyNumberField or ComboBox))) return;
        if (e.Key == Key.Space && (e.Source == PhotoImage || e.Source == this)) { OnSlideshow(sender, e); e.Handled = true; return; }
        if (e.Key == Key.Left) { await Navigate(-1); e.Handled = true; }
        if (e.Key == Key.Right) { await Navigate(1); e.Handled = true; }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_saving) { e.Cancel = true; Status.Text = "Finishing your saved copy…"; return; }
        if (_discardOnClose || _document is null) return;
        CommitAdjustments(discardInvalidDraft: true);
        FlushAdjustments();
        if (!_document.HasUnsavedChanges) return;
        e.Cancel = true;
        if (await ConfirmDiscard()) { _discardOnClose = true; Close(); }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true; _renderGeneration++; _scanGeneration++; _thumbnailGeneration++; _openGeneration++;
        _searchTimer.Stop(); _sizeTimer.Stop(); _slideshow.Stop(); _adjustTimer.Stop(); _renderBusyTimer.Stop(); _ocr?.Cancel(); _chrome.Dispose();
        ReleaseViewerPreview(); _document?.Dispose();
        _toastTimer.Stop(); _swipeIdle.Stop(); NeighborImage.Source = null; _neighborLease?.Dispose(); Tiles.Clear(); _images.Dispose();
        base.OnClosed(e);
    }
}
