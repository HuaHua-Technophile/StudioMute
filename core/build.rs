use std::{env, path::PathBuf, process::Command};
fn main() {
    println!("cargo:rerun-if-changed=../assets/StudioMute.ico");
    println!("cargo:rerun-if-env-changed=WINDRES");
    let icon = std::fs::read("../assets/StudioMute.ico").expect("missing StudioMute.ico");
    assert!(icon.starts_with(&[0, 0, 1, 0]), "invalid StudioMute.ico");
    let windres = env::var_os("WINDRES").unwrap_or_else(|| "windres".into());
    let out = PathBuf::from(env::var_os("OUT_DIR").unwrap());
    let file = out.join("icon.o");
    let rc = out.join("icon.rc");
    std::fs::write(&rc, r#"1 ICON "../assets/StudioMute.ico""#).unwrap();
    assert!(
        Command::new(windres)
            .arg("-i")
            .arg(rc)
            .args(["-O", "coff", "-o"])
            .arg(&file)
            .status()
            .expect("windres unavailable: install MinGW-w64 or set WINDRES")
            .success()
            && file.is_file(),
        "windres failed to compile StudioMute.ico"
    );
    println!("cargo:rustc-link-arg={}", file.display());
}
