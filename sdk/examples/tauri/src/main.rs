fn main() {
    tauri::Builder::default().on_page_load(|view, _| {
        // GTK's observed Wayland ID can differ from the bundle identifier.
        let id = std::env::var("DAISY_MICA_APP_ID").unwrap_or_else(|_| "daisy-mica-demo".into());
        let supported = daisy_window_material::set_application_material(&id,
            daisy_window_material::Material::Mica, daisy_window_material::Theme::System).unwrap_or(false);
        if supported { let _ = view.eval("document.documentElement.style.backgroundColor = 'transparent'"); }
    }).run(tauri::generate_context!()).expect("Tauri application failed");
}
