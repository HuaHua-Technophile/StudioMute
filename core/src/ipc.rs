//! The settings process talks to the existing MIDI listener. Never retry a toggle.
use super::*;
use std::{
    fs::{File, OpenOptions},
    io::{Read, Write},
    os::windows::io::{AsRawHandle, FromRawHandle},
    thread,
    time::Duration,
};
use windows_sys::Win32::{Foundation::*, Storage::FileSystem::*, System::Pipes::*};
fn name() -> String {
    format!(r"\\.\pipe\StudioMute.Host.{}", std::process::id())
}
pub fn call(pid: u32, c: &Config, op: &str) -> Answer {
    let mut stream = OpenOptions::new()
        .read(true)
        .write(true)
        .open(format!(r"\\.\pipe\StudioMute.Host.{pid}"))
        .map_err(|_| "后台正在处理请求，请稍后再试")?;
    let mut actual = 0;
    if unsafe { GetNamedPipeServerProcessId(stream.as_raw_handle(), &mut actual) } == 0
        || actual != pid
    {
        return Err("后台身份不匹配".into());
    }
    let payload = json!([c.host, c.track, op]).to_string();
    stream.write_all(payload.as_bytes()).map_err(err)?;
    let mut data = [0; 4096];
    let n = stream.read(&mut data).map_err(err)?;
    serde_json::from_slice(&data[..n]).map_err(err)?
}
fn serve_one(f: &mut File, c: &Config) -> Answer {
    let mut buf = [0; 2048];
    let mut avail = 0;
    for _ in 0..100 {
        if unsafe {
            PeekNamedPipe(
                f.as_raw_handle(),
                std::ptr::null_mut(),
                0,
                std::ptr::null_mut(),
                &mut avail,
                std::ptr::null_mut(),
            )
        } == 0
        {
            return Err("连接中断".into());
        }
        if avail > 0 {
            break;
        }
        thread::sleep(Duration::from_millis(5));
    }
    if avail == 0 || avail > 2048 {
        return Err("无效请求".into());
    }
    let n = f.read(&mut buf).map_err(err)?;
    let (host, track, op): (String, u8, String) = serde_json::from_slice(&buf[..n]).map_err(err)?;
    if host != c.host || track != c.track {
        return Err("目标已变化，请重新保存".into());
    }
    let r = action(c, &op);
    if op != "status" {
        desktop::notify(c, r.as_deref().unwrap_or("UNKNOWN"));
    }
    r
}
pub fn listen(c: Config) {
    thread::spawn(move || unsafe {
        let name: Vec<u16> = name().encode_utf16().chain([0]).collect();
        let h = CreateNamedPipeW(
            name.as_ptr(),
            PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE,
            PIPE_REJECT_REMOTE_CLIENTS,
            1,
            4096,
            2048,
            500,
            std::ptr::null(),
        );
        if h == INVALID_HANDLE_VALUE {
            return;
        }
        let mut file = File::from_raw_handle(h);
        loop {
            if ConnectNamedPipe(h, std::ptr::null_mut()) != 0
                || GetLastError() == ERROR_PIPE_CONNECTED
            {
                let result = serve_one(&mut file, &c);
                let _ = file.write_all(serde_json::to_string(&result).unwrap().as_bytes());
                FlushFileBuffers(h);
            }
            DisconnectNamedPipe(h);
        }
    });
}
