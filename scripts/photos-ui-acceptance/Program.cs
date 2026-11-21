using Avalonia.Controls.Primitives;
using Avalonia.Wayland;
using Avalonia.VisualTree;
using Avalonia.Platform;
using DaisyOS.Shell.Controls;
using Avalonia.Input.Platform;
using Avalonia.Input;
using Avalonia.Input.Raw;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using DaisyOS.Shell;
using DaisyOS.Shell.Apps.Photos;
using SkiaSharp;
using System.Reflection;

var nativeHeader = args.Contains("--native-header");
var output = Path.GetFullPath(args.FirstOrDefault(a=>!a.StartsWith("--")) ?? "artifacts/photos-ui"); Directory.CreateDirectory(output);
var fixtures = Path.Combine(Path.GetTempPath(), "daisy-photos-qa-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(fixtures);
Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(fixtures, "state"));
var cacheRoot = fixtures + "-cache"; Environment.SetEnvironmentVariable("XDG_CACHE_HOME", cacheRoot);
for (int i = 0; i < 12; i++)
{
    using var bitmap = new SKBitmap(640, 420); using var canvas = new SKCanvas(bitmap);
    using var sky = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0,0), new SKPoint(640,420), new[] { SKColor.Parse(i % 2 == 0 ? "#76b5c5" : "#e9ae86"), SKColor.Parse("#253d50") }, null, SKShaderTileMode.Clamp) };
    canvas.DrawRect(0,0,640,420,sky); using var hill = new SKPaint { Color = SKColor.Parse("#34564c") };
    canvas.DrawCircle(220,570,350,hill); hill.Color = SKColor.Parse("#193b35"); canvas.DrawCircle(540,600,360,hill);
    if (i == 0)
    {
        using var background = new SKPaint { Color = SKColors.White }; canvas.DrawRect(20,20,600,90,background);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var font = new SKFont(SKTypeface.FromFamilyName("DejaVu Sans"), 32);
        canvas.DrawText("Daisy Photos text recognition",35,76,font,ink);
    }
    using var image = SKImage.FromBitmap(bitmap); using var data = image.Encode(SKEncodedImageFormat.Png,100); using var stream = File.Create(Path.Combine(fixtures,$"Landscape {i+1:00}.png")); data.SaveTo(stream);
}
File.WriteAllText(Path.Combine(fixtures,"Unreadable photo.png"),"not an image");
File.Copy(Path.Combine(fixtures,"Landscape 02.png"),Path.Combine(fixtures,"A photograph with a very long filename that must truncate cleanly without pushing controls off screen.png"));
var builder=AppBuilder.Configure<ReferenceApp>();
if(nativeHeader) builder.With(new WaylandPlatformOptions { UseDmabufSwapchain=false }).UseWayland();
else builder.UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
builder.UseSkia().UseHarfBuzz().SetupWithoutStarting();
var maskMethod=typeof(Avalonia.Wayland.WaylandWindow).Assembly.GetType("Avalonia.Wayland.Server.Persistent.WXdgPopup")!.GetMethod("CreatePopupMaterialBlurRegions",BindingFlags.NonPublic|BindingFlags.Static)!;
var pillMask=(int[])maskMethod.Invoke(null,new object[]{292,72,999})!;
bool MaskContains(int x,int y) { for(int i=0;i<pillMask.Length;i+=4) if(x>=pillMask[i] && x<pillMask[i]+pillMask[i+2] && y>=pillMask[i+1] && y<pillMask[i+1]+pillMask[i+3]) return true; return false; }
if(MaskContains(16,16) || MaskContains(24,16) || !MaskContains(36,16) || !MaskContains(17,36) || MaskContains(0,36)) throw new Exception("Native blur mask does not follow the pill silhouette");

