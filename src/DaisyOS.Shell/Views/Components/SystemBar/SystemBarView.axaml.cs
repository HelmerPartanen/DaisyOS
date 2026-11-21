using System;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using DaisyOS.Shell;
using DaisyOS.Core.Models;
using DaisyOS.Core.Services;
using DaisyOS.Shell.Controls;
using DaisyOS.Shell.Services;
using DaisyOS.Shell.Services.Motion;
using DaisyOS.Shell.Services.Shell;
using DaisyOS.System.Power;

namespace DaisyOS.Shell.Views.Components.SystemBar;

public partial class SystemBarView : UserControl
{
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _batteryTimer;
    private Task? _batteryRefreshTask;
    private readonly ShellSessionState _sessionState = (Application.Current as App)?.SessionState ?? new ShellSessionState();
    private readonly IBatteryStatusService _batteryService = new LinuxBatteryStatusService();
    private static readonly IReadOnlyDictionary<string, string> PreferredCultureByCountry = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["AU"] = "en-AU", ["AT"] = "de-AT", ["BE"] = "nl-BE", ["BR"] = "pt-BR", ["CA"] = "en-CA",
        ["CH"] = "de-CH", ["CN"] = "zh-CN", ["CZ"] = "cs-CZ", ["DE"] = "de-DE", ["DK"] = "da-DK",
        ["EE"] = "et-EE", ["ES"] = "es-ES", ["FI"] = "fi-FI", ["FR"] = "fr-FR", ["GB"] = "en-GB",
        ["GR"] = "el-GR", ["HU"] = "hu-HU", ["IE"] = "en-IE", ["IN"] = "en-IN", ["IT"] = "it-IT",
        ["JP"] = "ja-JP", ["KR"] = "ko-KR", ["LT"] = "lt-LT", ["LV"] = "lv-LV", ["MX"] = "es-MX",
        ["NL"] = "nl-NL", ["NO"] = "nb-NO", ["NZ"] = "en-NZ", ["PL"] = "pl-PL", ["PT"] = "pt-PT",
        ["RO"] = "ro-RO", ["RU"] = "ru-RU", ["SE"] = "sv-SE", ["TR"] = "tr-TR", ["UA"] = "uk-UA",
        ["US"] = "en-US"
    };
    private TextBlock? _clockText;
    private TextBlock? _dateText;
    private string? _lastClockValue;
    private string? _lastDateValue;
    private readonly QuickSettings.QuickSettings _quickSettings;
    private readonly Control _notifications;
    private readonly Control _calendar;
    private readonly AppTrayView _appTray;
    private readonly DaisyIcon _trayChevron;
    public Control AppTrayMaterialFrame => _appTray.MaterialSurface;
    public Border QuickSettingsMaterialFrame => _quickSettings.MaterialSurface;
    public Control NotificationMaterialFrame => ((Notifications.NotificationCenterView)_notifications).MaterialSurface;
    public Control CalendarMaterialFrame => _calendar;

    public event EventHandler? QuickSettingsRequested;
    public event EventHandler? QuickSettingsDismissRequested;
    public event EventHandler<bool>? FlyoutVisibilityChanged;

    public SystemBarView()
    {
        InitializeComponent();
        _quickSettings = this.FindControl<QuickSettings.QuickSettings>("QuickSettingsPanel")!;
        _notifications = this.FindControl<Control>("NotificationDrawer")!;
        _calendar = this.FindControl<Control>("CalendarPanel")!;
        _appTray = this.FindControl<AppTrayView>("AppTrayPanel")!;
        _trayChevron = this.FindControl<DaisyIcon>("AppTrayChevron")!;
        _quickSettings.DismissRequested += (_, _) => QuickSettingsDismissRequested?.Invoke(this, EventArgs.Empty);
        _quickSettings.NetworkStatusChanged += UpdateNetworkPresentation;
        _quickSettings.NetworkStatusUnavailable += ShowOfflineNetworkPresentation;

        // Poll the wall clock frequently rather than advancing from an arbitrary
        // 30-second startup phase. The displayed minute now changes within one
        // second of the real minute boundary, even after suspend or UI stalls.
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        _statusTimer.Tick += (_, _) => QueueStatusRefresh();
        // sysfs reads are cheap, and a dedicated timer avoids waiting for the
        // considerably heavier network/Bluetooth refresh after AC changes.
        _batteryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _batteryTimer.Tick += (_, _) => QueueBatteryRefresh();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public bool IsAppTrayVisible => GuiMotion.IsOpen(_appTray);

    public bool IsQuickSettingsVisible => GuiMotion.IsOpen(_quickSettings);
    public bool IsNotificationPanelVisible => GuiMotion.IsOpen(_notifications);
    public bool IsCalendarPanelVisible => GuiMotion.IsOpen(_calendar);

    private bool _verticalDock;
    private Services.Appearance.DockEdge _dockEdge;
    internal Services.Shell.BottomChromeOverlayHost? DockOverlay { get; private set; }
    public void SetDockEdge(Services.Appearance.DockEdge edge)
    {
        if (_dockEdge != edge)
        {
            HideQuickSettingsPanel(immediate: true);
            HideNotificationPanel(immediate: true);
            HideCalendarPanel(immediate: true);
            HideAppTrayPanel(immediate: true);
        }
        _dockEdge = edge;
        _verticalDock = Services.Shell.DockGeometry.IsVertical(edge);
        var frame = this.FindControl<Border>("SystemBarFrame")!;
        frame.Height = _verticalDock ? double.NaN : 52;
        frame.Width = _verticalDock ? ShellSurfacePlan.VerticalSystemBarWidth : double.NaN;
        var items = this.FindControl<StackPanel>("SystemDockItems")!;
        items.Orientation = _verticalDock ? Avalonia.Layout.Orientation.Vertical : Avalonia.Layout.Orientation.Horizontal;
        items.Spacing = _verticalDock ? 4 : 0;
        var status = this.FindControl<StackPanel>("QuickStatusItems")!;
        status.IsVisible = true;
        status.Orientation = _verticalDock ? Avalonia.Layout.Orientation.Vertical : Avalonia.Layout.Orientation.Horizontal;
        status.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        status.Spacing = 12;
        this.FindControl<BatteryStatusView>("SystemBarBattery")!.ShowIcon = !_verticalDock;
        _trayChevron.Icon = edge switch
        {
            Services.Appearance.DockEdge.Left => "caret-right", Services.Appearance.DockEdge.Right => "caret-left",
            Services.Appearance.DockEdge.Top => "caret-down", _ => "caret-up"
        };
        foreach (var name in new[] { "CalendarButton", "QuickSettingsButton" })
        {
            var button = this.FindControl<Button>(name)!;
            Avalonia.Data.BindingOperations.GetBindingExpressionBase(button, HeightProperty)?.Dispose();
            button.Height = _verticalDock ? double.NaN : 40;
            button.Width = _verticalDock ? 40 : double.NaN;
            button.Padding = _verticalDock ? new Thickness(0, 8) : new Thickness(8, 0);
        }
        foreach (var name in new[] { "CalendarContent", "QuickSettingsContent" })
        {
            var content = this.FindControl<Border>(name)!;
            Avalonia.Data.BindingOperations.GetBindingExpressionBase(content, HeightProperty)?.Dispose();
            content.Height = _verticalDock ? double.NaN : 40;
        }
        var calendar = this.FindControl<StackPanel>("CalendarValues")!;
        calendar.Orientation = _verticalDock ? Avalonia.Layout.Orientation.Vertical : Avalonia.Layout.Orientation.Horizontal;
        calendar.Spacing = 12;
        void Radius(Border border, string normalKey)
        {
            Avalonia.Data.BindingOperations.GetBindingExpressionBase(border, Border.CornerRadiusProperty)?.Dispose();
            border.Bind(Border.CornerRadiusProperty, border.GetResourceObservable(normalKey));
        }
        Radius(frame, "RoundedXL");
        Radius(this.FindControl<Border>("SystemBarInnerFrame")!, "RoundedXLInset");
        Radius(this.FindControl<Border>("SystemBarFill")!, "RoundedXLDoubleInset");
        foreach (var name in new[] { "AppTrayButton", "NotificationsButton" })
            this.FindControl<Button>(name)!.HorizontalAlignment = _verticalDock ? Avalonia.Layout.HorizontalAlignment.Center : Avalonia.Layout.HorizontalAlignment.Stretch;
        var clock = this.FindControl<TextBlock>("ClockText")!;
        clock.SetCurrentValue(TextBlock.FontSizeProperty, this.TryFindResource("TypeSizeBodySmall", out var fontSize) && fontSize is double value ? value : 13);
        DockOverlay?.SetDockEdge(edge);
        UpdateClock(); InvalidateMeasure();
    }

    public Control DetachFlyoutsForNativeOverlay(double reservedExtent = ShellSurfacePlan.PrimaryPanelExclusiveZone)
    {
        var overlay = new BottomChromeOverlayHost();
        DockOverlay = overlay;
        if (Content is not Grid root)
            return overlay;

        // Clip flyouts at the reserved dock edge while menus in the outer
        // host retain access to the full output. Each flyout is positioned
        // relative to its own button when opened.

        foreach (var name in new[] { "QuickSettingsPanel", "NotificationDrawer", "CalendarPanel", "AppTrayPanel" })
        {
            if (this.FindControl<Control>(name) is { } panel)
            {
                root.Children.Remove(panel);
                // Initial fallback until the opening button supplies its position.
                panel.Margin = new Thickness(
                    0,
                    0,
                    ShellSurfacePlan.OverlayEdgeSafeInset,
                    0);
                overlay.Viewport.Children.Add(panel);
            }
        }

        overlay.SetDockEdge(_dockEdge, reservedExtent);
        return overlay;
    }

    private void PositionFlyout(Control panel, string buttonName) =>
        DockPopupPlacement.Position(panel, this.FindControl<Button>(buttonName)!, _dockEdge);

    private Point FlyoutOffset(Control panel)
    {
        var margin = panel.Margin;
        var width = Math.Max(panel.Bounds.Width, panel.DesiredSize.Width - margin.Left - margin.Right);
        var height = Math.Max(panel.Bounds.Height, panel.DesiredSize.Height - margin.Top - margin.Bottom);
        var viewport = (panel.Parent as Control)?.Bounds.Size ?? default;
        var distance = _dockEdge switch
        {
            Services.Appearance.DockEdge.Top => height + margin.Top,
            Services.Appearance.DockEdge.Left => width + margin.Left,
            Services.Appearance.DockEdge.Right => viewport.Width - margin.Left,
            _ => viewport.Height - margin.Top
        };
        return Services.Shell.DockGeometry.Slide(_dockEdge, Math.Max(GuiMotion.ShellSlideDistance, distance + 6));
    }

    private void RaiseFlyoutVisibilityChanged() =>
        FlyoutVisibilityChanged?.Invoke(this, IsQuickSettingsVisible || IsNotificationPanelVisible || IsCalendarPanelVisible || IsAppTrayVisible);

    /// <summary>Shows Quick Settings as an overlay within the shell window.</summary>
    public void ShowQuickSettingsPanel()
    {
        Services.Diagnostics.ResponsivenessTrace.Feedback(this, "quick-settings");
        HideAppTrayPanel(immediate: true);
        _quickSettings.ShowPanel();
        HideNotificationPanel(immediate: true);
        HideCalendarPanel(immediate: true);
        PositionFlyout(_quickSettings, "QuickSettingsButton");
        _ = GuiMotion.SetVisibleAsync(_quickSettings, _quickSettings.MaterialSurface, true, RaiseFlyoutVisibilityChanged,
            immediate: false, offset: FlyoutOffset(_quickSettings), durationOverride: GuiMotion.ShellSlideDuration(this, true), fadeOnEnter: false);
        QueueStatusRefresh();
        SetFlyoutButtonActive("QuickSettingsButton", true);
        RaiseFlyoutVisibilityChanged();
    }

    /// <summary>Hides Quick Settings overlay.</summary>
    public void HideQuickSettingsPanel(bool immediate = false)
    {
        _ = GuiMotion.SetVisibleAsync(_quickSettings, _quickSettings.MaterialSurface, false, RaiseFlyoutVisibilityChanged, immediate,
            FlyoutOffset(_quickSettings), GuiMotion.ShellSlideDuration(this, false), fadeOnExit: false);
        SetFlyoutButtonActive("QuickSettingsButton", false);
        RaiseFlyoutVisibilityChanged();
    }

    public void ShowNotificationPanel()
    {
        Services.Diagnostics.ResponsivenessTrace.Feedback(this, "notification-center");
        HideAppTrayPanel(immediate: true);
        PositionFlyout(_notifications, "NotificationsButton");
        _ = GuiMotion.SetVisibleAsync(_notifications, NotificationMaterialFrame, true, RaiseFlyoutVisibilityChanged,
            immediate: false, offset: FlyoutOffset(_notifications), durationOverride: GuiMotion.ShellSlideDuration(this, true), fadeOnEnter: false);
        HideQuickSettingsPanel(immediate: true);
        HideCalendarPanel(immediate: true);
        SetFlyoutButtonActive("NotificationsButton", true);
        RaiseFlyoutVisibilityChanged();
    }

    public void HideNotificationPanel(bool immediate = false)
    {
        _ = GuiMotion.SetVisibleAsync(_notifications, NotificationMaterialFrame, false, RaiseFlyoutVisibilityChanged, immediate,
            FlyoutOffset(_notifications), GuiMotion.ShellSlideDuration(this, false), fadeOnExit: false);
        SetFlyoutButtonActive("NotificationsButton", false);
        RaiseFlyoutVisibilityChanged();
    }

    public void ShowCalendarPanel()
    {
        Services.Diagnostics.ResponsivenessTrace.Feedback(this, "calendar");
        HideAppTrayPanel(immediate: true);
        PositionFlyout(_calendar, "CalendarButton");
        _ = GuiMotion.SetVisibleAsync(_calendar, _calendar, true, RaiseFlyoutVisibilityChanged,
            immediate: false, offset: FlyoutOffset(_calendar), durationOverride: GuiMotion.ShellSlideDuration(this, true), fadeOnEnter: false);
        HideQuickSettingsPanel(immediate: true);
        HideNotificationPanel(immediate: true);
        SetFlyoutButtonActive("CalendarButton", true);
        RaiseFlyoutVisibilityChanged();
    }

    public void HideCalendarPanel(bool immediate = false)
    {
        _ = GuiMotion.SetVisibleAsync(_calendar, _calendar, false, RaiseFlyoutVisibilityChanged, immediate,
            FlyoutOffset(_calendar), GuiMotion.ShellSlideDuration(this, false), fadeOnExit: false);
        SetFlyoutButtonActive("CalendarButton", false);
        RaiseFlyoutVisibilityChanged();
    }

    public void ShowAppTrayPanel()
    {
        Services.Diagnostics.ResponsivenessTrace.Feedback(this, "app-tray");
        HideQuickSettingsPanel(immediate: true);
        HideNotificationPanel(immediate: true);
        HideCalendarPanel(immediate: true);
        PositionFlyout(_appTray, "AppTrayButton");
        _ = GuiMotion.SetVisibleAsync(_appTray, _appTray.MaterialSurface, true, RaiseFlyoutVisibilityChanged,
            immediate: false, offset: FlyoutOffset(_appTray), durationOverride: GuiMotion.ShellSlideDuration(this, true), fadeOnEnter: false);
        ConfigureTrayTransition();
        _trayChevron.RenderTransform = TransformOperations.Parse("rotate(180deg)");
        SetFlyoutButtonActive("AppTrayButton", true);
        RaiseFlyoutVisibilityChanged();
    }

    public void HideAppTrayPanel(bool immediate = false)
    {
        _ = GuiMotion.SetVisibleAsync(_appTray, _appTray.MaterialSurface, false, RaiseFlyoutVisibilityChanged, immediate,
            FlyoutOffset(_appTray), GuiMotion.ShellSlideDuration(this, false), fadeOnExit: false);
        ConfigureTrayTransition();
        _trayChevron.RenderTransform = TransformOperations.Parse("rotate(0deg)");
        SetFlyoutButtonActive("AppTrayButton", false);
        RaiseFlyoutVisibilityChanged();
    }

    private void ConfigureTrayTransition()
    {
        var duration = this.TryFindResource("MotionDurationBase", out var resource) && resource is TimeSpan configured
            ? configured : TimeSpan.FromMilliseconds(160);
        if (duration == TimeSpan.Zero)
        {
            _trayChevron.Transitions = null;
            return;
        }
        if (_trayChevron.Transitions?.FirstOrDefault() is Avalonia.Animation.TransformOperationsTransition current && current.Duration == duration) return;
        _trayChevron.Transitions = new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.TransformOperationsTransition
            {
                Property = Visual.RenderTransformProperty,
                Duration = duration,
                Easing = new Avalonia.Animation.Easings.CubicEaseOut()
            }
        };
    }

    private void OnAppTrayRequested(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (IsAppTrayVisible) HideAppTrayPanel();
        else ShowAppTrayPanel();
    }

    private void OnNotificationsRequested(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (IsNotificationPanelVisible) HideNotificationPanel();
        else ShowNotificationPanel();
    }

    private void OnCalendarRequested(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (IsCalendarPanelVisible) HideCalendarPanel();
        else ShowCalendarPanel();
    }

    private void OnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _clockText ??= this.FindControl<TextBlock>("ClockText");
        _dateText ??= this.FindControl<TextBlock>("DateText");
        UpdateClock();
        if (Application.Current is App trayApp) _appTray.Connect(trayApp.AppTray);
        _clockTimer.Start();
        _statusTimer.Start();
        _batteryTimer.Start();
        if (Application.Current is App app)
        {
            app.Notifications.UnreadCountChanged += OnUnreadNotificationsCountChanged;
            app.SessionState.Changed += OnSessionStateChanged;
            UpdateNotificationBadge(app.Notifications.UnreadCount);
        }
        // Fast adapter state preloads after the shell is interactive so
        // opening Quick Settings never waits behind a Wi-Fi scan or paired-device enumeration.
        Dispatcher.UIThread.Post(QueueStatusRefresh, DispatcherPriority.Background);
    }

    private void OnUnloaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _appTray.Disconnect();
        _clockTimer.Stop();
        _statusTimer.Stop();
        _batteryTimer.Stop();
        if (Application.Current is App app)
        {
            app.Notifications.UnreadCountChanged -= OnUnreadNotificationsCountChanged;
            app.SessionState.Changed -= OnSessionStateChanged;
        }
    }

    private void OnUnreadNotificationsCountChanged(object? sender, int count)
    {
        Dispatcher.UIThread.Post(() => UpdateNotificationBadge(count));
    }

    private void UpdateNotificationBadge(int count)
    {
        if (this.FindControl<Border>("NotificationBadge") is { } badge)
        {
            if (this.FindControl<TextBlock>("NotificationBadgeCount") is { } label)
                label.Text = count > 99 ? "99+" : Math.Max(0, count).ToString();
            badge.IsVisible = count > 0;
        }
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        // Clock-format and system-bar date changes are shell preferences, so
        // acknowledge them immediately instead of waiting for the next tick.
        Dispatcher.UIThread.Post(UpdateClock);
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var culture = ResolveDateTimeCulture();
        var clockPreference = (Application.Current as App)?.GetPreference("time.clock-format", "System default")
            ?? "System default";
        var showDate = (Application.Current as App)?.SessionState.ShowDateInSystemBar ?? false;
        var timePattern = ResolveTimePattern(culture, clockPreference);
        // Keep the date compact, but preserve the user's regional ordering,
        // separator, weekday language, and local timezone. For example, this
        // becomes "su 23.8 03.36" in Finnish and "Sun 8/23 3:36 AM" in US English.
        var clockValue = now.ToString(timePattern, culture);
        ToolTip.SetTip(this.FindControl<Button>("CalendarButton")!, now.ToString("f", culture));
        if (_verticalDock)
        {
            // Keep the compact clock on one line; the full regional time and
            // date remain available as its tooltip and in the calendar.
            clockValue = now.ToString(timePattern.Replace(" tt", "").Replace("tt", "").Trim(), culture);
        }
        if (_clockText is not null && !string.Equals(clockValue, _lastClockValue, StringComparison.Ordinal))
        {
            _lastClockValue = clockValue;
            _clockText.Text = clockValue;
        }

        if (_dateText is not null)
        {
            _dateText.IsVisible = showDate;
            var datePreference = (Application.Current as App)?.GetPreference("time.date-format", "System default") ?? "System default";
            var dateValue = FormatClockDate(now, culture, datePreference, _verticalDock);
            if (!string.Equals(dateValue, _lastDateValue, StringComparison.Ordinal))
            {
                _lastDateValue = dateValue;
                _dateText.Text = dateValue;
            }
        }
    }

    internal static string FormatClockDate(DateTime now, CultureInfo culture, string preference, bool vertical) => preference switch
    {
        "Sat 11/21" => now.ToString(vertical ? "MM'/'dd" : "ddd MM'/'dd", CultureInfo.InvariantCulture),
        "21.11" => now.ToString("dd'.'MM", CultureInfo.InvariantCulture),
        _ => (vertical ? "" : now.ToString("ddd", CultureInfo.CurrentCulture) + " ") +
             now.ToString(GetCompactDatePattern(culture.DateTimeFormat.ShortDatePattern), culture)
    };

    private static string ResolveTimePattern(CultureInfo culture, string preference) => preference switch
    {
        "12-hour" => "h:mm tt",
        "24-hour" => culture.DateTimeFormat.ShortTimePattern
            .Replace('h', 'H')
            .Replace('K', 'H')
            .Replace(" tt", string.Empty, StringComparison.Ordinal)
            .Replace("t", string.Empty, StringComparison.Ordinal)
            .Trim(),
        _ => culture.DateTimeFormat.ShortTimePattern
    };

    private static string GetCompactDatePattern(string shortDatePattern)
    {
        var yearStart = shortDatePattern.IndexOfAny(['y', 'Y']);
        if (yearStart < 0)
        {
            return shortDatePattern;
        }

        var yearEnd = yearStart;
        while (yearEnd < shortDatePattern.Length && shortDatePattern[yearEnd] is 'y' or 'Y')
        {
            yearEnd++;
        }

        // A leading year (for example yyyy-MM-dd) loses the following
        // separator; a trailing/middle year loses the separator before it.
        if (yearStart == 0)
        {
            while (yearEnd < shortDatePattern.Length && IsDateSeparator(shortDatePattern[yearEnd]))
            {
                yearEnd++;
            }

            return shortDatePattern[yearEnd..].Trim();
        }

        var removalStart = yearStart;
        while (removalStart > 0 && IsDateSeparator(shortDatePattern[removalStart - 1]))
        {
            removalStart--;
        }

        return shortDatePattern.Remove(removalStart, yearEnd - removalStart).Trim();
    }

    private static bool IsDateSeparator(char value) =>
        value is '/' or '.' or '-' || char.IsWhiteSpace(value);

    private static CultureInfo ResolveDateTimeCulture()
    {
        var systemCulture = CultureInfo.CurrentCulture;
        var timeLocale = Environment.GetEnvironmentVariable("LC_TIME");
        if (!IsGenericTimeLocale(timeLocale))
        {
            return systemCulture;
        }

        var countryCode = TryGetTimeZoneCountryCode(TimeZoneInfo.Local.Id);
        if (countryCode is null || !PreferredCultureByCountry.TryGetValue(countryCode, out var cultureName))
        {
            return systemCulture;
        }

        try
        {
            return CultureInfo.GetCultureInfo(cultureName);
        }
        catch (CultureNotFoundException)
        {
            return systemCulture;
        }
    }

    private static bool IsGenericTimeLocale(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value, "C", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, "C.UTF-8", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, "POSIX", StringComparison.OrdinalIgnoreCase);

    private static readonly Lazy<IReadOnlyDictionary<string, string>> TimeZoneCountries = new(LoadTimeZoneCountries);

    private static string? TryGetTimeZoneCountryCode(string timeZoneId) =>
        TimeZoneCountries.Value.TryGetValue(timeZoneId, out var country) ? country : null;

    private static IReadOnlyDictionary<string, string> LoadTimeZoneCountries()
    {
        var countries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in new[] { "/usr/share/zoneinfo/zone1970.tab", "/usr/share/zoneinfo/zone.tab" })
        {
            try
            {
                foreach (var line in File.ReadLines(path))
                {
                    if (line.StartsWith('#')) continue;
                    var columns = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
                    if (columns.Length < 3) continue;
                    var country = columns[0].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
                    if (country is not null) countries.TryAdd(columns[2], country);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return countries;
    }

    private void ShowOfflineNetworkPresentation()
    {
        if (this.FindControl<WifiSignalIcon>("SystemBarWifiIcon") is { } wifiIcon) wifiIcon.IsVisible = false;
        if (this.FindControl<DaisyIcon>("SystemBarEthernetIcon") is { } ethernetIcon) ethernetIcon.IsVisible = false;
        if (this.FindControl<DaisyIcon>("SystemBarOfflineIcon") is { } offlineIcon) offlineIcon.IsVisible = true;
    }

    private void OnQuickSettingsRequested(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        QuickSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnNotificationsFlyoutOpened(object? sender, EventArgs e) =>
        SetFlyoutButtonActive("NotificationsButton", true);

    private void OnNotificationsFlyoutClosed(object? sender, EventArgs e) =>
        SetFlyoutButtonActive("NotificationsButton", false);

    private void SetFlyoutButtonActive(string buttonName, bool isActive) =>
        this.FindControl<Button>(buttonName)?.Classes.Set("ShellButtonActive", isActive);

    private void UpdateNetworkPresentation(NetworkStatus network, WirelessRadioStatus wifi, BluetoothStatus bluetooth)
    {
        var hasInternet = network.IsConnected && network.Connectivity == NetworkConnectivity.Full;
        var wifiIsOnline = hasInternet && network.ConnectionKind == NetworkConnectionKind.WiFi;
        var ethernetIsOnline = hasInternet && network.ConnectionKind == NetworkConnectionKind.Ethernet;
        var ethernetIsActive = network.IsConnected && network.ConnectionKind == NetworkConnectionKind.Ethernet;
        var wifiReceiverMissing = !wifi.IsAvailable;
        var bluetoothReceiverMissing = !bluetooth.IsAvailable;

        if (this.FindControl<WifiSignalIcon>("SystemBarWifiIcon") is { } wifiIcon)
        {
            wifiIcon.IsVisible = wifiIsOnline;
            wifiIcon.SignalPercent = network.SignalPercent ?? 0;
            ToolTip.SetTip(wifiIcon, network.DisplayName);
        }
        if (this.FindControl<DaisyIcon>("SystemBarEthernetIcon") is { } ethernetIcon)
        {
            ethernetIcon.IsVisible = ethernetIsOnline;
            ToolTip.SetTip(ethernetIcon, network.DisplayName);
        }
        if (this.FindControl<DaisyIcon>("SystemBarOfflineIcon") is { } offlineIcon)
        {
            offlineIcon.IsVisible = !wifiIsOnline && !ethernetIsOnline;
            ToolTip.SetTip(offlineIcon, Loc.Get("No internet connection"));
        }
        if (this.FindControl<DaisyIcon>("SystemBarBluetoothIcon") is { } bluetoothIcon)
        {
            bluetoothIcon.IsVisible = !bluetoothReceiverMissing;
            bluetoothIcon.Icon = bluetooth.IsEnabled ? "bluetooth" : "bluetooth-slash";
            ToolTip.SetTip(bluetoothIcon, bluetooth.Detail);
        }
    }

    private void QueueStatusRefresh()
    {
        _quickSettings.RefreshStatus();
        QueueBatteryRefresh();
    }

    private void QueueBatteryRefresh()
    {
        if (_batteryRefreshTask is { IsCompleted: false }) return;
        _batteryRefreshTask = RefreshBatteryAsync();
    }

    private async Task RefreshBatteryAsync()
    {
        try { UpdateBatteryPresentation(await _batteryService.GetStatusAsync()); }
        catch { UpdateBatteryPresentation(new BatteryStatus(false, null, "Unavailable", "Battery status is unavailable.")); }
    }

    private void UpdateBatteryPresentation(BatteryStatus battery)
    {
        _quickSettings.UpdateBatteryPresentation(battery);
        if (this.FindControl<BatteryStatusView>("SystemBarBattery") is not { } batteryView) return;
        batteryView.IsVisible = battery.IsPresent && battery.ChargePercent.HasValue;
        if (battery.ChargePercent is { } charge) batteryView.ChargePercent = charge;
        batteryView.IsCharging = BatteryStatusView.IsChargingState(battery.State);
        batteryView.StateText = Loc.Get(battery.State);
        ToolTip.SetTip(batteryView, battery.Detail);
    }
}
