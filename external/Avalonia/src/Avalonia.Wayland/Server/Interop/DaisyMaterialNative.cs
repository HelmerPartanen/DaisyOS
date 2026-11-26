using System;
using System.Runtime.InteropServices;

namespace Avalonia.Wayland.Server.Interop;

// Calls run exclusively on the Wayland worker. Child proxies inherit the registry's
// native event queue; callbacks therefore cannot race UI or another dispatcher.
internal static class DaisyMaterialNative
{
    private const string Library = "libdaisy-material.so.1";
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void Applied(IntPtr context, uint kind, uint state);
    [DllImport(Library, EntryPoint = "daisy_material_bind")]
    internal static extern IntPtr Bind(IntPtr registry, uint name);
    [DllImport(Library, EntryPoint = "daisy_material_bind_versioned")]
    internal static extern IntPtr BindVersioned(IntPtr registry, uint name, uint version);
    [DllImport(Library, EntryPoint = "daisy_material_region_limit")]
    private static extern uint NativeRegionLimit(IntPtr surface);
    internal static uint RegionLimit(IntPtr surface)
    {
        try { return NativeRegionLimit(surface); }
        catch (EntryPointNotFoundException) { return 256; }
    }
    [DllImport(Library, EntryPoint = "daisy_material_unbind")]
    internal static extern void Unbind(IntPtr manager);
    [DllImport(Library, EntryPoint = "daisy_material_create")]
    internal static extern IntPtr Create(IntPtr manager, IntPtr surface, Applied applied, IntPtr context);
    [DllImport(Library, EntryPoint = "daisy_material_set")]
    internal static extern void Set(IntPtr surface, uint kind, uint theme);
    [DllImport(Library, EntryPoint = "daisy_material_region")]
    internal static extern void Region(IntPtr surface, int wholeSurface, int[] rectangles, uint count);
    [DllImport(Library, EntryPoint = "daisy_material_destroy")]
    internal static extern void Destroy(IntPtr surface);
}
