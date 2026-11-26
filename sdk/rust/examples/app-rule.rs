fn main() {
    let id = std::env::args().nth(1).expect("Pass the application's exact Wayland app ID");
    let applied = daisy_window_material::set_application_material(&id,
        daisy_window_material::Material::Mica, daisy_window_material::Theme::System).unwrap_or(false);
    println!("{applied}");
    if !applied { std::process::exit(1); }
}