DaisyOS.Shell.Services.Localization.Loc.Apply(Application.Current!.Resources, "en-US");
if(nativeHeader)
{
    Exception? failure=null;
    var completed=false;
    PhotosWindow? smokeWindow=null;
    using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(45));
    Dispatcher.UIThread.Post(async () =>
    {
        PhotosWindow? window=null;
        try
        {
            window=ClientSideDecorationsWindow.Create(()=>new PhotosWindow()); smokeWindow=window;
            WaylandWindow.SetAppId(window,"org.daisyos.photos.header-smoke."+Environment.ProcessId); window.Show();
            await (Task)typeof(PhotosWindow).GetMethod("LoadFolder",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,new object[] { fixtures })!;
            var search=window.FindControl<DaisyFloatingMaterial>("SearchMaterial")!;
            var sort=window.FindControl<DaisyFloatingMaterial>("SortMaterial")!;
            await Wait(()=>search.IsNativeMaterial && sort.IsNativeMaterial,"KWin floating material surfaces did not open");
            window.FindControl<SearchBar>("SearchBox")!.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent,Key=Key.F11 });
            await Wait(()=>window.WindowState==WindowState.FullScreen,"Fullscreen shortcut did not cross the native header input root");
            window.FindControl<SearchBar>("SearchBox")!.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent,Key=Key.F11 });
            await Wait(()=>window.WindowState==WindowState.Normal,"Fullscreen shortcut did not restore the owner");
            window.FindControl<SearchBar>("SearchBox")!.Text="Landscape 01";
            await Wait(()=>window.FindControl<Panel>("Tiles")!.Children.Count==1,"Native floating search did not filter photos");
            var nativeSearch=window.FindControl<SearchBar>("SearchBox")!;
            nativeSearch.FocusInput();
            await Wait(()=>nativeSearch.IsKeyboardFocusWithin,"Native search did not acquire keyboard focus");
            using(var pointer=new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(),PointerType.Mouse,true))
                window.RaiseEvent(new PointerPressedEventArgs(window,pointer,window,new Point(500,300),0,new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None));
            await Wait(()=>!nativeSearch.IsKeyboardFocusWithin,"Clicking the owner did not clear focus in the native search popup");
            window.FindControl<ComboBox>("SortBox")!.IsDropDownOpen=true;
            await Task.Delay(200); window.FindControl<ComboBox>("SortBox")!.SelectedIndex=2;
            window.FindControl<ComboBox>("SortBox")!.IsDropDownOpen=false;
            window.Width=860; window.Height=580; await Task.Delay(250);
            foreach(var state in new[]{WindowState.Maximized,WindowState.Normal,WindowState.Maximized,WindowState.Normal})
            {
                window.WindowState=state; await Task.Delay(350);
                foreach(var material in new[]{search,sort})
                {
                    try { await Wait(()=> { var expected=material.TranslatePoint(default,window)!.Value; return material.NativeMaterialBounds is { } actual && Math.Abs(actual.X-expected.X)<=2 && Math.Abs(actual.Y-expected.Y)<=2; },"Floating material moved away from its anchor during maximize/restore"); }
                    catch(Exception ex) { throw new Exception($"{ex.Message}: state={state}, material={material.Name}, expected={material.TranslatePoint(default,window)}, actual={material.NativeMaterialBounds}, placement={material.NativePlacementBounds}, owner={window.Bounds}",ex); }
                }
                if(search.PointToScreen(default).X+search.Bounds.Width+8>sort.PointToScreen(default).X) throw new Exception("Floating bars overlap after maximize/restore");
            }
            window.WindowState=WindowState.Minimized;
            await Wait(()=>!search.IsNativeMaterial && !sort.IsNativeMaterial,"Floating materials remained open when minimized");
            window.WindowState=WindowState.Normal;
            await RestoreThroughKWin();
            await Wait(()=>search.IsNativeMaterial && sort.IsNativeMaterial,"Floating materials did not restore");
            await (Task)typeof(PhotosWindow).GetMethod("OpenPhoto",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,new object[] { Path.Combine(fixtures,"Landscape 01.png") })!;
            await Wait(()=>!search.IsNativeMaterial && !sort.IsNativeMaterial,"Floating library controls leaked over the viewer");
            var fullscreen = window.FindControl<Button>("FullscreenButton")!;
            window.WindowState = WindowState.Maximized;
            await Wait(() => window.WindowState == WindowState.Maximized, "Viewer did not maximize");
            fullscreen.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Wait(() => window.WindowState == WindowState.FullScreen && fullscreen.Classes.Contains("Active"), "Fullscreen button did not enter fullscreen");
            fullscreen.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Wait(() => window.WindowState == WindowState.Maximized && !fullscreen.Classes.Contains("Active"), "Fullscreen button did not restore maximized state");
            await (Task)typeof(PhotosWindow).GetMethod("ReturnToLibrary",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,null)!;
            await Wait(()=>search.IsNativeMaterial && sort.IsNativeMaterial,"Floating materials did not return with the library");
            window.Close(); window=null; smokeWindow=null; completed=true;
        }
        catch(Exception ex) { failure=ex; }
        finally { try { window?.Close(); } catch(Exception cleanup) { failure ??=cleanup; } finally { stop.Cancel(); } }
    });
    Dispatcher.UIThread.MainLoop(stop.Token);
    if(failure is not null) throw failure;
    if(!completed) { smokeWindow?.Close(); throw new TimeoutException("Native header smoke test timed out."); }
    Directory.Delete(fixtures,true); Directory.Delete(cacheRoot,true);
    Console.WriteLine("PASS: native Wayland/KWin material popups, floating search, nested sort dropdown, resize, minimize/restore, viewer transitions and close.");
    return;
    async Task RestoreThroughKWin()
    {
        // Wayland Activate() is deliberately a no-op; use the same compositor restore path as the dock.
        var name="daisy-photos-header-smoke-"+Environment.ProcessId;
        var path=Path.Combine(fixtures,"restore-header.js");
        var appId="org.daisyos.photos.header-smoke."+Environment.ProcessId;
        File.WriteAllText(path,$"workspace.windowList().forEach(function(w) {{ if (String(w.resourceClass).toLowerCase() === '{appId}' || String(w.resourceName).toLowerCase() === '{appId}') {{ w.minimized=false; workspace.activeWindow=w; }} }});");
        try { await Dbus("org.kde.KWin","/Scripting","org.kde.kwin.Scripting.loadScript",path,name); await Dbus("org.kde.KWin","/Scripting","org.kde.kwin.Scripting.start"); }
        finally { await Dbus("org.kde.KWin","/Scripting","org.kde.kwin.Scripting.unloadScript",name); }
    }
    async Task Dbus(params string[] arguments)
    {
        using var process=new global::System.Diagnostics.Process { StartInfo=new global::System.Diagnostics.ProcessStartInfo("qdbus6") { UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true } };
        foreach(var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        process.Start(); var output=process.StandardOutput.ReadToEndAsync(); var error=process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); await output; var detail=await error;
        if(process.ExitCode!=0) throw new Exception("KWin QA restore failed: "+detail);
    }
    async Task Wait(Func<bool> predicate,string error) { var end=DateTime.UtcNow.AddSeconds(10); while(!predicate() && DateTime.UtcNow<end) await Task.Delay(30); if(!predicate()) throw new Exception(error); }
}
// Requests for the same fingerprint coalesce; a new service uses disk, and a changed file invalidates it.
var cachePhoto=Path.Combine(fixtures,"Cache probe.png"); File.Copy(Path.Combine(fixtures,"Landscape 02.png"),cachePhoto);
using(var cache=new PhotoImageCache())
{
    var a=cache.AcquireAsync(cachePhoto,64); var b=cache.AcquireAsync(cachePhoto,64); Pump(Task.WhenAll(a,b));
    using var first=a.Result; using var second=b.Result;
    if(cache.SourceDecodes!=1 || !ReferenceEquals(first.Bitmap,second.Bitmap)) throw new Exception("Concurrent thumbnail requests did not coalesce");
}
using(var cache=new PhotoImageCache())
{
    var task=cache.AcquireAsync(cachePhoto,64); Pump(task); using var lease=task.Result;
    if(cache.SourceDecodes!=0 || cache.DiskHits!=1) throw new Exception("Persistent thumbnail cache did not avoid decoding");
    File.SetLastWriteTimeUtc(cachePhoto,DateTime.UtcNow.AddSeconds(3)); cache.Register(new[]{PhotoFileEntry.Read(cachePhoto)!});
    var changed=cache.AcquireAsync(cachePhoto,64); Pump(changed); using var fresh=changed.Result;
    if(cache.SourceDecodes!=1 || fresh.Key==lease.Key) throw new Exception("Changed source did not invalidate thumbnail fingerprint");
}
File.Delete(cachePhoto);
foreach (var dark in new[] { false, true })
{
    Application.Current.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
    var window = new PhotosWindow(); window.Show();
    Pump((Task)typeof(PhotosWindow).GetMethod("LoadFolder",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,new object[] { fixtures })!);
    var titleBar = window.FindControl<DaisyOS.Shell.Controls.AppWindowTitleBar>("TitleBar")!;
    var rootLayout = window.FindControl<Grid>("MainPaneLayout")!;
    var sidebar = window.FindControl<Border>("NavigationSidebar")!;
    var sidebarTop = sidebar.TranslatePoint(default, window)!.Value.Y;
    var contentLeft = rootLayout.TranslatePoint(default, window)!.Value.X;
    if (Math.Abs(sidebarTop) > .1 || contentLeft < 200 || Math.Abs(sidebar.Bounds.Height - window.Bounds.Height) > .1)
        throw new Exception("Sidebar must extend to the top and bottom beside the main-pane title bar");
    Tick(2);
    if (Math.Abs(rootLayout.RowDefinitions[0].ActualHeight - titleBar.Height) > .1) throw new Exception("Title bar row does not match the shared title bar height");
    window.Resources["KWinDecorationTitleBarHeight"] = 40d; Tick(2);
    if (Math.Abs(rootLayout.RowDefinitions[0].ActualHeight - 40) > .1) throw new Exception("Title bar does not follow theme sizing");
    window.Resources.Remove("KWinDecorationTitleBarHeight"); Tick(2);
    window.WindowState = WindowState.FullScreen; Tick(2);
    if (titleBar.IsVisible || rootLayout.RowDefinitions[0].ActualHeight > .1) throw new Exception("Fullscreen did not hide shared chrome");
    var fullscreenIcon = window.FindControl<DaisyIcon>("FullscreenIcon")!;
    if (!AssetLoader.Exists(new Uri(fullscreenIcon.Path!))) throw new Exception("Fullscreen state icon is missing");
    window.WindowState = WindowState.Normal; Tick(2);
    if (!titleBar.IsVisible || Math.Abs(rootLayout.RowDefinitions[0].ActualHeight - titleBar.Height) > .1) throw new Exception("Shared chrome did not restore after fullscreen");
    var tiles = window.FindControl<Panel>("Tiles")!; if (tiles.Children.Count != 14) throw new Exception("Library did not load all fixtures");
    var searchMaterial=window.FindControl<DaisyFloatingMaterial>("SearchMaterial")!;
    var sortMaterial=window.FindControl<DaisyFloatingMaterial>("SortMaterial")!;
    var searchTop=searchMaterial.TranslatePoint(default,window)!.Value;
    var sortTop=sortMaterial.TranslatePoint(default,window)!.Value;
    if (Math.Abs(searchMaterial.Bounds.X)> .1 || searchTop.X >= sortTop.X) throw new Exception("Search must float at the left edge of the gallery");
    if(Math.Abs(searchTop.Y-sortTop.Y)>.1 || searchMaterial.Bounds.Height>42 || sortMaterial.Bounds.Height>42) throw new Exception("Floating controls must share one compact row");
    if (window.FindControl<Grid>("LibraryWorkspace")!.RowDefinitions.Count != 3) throw new Exception("Library toolbar, gallery and footer must have separate rows");
    if(searchMaterial.IsNativeMaterial || sortMaterial.IsNativeMaterial) throw new Exception("Headless backend must use readable opaque material fallback");
    var smallScroll=window.FindControl<ScrollViewer>("LibraryScroll")!;
    var galleryTop = smallScroll.TranslatePoint(default, window)!.Value.Y;
    if (galleryTop < searchTop.Y + searchMaterial.Bounds.Height ||
        tiles.Children.Cast<Control>().Min(tile => tile.Bounds.Top) > 5)
        throw new Exception("A short library must start immediately below the toolbar without overlapping it");
    Capture(window, $"library-{(dark ? "dark" : "light")}");
    Pump((Task)typeof(PhotosWindow).GetMethod("OpenPhoto",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,new object[] { Path.Combine(fixtures,"Unreadable photo.png") })!);
    if (window.FindControl<Grid>("Viewer")!.IsVisible) throw new Exception("Unreadable image should keep the library visible");
    window.FindControl<Slider>("SizeSlider")!.Value = 168;
    Tick(3);
    if (((Button)tiles.Children[0]).Width < 168) throw new Exception("Thumbnail slider did not resize tiles");
    Pump((Task)typeof(PhotosWindow).GetMethod("OpenPhoto",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,new object[] { Path.Combine(fixtures,"Landscape 01.png") })!);
    if(window.FindControl<ToggleButton>("EditToggle")!.IsChecked==true || window.FindControl<Border>("EditPanel")!.IsVisible) throw new Exception("Photo opened in edit mode");
    Tick(5);
    var fullscreenButton = window.FindControl<Button>("FullscreenButton")!;
    if (ToolTip.GetPlacement(fullscreenButton) != PlacementMode.Top || ToolTip.GetVerticalOffset(fullscreenButton) >= 0)
        throw new Exception("Fullscreen tooltip must open above and clear of the bottom-row pointer target");
    window.WindowState = WindowState.Maximized;
    Tick(4);
    var fullscreenCenter = fullscreenButton.TranslatePoint(new Point(fullscreenButton.Bounds.Width / 2, fullscreenButton.Bounds.Height / 2), window)!.Value;
    window.MouseMove(fullscreenCenter, RawInputModifiers.None);
    Until(() => fullscreenButton.IsPointerOver && ToolTip.GetIsOpen(fullscreenButton),
        "The fullscreen tooltip did not open while hovering the button");
    Tick(20);
    if (!fullscreenButton.IsPointerOver || !ToolTip.GetIsOpen(fullscreenButton))
        throw new Exception("The tooltip interrupted the fullscreen button's hover state");
    window.MouseDown(fullscreenCenter, MouseButton.Left);
    window.MouseUp(fullscreenCenter, MouseButton.Left);
    Tick(4);
    if (window.WindowState != WindowState.FullScreen || !fullscreenButton.Classes.Contains("Active") || titleBar.IsVisible)
        throw new Exception("Clicking fullscreen did not synchronize viewer controls and window chrome");
    window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
    Tick(4);
    if (window.WindowState != WindowState.Maximized || fullscreenButton.Classes.Contains("Active") || !titleBar.IsVisible)
        throw new Exception("Escape did not restore the maximized window after clicking fullscreen");
    window.WindowState = WindowState.Normal;
    Tick(4);
    var viewed=window.FindControl<Image>("PhotoImage")!;
    var originalPath=(string)typeof(PhotosWindow).GetField("_path",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)!;
    var swipeCenter=viewed.TranslatePoint(new Point(viewed.Bounds.Width*.4,viewed.Bounds.Height*.5),window)!.Value;
    window.MouseDown(swipeCenter,MouseButton.Left); window.MouseMove(swipeCenter+new Vector(-220,0),RawInputModifiers.LeftMouseButton); Tick(2); window.MouseUp(swipeCenter+new Vector(-220,0),MouseButton.Left);
    Until(()=>(string)typeof(PhotosWindow).GetField("_path",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)! != originalPath,"Dragging left did not navigate to the next photo");
    Tick(25);
    // Opening another photo always closes the editing tools, even after using them.
    window.FindControl<ToggleButton>("EditToggle")!.IsChecked=true;
    Pump((Task)typeof(PhotosWindow).GetMethod("OpenPhoto",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,new object[]{originalPath})!);
    if(window.FindControl<ToggleButton>("EditToggle")!.IsChecked==true) throw new Exception("Navigation retained edit mode");
    window.FindControl<ToggleButton>("EditToggle")!.IsChecked = true;
    Tick(5);
    window.FindControl<Slider>("ZoomSlider")!.Value = 200; Tick(2);
    if (window.FindControl<ScrollViewer>("ImageScroll")!.Offset.X <= 0) throw new Exception("Zoom should preserve the image center");
    typeof(PhotosWindow).GetMethod("OnFit",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,new object?[] { null,new Avalonia.Interactivity.RoutedEventArgs() });
    Capture(window, $"editor-{(dark ? "dark" : "light")}");
    window.FindControl<Button>("FavoriteButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    var doc = (PhotoDocument)typeof(PhotosWindow).GetField("_document",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)!;
    var exposureControl = window.FindControl<DaisyAdjustmentSlider>("Exposure")!;
    if (window.FindControl<Border>("EditPanel")!.GetVisualDescendants().OfType<NumericUpDown>().Any()) throw new Exception("Editor must not contain Fluent numeric spinners");
    var track = exposureControl.GetVisualDescendants().OfType<Track>().Single();
    var baselinePixel = PreviewLuminance();
    var trackCenter = track.TranslatePoint(new Point(track.Bounds.Width*.5,track.Bounds.Height/2),window)!.Value;
    var trackRight = track.TranslatePoint(new Point(track.Bounds.Width*.65,track.Bounds.Height/2),window)!.Value;
    window.MouseDown(trackCenter,MouseButton.Left);
    window.MouseMove(trackRight,RawInputModifiers.LeftMouseButton); Tick(6);
    if (doc.Edits.Exposure <= .05f || PreviewLuminance() <= baselinePixel) throw new Exception("Exposure must visibly update pixels before releasing the slider");
    var trackFurther = track.TranslatePoint(new Point(track.Bounds.Width*.72,track.Bounds.Height/2),window)!.Value;
    window.MouseMove(trackFurther,RawInputModifiers.LeftMouseButton); Tick(5);
    window.MouseUp(trackFurther,MouseButton.Left); Tick(4);
    doc.Undo();
    if (doc.Edits != new PhotoEdits() || doc.CanUndo) throw new Exception("One slider gesture must be one undo step");
    Invoke("SyncEdits"); Invoke("Render"); Tick(5);
    var contrastControl=window.FindControl<DaisyAdjustmentSlider>("Contrast")!;
    var contrastTrack=contrastControl.GetVisualDescendants().OfType<Track>().Single();
    var contrastCenter=contrastTrack.TranslatePoint(new Point(contrastTrack.Bounds.Width*.5,contrastTrack.Bounds.Height/2),window)!.Value;
    var contrastRight=contrastTrack.TranslatePoint(new Point(contrastTrack.Bounds.Width*.72,contrastTrack.Bounds.Height/2),window)!.Value;
    var neutralLuminance=PreviewLuminance();
    window.MouseDown(contrastCenter,MouseButton.Left); window.MouseMove(contrastRight,RawInputModifiers.LeftMouseButton); Tick(6);
    if (doc.Edits.Contrast <= .05f || PreviewLuminance() >= neutralLuminance) throw new Exception("Contrast must visibly deepen dark pixels before release");
    window.MouseUp(contrastRight,MouseButton.Left); Tick(3); doc.Undo(); Invoke("SyncEdits"); Invoke("Render"); Tick(4);
    exposureControl.Focus(); window.KeyPressQwerty(PhysicalKey.ArrowRight,RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.ArrowRight,RawInputModifiers.None); Tick(3);
    if (doc.Edits.Exposure <= 0 || doc.Edits.Exposure > .03f) throw new Exception("Keyboard slider precision must use SmallChange");
    window.FindControl<Button>("ResetButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    window.FindControl<Slider>("Exposure")!.Value = .4;
    if (!window.FindControl<Button>("ResetButton")!.IsEnabled) throw new Exception("Reset should be available for a pending adjustment");
    window.FindControl<Button>("ResetButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    if (window.FindControl<Slider>("Exposure")!.Value != 0) throw new Exception("Reset should clear a pending slider change");
    window.FindControl<Slider>("Saturation")!.Value = -1; Tick(15);
    Invoke("FlushAdjustments");
    if (!doc.CanUndo || doc.Edits.Saturation != -1) throw new Exception("Adjustment did not update document");
    window.FindControl<ToggleButton>("CompareToggle")!.IsChecked = true; Tick(5);
    if (doc.Edits.Saturation != -1) throw new Exception("Original comparison changed the edit recipe");
    Capture(window,$"compare-{(dark ? "dark" : "light")}");
    window.FindControl<ToggleButton>("CompareToggle")!.IsChecked = false; Tick(5);
    var ocr = window.FindControl<Button>("OcrButton")!;
    ocr.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    var deadline = DateTime.UtcNow.AddSeconds(50);
    while (!ocr.IsEnabled && DateTime.UtcNow < deadline) Tick(1);
    if (!ocr.IsEnabled) throw new Exception("OCR did not complete or report its missing dependency");
    if (string.IsNullOrEmpty(window.FindControl<TextBlock>("Status")!.Text)) throw new Exception("OCR did not report a result");
    if (Environment.GetEnvironmentVariable("DAISYOS_PHOTOS_REQUIRE_OCR") == "1")
    {
        var clipboardText = window.Clipboard!.TryGetTextAsync(); Pump(clipboardText);
        if (!(clipboardText.Result ?? "").Contains("Daisy Photos",StringComparison.OrdinalIgnoreCase)) throw new Exception("Recognized text did not reach clipboard: " + window.FindControl<TextBlock>("Status")!.Text);
    }
    window.Width = 860; window.Height = 580; Capture(window,$"editor-compact-{(dark ? "dark" : "light")}");
    window.FindControl<DaisySegmentedControl>("EditorSections")!.SelectedIndex = 1; Tick(3);
    var cropNumber = window.FindControl<DaisyNumberField>("CropLeft")!;
    var cropEntry = cropNumber.GetVisualDescendants().OfType<TextBox>().Single();
    var committedValue = cropNumber.Value;
    cropEntry.Text = "not a number";
    if (cropNumber.Commit() || cropNumber.Value != committedValue || !cropNumber.HasError) throw new Exception("Invalid numeric drafts must not change committed values");
    cropEntry.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Key=Key.Escape });
    if (cropNumber.HasError) throw new Exception("Escape must restore a valid numeric value");
    cropEntry.Text = "12.5";
    var committed = cropNumber.Commit();
    if (!committed || cropNumber.Value != 12.5m) throw new Exception($"Precision numeric entry failed: success={committed}, value={cropNumber.Value}, text={cropEntry.Text}, range={cropNumber.Minimum}..{cropNumber.Maximum}, error={cropNumber.HasError}");
    var culture=global::System.Globalization.CultureInfo.CurrentCulture;
    try
    {
        global::System.Globalization.CultureInfo.CurrentCulture=global::System.Globalization.CultureInfo.GetCultureInfo("fi-FI");
        cropEntry.Text="13,5";
        if (!cropNumber.Commit() || cropNumber.Value!=13.5m) throw new Exception("Locale decimal separators must be supported");
    }
    finally { global::System.Globalization.CultureInfo.CurrentCulture=culture; }
    cropNumber.Value = 20;
    window.FindControl<ComboBox>("CropPreset")!.SelectedIndex = 1;
    if(cropNumber.Value!=0) throw new Exception("Original crop preset must clear an unapplied numeric draft");
    cropNumber.Value = committedValue;
    var segments=window.FindControl<DaisySegmentedControl>("EditorSections")!.GetVisualDescendants().OfType<DaisySegmentButton>().ToArray();
    if (segments.Count(b=>b.IsChecked==true)!=1 || segments.SelectMany(b=>b.GetVisualDescendants().OfType<Border>()).Count(b=>b.Name=="SelectedSurface" && b.IsVisible)!=1) throw new Exception("Segmented controls must have exactly one visible selection");
    Capture(window,$"crop-controls-{(dark ? "dark" : "light")}");
    window.FindControl<ComboBox>("CropPreset")!.SelectedIndex = 2; Tick(4);
    if (Math.Abs((doc.Edits.CropRight-doc.Edits.CropLeft)*doc.Width - (doc.Edits.CropBottom-doc.Edits.CropTop)*doc.Height) > 1)
        throw new Exception("Square crop preset did not produce square geometry");
    window.FindControl<DaisySegmentedControl>("EditorSections")!.SelectedIndex = 2;
    window.FindControl<CheckBox>("ResizeToggle")!.IsChecked = true;
    window.FindControl<DaisyNumberField>("ExportWidth")!.Value = 210;
    if (window.FindControl<DaisyNumberField>("ExportHeight")!.Value != 210) throw new Exception("Resize aspect lock did not follow crop geometry");
    Capture(window,$"resize-controls-{(dark ? "dark" : "light")}");
    window.FindControl<Button>("UndoButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    if (!doc.CanRedo) throw new Exception("Undo did not preserve redo");
    foreach (var imageIcon in window.GetVisualDescendants().OfType<DaisyIcon>())
        if (!string.IsNullOrWhiteSpace(imageIcon.Path) && !AssetLoader.Exists(new Uri(imageIcon.Path)))
            throw new Exception("Missing bundled icon: " + imageIcon.Icon);
    doc.Apply(doc.Edits with { Rotation = 90 }); Invoke("SyncEdits");
    using (var beforeFlip = doc.Render())
    {
        Handler("OnFlip"); using var horizontal = doc.Render();
        if (beforeFlip.GetPixel(beforeFlip.Width-11,10) != horizontal.GetPixel(10,10)) throw new Exception("Horizontal flip should follow the displayed orientation");
        Handler("OnFlipVertical"); using var vertical = doc.Render();
        if (horizontal.GetPixel(10,horizontal.Height-11) != vertical.GetPixel(10,10)) throw new Exception("Vertical flip should follow the displayed orientation");
    }
    window.FindControl<DaisyNumberField>("CropLeft")!.Value = 10;
    window.FindControl<Slider>("Exposure")!.Value = .2;
    Handler("OnCrop");
    if (Math.Abs(doc.Edits.CropLeft-.1f)>.001 || Math.Abs(doc.Edits.Exposure-.2f)>.001) throw new Exception("Applying crop should retain pending adjustments and crop fields");
    var leaveAttempt = (Task<bool>)Invoke("ReturnToLibrary")!; Tick(3);
    var confirmation = window.OwnedWindows.Single();
    var cancel = confirmation.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content,"Keep editing"));
    cancel.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Pump(leaveAttempt);
    if (leaveAttempt.Result || !window.FindControl<Grid>("Viewer")!.IsVisible) throw new Exception("Keep editing should cancel navigation");
    doc.MarkSaved();
    Pump((Task)Invoke("ReturnToLibrary")!);
    if (!sidebar.IsVisible || Math.Abs(sidebar.TranslatePoint(default,window)!.Value.Y) > .1) throw new Exception("Full-height sidebar was not restored");
    window.FindControl<SearchBar>("SearchBox")!.Text = "not-a-real-filename";
    Tick(24);
    try { Until(() => window.FindControl<TextBlock>("EmptyTitle")!.Text == "No matching photos" && tiles.Children.Count == 0, "Search empty-state label is incorrect"); }
    catch(Exception ex) { throw new Exception($"Search state: query={window.FindControl<SearchBar>("SearchBox")!.Text}, title={window.FindControl<TextBlock>("EmptyTitle")!.Text}, tiles={tiles.Children.Count}, status={window.FindControl<TextBlock>("Status")!.Text}, visible={window.IsVisible}, closed={typeof(PhotosWindow).GetField("_closed",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)}, timer={((DispatcherTimer)typeof(PhotosWindow).GetField("_searchTimer",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)!).IsEnabled}",ex); }
    Capture(window,$"search-empty-{(dark ? "dark" : "light")}");
    window.FindControl<SearchBar>("SearchBox")!.Text = "";
    Tick(24);
    window.Width = 860; window.Height = 580;
    Pump((Task)Invoke("RefreshLibrary")!);
    var order=window.FindControl<ComboBox>("SortBox")!; var refresh=window.FindControl<Button>("RefreshButton")!;
    var orderGrid=(Grid)order.Parent!;
    if(order.Bounds.Right>orderGrid.Bounds.Width+.1 || refresh.Bounds.Right>orderGrid.Bounds.Width+.1 || order.Bounds.Right>refresh.Bounds.Left) throw new Exception("Sort/refresh controls overflow their pill");
    Capture(window,$"library-compact-{(dark ? "dark" : "light")}");
    window.FindControl<SearchBar>("SearchBox")!.Text = "Unreadable"; Tick(24);
    Capture(window,$"unreadable-{(dark ? "dark" : "light")}");
    window.FindControl<SearchBar>("SearchBox")!.Text = ""; Tick(24);
    var paging = Path.Combine(Path.GetTempPath(), "daisy-photos-pages-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(paging);
    for (var p=0;p<1000;p++) File.Copy(Path.Combine(fixtures,"Landscape 02.png"),Path.Combine(paging,$"Photo {p:0000}.png"));
    Pump((Task)typeof(PhotosWindow).GetMethod("LoadFolder",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,new object[] { paging })!);
    Tick(5);
    if ((int)tiles.GetType().GetProperty("ItemCount")!.GetValue(tiles)! != 1000 || tiles.Children.Count >= 200) throw new Exception("Continuous library must virtualize all 1,000 photos");
    var libraryScroll=window.FindControl<ScrollViewer>("LibraryScroll")!;
    if(libraryScroll.Extent.Height-libraryScroll.Viewport.Height-libraryScroll.Offset.Y>2) throw new Exception("Library did not automatically open at the newest end");
    libraryScroll.Offset=new Vector(0,libraryScroll.Extent.Height); Tick(8);
    if (!tiles.Children.Cast<Control>().Any(t=>((string?)t.Tag)?.EndsWith("Photo 0999.png")==true)) throw new Exception("Continuous scrolling did not realize the final photo");
    if(libraryScroll.Extent.Height-libraryScroll.Viewport.Height-libraryScroll.Offset.Y>2) throw new Exception("Library did not open at the newest end");
    var sorted=(List<string>)typeof(PhotosWindow).GetField("_filtered",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(window)!;
    if(File.GetLastWriteTimeUtc(sorted[0])>File.GetLastWriteTimeUtc(sorted[^1])) throw new Exception("Default chronological order is reversed");
    libraryScroll.Offset=new Vector(0,Math.Max(0,libraryScroll.Offset.Y-600)); Tick(8);
    var beforeResize=libraryScroll.Offset;
    if(libraryScroll.Extent.Height-libraryScroll.Viewport.Height-libraryScroll.Offset.Y<100) throw new Exception("Could not scroll up from the newest photos");
    window.Width=1320; window.Height=900; Tick(8);
    window.Width=860; window.Height=580; Tick(8);
    if(libraryScroll.Extent.Height-libraryScroll.Viewport.Height-libraryScroll.Offset.Y<100) throw new Exception("Resize unexpectedly snapped an older position to the bottom");
    window.FindControl<SearchBar>("SearchBox")!.FocusInput(); Tick(1);
    var blankPoint=window.FindControl<Grid>("LibraryWorkspace")!.TranslatePoint(new Point(5,200),window)!.Value;
    window.MouseDown(blankPoint,MouseButton.Left); window.MouseUp(blankPoint,MouseButton.Left); Tick(2);
    if(window.FindControl<SearchBar>("SearchBox")!.IsKeyboardFocusWithin) throw new Exception("Clicking outside search retained its keyboard focus");
    var beforeMenu=libraryScroll.Offset;
    var menuTile=(Button)tiles.Children[0]; menuTile.ContextMenu!.Open(menuTile); Tick(3); menuTile.ContextMenu.Close(); Tick(3);
    if (Math.Abs(libraryScroll.Offset.Y-beforeMenu.Y)>.1) throw new Exception("Context menu dismissal changed scroll position");
    foreach(var size in new[]{52d,110d,168d})
    {
        window.FindControl<Slider>("SizeSlider")!.Value=size; Tick(5);
        var cells=tiles.Children.Cast<Control>().GroupBy(c=>Math.Round(c.Bounds.Y)).OrderByDescending(g=>g.Count()).First();
        if(Math.Abs(cells.Max(c=>c.Bounds.Right)-tiles.Bounds.Width)>.5) throw new Exception($"Grid does not fill its row at thumbnail size {size}: right edge {cells.Max(c=>c.Bounds.Right)}, panel width {tiles.Bounds.Width}, row tiles {cells.Count()}");
    }
    Tick(20);
    // The next window has a usable catalogue before any scan or Show call.
    Until(()=>Directory.GetFiles(Path.Combine(cacheRoot,"daisyos/photos"),"launch-*.bin").Length>0,"Launch catalogue was not written");
    var warm=new PhotosWindow();
    var warmPanel=warm.FindControl<Panel>("Tiles")!;
    if((int)warmPanel.GetType().GetProperty("ItemCount")!.GetValue(warmPanel)! == 0) throw new Exception("Warm launch did not populate the catalogue synchronously");
    var warmCache=(PhotoImageCache)typeof(PhotosWindow).GetField("_images",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(warm)!;
    if(warmCache.DiskHits==0 || warmCache.SourceDecodes!=0) throw new Exception("Warm launch did not prepare disk thumbnails before showing the window");
    warm.Close();
    window.Close(); Tick(2); Directory.Delete(paging,true);
    int PreviewLuminance()
    {
        var bitmap=(Avalonia.Media.Imaging.Bitmap)window.FindControl<Image>("PhotoImage")!.Source!;
        var address=Marshal.AllocHGlobal(4);
        try { bitmap.CopyPixels(new PixelRect(bitmap.PixelSize.Width/2,bitmap.PixelSize.Height/2,1,1),address,4,4); return Marshal.ReadByte(address)+Marshal.ReadByte(address,1)+Marshal.ReadByte(address,2); }
        finally { Marshal.FreeHGlobal(address); }
    }
    void Handler(string name) => typeof(PhotosWindow).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,new object?[] { null,new Avalonia.Interactivity.RoutedEventArgs() });
    object? Invoke(string name) => typeof(PhotosWindow).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,null);
}
Directory.Delete(fixtures,true); Directory.Delete(cacheRoot,true);
Console.WriteLine("PASS: native pointer/keyboard precision sliders, live pixel changes during drag, one-gesture undo, validated numeric drafts, DaisyOS editor controls, full-height sidebar, shared theme-sized title bar and fullscreen restoration, crop presets and aspect-locked resize, original comparison, search empty state, unreadable files, long filenames, persistent cache reuse and invalidation, coalesced decoding, warm-start previews, viewer-first opening, swipe navigation, continuous virtualized scrolling, context-menu scroll preservation, full-width grid, bundled icons, light/dark library and editor, thumbnail sizing, photo loading, favorite, color adjustment, OCR completion/error handling, compact layout, and cleanup.");
void Capture(Window window,string name) { Tick(4); using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)window.Width,(int)window.Height),new Vector(96,96)); bitmap.Render(window); bitmap.Save(Path.Combine(output,name+".png")); }
void Pump(Task task) { var timeout = DateTime.UtcNow.AddSeconds(30); while (!task.IsCompleted && DateTime.UtcNow < timeout) { Tick(1); Thread.Sleep(10); } if (!task.IsCompleted) throw new TimeoutException("Asynchronous UI work did not complete in 30 seconds."); task.GetAwaiter().GetResult(); Tick(2); }
void Until(Func<bool> predicate,string error) { var deadline=DateTime.UtcNow.AddSeconds(10); while(!predicate() && DateTime.UtcNow<deadline) Tick(1); if(!predicate()) throw new Exception(error); }
void Tick(int count) { for (var i=0;i<count;i++) { using var turn=new CancellationTokenSource(10); Dispatcher.UIThread.MainLoop(turn.Token); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); } }
public sealed class ReferenceApp : Application
{
 public override void Initialize() { var original = new App(); original.Initialize(); var resources = original.Resources; original.Resources = new ResourceDictionary(); Resources = resources; foreach (var style in original.Styles.ToArray()) { original.Styles.Remove(style); Styles.Add(style); } }
}
