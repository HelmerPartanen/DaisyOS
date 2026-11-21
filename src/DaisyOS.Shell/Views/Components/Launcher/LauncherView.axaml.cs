using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DaisyOS.Shell.ViewModels;
using DaisyOS.Shell.Services;
using DaisyOS.Shell.Services.Motion;
using DaisyOS.System.Power;
using DaisyOS.System.Processes;

namespace DaisyOS.Shell.Views.Components.Launcher;

public partial class LauncherView : UserControl
{
    private async void OnSearchSettingClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.ToggleSwitch { DataContext: SettingSearchResultViewModel setting })
        {
            e.Handled = true;
            await setting.ToggleAsync();
        }
    }

    private void OnUniversalResultLoaded(object? sender, RoutedEventArgs e) => RegisterUniversalIcon(sender as Control);
    private void OnUniversalResultDataContextChanged(object? sender, EventArgs e)
    {
        if (sender is Control { IsLoaded: true } control) RegisterUniversalIcon(control);
    }
    private void RegisterUniversalIcon(Control? control)
    {
        if (control?.DataContext is UniversalSearchResultViewModel { Application: { } item })
            _icons.Register(item, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }
    private void OnUniversalResultPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: UniversalSearchResultViewModel { Result.Payload: DaisyOS.Core.Search.ApplicationSearchPayload payload } })
        {
            _activationApp = payload.ApplicationId;
            _activationToken = Avalonia.Wayland.WaylandActivation.RequestAsync(e, payload.ApplicationId.Replace(".desktop", ""));
        }
    }
    private async void OnUniversalResultClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: UniversalSearchResultViewModel result })
        {
            e.Handled = true;
            ViewModel.SelectedUniversalResult = result;
            await ActivateUniversalAsync(result);
        }
    }
    private async Task ActivateUniversalAsync(UniversalSearchResultViewModel result)
    {
        if (!ViewModel.HasCurrentSearchResults)
        {
            await ViewModel.SearchReady;
            if (!ViewModel.HasCurrentSearchResults) return;
            var current = ViewModel.UniversalResults.FirstOrDefault(row => row.Result.ProviderId == result.Result.ProviderId && row.Result.Id == result.Result.Id);
            if (current is null) return;
            result = current;
        }
        if (result.HasSetting && result.Setting is { } setting)
        {
            if (setting.IsBoolean) await setting.ToggleAsync();
            else if (setting.IsChoice)
            {
                var list = this.FindControl<ListBox>("UniversalSearchList");
                list?.ScrollIntoView(result);
                list?.UpdateLayout();
                var container = list?.ContainerFromIndex(ViewModel.UniversalResults.IndexOf(result));
                var selector = container?.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault();
                if (selector is not null) { selector.Focus(); selector.IsDropDownOpen = true; }
            }
            return;
        }
        if (result.Result.Payload is DaisyOS.Core.Search.ApplicationSearchPayload payload &&
            ViewModel.AllApps.FirstOrDefault(item => item.App.Id == payload.ApplicationId) is { } app)
            await LaunchItemAsync(app);
        else
        {
            await result.ActivateAsync();
            if (result.Error is null && result.CanActivate && result.Result.Type != DaisyOS.Core.Search.SearchResultType.Calculator)
                AppLaunchRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private static readonly Easing StageEnterEasing = new SplineEasing(0.16, 1.0, 0.3, 1.0);
    private static readonly Easing StageExitEasing = new CubicEaseIn();

    private Task<string>? _activationToken;
    private string? _activationApp;
    private readonly InstalledApplicationService _installedApplications = new();
    private readonly DaisyOS.Shell.Services.Diagnostics.LauncherIconLoader _icons = new();
    private CancellationTokenSource? _animationCts;
    private CancellationTokenSource? _stageAnimationCts;
    private readonly Border _launcherRoot;
    private readonly Grid _launcherStage;
    private readonly Grid _pageViewport;
    private ItemsControl _applicationGrid;
    private ItemsControl _outgoingPageGrid;
    internal ItemsControl CurrentPageGrid => _applicationGrid;
    internal ItemsControl NeighbourPageGrid => _outgoingPageGrid;
    private Border? _powerMenu;
    private Border? _appContextMenu;
    private readonly MenuItem? _appContextUninstallItem;
    private Button? _contextMenuButton;
    private LauncherItemViewModel? _contextMenuItem;
    private bool _iconsReclaimed;
    private bool _preparingOpen;
    public bool IsOpen { get; private set; }
    public event EventHandler<bool>? OpenStateChanged;
    public event EventHandler<bool>? PowerMenuVisibilityChanged;
    public event EventHandler<bool>? AppContextMenuVisibilityChanged;
    public event EventHandler? BackdropStyleChanged;
    public bool UseSolidBackdrop { get; private set; }
    public bool IsPowerMenuVisible => (_powerMenu ?? this.FindControl<Border>("MenuBlurHost"))?.IsVisible == true;
    public bool IsAppContextMenuVisible => (_appContextMenu ?? this.FindControl<Border>("LauncherAppContextMenuHost"))?.IsVisible == true;

    /// <summary>
    /// Gaming mode and fullscreen clients use an opaque panel. A
    /// KWin blur sample is unnecessary there and competes with the game for
    /// GPU time; the translucent role is only used on the desktop.
    /// </summary>
    public void SetSolidBackdrop(bool solid)
    {
        if (UseSolidBackdrop == solid) return;
        UseSolidBackdrop = solid;
        var fill = this.FindControl<Border>("LauncherPanelClip");
        fill?.Classes.Set("SolidBackdrop", solid);
        BackdropStyleChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>True when the pointer landed inside the launcher content.</summary>
    public bool IsWithinInteractiveContent(Visual source) =>
        this.FindControl<Grid>("LauncherInteractiveContent") is { } content &&
        IsWithin(source, content);

    /// <summary>
    /// True when the pointer landed on live launcher chrome. Everything else is
    /// the dismissal backdrop, including the area around the centred column.
    /// </summary>
    public bool IsWithinInteractiveSurface(Visual source) =>
        (_launcherRoot is { } frame && IsWithin(source, frame)) ||
        (this.FindControl<Border>("MenuBlurHost") is { } powerMenu && IsWithin(source, powerMenu)) ||
        (this.FindControl<Border>("LauncherAppContextMenuHost") is { } appMenu && IsWithin(source, appMenu));

    private static bool IsWithin(Visual source, Visual target) =>
        ReferenceEquals(source, target) ||
        source.GetVisualAncestors().Any(ancestor => ReferenceEquals(ancestor, target));

    private TimeSpan ResolveLauncherDuration(bool entering)
    {
        if (Application.Current is App { ReduceMotionEnabled: true })
            return TimeSpan.Zero;
        var key = entering ? "MotionDurationShellEnter" : "MotionDurationShellExit";
        if (Resources.TryGetResource(key, ActualThemeVariant, out var localOverride) && localOverride is TimeSpan overridden)
            return overridden;
        return GuiMotion.ShellSlideDuration(this, entering);
    }

    private void AnimateStage(bool entering, TimeSpan duration, bool immediate = false)
    {
        var stage = _launcherStage;
        if (stage is null) return;

        var startScale = entering ? 0.972 : 1.0;
        var startY = entering ? 14.0 : 0.0;
        if (_stageAnimationCts is not null && stage.RenderTransform is { } existing)
        {
            startScale = existing.Value.M11;
            startY = existing.Value.M32;
        }

        _stageAnimationCts?.Cancel();
        _stageAnimationCts?.Dispose();
        _stageAnimationCts = null;

        if (immediate || duration <= TimeSpan.Zero || TopLevel.GetTopLevel(this) is not { } host)
        {
            stage.RenderTransform = null;
            return;
        }

        var cts = new CancellationTokenSource();
        _stageAnimationCts = cts;
        var targetScale = entering ? 1.0 : 0.985;
        var targetY = entering ? 0.0 : 8.0;
        var easing = entering ? StageEnterEasing : StageExitEasing;
        TimeSpan? lastFrame = null;
        var elapsedSeconds = 0d;
        var totalSeconds = duration.TotalSeconds;

        ApplyStageTransform(stage, startScale, startY);

        void Frame(TimeSpan timestamp)
        {
            if (cts.IsCancellationRequested || !ReferenceEquals(_stageAnimationCts, cts)) return;
            var dt = lastFrame is { } prev ? Math.Max(0, (timestamp - prev).TotalSeconds) : 0;
            lastFrame = timestamp;
            elapsedSeconds += dt;
            if (elapsedSeconds >= totalSeconds)
            {
                _stageAnimationCts = null;
                cts.Dispose();
                stage.RenderTransform = entering ? null : CreateStageTransform(targetScale, targetY);
                return;
            }

            var t = easing.Ease(Math.Clamp(elapsedSeconds / totalSeconds, 0, 1));
            var s = startScale + (targetScale - startScale) * t;
            var y = startY + (targetY - startY) * t;
            ApplyStageTransform(stage, s, y);
            host.RequestAnimationFrame(Frame);
        }

        host.RequestAnimationFrame(Frame);
    }

    private static TransformGroup CreateStageTransform(double scale, double translateY)
    {
        var group = new TransformGroup();
        group.Children.Add(new ScaleTransform(scale, scale));
        group.Children.Add(new TranslateTransform(0, translateY));
        return group;
    }

    private static void ApplyStageTransform(Control stage, double scale, double translateY)
    {
        if (stage.RenderTransform is TransformGroup { Children.Count: 2 } group &&
            group.Children[0] is ScaleTransform scaleTransform &&
            group.Children[1] is TranslateTransform translateTransform)
        {
            scaleTransform.ScaleX = scale;
            scaleTransform.ScaleY = scale;
            translateTransform.Y = translateY;
            return;
        }
        stage.RenderTransform = CreateStageTransform(scale, translateY);
    }

    public async void AnimateIn(bool interactive = false)
    {
        CancelInteractiveReveal();
        _animationCts?.Cancel();
        _animationCts?.Dispose();
        var cts = new CancellationTokenSource();
        _animationCts = cts;
        IsOpen = true;
        CancelPageDrag();
        // Reset the page before revealing the launcher. Opening should not
        // construct and animate an outgoing page underneath its own reveal.
        _preparingOpen = true;
        try { ViewModel.GoToPage(0); }
        finally { _preparingOpen = false; }

        var content = _launcherRoot;

        if (!IsVisible)
        {
            // Scale/opacity reveals do not need a synchronous layout pass.
            // Let the normal render transaction measure newly visible content.
            Opacity = 0;
            IsVisible = true;
        }

        var duration = interactive ? TimeSpan.Zero : ResolveLauncherDuration(entering: true);
        if (content is not null)
        {
            _ = GuiMotion.SetScaleVisibleAsync(
                this,
                content,
                true,
                closedScale: 1.0,
                durationOverride: duration,
                immediate: interactive,
                easingOverride: StageEnterEasing);
        }
        AnimateStage(entering: true, duration);

        ViewModel.ResetSelection();
        Opacity = 1;
        OpenStateChanged?.Invoke(this, true);

        try
        {
            await ViewModel.ApplicationsReady;
            ScheduleCatalogIconPreload();
        }
        catch (Exception error)
        {
            global::System.Console.Error.WriteLine($"[daisy-launcher] Could not prepare launcher icons: {error.Message}");
        }
        if (!ReferenceEquals(_animationCts, cts) || !IsOpen) return;
        _animationCts = null;
        cts.Dispose();
    }

    public void CloseImmediate()
    {
        CancelInteractiveReveal();
        IsOpen = false;
        CancelPageDrag();
        _animationCts?.Cancel();
        _animationCts?.Dispose();
        _animationCts = null;
        AnimateStage(entering: false, TimeSpan.Zero, immediate: true);

        var content = _launcherRoot;
        if (content is not null)
        {
            _ = GuiMotion.SetScaleVisibleAsync(
                this,
                content,
                false,
                immediate: true,
                closedScale: 1.0);
        }
        CloseSearchChoiceMenu();
        ClosePowerMenu();
        CloseAppContextMenu();

        Opacity = 0;
        IsVisible = false;
        OpenStateChanged?.Invoke(this, false);
    }

    public async void AnimateOut(Action onCompleted)
    {
        CancelInteractiveReveal();
        if (!IsOpen)
        {
            if (_animationCts != null)
            {
                return;
            }

            onCompleted();
            return;
        }

        IsOpen = false;
        CancelPageDrag();
        OpenStateChanged?.Invoke(this, false);
        _animationCts?.Cancel();
        _animationCts?.Dispose();
        var cts = new CancellationTokenSource();
        _animationCts = cts;

        var duration = ResolveLauncherDuration(entering: false);
        var content = _launcherRoot;
        AnimateStage(entering: false, duration);

        if (content is not null)
        {
            await GuiMotion.SetScaleVisibleAsync(
                this,
                content,
                false,
                closedScale: 1.0,
                durationOverride: duration,
                easingOverride: StageExitEasing);
        }
        if (!cts.IsCancellationRequested && ReferenceEquals(_animationCts, cts))
        {
            _animationCts = null;
            cts.Dispose();
            AnimateStage(entering: false, TimeSpan.Zero, immediate: true);
            onCompleted();
            OpenStateChanged?.Invoke(this, false);
        }
    }

    public override void Render(Avalonia.Media.DrawingContext context)
    {
        base.Render(context);
        DaisyOS.Shell.Services.Diagnostics.ResponsivenessTrace.Complete("launcher", "launcher.render.pass");
    }

    private void OnTileLoaded(object? sender, RoutedEventArgs e) { if (sender is Button button) RegisterTile(button); }
    private void OnTileUnloaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) button.Tag = null;
    }
    private void OnTileDataContextChanged(object? sender, EventArgs e)
    {
        if (sender is Button button && button.IsLoaded) RegisterTile(button);
    }

    /// <summary>Full reload: purge cache and re-decode everything (theme change).</summary>
    private void ReloadRealizedIcons()
    {
        _icons.Dispose();
        if (ViewModel != null)
        {
            foreach (var item in ViewModel.AllApps) item.IconBitmap = null;
            _catalogIconsDirty = true;
            ScheduleCatalogIconPreload();
        }
        foreach (var button in this.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("LauncherTile") && button.IsLoaded))
        {
            button.Tag = null;
            RegisterTile(button);
        }
    }

    /// <summary>Soft reload: only register tiles that don't have icons yet (visibility restore).</summary>
    private void EnsureRealizedIcons()
    {
        foreach (var button in this.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("LauncherTile") && button.IsLoaded))
            RegisterTile(button);
    }

    private void RegisterTile(Button button)
    {
        if (_iconsReclaimed && !IsOpen) return;
        if (ReferenceEquals(button.Tag, button.DataContext)) return;
        button.Tag = button.DataContext;
        if (button.DataContext is LauncherItemViewModel item)
            _icons.Register(item, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    private bool _catalogIconsDirty = true;
    private bool _catalogPreloadQueued;
    private bool _backgroundWorkSuspended;

    public void SetBackgroundWorkSuspended(bool suspended)
    {
        if (_backgroundWorkSuspended == suspended) return;
        _backgroundWorkSuspended = suspended;
        _catalogIconsDirty = true;
        _icons.SetBackgroundSuspended(suspended, IsOpen ? ViewModel.PageApps : []);
        // Leaving a game does not trigger a catalog decode burst. Visible tiles
        // still register on demand; the next open can preload the catalog.
    }

    private void ScheduleCatalogIconPreload()
    {
        if (_backgroundWorkSuspended || _catalogPreloadQueued || !_catalogIconsDirty) return;
        _catalogPreloadQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _catalogPreloadQueued = false;
            PreloadCatalogIcons();
        }, DispatcherPriority.Background);
    }

    private void PreloadCatalogIcons()
    {
        if (_backgroundWorkSuspended || !_catalogIconsDirty || _iconsReclaimed && !IsOpen) return;
        _catalogIconsDirty = false;
        _iconsReclaimed = false;
        // Queue currently visible page tiles ahead of off-screen pages for instant first-frame icons.
        _icons.Preload(ViewModel.PageApps.Concat(ViewModel.AllApps), TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
    }

    internal void ReclaimHiddenIcons()
    {
        if (IsVisible || IsOpen || _iconsReclaimed) return;
        _iconsReclaimed = true;
        _catalogIconsDirty = true;
        _icons.Dispose();
    }

    public LauncherViewModel ViewModel { get; }
    public event EventHandler? AppLaunchRequested;

    static LauncherView()
    {
        IsVisibleProperty.Changed.AddClassHandler<LauncherView>((view, _) =>
        {
            if (!view.IsVisible)
            {
                view.CancelPageDrag();
                view.CancelInteractiveReveal();
                view.CloseSearchChoiceMenu();
                view.ClosePowerMenu();
                view.CloseAppContextMenu();
            }
        });
    }

    private double _pageWheelDelta;
    private long _lastPageWheelTime;
    private long _lastPageChangeTime;

    private void OnPageViewportSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is not LauncherViewModel model) return;
        model.SetPageLayout(
            (int)(e.NewSize.Width / 136),
            Math.Min(LauncherViewModel.MaxPageRows, (int)(e.NewSize.Height / 128)));
    }

    private void OnPageWheel(object? sender, PointerWheelEventArgs e)
    {
        if (ViewModel.ShowUnifiedSearch || IsWithinFlyout(e.Source as Visual ?? this)) return;
        if (e.IsPrecise)
        {
            _pageStepTarget = null;
            e.Handled = true;
            var time = e.Timestamp > 0 ? (long)e.Timestamp : Environment.TickCount64;
            DragPage(e.GetScrollDelta(), time);
            if (e.IsScrollEnd) SettlePageDrag(time);
            return;
        }
        var now = Environment.TickCount64;
        if (now - _lastPageWheelTime > 160) _pageWheelDelta = 0;
        _lastPageWheelTime = now;
        e.Handled = true;
        if (now - _lastPageChangeTime < 220) return;
        var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
        _pageWheelDelta += delta;
        if (Math.Abs(_pageWheelDelta) < 1) return;
        NavigatePage(ViewModel.PageIndex + (_pageWheelDelta < 0 ? 1 : -1));
        _pageWheelDelta = 0;
        _lastPageChangeTime = now;
    }

    // Discrete mouse input uses the same two page surfaces and settlement as a swipe.
    // Keep the visible page intact until its neighbour has reached the viewport.
    private int? _pageStepTarget;
    private void NavigatePage(int target)
    {
        if (_pageDragging || target == ViewModel.PageIndex || target < 0 || target >= ViewModel.PageCount) return;
        DragPage(new Vector(-Math.Sign(target - ViewModel.PageIndex) * 4, 0), Environment.TickCount64);
        _pageStepTarget = target;
        _pageVelocity.Reset();
        _pageDragOffset = 0;
        RenderPageDrag(0);
        SettlePageDrag(forceCommit: true);
    }

    private readonly DispatcherTimer _pageDragIdle = new() { Interval = TimeSpan.FromMilliseconds(500) };
    internal TimeSpan PageDragIdleTimeout
    {
        get => _pageDragIdle.Interval;
        set => _pageDragIdle.Interval = value;
    }
    private Vector _pageAxisTravel;
    private bool? _pageHorizontal;
    private readonly SwipeVelocityTracker _pageVelocity = new();
    private readonly TranslateTransform _pageCurrentTransform = new();
    private readonly TranslateTransform _pageNeighbourTransform = new();
    private bool _pageDragging;
    private bool _committingDrag;
    private double _pageDragOffset;
    private int _dragNeighbour = -1;
    private int _dragGeneration;
    private double PageStride => Math.Max(1, _pageViewport.Bounds.Width);

    private void DragPage(Vector delta, long now)
    {
        if (ViewModel.PageCount <= 1) return;
        if (!double.IsFinite(delta.X) || !double.IsFinite(delta.Y)) return;
        _pageDragIdle.Stop();
        _pageDragIdle.Start();
        _pageAxisTravel += delta;
        if (_pageHorizontal is null)
        {
            // Ignore initial sensor noise, then keep one axis for the entire swipe.
            if (Math.Max(Math.Abs(_pageAxisTravel.X), Math.Abs(_pageAxisTravel.Y)) < 4) return;
            _pageHorizontal = Math.Abs(_pageAxisTravel.X) >= Math.Abs(_pageAxisTravel.Y);
            delta = _pageAxisTravel;
        }
        var movement = _pageHorizontal.Value ? delta.X : delta.Y;
        if (movement == 0) return;
        _pageVelocity.Add(movement, now);
        if (!_pageDragging)
        {
            ++_pageTransitionGeneration;
            var current = _applicationGrid;
            GuiMotion.Cancel(current);
            GuiMotion.Cancel(_outgoingPageGrid);
            _pageDragOffset = 0;
            _pageDragging = true;
            current.IsHitTestVisible = false;
            CloseAppContextMenu();
        }
        ++_dragGeneration; // Interrupt settling without resetting the finger position.
        _pageDragOffset = Math.Clamp(_pageDragOffset + movement, -PageStride, PageStride);
        RenderPageDrag(_pageDragOffset);
        _pageDragIdle.Stop();
        _pageDragIdle.Start(); // Fallback for devices that do not send axis_stop.
    }

    private void RenderPageDrag(double offset)
    {
        var current = _applicationGrid;
        var neighbour = _outgoingPageGrid;
        var direction = _pageStepTarget is { } target ? Math.Sign(target - ViewModel.PageIndex) : offset < 0 ? 1 : -1;
        var index = _pageStepTarget ?? ViewModel.PageIndex + direction;
        var valid = index >= 0 && index < ViewModel.PageCount;
        var changed = _dragNeighbour != index || neighbour.ItemsSource is null;
        if (changed)
        {
            _dragNeighbour = index;
            neighbour.ItemsSource = valid ? ViewModel.GetPageApps(index) : null;
        }
        neighbour.IsVisible = valid;
        if (valid && changed) neighbour.UpdateLayout();
        // Resist pulling beyond the first or last page.
        var visibleOffset = valid ? offset : 80 * offset / (Math.Abs(offset) + 80);
        current.Opacity = neighbour.Opacity = 1;
        _pageCurrentTransform.X = visibleOffset;
        _pageNeighbourTransform.X = visibleOffset + direction * PageStride;
        current.RenderTransform = _pageCurrentTransform;
        neighbour.RenderTransform = _pageNeighbourTransform;
    }

    private void SettlePageDrag(long? releaseTime = null, bool forceCommit = false)
    {
        _pageDragIdle.Stop();
        if (!_pageDragging)
        {
            _pageAxisTravel = default;
            _pageHorizontal = null;
            return;
        }
        var generation = ++_dragGeneration;
        var from = _pageDragOffset;
        var direction = _pageStepTarget is { } target ? Math.Sign(target - ViewModel.PageIndex) : from < 0 ? 1 : -1;
        var targetPage = _pageStepTarget ?? ViewModel.PageIndex + direction;
        // The idle fallback represents a missing axis_stop, not a stationary finger.
        var velocity = _pageVelocity.VelocityAt(releaseTime ?? _pageVelocity.LastMotionTime);
        // A new swipe can choose a fresh axis even while this one settles.
        _pageHorizontal = null;
        _pageAxisTravel = default;
        _pageVelocity.Reset();
        var commit = (forceCommit || LauncherSwipePhysics.ShouldCommit(from, velocity, PageStride)) &&
            targetPage >= 0 && targetPage < ViewModel.PageCount;
        var to = commit ? -direction * PageStride : 0;
        TimeSpan? start = null;
        void Finish()
        {
            if (generation != _dragGeneration) return;
            _committingDrag = true;
            _pageDragging = false;
            _pageDragOffset = 0;
            if (commit)
            {
                // Keep the page the user is already looking at. Rebinding the
                // old current grid here reused its icon visuals at the exact
                // handoff frame and could flash another application's icon.
                (_applicationGrid, _outgoingPageGrid) = (_outgoingPageGrid, _applicationGrid);
                _dragNeighbour = -1;
                ViewModel.GoToPage(targetPage);
            }
            else OnPageChanged(); // Restore transforms and hit testing even when the index stays unchanged.
            _committingDrag = false;
        }
        if (ResolveLauncherDuration(entering: true) == TimeSpan.Zero || TopLevel.GetTopLevel(this) is not { } host)
        {
            Finish();
            return;
        }
        var settleDuration = GestureSettlement.Duration(to - from, velocity, 120, 240);
        void Frame(TimeSpan time)
        {
            if (generation != _dragGeneration) return;
            if (!IsEffectivelyVisible) { CancelPageDrag(); return; }
            start ??= time;
            var t = Math.Clamp((time - start.Value).TotalMilliseconds / settleDuration, 0, 1);
            _pageDragOffset = Math.Clamp(GestureSettlement.Position(from, to, velocity,
                (time - start.Value).TotalMilliseconds, settleDuration), -PageStride, PageStride);
            RenderPageDrag(_pageDragOffset);
            if (t >= 1) Finish();
            else host.RequestAnimationFrame(Frame);
        }
        host.RequestAnimationFrame(Frame);
    }

    private void CancelPageDrag()
    {
        if (_pageDragging)
        {
            _applicationGrid.RenderTransform = null;
            var neighbour = _outgoingPageGrid;
            neighbour.RenderTransform = null;
            neighbour.IsVisible = false;
            neighbour.ItemsSource = null;
        }
        ++_dragGeneration;
        _pageDragIdle.Stop();
        _pageDragging = false;
        _pageDragOffset = 0;
        _pageHorizontal = null;
        _pageAxisTravel = default;
        _pageVelocity.Reset();
        _dragNeighbour = -1;
        _pageStepTarget = null;
        _applicationGrid.IsHitTestVisible = true;
    }

    private LauncherItemViewModel[] _displayedPage = [];
    private int _displayedPageIndex;
    private int _pageTransitionGeneration;

    private async void OnPageChanged()
    {
        CancelPageDrag();
        var incoming = _applicationGrid;
        var outgoing = _outgoingPageGrid;
        var previous = _displayedPage;
        var direction = Math.Sign(ViewModel.PageIndex - _displayedPageIndex);
        _displayedPageIndex = ViewModel.PageIndex;
        _displayedPage = ViewModel.GetPageApps(ViewModel.PageIndex);
        // A promoted swipe neighbour already owns this exact page snapshot.
        // Avoid resetting its containers or their image sources at settlement.
        if (!ReferenceEquals(incoming.ItemsSource, _displayedPage)) incoming.ItemsSource = _displayedPage;
        var generation = ++_pageTransitionGeneration;
        GuiMotion.Cancel(incoming);
        GuiMotion.Cancel(outgoing);
        incoming.Opacity = 1;
        incoming.RenderTransform = null;
        // Complete recycled tile bindings and arrangement before removing the
        // already-painted neighbour at a swipe commit. No empty grid frame.
        if (IsEffectivelyVisible) incoming.UpdateLayout();
        outgoing.IsVisible = false;
        outgoing.ItemsSource = null;
        UpdatePageIndicators();
        if (_committingDrag || _preparingOpen || direction == 0 || previous.Length == 0 || !IsEffectivelyVisible ||
            TopLevel.GetTopLevel(this) is null || ResolveLauncherDuration(entering: true) == TimeSpan.Zero)
            return;

        CloseAppContextMenu();
        outgoing.ItemsSource = previous;
        outgoing.IsVisible = true;
        outgoing.Opacity = 1;
        outgoing.RenderTransform = null;
        // Realize both pages before the first animated frame. Deferred layout
        // otherwise lets recycled containers briefly disappear during paging.
        outgoing.UpdateLayout();
        // Move only the tiles: the material, search, dots, and footer stay still.
        var duration = TimeSpan.FromMilliseconds(190);
        await Task.WhenAll(
            GuiMotion.SlideOutAsync(outgoing, new Point(-direction * PageStride, 0), duration),
            GuiMotion.SlideInAsync(incoming, new Point(direction * PageStride, 0), duration));
        if (generation != _pageTransitionGeneration) return;
        outgoing.IsVisible = false;
        outgoing.ItemsSource = null;
    }

    private IBrush ResolveIndicatorBrush(bool active)
    {
        var key = active ? "LauncherDotActiveBrush" : "LauncherDotInactiveBrush";
        if (this.TryFindResource(key, ActualThemeVariant, out var resource) && resource is IBrush brush)
            return brush;
        if (this.TryFindResource("ContentPrimaryBrush", ActualThemeVariant, out var fallback) && fallback is IBrush contentBrush)
            return contentBrush;
        return Brushes.Gray;
    }

    private void UpdatePageIndicators()
    {
        var host = this.FindControl<StackPanel>("LauncherPageIndicators");
        if (host is null) return;

        var multiPage = ViewModel.PageCount > 1;
        host.Opacity = multiPage ? 1 : 0;
        host.IsHitTestVisible = multiPage;
        host.IsEnabled = multiPage;
        host.Width = multiPage ? double.NaN : 0;

        var activeBrush = ResolveIndicatorBrush(active: true);
        var inactiveBrush = ResolveIndicatorBrush(active: false);

        const int maxIndicators = 7;
        var indicatorCount = Math.Min(maxIndicators, ViewModel.PageCount);
        var firstPage = Math.Clamp(ViewModel.PageIndex - indicatorCount / 2, 0, ViewModel.PageCount - indicatorCount);
        if (host.Children.Count == indicatorCount && host.Children.FirstOrDefault() is Button { Tag: int first } && first == firstPage)
        {
            for (var i = 0; i < host.Children.Count; i++)
            {
                if (host.Children[i] is Button { Content: Border pill } button)
                {
                    var label = Loc.Format("Page {0} of {1}", firstPage + i + 1, ViewModel.PageCount);
                    Avalonia.Automation.AutomationProperties.SetName(button, label);
                    ToolTip.SetTip(button, label);
                    var isCurrent = firstPage + i == ViewModel.PageIndex;
                    pill.Width = isCurrent ? 20 : 7;
                    pill.Background = isCurrent ? activeBrush : inactiveBrush;
                    pill.Opacity = isCurrent ? 0.95 : 0.75;
                }
            }
            return;
        }

        host.Children.Clear();
        var transitionDuration = ResolveLauncherDuration(entering: true) == TimeSpan.Zero
            ? TimeSpan.Zero
            : TimeSpan.FromMilliseconds(150);

        for (var index = firstPage; index < firstPage + indicatorCount; index++)
        {
            var page = index;
            var isCurrent = index == ViewModel.PageIndex;
            var button = new Button
            {
                Classes = { "LauncherPageDotButton" },
                Tag = index,
                Height = 24,
                Padding = new Thickness(5, 8),
                Content = new Border
                {
                    Width = isCurrent ? 20 : 7,
                    Height = 7,
                    CornerRadius = new CornerRadius(999),
                    Background = isCurrent ? activeBrush : inactiveBrush,
                    Opacity = isCurrent ? 0.95 : 0.75,
                    IsHitTestVisible = false,
                    Transitions = new Transitions
                    {
                        new DoubleTransition { Property = WidthProperty, Duration = transitionDuration, Easing = StageEnterEasing },
                        new DoubleTransition { Property = OpacityProperty, Duration = transitionDuration, Easing = StageEnterEasing }
                    }
                }
            };
            Avalonia.Automation.AutomationProperties.SetName(button, Loc.Format("Page {0} of {1}", index + 1, ViewModel.PageCount));
            ToolTip.SetTip(button, Loc.Format("Page {0} of {1}", index + 1, ViewModel.PageCount));
            button.Click += (_, _) => NavigatePage(page);
            host.Children.Add(button);
        }
    }

    public LauncherView() : this(null) { }

    internal LauncherView(LauncherViewModel? viewModel)
    {
        InitializeComponent();
        _launcherRoot = this.FindControl<Border>("LauncherRootBorder")!;
        _launcherStage = this.FindControl<Grid>("LauncherStage")!;
        _pageViewport = this.FindControl<Grid>("LauncherPageViewport")!;
        _applicationGrid = this.FindControl<ItemsControl>("ApplicationGrid")!;
        _outgoingPageGrid = this.FindControl<ItemsControl>("OutgoingPageGrid")!;
        _pageDragIdle.Tick += (_, _) => SettlePageDrag();
        // This menu is later reparented to a separate native layer surface.
        // Retain named children while the Launcher name scope is still intact.
        _appContextUninstallItem = this.FindControl<MenuItem>("LauncherUninstallMenuItem");
        ActualThemeVariantChanged += (_, _) =>
        {
            ReloadRealizedIcons();
            UpdatePageIndicators();
        };
        _ = new DaisyOS.Shell.Services.Diagnostics.VisualActivityGate(this, visible =>
        {
            if (visible) EnsureRealizedIcons();
        });
        Focusable = true;
        AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(InputElement.PointerReleasedEvent, OnEmptySpacePointerReleased, RoutingStrategies.Tunnel);
        AddHandler(InputElement.LostFocusEvent, OnLostFocus, RoutingStrategies.Tunnel);

        var powerButton = this.FindControl<Button>("PowerButton");
        if (powerButton != null)
        {
            powerButton.LostFocus += (s, e) =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
                    if (focused is not Visual visual || (!IsWithinFlyout(visual) && visual != powerButton))
                    {
                        ClosePowerMenu();
                    }
                }, DispatcherPriority.Input);
            };
        }

        AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.Source is Visual visual)
            {
                var button = visual.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault(b => b.DataContext is LauncherItemViewModel);
                if (button?.DataContext is LauncherItemViewModel target)
                {
                    _activationApp = target.App.Id;
                    _activationToken = Avalonia.Wayland.WaylandActivation.RequestAsync(e, target.App.Id.Replace(".desktop", ""));
                }
            }
        }, RoutingStrategies.Tunnel);

        AddHandler(InputElement.KeyDownEvent, OnLauncherTunnelKeyDown, RoutingStrategies.Tunnel);
        AddHandler(InputElement.TextInputEvent, OnLauncherTunnelTextInput, RoutingStrategies.Tunnel);

        DetachedFromVisualTree += (_, _) => { CancelPageDrag(); CancelInteractiveReveal(); };
        ViewModel = viewModel ?? new LauncherViewModel((Application.Current as App)?.SessionState);
        Loc.RefreshOnChange(this, () => { foreach (var item in ViewModel.AllApps) item.UpdateApp(item.App); _ = ViewModel.ReloadApplicationsAsync(); });
        ViewModel.AllApps.CollectionChanged += (_, _) =>
        {
            _catalogIconsDirty = true;
            ScheduleCatalogIconPreload();
        };
        ScheduleCatalogIconPreload();
        DataContext = ViewModel;
        ViewModel.ClipboardWriter = async text =>
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException("Clipboard is unavailable.");
            await clipboard.SetTextAsync(text);
        };
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LauncherViewModel.PageIndex)) OnPageChanged();
            else if (e.PropertyName == nameof(LauncherViewModel.PageCount)) UpdatePageIndicators();
        };
        AddHandler(InputElement.PointerWheelChangedEvent, OnPageWheel, RoutingStrategies.Tunnel);
        OnPageChanged();
    }

    private TextBox? GetSearchInput() =>
        this.FindControl<Controls.SearchBar>("LauncherSearchBar")?.FindControl<TextBox>("SearchInput");

    private void FocusSearchAtEnd()
    {
        if (GetSearchInput() is not { } input) return;
        input.Focus();
        var len = input.Text?.Length ?? 0;
        input.SelectionStart = len;
        input.SelectionEnd = len;
    }

    private static LauncherItemViewModel? GetFocusedTileItem(Visual? source) =>
        source?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault(b => b.DataContext is LauncherItemViewModel)?.DataContext as LauncherItemViewModel;

    private async void OnLauncherTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (IsWithinFlyout(e.Source as Visual)) return;
        // Interactive search controls own their keys, including Space and Enter.
        if (e.Source is StyledElement { DataContext: SettingSearchResultViewModel }) return;
        if (e.Source is Visual control && (control is ToggleSwitch or Slider or ComboBox ||
            control.GetVisualAncestors().Any(parent => parent is ToggleSwitch or Slider or ComboBox))) return;
        if (e.Key == Key.Tab && ViewModel.ShowUnifiedSearch) return;
        if (ViewModel.ShowUnifiedSearch)
        {
            if (e.Key is Key.Down or Key.Up or Key.PageDown or Key.PageUp)
            {
                var delta = e.Key switch { Key.Down => 1, Key.Up => -1, Key.PageDown => 5, _ => -5 };
                if (ViewModel.MoveUniversalSelection(delta))
                {
                    this.FindControl<ListBox>("UniversalSearchList")?.ScrollIntoView(ViewModel.SelectedUniversalResult!);
                    FocusSearchAtEnd();
                }
                e.Handled = true;
                return;
            }
            var focusedResult = (e.Source as StyledElement)?.DataContext as UniversalSearchResultViewModel;
            if (e.Key == Key.Enter && (focusedResult ?? ViewModel.SelectedUniversalResult) is { } selected)
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
                {
                    if (selected.Actions.Count == 0) { e.Handled = true; return; }
                    var list = this.FindControl<ListBox>("UniversalSearchList");
                    var container = list?.ContainerFromIndex(ViewModel.UniversalResults.IndexOf(selected));
                    var border = container?.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.ContextMenu is not null);
                    if (border is not null) border.ContextMenu!.Open(border);
                    e.Handled = true;
                    return;
                }
                if (selected.Result.Payload is DaisyOS.Core.Search.ApplicationSearchPayload payload)
                {
                    _activationApp = payload.ApplicationId;
                    _activationToken = Avalonia.Wayland.WaylandActivation.RequestAsync(e, payload.ApplicationId.Replace(".desktop", ""));
                }
                await ActivateUniversalAsync(selected);
                e.Handled = true;
                return;
            }
        }

        // Space activates an explicitly focused tile button without interfering with typing spaces in Search.
        if (e.Key == Key.Space && e.Source is Visual spaceVisual && GetSearchInput()?.IsFocused != true)
        {
            if (GetFocusedTileItem(spaceVisual) is { } tileTarget)
            {
                _activationApp = tileTarget.App.Id;
                _activationToken = Avalonia.Wayland.WaylandActivation.RequestAsync(e, tileTarget.App.Id.Replace(".desktop", ""));
            }
            return;
        }

        // Alt+1..9 or Ctrl+1..9 launches visible page tiles directly.
        if ((e.KeyModifiers.HasFlag(KeyModifiers.Alt) || e.KeyModifiers.HasFlag(KeyModifiers.Control)) &&
            e.Key >= Key.D1 && e.Key <= Key.D9)
        {
            var quickIndex = (int)(e.Key - Key.D1);
            if (quickIndex >= 0 && quickIndex < ViewModel.PageApps.Count)
            {
                var quickTarget = ViewModel.PageApps[quickIndex];
                e.Handled = true;
                _activationApp = quickTarget.App.Id;
                _activationToken = Avalonia.Wayland.WaylandActivation.RequestAsync(e, quickTarget.App.Id.Replace(".desktop", ""));
                await LaunchItemAsync(quickTarget);
                return;
            }
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.U)
        {
            if (!string.IsNullOrEmpty(ViewModel.SearchText))
            {
                ViewModel.SearchText = string.Empty;
                FocusSearchAtEnd();
                e.Handled = true;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
            {
                var target = ViewModel.HasSearchQuery
                    ? ViewModel.ResolveSearchResult()
                    : (GetFocusedTileItem(e.Source as Visual) ?? ViewModel.SelectedItem);
                if (target is null) return;

                e.Handled = true;
                _activationApp = target.App.Id;
                _activationToken = Avalonia.Wayland.WaylandActivation.RequestAsync(e, target.App.Id.Replace(".desktop", ""));
                await LaunchItemAsync(target);
                return;
            }

            case Key.Down:
            case Key.Up:
                if (ViewModel.MoveSelection(0, e.Key == Key.Down ? 1 : -1))
                {
                    e.Handled = true;
                }
                return;

            case Key.Tab:
            {
                var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
                if (ViewModel.MoveSelection(step, 0))
                {
                    FocusSearchAtEnd();
                    e.Handled = true;
                }
                return;
            }

            case Key.Left:
            case Key.Right:
            {
                if (e.KeyModifiers != KeyModifiers.None) return;
                var delta = e.Key == Key.Right ? 1 : -1;
                if (!ViewModel.HasSearchQuery)
                {
                    if (ViewModel.MoveSelection(delta, 0)) e.Handled = true;
                    return;
                }

                var input = GetSearchInput();
                var searchFocused = input?.IsFocused == true;
                var navigatedBeyondFirst = ViewModel.SelectedItem is not null &&
                    !ReferenceEquals(ViewModel.SelectedItem, ViewModel.FilteredApps.FirstOrDefault());
                var caretAtEnd = input is not null &&
                    input.SelectionStart == (input.Text?.Length ?? 0) &&
                    input.SelectionEnd == (input.Text?.Length ?? 0);

                if (!searchFocused || navigatedBeyondFirst || (e.Key == Key.Right && caretAtEnd))
                {
                    if (ViewModel.MoveSelection(delta, 0)) e.Handled = true;
                }
                return;
            }

            case Key.PageDown:
            case Key.PageUp:
                if (ViewModel.PageCount > 1)
                {
                    ViewModel.GoToPage(ViewModel.PageIndex + (e.Key == Key.PageDown ? 1 : -1));
                    ViewModel.ResetSelection();
                    e.Handled = true;
                }
                return;

            case Key.Back:
            {
                var input = GetSearchInput();
                if (input is not null && !input.IsFocused && !string.IsNullOrEmpty(ViewModel.SearchText))
                {
                    ViewModel.SearchText = ViewModel.SearchText[..^1];
                    FocusSearchAtEnd();
                    e.Handled = true;
                }
                return;
            }
        }
    }

    private void OnLauncherTunnelTextInput(object? sender, TextInputEventArgs e)
    {
        if (IsWithinFlyout(e.Source as Visual)) return;
        if (e.Source is Visual control && (control is ComboBox or ComboBoxItem ||
            control.GetVisualAncestors().Any(parent => parent is ComboBox or ComboBoxItem))) return;
        if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        var input = GetSearchInput();
        if (input is null || input.IsFocused) return;

        ViewModel.SearchText += e.Text;
        FocusSearchAtEnd();
        e.Handled = true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is Window window)
        {
            window.Deactivated += OnWindowDeactivated;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelPageDrag();
        base.OnDetachedFromVisualTree(e);
        if (TopLevel.GetTopLevel(this) is Window window)
        {
            window.Deactivated -= OnWindowDeactivated;
        }
        ClosePowerMenu();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        ClosePowerMenu();
        CloseAppContextMenu();
    }

    public void ClosePowerMenu()
    {
        if ((_powerMenu ?? this.FindControl<Border>("MenuBlurHost")) is { IsVisible: true } menu)
        {
            menu.IsVisible = false;
            PowerMenuVisibilityChanged?.Invoke(this, false);
        }
    }

    public Control? DetachPowerMenuForNativeOverlay()
    {
        var menu = _powerMenu = this.FindControl<Border>("MenuBlurHost");
        if (menu?.Parent is Panel parent) parent.Children.Remove(menu);
        return menu;
    }

    public Control? DetachAppContextMenuForNativeOverlay()
    {
        var menu = _appContextMenu = this.FindControl<Border>("LauncherAppContextMenuHost");
        if (menu?.Parent is Panel parent) parent.Children.Remove(menu);
        return menu;
    }

    public void CloseAppContextMenu()
    {
        if ((_appContextMenu ?? this.FindControl<Border>("LauncherAppContextMenuHost")) is { IsVisible: true } menu)
        {
            menu.IsVisible = false;
            AppContextMenuVisibilityChanged?.Invoke(this, false);
        }
        _contextMenuButton?.Classes.Remove("ContextMenuActive");
        _contextMenuButton = null;
        _contextMenuItem = null;
    }

    private void OnTilePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not LauncherItemViewModel item
            || !e.GetCurrentPoint(button).Properties.IsRightButtonPressed)
        {
            return;
        }
        ShowAppContextMenu(button, item);
        e.Handled = true;
    }

    private void ShowAppContextMenu(Button button, LauncherItemViewModel item)
    {
        ClosePowerMenu();
        CloseAppContextMenu();
        var menu = _appContextMenu ?? this.FindControl<Border>("LauncherAppContextMenuHost");
        var overlay = menu is null ? null : TopLevel.GetTopLevel(menu);
        if (menu is null || overlay is null) return;

        _contextMenuButton = button;
        _contextMenuItem = item;
        button.Classes.Add("ContextMenuActive");
        if (_appContextUninstallItem is { } uninstall)
            uninstall.IsEnabled = item.CanRequestUninstall;

        // Position margins participate in DesiredSize. Never include the
        // previous anchor offset when measuring a reopened menu.
        menu.Margin = default;
        menu.MaxWidth = double.PositiveInfinity;
        menu.MaxHeight = double.PositiveInfinity;
        menu.IsVisible = true;
        menu.Measure(Size.Infinity);
        var anchor = overlay.PointToClient(button.PointToScreen(default));
        var anchorRight = overlay.PointToClient(button.PointToScreen(new Point(button.Bounds.Width, 0))).X;
        var x = anchorRight;
        var y = anchor.Y;
        var width = Math.Max(menu.DesiredSize.Width, 204);
        var height = menu.DesiredSize.Height;
        var bounds = overlay.Bounds;
        if (x + width > bounds.Width - 6) x = anchor.X - width;
        if (y + height > bounds.Height - 6) y = bounds.Height - height - 6;
        menu.Margin = new Thickness(Math.Clamp(x, 6, Math.Max(6, bounds.Width - width - 6)), Math.Clamp(y, 6, Math.Max(6, bounds.Height - height - 6)), 0, 0);
        AppContextMenuVisibilityChanged?.Invoke(this, true);
        menu.Focus();
    }

    private void OnPowerButtonClicked(object? sender, RoutedEventArgs e)
    {
        if (IsPowerMenuVisible)
        {
            ClosePowerMenu();
            return;
        }

        CloseSearchChoiceMenu();
        var menu = _powerMenu ?? this.FindControl<Border>("MenuBlurHost");
        var button = this.FindControl<Button>("PowerButton");
        var surface = menu is null ? null : TopLevel.GetTopLevel(menu);
        if (menu is null || button is null || surface is null) return;
        // Measure the real visible card before mapping its native overlay.
        // This also lets KWinBlur publish the region before the surface is
        // presented, avoiding the old one-frame unblurred flash.
        // Position margins participate in DesiredSize. Never include the
        // previous anchor offset when measuring a reopened menu.
        menu.Margin = default;
        menu.MaxWidth = double.PositiveInfinity;
        menu.MaxHeight = double.PositiveInfinity;
        menu.IsVisible = true;
        menu.Measure(Size.Infinity);
        // Let the backend map between surfaces. Wayland screen coordinates
        // are logical; dividing them by RenderScaling scales the anchor twice.
        var buttonTopRight = surface.PointToClient(button.PointToScreen(new Point(button.Bounds.Width, 0)));
        var width = Math.Min(Math.Max(menu.DesiredSize.Width, 184), Math.Max(0, surface.Bounds.Width - 12));
        menu.MaxWidth = width;
        menu.MaxHeight = Math.Max(0, surface.Bounds.Height - 12);
        menu.Measure(new Size(width, menu.MaxHeight));
        var height = Math.Min(menu.DesiredSize.Height, menu.MaxHeight);
        menu.Margin = new Thickness(
            Math.Clamp(buttonTopRight.X - width, 6, Math.Max(6, surface.Bounds.Width - width - 6)),
            Math.Clamp(buttonTopRight.Y - height, 6, Math.Max(6, surface.Bounds.Height - height - 6)), 0, 0);
        PowerMenuVisibilityChanged?.Invoke(this, true);
        menu.Focus();
        e.Handled = true;
    }

    private void OnLostFocus(object? sender, RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (focused is null || (!IsWithinFlyout(focused as Visual) && (focused as Visual) != this.FindControl<Button>("PowerButton")))
            {
                ClosePowerMenu();
            }
        }, DispatcherPriority.Input);
    }

    private static bool IsWithinFlyout(Visual? visual)
    {
        while (visual != null)
        {
            if (visual is MenuFlyoutPresenter or MenuItem or FlyoutPresenter or ComboBoxItem)
                return true;
            visual = visual.GetVisualParent();
        }
        return false;
    }

    private async void OnAppItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.DataContext is LauncherItemViewModel item)
        {
            await LaunchItemAsync(item);
        }
    }

    private async void OnContextOpenClicked(object? sender, RoutedEventArgs e)
    {
        if (_contextMenuItem is not { } item) return;
        CloseAppContextMenu();
        await LaunchItemAsync(item);
    }

    private void OnAddToDesktopClicked(object? sender, RoutedEventArgs e)
    {
        if (_contextMenuItem is not { } item) return;
        CloseAppContextMenu();
        try
        {
            var path = _installedApplications.AddToDesktop(item.App);
            (Application.Current as App)?.Feedback.Show(path is null
                ? Loc.Format("{0} does not provide a desktop shortcut.", item.Name)
                : Loc.Format("Added {0} to the Desktop.", item.Name));
        }
        catch (Exception ex)
        {
            (Application.Current as App)?.Feedback.Show(Loc.Format("Couldn’t add {0} to the Desktop: {1}", item.Name, ex.Message));
        }
    }

    private void OnPinToTaskbarClicked(object? sender, RoutedEventArgs e)
    {
        if (_contextMenuItem is not { } item || Application.Current is not App app) return;
        CloseAppContextMenu();
        app.PinApplicationToTaskbar(item.App.Id);
        app.Feedback.Show(Loc.Format("Pinned {0} to the Taskbar.", item.Name));
    }

    private async void OnLauncherUninstallClicked(object? sender, RoutedEventArgs e)
    {
        if (_contextMenuItem is not { } item) return;
        var owner = TopLevel.GetTopLevel(this) as Window;
        CloseAppContextMenu();
        // A normal dialog cannot stack above the native launcher's layer surface.
        // Release that surface and its keyboard grab before handing focus to the dialog.
        (Application.Current as App)?.HideLauncher(immediate: true, restoreFocus: false);
        if (await Services.ApplicationManagementUi.RemoveAsync(_installedApplications, item.App, owner))
            await ViewModel.ReloadApplicationsAsync();
    }

    private async void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Enter) return;
        if (ViewModel.ResolveSearchResult() is not { } item) return;

        e.Handled = true;
        _activationApp = item.App.Id;
        _activationToken = Avalonia.Wayland.WaylandActivation.RequestAsync(e, item.App.Id.Replace(".desktop", ""));
        await LaunchItemAsync(item);
    }

    private async Task LaunchItemAsync(LauncherItemViewModel item)
    {
        ClosePowerMenu();
        CloseAppContextMenu();
        // Launcher activation dismisses immediately, matching established desktop launchers.
        AppLaunchRequested?.Invoke(this, EventArgs.Empty);
        var tokenTask = _activationApp == item.App.Id ? _activationToken : null;
        _activationToken = null; _activationApp = null;
        var result = await ViewModel.LaunchAppAsync(item, tokenTask is null ? "" : await tokenTask);
        if (result is { Succeeded: true })
        {
            ViewModel.RecordSuccessfulLaunch(item);
        }
        else if (result is { Succeeded: false })
        {
            (Application.Current as App)?.Feedback.Show(Loc.Get(result.Message));
        }
    }

    private void OnPointerPressed(object? sender, PointerEventArgs e)
    {
        if (IsAppContextMenuVisible)
        {
            CloseAppContextMenu();
        }
        var powerButton = this.FindControl<Button>("PowerButton");
        if (e.Source is not Visual source || (source != powerButton && !source.GetVisualAncestors().Contains(powerButton)))
        {
            ClosePowerMenu();
        }

        if (e.Source is not Visual src || IsInteractive(src))
        {
            return;
        }

        if (!IsWithinInteractiveSurface(src))
        {
            // The fullscreen backdrop is the dismissal target. The native
            // surface has the same boundary in App.ConfigureTransientSurfaceDismissal;
            // keeping it here too preserves the behaviour when the launcher is
            // hosted inline by the windowed prototype.
            e.Handled = true;
            (Application.Current as App)?.HideLauncher();
            return;
        }

        // The default pointer focus handler would focus the launcher after
        // this tunnel handler, immediately undoing the search focus.
        FocusSearchAtEnd();
        e.Handled = true;
    }

    private void OnEmptySpacePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // Avalonia also applies pointer focus on release. Preserve the search
        // focus for the entire click, while leaving buttons and text editing alone.
        if (e.Source is Visual source && !IsInteractive(source) && IsWithinInteractiveSurface(source))
            e.Handled = true;
    }

    private static bool IsInteractive(Visual source) =>
        source is TextBox or Button or ToggleSwitch or ComboBox or ComboBoxItem or ScrollBar ||
        source.GetVisualAncestors().Any(ancestor => ancestor is TextBox or Button or ToggleSwitch or ComboBox or ComboBoxItem or ScrollBar);

    public void FocusSearch()
    {
        ClosePowerMenu();
        if (!string.IsNullOrEmpty(ViewModel.SearchText))
        {
            ViewModel.SearchText = string.Empty;
        }
        var searchBar = this.FindControl<Controls.SearchBar>("LauncherSearchBar");
        searchBar?.FocusInput();
    }

    private void OnLockClicked(object? sender, RoutedEventArgs e)
    {
        ClosePowerMenu();
        (Application.Current as App)?.LockSession();
    }

    private async void OnSuspendClicked(object? sender, RoutedEventArgs e)
    {
        ClosePowerMenu();
        if (Application.Current is App app) await app.SuspendSessionAsync();
        else await RunPowerActionAsync(service => service.SuspendAsync());
    }

    private async void OnLogOutClicked(object? sender, RoutedEventArgs e)
    {
        ClosePowerMenu();
        await RunPowerActionAsync(service => service.LogOutAsync());
    }

    private async void OnRestartClicked(object? sender, RoutedEventArgs e)
    {
        ClosePowerMenu();
        await RunPowerActionAsync(service => service.RebootAsync());
    }

    private async void OnShutdownClicked(object? sender, RoutedEventArgs e)
    {
        ClosePowerMenu();
        await RunPowerActionAsync(service => service.ShutdownAsync());
    }

    private static async Task RunPowerActionAsync(Func<LinuxPowerService, Task<DaisyOS.Core.Models.PowerActionResult>> action)
    {
        // Each menu selection is deliberate; systemd/logind remains the policy authority and
        // returns a clean failure when the session is not allowed to perform the action.
        try
        {
            var result = await action(new LinuxPowerService(new SafeCommandRunner()));
            if (!result.Succeeded) (Application.Current as App)?.Feedback.Show(Loc.Get("Couldn’t complete that power action."));
        }
        catch (Exception exception)
        {
            global::System.Console.Error.WriteLine($"[power] Action failed: {exception.Message}");
            (Application.Current as App)?.Feedback.Show(Loc.Get("Couldn’t complete that power action."));
        }
    }
}
