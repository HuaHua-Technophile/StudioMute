//! Local, bounded handoff to Settings. No HTTP, exception data or user text.
use std::{
    fs::{self, OpenOptions},
    io::{self, Write},
    os::windows::ffi::OsStrExt,
    panic,
    path::Path,
};
use windows_sys::Win32::Storage::FileSystem::MoveFileW;

const PANIC: &[u8] = concat!(env!("CARGO_PKG_VERSION"), "|core-panic").as_bytes();
const FAILURE: &[u8] = concat!(env!("CARGO_PKG_VERSION"), "|core-failure").as_bytes();

// A panic hook would also capture panics that a dependency handles. Instead,
// record only an unwind that escapes the resident, then preserve its exit.
pub(crate) fn resident<T>(run: impl FnOnce() -> T + panic::UnwindSafe) -> T {
    match panic::catch_unwind(run) {
        Ok(result) => result,
        Err(payload) => {
            record(PANIC);
            panic::resume_unwind(payload)
        }
    }
}

pub(crate) fn loop_failure() {
    record(FAILURE);
}

fn record(marker: &'static [u8]) {
    // The original panic is already caught here. A reporting error must
    // never replace it or cause a second panic during stack unwinding.
    let _ = panic::catch_unwind(|| {
        if let Ok(config) = crate::path()
            && let Some(folder) = config.parent()
        {
            let _ = write(folder, marker);
        }
    });
}

fn absent(file: &Path) -> io::Result<bool> {
    match file.symlink_metadata() {
        Ok(_) => Ok(false), // includes directories and dangling symlinks
        Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(true),
        Err(e) => Err(e),
    }
}

fn write(folder: &Path, marker: &'static [u8]) -> io::Result<()> {
    let disabled = folder.join("reporting.disabled");
    let pending = folder.join("core-error.pending");
    if !absent(&disabled)? || !absent(&pending)? {
        return Ok(());
    }
    fs::create_dir_all(folder)?;
    let temp = folder.join(format!(".core-error-{}.tmp", std::process::id()));
    let mut file = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&temp)?;
    let result = (|| {
        file.write_all(marker)?;
        file.sync_all()?;
        drop(file);
        if !absent(&disabled)? {
            return Ok(false);
        }
        // Same-directory publication; MoveFileW never replaces an existing
        // destination, even if another process won after our first check.
        let wide = |path: &Path| {
            path.as_os_str()
                .encode_wide()
                .chain([0])
                .collect::<Vec<_>>()
        };
        let from = wide(&temp);
        let to = wide(&pending);
        if unsafe { MoveFileW(from.as_ptr(), to.as_ptr()) } == 0 {
            return Err(io::Error::last_os_error());
        }
        Ok(true)
    })();
    if !matches!(result, Ok(true)) {
        let _ = fs::remove_file(&temp);
    }
    result.map(drop)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn opt_out_no_overwrite_and_exact_bytes() {
        let dir = std::env::temp_dir().join(format!(
            "StudioMute-marker-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        fs::create_dir(&dir).unwrap();
        let flag = dir.join("reporting.disabled");
        let path = dir.join("core-error.pending");
        let temp = dir.join(format!(".core-error-{}.tmp", std::process::id()));
        fs::write(&flag, b"").unwrap();
        write(&dir, PANIC).unwrap();
        assert!(!path.exists() && !temp.exists());
        fs::remove_file(&flag).unwrap();
        fs::create_dir(&flag).unwrap();
        write(&dir, FAILURE).unwrap();
        assert!(!path.exists());
        fs::remove_dir(&flag).unwrap();
        fs::write(&temp, b"other").unwrap();
        assert!(write(&dir, PANIC).is_err());
        assert_eq!(fs::read(&temp).unwrap(), b"other");
        fs::remove_file(temp).unwrap();
        write(&dir, FAILURE).unwrap();
        write(&dir, PANIC).unwrap();
        assert_eq!(
            fs::read_to_string(&path).unwrap(),
            format!("{}|core-failure", env!("CARGO_PKG_VERSION"))
        );
        fs::remove_file(&path).unwrap();
        write(&dir, PANIC).unwrap();
        assert_eq!(
            fs::read_to_string(&path).unwrap(),
            format!("{}|core-panic", env!("CARGO_PKG_VERSION"))
        );
        fs::remove_file(path).unwrap();
        fs::remove_dir(dir).unwrap();
    }

    #[test]
    fn ordinary_results_pass_through() {
        assert_eq!(
            resident(|| Err::<(), _>("not configured")),
            Err("not configured")
        );
        assert_eq!(resident(|| 42), 42);
    }
}
