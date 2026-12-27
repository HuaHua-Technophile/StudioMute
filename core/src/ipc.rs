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

const FRAME: usize = 16 * 1024;
// Both sides verify the user owning the opposite process. Read-only title
// queries may cross Windows sessions, but only under that same account.
pub(crate) fn peer(pid: u32) -> Result<bool, String> {
    same_user_image(pid, "studiomute-core.exe")
}
pub(crate) fn same_user_image(pid: u32, name_expected: &str) -> Result<bool, String> {
    let exe = user_image(pid)?;
    if !image_is(&exe, name_expected) {
        return Err("未知通信端".into());
    }
    Ok(exe.parent() == std::env::current_exe().map_err(err)?.parent())
}
fn image_is(exe: &std::path::Path, name: &str) -> bool {
    exe.file_name()
        .is_some_and(|n| n.eq_ignore_ascii_case(name))
}
fn user_image(pid: u32) -> Result<PathBuf, String> {
    use windows_sys::Win32::{Security::*, System::Threading::*};
    struct Owned(HANDLE);
    impl Drop for Owned {
        fn drop(&mut self) {
            unsafe {
                CloseHandle(self.0);
            }
        }
    }
    fn owner(h: HANDLE) -> Result<Vec<usize>, String> {
        unsafe {
            let mut token = null_mut();
            if OpenProcessToken(h, TOKEN_QUERY, &mut token) == 0 {
                return Err("无法验证进程令牌".into());
            }
            let token = Owned(token);
            let mut bytes = 0;
            GetTokenInformation(token.0, TokenUser, null_mut(), 0, &mut bytes);
            if !(std::mem::size_of::<TOKEN_USER>() as u32..=4096).contains(&bytes) {
                return Err("无效用户信息".into());
            }
            let mut data = vec![0usize; (bytes as usize).div_ceil(std::mem::size_of::<usize>())];
            if GetTokenInformation(
                token.0,
                TokenUser,
                data.as_mut_ptr().cast(),
                bytes,
                &mut bytes,
            ) == 0
            {
                return Err("无法读取用户信息".into());
            }
            Ok(data)
        }
    }
    unsafe {
        let h = Owned(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid));
        if h.0.is_null() {
            std::mem::forget(h);
            return Err("后台进程已退出或权限不符".into());
        }
        let a = owner(GetCurrentProcess())?;
        let b = owner(h.0)?;
        if EqualSid(
            (*(a.as_ptr() as *const TOKEN_USER)).User.Sid,
            (*(b.as_ptr() as *const TOKEN_USER)).User.Sid,
        ) == 0
        {
            return Err("进程用户不匹配".into());
        }
        let mut name = vec![0u16; 32768];
        let mut size = name.len() as u32;
        if QueryFullProcessImageNameW(h.0, 0, name.as_mut_ptr(), &mut size) == 0 {
            return Err("无法识别进程".into());
        }
        Ok(PathBuf::from(String::from_utf16_lossy(
            &name[..size as usize],
        )))
    }
}
fn same_session(pid: u32) -> bool {
    let (mut client, mut host) = (0, 0);
    unsafe {
        ProcessIdToSessionId(pid, &mut client) != 0
            && ProcessIdToSessionId(std::process::id(), &mut host) != 0
            && host == client
    }
}
// An SSH agent needs the interactive Studio One title, but not the keyboard
// session's rule states or the ability to operate the listener's rules.
fn allowed_client(exe: &std::path::Path, host: &std::path::Path, op: &str, local: bool) -> bool {
    if matches!(
        op,
        "preview" | "preview-update" | "preview-stop" | "preview-state"
    ) {
        return local
            && exe.parent() == host.parent()
            && (image_is(exe, "StudioMute.Settings.exe") || image_is(exe, "studiomute-core.exe"));
    }
    exe.parent() == host.parent()
        && ((image_is(exe, "studiomute-core.exe")
            && (op == "title"
                || local && matches!(op, "states" | "status" | "mute" | "live" | "toggle")))
            || (local && op == "states" && image_is(exe, "StudioMute.Settings.exe")))
}
#[test]
fn remote_core_can_read_only_the_title() {
    use std::path::Path;
    let host = Path::new(r"C:\App\studiomute-core.exe");
    let other = Path::new(r"C:\Other\studiomute-core.exe");
    for op in ["states", "status", "mute", "live", "toggle"] {
        assert!(allowed_client(host, host, op, true));
        assert!(!allowed_client(host, host, op, false));
        assert!(!allowed_client(other, host, op, true));
    }
    for local in [true, false] {
        assert!(allowed_client(host, host, "title", local));
        assert!(!allowed_client(other, host, "title", local));
        assert!(!allowed_client(host, host, "unknown", local));
    }
}
#[test]
fn settings_can_only_poll_the_same_install_and_session() {
    use std::path::Path;
    let host = Path::new(r"C:\App\studiomute-core.exe");
    let settings = Path::new(r"C:\App\StudioMute.Settings.exe");
    for op in ["preview", "preview-update", "preview-stop", "preview-state"] {
        for source in [settings, host] {
            assert!(allowed_client(source, host, op, true));
            assert!(!allowed_client(source, host, op, false));
        }
        assert!(!allowed_client(
            Path::new(r"C:\Other\StudioMute.Settings.exe"),
            host,
            op,
            true
        ));
    }
    assert!(allowed_client(settings, host, "states", true));
    assert!(!allowed_client(settings, host, "states", false));
    for op in ["title", "mute", "toggle", "live", "status", "unknown"] {
        assert!(!allowed_client(settings, host, op, true));
    }
    assert!(allowed_client(host, host, "title", false));
    assert!(!allowed_client(
        Path::new(r"C:\Other\StudioMute.Settings.exe"),
        host,
        "states",
        true
    ));
    assert!(!allowed_client(
        Path::new(r"C:\App\Other.exe"),
        host,
        "states",
        true
    ));
}
// Peek before reading so a stalled client cannot hold the only listener forever.
fn readable(f: &File, limit: Duration) -> Result<usize, String> {
    let start = std::time::Instant::now();
    loop {
        let mut available = 0;
        if unsafe {
            PeekNamedPipe(
                f.as_raw_handle(),
                null_mut(),
                0,
                null_mut(),
                &mut available,
                null_mut(),
            )
        } == 0
        {
            return Err("连接中断".into());
        }
        if available > 0 {
            return Ok(available as usize);
        }
        if start.elapsed() >= limit {
            return Err("通信超时，请检查当前状态".into());
        }
        thread::sleep(Duration::from_millis(3))
    }
}
fn request(pid: u32, v: Value) -> Answer {
    use std::os::windows::fs::OpenOptionsExt;
    let address = pipe(pid);
    let start = std::time::Instant::now();
    // Only retry before any bytes are sent.
    let mut stream = loop {
        match OpenOptions::new()
            .read(true)
            .write(true)
            .security_qos_flags(SECURITY_IDENTIFICATION)
            .open(&address)
        {
            Ok(f) => break f,
            Err(e)
                if e.raw_os_error() == Some(ERROR_PIPE_BUSY as i32)
                    && start.elapsed() < Duration::from_millis(160) =>
            {
                thread::sleep(Duration::from_millis(5))
            }
            Err(_) => return Err("后台未响应或正在处理请求".into()),
        }
    };
    let mut actual = 0;
    if unsafe { GetNamedPipeServerProcessId(stream.as_raw_handle(), &mut actual) } == 0
        || actual != pid
        || !peer(pid)?
    {
        return Err("后台身份不匹配".into());
    }
    let payload = v.to_string();
    if payload.len()
        > if v["op"] == "preview" {
            MAX_FRAME as usize
        } else {
            FRAME
        }
    {
        return Err("请求过长".into());
    }
    stream.write_all(payload.as_bytes()).map_err(err)?;
    let limit = if v["op"] == "title" { 500 } else { 12000 };
    let n = readable(&stream, Duration::from_millis(limit))?;
    if n > FRAME {
        return Err("响应过长".into());
    }
    let mut data = vec![0; n];
    stream.read_exact(&mut data).map_err(err)?;
    let _ = stream.write_all(&[1]);
    serde_json::from_slice(&data).map_err(err)?
}
fn target(c: &Config) -> Value {
    json!([
        c.id,
        c.host.to_ascii_lowercase(),
        c.track,
        c.tracks,
        c.group,
        c.song,
        c.track_id,
        c.track_ids
    ])
}
fn matches_target(rule: &Config, requested: &Value) -> bool {
    let mut t = target(rule);
    if rule.id.is_empty() && requested[0].is_string() {
        t[0] = requested[0].clone();
    }
    t == *requested
}
#[test]
fn resident_and_server_agree_on_legacy_and_explicit_ids() {
    for id in ["", "one"] {
        let rule = Config {
            id: id.into(),
            ..Config::default()
        };
        for requested in ["", "one", "two"] {
            let c = Config {
                id: requested.into(),
                host: "LOCAL".into(),
                ..Config::default()
            };
            let expected = id.is_empty() || requested == id;
            assert_eq!(rule.same_target(&c), expected);
            assert_eq!(matches_target(&rule, &target(&c)), expected);
        }
    }
}
pub fn call(pid: u32, c: &Config, op: &str) -> Answer {
    request(pid, json!({"op":op,"target":target(c)}))
}
pub fn preview(rule: Option<&Config>) -> Answer {
    let id = match desktop::resident_pid() {
        Some(id) => id,
        None if rule.is_none() => return Ok("STOPPED".into()),
        None => {
            desktop::ensure_preview_host()?;
            desktop::resident_pid().ok_or("后台未启动")?
        }
    };
    let token = "00000000000000000000000000000000";
    let payload = if let Some(rule) = rule {
        json!({"op":"preview","token":token,"rule":rule})
    } else {
        json!({"op":"preview-stop","token":token})
    };
    request(id, payload)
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
                && let Ok(t) = request(p.th32ProcessID, json!({"op":"title"}))
                && !t.is_empty()
            {
                titles.insert(t);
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
fn same_bindings(c: &Config, disk: &Config) -> bool {
    // The listener owns hotkeys, foreground scope, overlays and discovery.
    // Matching channels alone doesn't prove the loaded configuration is
    // current. Dragging only changes screen/position/x/y in the desktop
    // thread; those four fields may legitimately differ from the IPC copy.
    c.rules.len() == disk.rules.len()
        && c.bindings_ref().zip(disk.bindings_ref()).all(|(x, y)| {
            x.id == y.id
                && x.enabled == y.enabled
                && x.same_target(y)
                && x.label == y.label
                && x.toggle_key == y.toggle_key
                && x.mute_key == y.mute_key
                && x.live_key == y.live_key
                && x.hold_mute_key == y.hold_mute_key
                && x.hold_live_key == y.hold_live_key
                && x.apps == y.apps
                && x.advertise == y.advertise
                && x.mode == y.mode
                && x.style == y.style
                && x.color == y.color
                && x.warn_color == y.warn_color
                && x.live_color == y.live_color
                && x.radius == y.radius
                && x.opacity == y.opacity
                && x.size == y.size
                && x.duration == y.duration
                && x.through == y.through
                && x.draggable == y.draggable
                && x.exclude_capture == y.exclude_capture
                && x.topmost == y.topmost
                && x.animate == y.animate
        })
}

#[test]
fn only_drag_coordinates_can_differ_from_loaded_settings() {
    let profile = Config {
        rules: vec![Config {
            id: "second".into(),
            ..Default::default()
        }],
        ..Default::default()
    };
    // Exercise every serialized field in both the parent and a child.
    // New profile fields must be considered explicitly by same_bindings.
    let initial = serde_json::to_value(&profile).unwrap();
    for row in [None, Some(0_usize)] {
        let source = row.map_or(&initial, |i| &initial["rules"][i]);
        for (name, old) in source.as_object().unwrap() {
            if name == "rules" {
                continue;
            }
            let replacement = match old {
                Value::String(s) => json!(format!("{s}X")),
                Value::Bool(b) => json!(!b),
                Value::Number(n) => json!(n.as_i64().unwrap() + 1),
                Value::Array(_) if name == "tracks" => json!([3]),
                Value::Array(_) if name == "trackIds" => json!(["different"]),
                _ => panic!("missing fixture for {name}"),
            };
            let mut changed = initial.clone();
            let target = match row {
                Some(i) => &mut changed["rules"][i],
                None => &mut changed,
            };
            target[name] = replacement;
            let disk: Config = serde_json::from_value(changed).unwrap();
            assert_eq!(
                same_bindings(&profile, &disk),
                matches!(name.as_str(), "screen" | "position" | "x" | "y"),
                "row {row:?}, field {name}"
            );
        }
    }
}
#[test]
fn state_polling_checks_disk_identity_without_cloning_bindings() {
    let c = Config {
        rules: vec![Config {
            id: "two".into(),
            ..Default::default()
        }],
        ..Default::default()
    };
    let mut disk = c.clone();
    disk.x = 100;
    disk.host = c.host.to_ascii_uppercase();
    assert!(same_bindings(&c, &disk));
    disk.id = "replacement".into();
    assert!(!same_bindings(&c, &disk));
    disk = c.clone();
    disk.rules[0].enabled = !disk.rules[0].enabled;
    assert!(!same_bindings(&c, &disk));
    disk.rules.clear();
    assert!(!same_bindings(&c, &disk));
}
fn serve_one(f: &mut File, c: Option<&Config>, previews: &desktop::preview::Sender) -> Answer {
    let mut client = 0;
    if unsafe { GetNamedPipeClientProcessId(f.as_raw_handle(), &mut client) } == 0 {
        return Err("缺少客户端进程".into());
    }
    let image = user_image(client)?;
    let host = std::env::current_exe().map_err(err)?;
    let local = same_session(client);
    // Before receiving the operation admit either kind of reader. Check the
    // actual request separately below, before touching the DAW or any rules.
    if !allowed_client(&image, &host, "states", local)
        && !allowed_client(&image, &host, "title", local)
    {
        return Err("客户端与后台不是同一安装或会话".into());
    }
    let n = readable(f, Duration::from_millis(500))?;
    if n > MAX_FRAME as usize {
        return Err("无效请求".into());
    }
    let mut buf = vec![0; n];
    f.read_exact(&mut buf).map_err(err)?;
    let v = packet(&buf)?;
    let op = v["op"].as_str().ok_or("无效请求")?;
    if !allowed_client(&image, &host, op, local) {
        return Err("客户端无权在此会话执行该操作".into());
    }
    if matches!(
        op,
        "preview" | "preview-update" | "preview-stop" | "preview-state"
    ) {
        return previews.submit(
            v,
            image_is(&image, "StudioMute.Settings.exe").then_some(client),
        );
    }
    if n > FRAME {
        return Err("无效请求".into());
    }
    if op == "title" {
        return midi::studio().map(|s| s.1);
    }
    let Some(c) = c else {
        return if op == "states" {
            Ok("[]".into())
        } else {
            Err("请先保存并启用控制".into())
        };
    };
    if !same_bindings(c, &read_config()?) {
        return Err("磁盘绑定已变化，请重新载入并保存".into());
    }
    match op {
        "states" => {
            return serde_json::to_string(&c.bindings_ref().map(cached_state).collect::<Vec<_>>())
                .map_err(err);
        }
        "status" | "toggle" | "mute" | "live" => {}
        _ => return Err("无效指令".into()),
    }
    let item = c
        .bindings_ref()
        .find(|r| r.enabled && matches_target(r, &v["target"]))
        .ok_or("目标已变化，请保存配置后再操作")?;
    let r = action(item, op);
    if op != "status" {
        desktop::notify(item, r.as_deref().unwrap_or("UNKNOWN"));
    }
    r
}
pub fn listen(c: Option<Config>, previews: desktop::preview::Sender) -> Result<(), String> {
    let mut file = unsafe {
        let name: Vec<u16> = pipe(std::process::id()).encode_utf16().chain([0]).collect();
        let h = CreateNamedPipeW(
            name.as_ptr(),
            PIPE_ACCESS_DUPLEX | FILE_FLAG_FIRST_PIPE_INSTANCE,
            PIPE_REJECT_REMOTE_CLIENTS | PIPE_TYPE_MESSAGE,
            1,
            FRAME as u32,
            MAX_FRAME as u32,
            500,
            std::ptr::null(),
        );
        if h == INVALID_HANDLE_VALUE {
            return Err(format!(
                "无法建立后台通信：{}",
                std::io::Error::last_os_error()
            ));
        }
        File::from_raw_handle(h)
    };
    thread::Builder::new()
        .name("ipc".into())
        .spawn(move || unsafe {
            let h = file.as_raw_handle();
            loop {
                if ConnectNamedPipe(h, std::ptr::null_mut()) != 0
                    || GetLastError() == ERROR_PIPE_CONNECTED
                {
                    let result = serve_one(&mut file, c.as_ref(), &previews);
                    let reply = serde_json::to_vec(&result).unwrap_or_default();
                    if reply.len() <= FRAME && file.write_all(&reply).is_ok() {
                        let _ = readable(&file, Duration::from_millis(300));
                    }
                }
                DisconnectNamedPipe(h);
            }
        })
        .map_err(err)?;
    Ok(())
}
