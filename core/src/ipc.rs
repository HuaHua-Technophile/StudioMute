//! Route actions through the resident MIDI listener. Never replay an action.
use super::*;
use std::{
    fs::{File, OpenOptions},
    io::{Read, Write},
    os::windows::io::{AsRawHandle, FromRawHandle},
    ptr::null_mut,
    thread,
    time::Duration,
};
use windows_sys::Win32::{
    Foundation::*,
    Storage::FileSystem::*,
    System::{Diagnostics::ToolHelp::*, Pipes::*, RemoteDesktop::ProcessIdToSessionId},
};

fn pipe(pid: u32) -> String {
    format!(r"\\.\pipe\StudioMute.Host.{pid}")
}
fn request(pid: u32, v: Value) -> Answer {
    let mut stream = OpenOptions::new()
        .read(true)
        .write(true)
        .open(pipe(pid))
        .map_err(|_| "后台正在处理请求，请稍后再试")?;
    let mut actual = 0;
    if unsafe { GetNamedPipeServerProcessId(stream.as_raw_handle(), &mut actual) } == 0
        || actual != pid
    {
        return Err("后台身份不匹配".into());
    }
    let payload = v.to_string();
    if payload.len() > 16384 {
        return Err("请求过长".into());
    }
    stream.write_all(payload.as_bytes()).map_err(err)?;
    let mut data = [0u8; 16384];
    let n = stream.read(&mut data).map_err(err)?;
    serde_json::from_slice(&data[..n]).map_err(err)?
}
fn target(c: &Config) -> Value {
    json!([c.id, c.host, c.track, c.tracks, c.group, c.song, c.track_id])
}
pub fn call(pid: u32, c: &Config, op: &str) -> Answer {
    request(pid, json!({"op":op,"target":target(c)}))
}
pub fn states() -> Result<Value, String> {
    let pid = desktop::resident_pid().ok_or("后台未启动")?;
    serde_json::from_str(&request(pid, json!({"op":"states"}))?).map_err(err)
}
// SSH has no desktop. Ask only an interactive listener for its visible DAW title.
pub fn remote_title() -> Answer {
    let mut session = 0u32;
    let mut titles = std::collections::BTreeSet::new();
    unsafe {
        if ProcessIdToSessionId(std::process::id(), &mut session) == 0 || session != 0 {
            return Err("当前看不到已打开的工程".into());
        }
        let snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if snap == INVALID_HANDLE_VALUE {
            return Err("无法读取进程".into());
        }
        let mut p = PROCESSENTRY32W {
            dwSize: std::mem::size_of::<PROCESSENTRY32W>() as u32,
            ..Default::default()
        };
        let mut more = Process32FirstW(snap, &mut p);
        while more != 0 {
            let len = p
                .szExeFile
                .iter()
                .position(|x| *x == 0)
                .unwrap_or(p.szExeFile.len());
            if String::from_utf16_lossy(&p.szExeFile[..len])
                .eq_ignore_ascii_case("studiomute-core.exe")
                && ProcessIdToSessionId(p.th32ProcessID, &mut session) != 0
                && session > 0
            {
                if let Ok(t) = request(p.th32ProcessID, json!({"op":"title"})) {
                    if !t.is_empty() {
                        titles.insert(t);
                    }
                }
            }
            more = Process32NextW(snap, &mut p)
        }
        CloseHandle(snap);
    }
    if titles.len() == 1 {
        Ok(titles.pop_first().unwrap())
    } else {
        Err("请在机架电脑登录用户的桌面启动 StudioMute 后台并打开目标工程，再确认绑定。".into())
    }
}
fn serve_one(f: &mut File, c: &Config) -> Answer {
    let mut buf = [0u8; 16384];
    let mut avail = 0;
    for _ in 0..100 {
        if unsafe {
            PeekNamedPipe(
                f.as_raw_handle(),
                null_mut(),
                0,
                null_mut(),
                &mut avail,
                null_mut(),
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
    if avail == 0 || avail > 16384 {
        return Err("无效请求".into());
    }
    let n = f.read(&mut buf).map_err(err)?;
    let v: Value = serde_json::from_slice(&buf[..n]).map_err(err)?;
    let op = v["op"].as_str().ok_or("无效请求")?;
    match op {
        "title" => return midi::studio().map(|s| s.1),
        "states" => {
            return Ok(
                json!(c.bindings().iter().map(cached_state).collect::<Vec<_>>()).to_string(),
            );
        }
        "status" | "toggle" | "mute" | "live" => {}
        _ => return Err("无效指令".into()),
    }
    let item = c
        .bindings()
        .into_iter()
        .find(|r| {
            if !r.enabled {
                return false;
            }
            let mut t = target(r);
            if r.id.is_empty() {
                t[0] = v["target"][0].clone()
            }
            t == v["target"]
        })
        .ok_or("目标已变化，请保存配置后再操作")?;
    let r = action(&item, op);
    if op != "status" {
        desktop::notify(&item, r.as_deref().unwrap_or("UNKNOWN"));
    }
    r
}
pub fn listen(c: Config) {
    thread::spawn(move || unsafe {
        let name: Vec<u16> = pipe(std::process::id()).encode_utf16().chain([0]).collect();
        let h = CreateNamedPipeW(
            name.as_ptr(),
            PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE,
            PIPE_REJECT_REMOTE_CLIENTS,
            1,
            16384,
            16384,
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
