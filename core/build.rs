use std::{env, path::PathBuf, process::Command};
fn main() {
    println!("cargo:rerun-if-changed=../assets/StudioMute.ico");
    let out = PathBuf::from(env::var_os("OUT_DIR").unwrap());
    let file = out.join("icon.o");
    let rc = out.join("icon.rc");
    std::fs::write(&rc, r#"1 ICON "../assets/StudioMute.ico""#).unwrap();
    assert!(
        Command::new("windres")
            .arg("-i")
            .arg(rc)
            .args(["-O", "coff", "-o"])
            .arg(&file)
            .status()
            .unwrap()
            .success()
    );
    println!("cargo:rustc-link-arg={}", file.display());
}
