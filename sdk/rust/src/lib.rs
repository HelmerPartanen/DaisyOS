//! Call only on the toolkit's Wayland thread. This library never connects,
//! dispatches or commits a surface. The host remains responsible for its queue.
use std::{cell::Cell, ffi::c_void, marker::PhantomData, ptr::NonNull, rc::Rc};
#[repr(u32)]
#[derive(Clone, Copy)]
pub enum Material { None = 0, Mica = 1, MicaAlt = 2 }
#[repr(u32)]
#[derive(Clone, Copy)]
pub enum Theme { System = 0, Light = 1, Dark = 2 }
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Applied { Unavailable, Material, Fallback }

#[link(name = "daisy-material")]
extern "C" {
    fn daisy_material_bind(registry: *mut c_void, name: u32) -> *mut c_void;
    fn daisy_material_unbind(manager: *mut c_void);
    fn daisy_material_create(manager: *mut c_void, surface: *mut c_void,
        callback: unsafe extern "C" fn(*mut c_void, u32, u32), context: *mut c_void) -> *mut c_void;
    fn daisy_material_set(surface: *mut c_void, kind: u32, theme: u32);
    fn daisy_material_destroy(surface: *mut c_void);
    fn daisy_material_region(surface: *mut c_void, whole: i32, rectangles: *const i32, count: u32);
    fn daisy_material_set_x11(connection: *mut c_void, window: u32, kind: u32, theme: u32) -> i32;
}

pub struct Manager { raw: NonNull<c_void>, _thread: PhantomData<Rc<()>> }
impl Manager {
    /// # Safety
    /// `registry` must be the live toolkit registry. `name` must be its advertised
    /// daisy_material_manager_v1 global. Drop before that connection is destroyed.
    pub unsafe fn bind(registry: NonNull<c_void>, name: u32) -> Option<Self> {
        NonNull::new(daisy_material_bind(registry.as_ptr(), name)).map(|raw| Self { raw, _thread: PhantomData })
    }
    /// # Safety
    /// Surface and manager must belong to the SAME display/queue. Create only
    /// one material object per surface, and drop it before destroying the surface.
    pub unsafe fn surface(&self, surface: NonNull<c_void>) -> Option<Surface<'_>> {
        let state = Box::new(Cell::new(Applied::Unavailable));
        let context = (&*state as *const Cell<Applied>).cast_mut().cast::<c_void>();
        let raw = NonNull::new(daisy_material_create(self.raw.as_ptr(), surface.as_ptr(), applied, context))?;
        Some(Surface { raw, state, _manager: PhantomData })
    }
}
impl Drop for Manager { fn drop(&mut self) { unsafe { daisy_material_unbind(self.raw.as_ptr()) } } }
pub struct Surface<'a> { raw: NonNull<c_void>, state: Box<Cell<Applied>>, _manager: PhantomData<&'a Manager> }
impl Surface<'_> {
    pub fn set(&mut self, material: Material, theme: Theme) {
        unsafe { daisy_material_set(self.raw.as_ptr(), material as u32, theme as u32) }
    }
    pub fn applied(&self) -> Applied { self.state.get() }
    /// None selects the whole surface; an empty slice selects no material area.
    /// Rectangles are surface-local logical x/y/width/height values.
    pub fn set_region(&mut self, rectangles: Option<&[[i32; 4]]>) -> bool {
        let region = rectangles.unwrap_or(&[]);
        if region.len() > 256 || region.iter().any(|r| r[0].abs_diff(0) > 32768 || r[1].abs_diff(0) > 32768 || !(0..=32768).contains(&r[2]) || !(0..=32768).contains(&r[3])) { return false; }
        unsafe { daisy_material_region(self.raw.as_ptr(), if rectangles.is_none() { 1 } else { 0 }, region.as_ptr().cast(), region.len() as u32) }
        true
    }
}
impl Drop for Surface<'_> { fn drop(&mut self) { unsafe { daisy_material_destroy(self.raw.as_ptr()) } } }
unsafe extern "C" fn applied(context: *mut c_void, _kind: u32, state: u32) {
    let state_cell = &*context.cast::<Cell<Applied>>();
    state_cell.set(match state { 1 => Applied::Material, 2 => Applied::Fallback, _ => Applied::Unavailable });
}
/// # Safety
/// Connection must be a live xcb_connection_t used on its owning thread.
pub unsafe fn set_x11(connection: NonNull<c_void>, window: u32, material: Material, theme: Theme) -> bool {
    daisy_material_set_x11(connection.as_ptr(), window, material as u32, theme as u32) != 0
}

/// Explicit application-wide opt-in for toolkits (including Tauri) that do not
/// expose their Wayland registry. Requires the app's exact xdg application ID.
/// The rule lasts until cleared or the compositor exits. No background process.
pub fn set_application_material(app_id: &str, material: Material, theme: Theme) -> std::io::Result<bool> {
    let result = std::process::Command::new("qdbus6").args([
        "org.kde.KWin", "/DaisyOS/WindowMaterial", "org.daisyos.WindowMaterial1.SetApplicationMaterial",
        app_id, &(material as u32).to_string(), &(theme as u32).to_string(),
    ]).output()?;
    Ok(result.status.success() && String::from_utf8_lossy(&result.stdout).trim() == "true")
}

pub fn clear_application_material(app_id: &str) -> std::io::Result<bool> {
    let result = std::process::Command::new("qdbus6").args([
        "org.kde.KWin", "/DaisyOS/WindowMaterial", "org.daisyos.WindowMaterial1.ClearApplicationMaterial", app_id,
    ]).output()?;
    Ok(result.status.success())
}
