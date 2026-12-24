use super::*;
use std::{
    fs,
    ptr::{null, null_mut},
    thread,
    time::{Duration, Instant},
};
use windows_sys::Win32::{
    Foundation::*,
    Graphics::Gdi::*,
    System::LibraryLoader::GetModuleHandleW,
    UI::{HiDpi::*, Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
};
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}
fn host_class() -> String {
    let exe = env::current_exe().expect("program path");
    if exe.with_file_name("portable.flag").is_file() {
        use std::hash::{Hash, Hasher};
        let mut h = std::hash::DefaultHasher::new();
        exe.to_string_lossy().to_lowercase().hash(&mut h);
        format!("StudioMute.Portable.{:016x}", h.finish())
    } else {
        "StudioMute.Host.v1".into()
    }
}
const CHANGE: u32 = WM_APP + 12;
fn hwnd() -> HWND {
    unsafe { FindWindowW(wide(&host_class()).as_ptr(), null()) }
}
unsafe extern "system" fn monitor(m: HMONITOR, _: HDC, _: *mut RECT, l: LPARAM) -> i32 {
    unsafe {
        let v = &mut *(l as *mut Vec<(String, RECT)>);
        let mut info: MONITORINFOEXW = std::mem::zeroed();
        info.monitorInfo.cbSize = std::mem::size_of_val(&info) as u32;
        if GetMonitorInfoW(m, &mut info.monitorInfo) != 0 {
            let name = String::from_utf16_lossy(&info.szDevice)
                .trim_end_matches('\0')
                .to_string();
            let i = if info.monitorInfo.dwFlags & 1 != 0 {
                0
            } else {
                v.len()
            };
            v.insert(i, (name, info.monitorInfo.rcWork));
        }
        1
    }
}
fn displays() -> Vec<(String, RECT)> {
    unsafe {
        SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        let mut v = Vec::new();
        EnumDisplayMonitors(null_mut(), null(), Some(monitor), &mut v as *mut _ as isize);
        v
    }
}
pub fn screens() -> Vec<String> {
    displays().into_iter().map(|p| p.0).collect()
}
fn key(s: &str) -> Result<(u32, u32), String> {
    let mut m = MOD_NOREPEAT;
    let mut k = 0;
    for part in s.split('+') {
        let p = part.trim().to_ascii_uppercase();
        let flag = match p.as_str() {
            "CTRL" | "CONTROL" => MOD_CONTROL,
            "ALT" => MOD_ALT,
            "SHIFT" => MOD_SHIFT,
            "WIN" | "WINDOWS" => MOD_WIN,
            _ => 0,
        };
        if flag != 0 {
            if m & flag != 0 {
                return Err("重复修饰键".into());
            }
            m |= flag;
            continue;
        }
        if k != 0 {
            return Err("每个组合只能有一个主键".into());
        }
        k = match p.as_str() {
            "SPACE" => 32,
            "PAUSE" => 19,
            "INSERT" => 45,
            "HOME" => 36,
            "END" => 35,
            "PAGEUP" => 33,
            "PAGEDOWN" => 34,
            "SCROLLLOCK" => 145,
            "F12" => return Err("系统保留 F12".into()),
            _ if p.len() == 1 && p.as_bytes()[0].is_ascii_alphanumeric() => p.as_bytes()[0] as u32,
            _ if p.starts_with('F') => p[1..]
                .parse::<u32>()
                .ok()
                .filter(|n| (1..=24).contains(n) && *n != 12)
                .map_or(0, |n| 111 + n),
            _ if p.starts_with("NUMPAD") => p[6..]
                .parse::<u32>()
                .ok()
                .filter(|n| *n < 10)
                .map_or(0, |n| 96 + n),
            _ => 0,
        };
        if k == 0 {
            return Err(format!("无效按键 {s}"));
        }
    }
    if k == 0 {
        return Err("缺少主键".into());
    }
    Ok((m, k))
}
fn bind(c: &Config) -> Answer {
    let mut n = 0;
    for (i, s) in [&c.toggle_key, &c.mute_key, &c.live_key]
        .into_iter()
        .enumerate()
    {
        if s.trim().is_empty() {
            continue;
        }
        let (m, k) = key(s)?;
        if unsafe { RegisterHotKey(null_mut(), 100 + i as i32, m, k) } == 0 {
            return Err(format!("快捷键冲突 {s}"));
        }
        n += 1;
    }
    if n == 0 {
        return Err("请至少设置一个快捷键".into());
    }
    Ok("已注册".into())
}
pub fn stop() -> Answer {
    let h = hwnd();
    if !h.is_null() {
        unsafe {
            PostMessageW(h, WM_CLOSE, 0, 0);
        }
        for _ in 0..60 {
            thread::sleep(Duration::from_millis(40));
            if hwnd().is_null() {
                return Ok("后台已停止".into());
            }
        }
        return Err("后台未及时退出".into());
    }
    Ok("后台未运行".into())
}
fn start() -> Answer {
    use windows_sys::Win32::System::Threading::*;
    let exe = env::current_exe().map_err(err)?;
    let mut line = wide(&format!("\"{}\" serve", exe.display()));
    let mut pi = PROCESS_INFORMATION::default();
    let info = STARTUPINFOW {
        cb: std::mem::size_of::<STARTUPINFOW>() as u32,
        ..Default::default()
    };
    unsafe {
        if CreateProcessW(
            null(),
            line.as_mut_ptr(),
            null(),
            null(),
            0,
            CREATE_NO_WINDOW,
            null(),
            null(),
            &info,
            &mut pi,
        ) == 0
        {
            return Err(io::Error::last_os_error().to_string());
        }
        CloseHandle(pi.hThread);
        for _ in 0..80 {
            if WaitForSingleObject(pi.hProcess, 40) != WAIT_TIMEOUT {
                break;
            }
            if !hwnd().is_null() {
                CloseHandle(pi.hProcess);
                return Ok("已保存并启用快捷键".into());
            }
        }
        TerminateProcess(pi.hProcess, 1);
        CloseHandle(pi.hProcess);
    }
    Err("后台启动失败，检查快捷键冲突".into())
}
const TRAY: u32 = WM_APP + 14;
fn tray(h: HWND, add: bool) {
    use windows_sys::Win32::UI::Shell::*;
    unsafe {
        let mut icon = NOTIFYICONDATAW {
            cbSize: std::mem::size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: h,
            uID: 1,
            uFlags: NIF_ICON | NIF_TIP | NIF_MESSAGE,
            uCallbackMessage: TRAY,
            hIcon: LoadIconW(GetModuleHandleW(null()), 1usize as *const u16),
            ..Default::default()
        };
        let tip = wide("StudioMute · 双击设置，右键退出");
        icon.szTip[..tip.len()].copy_from_slice(&tip);
        Shell_NotifyIconW(if add { NIM_ADD } else { NIM_DELETE }, &icon);
    }
}
fn tray_action(h: HWND, event: u32) {
    unsafe {
        let mut action = 0;
        if event == WM_RBUTTONUP {
            let menu = CreatePopupMenu();
            let mut pt = POINT::default();
            GetCursorPos(&mut pt);
            AppendMenuW(menu, MF_STRING, 1, wide("打开 StudioMute 设置").as_ptr());
            AppendMenuW(menu, MF_STRING, 2, wide("退出后台").as_ptr());
            SetForegroundWindow(h);
            action = TrackPopupMenu(
                menu,
                TPM_RETURNCMD | TPM_RIGHTBUTTON,
                pt.x,
                pt.y,
                0,
                h,
                null(),
            );
            DestroyMenu(menu);
        }
        if event == WM_LBUTTONDBLCLK || action == 1 {
            if let Ok(exe) = env::current_exe() {
                let _ = Command::new(exe.with_file_name("StudioMute.Settings.exe")).spawn();
            }
        } else if action == 2 {
            PostMessageW(h, WM_CLOSE, 0, 0);
        }
    }
}
fn replace_config(p: &std::path::Path, data: &[u8]) -> Answer {
    let tmp = p.with_extension(format!("{}.tmp", std::process::id()));
    fs::write(&tmp, data).map_err(err)?;
    if let Err(e) = fs::rename(&tmp, p) {
        let _ = fs::remove_file(tmp);
        return Err(e.to_string());
    }
    Ok("".into())
}
pub fn save(c: &Config) -> Answer {
    if !(1..=8).contains(&c.track) || c.host.trim().is_empty() {
        return Err("请选择设备及通道 1–8".into());
    }
    let p = path();
    fs::create_dir_all(p.parent().unwrap()).map_err(err)?;
    let bytes = serde_json::to_vec_pretty(c).map_err(err)?;
    let old = match fs::read(&p) {
        Ok(v) => Some(v),
        Err(e) if e.kind() == io::ErrorKind::NotFound => None,
        Err(e) => return Err(e.to_string()),
    };
    let running = !hwnd().is_null();
    stop()?;
    let check = bind(c);
    for id in 100..103 {
        unsafe {
            UnregisterHotKey(null_mut(), id);
        }
    }
    let r = check
        .and_then(|_| replace_config(&p, &bytes))
        .and_then(|_| start());
    if r.is_err() {
        if let Some(data) = old {
            replace_config(&p, &data)?;
            if running {
                start()?;
            }
        } else {
            let _ = fs::remove_file(p);
        }
    }
    r
}
pub fn resident(c: &Config) -> Option<u32> {
    let old = read_config().ok()?;
    if old.host != c.host || old.track != c.track {
        return None;
    }
    let h = hwnd();
    if h.is_null() {
        return None;
    }
    let mut pid = 0;
    unsafe {
        GetWindowThreadProcessId(h, &mut pid);
    }
    Some(pid)
}
pub fn notify(c: &Config, s: &str) {
    if let Ok(old) = read_config() {
        if old.host == c.host && old.track == c.track {
            let h = hwnd();
            if !h.is_null() {
                unsafe {
                    PostMessageW(
                        h,
                        CHANGE,
                        match s {
                            "MUTED" => 1,
                            "LIVE" => 2,
                            _ => 0,
                        },
                        0,
                    );
                }
            }
        }
    }
}
fn bg(s: &str) -> u32 {
    let n = u32::from_str_radix(s.trim_start_matches('#'), 16).unwrap_or(0xbc3348);
    n.swap_bytes() >> 8
}
unsafe extern "system" fn proc(h: HWND, m: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    unsafe {
        match m {
            WM_DESTROY => {
                tray(h, false);
                PostQuitMessage(0);
                0
            }
            TRAY => {
                tray_action(h, l as u32);
                0
            }
            WM_NCHITTEST => HTTRANSPARENT as isize,
            WM_PAINT => {
                let mut ps: PAINTSTRUCT = std::mem::zeroed();
                let dc = BeginPaint(h, &mut ps);
                let mut r = RECT::default();
                GetClientRect(h, &mut r);
                let brush = CreateSolidBrush(GetWindowLongPtrW(h, GWLP_USERDATA) as u32);
                FillRect(dc, &r, brush);
                DeleteObject(brush);
                let font = CreateFontW(
                    -((r.bottom * 4) / 10),
                    0,
                    0,
                    0,
                    600,
                    0,
                    0,
                    0,
                    1,
                    0,
                    0,
                    5,
                    0,
                    wide("Microsoft YaHei UI").as_ptr(),
                );
                let old = SelectObject(dc, font);
                SetBkMode(dc, TRANSPARENT as i32);
                SetTextColor(dc, 0xffffff);
                let mut buf = [0; 256];
                let len = GetWindowTextW(h, buf.as_mut_ptr(), 256);
                DrawTextW(
                    dc,
                    buf.as_mut_ptr(),
                    len,
                    &mut r,
                    DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX,
                );
                SelectObject(dc, old);
                DeleteObject(font);
                EndPaint(h, &ps);
                0
            }
            _ => DefWindowProcW(h, m, w, l),
        }
    }
}
fn display(h: HWND, c: &Config, state: &str, demo: bool) {
    unsafe {
        if !demo && (c.mode == "off" || (c.mode == "muted" && state == "LIVE")) {
            ShowWindow(h, SW_HIDE);
            return;
        }
        let v = displays();
        let Some((_, r)) = v.iter().find(|a| a.0 == c.screen).or(v.first()) else {
            return;
        };
        let (s, color) = match state {
            "MUTED" => ("已静音", bg(&c.color)),
            "LIVE" => ("已开启", 0x507912),
            _ => ("状态未知", 0x0a519c),
        };
        let title = format!(
            "{}  ·  {}{}",
            c.label.chars().take(40).collect::<String>(),
            s,
            if demo { "  (预览)" } else { "" }
        );
        let size = c.size.clamp(12, 64);
        let width = ((title.chars().count() as i32 + 2) * size)
            .max(size * 8)
            .min(r.right - r.left);
        let height = size * 5 / 2;
        let pos = |a: i32, b: i32, d: i32, lo: &str, hi: &str, z: i32| {
            let z = z.clamp(0, (b - a - d).max(0));
            if c.position.contains(lo) {
                a + z
            } else if c.position.contains(hi) {
                b - d - z
            } else {
                (a + b - d) / 2
            }
        };
        let x = pos(r.left, r.right, width, "left", "right", c.x);
        let y = pos(r.top, r.bottom, height, "top", "bottom", c.y);
        SetWindowLongPtrW(h, GWLP_USERDATA, color as isize);
        SetWindowTextW(h, wide(&title).as_ptr());
        SetLayeredWindowAttributes(
            h,
            0,
            (c.opacity.clamp(20, 100) * 255 / 100) as u8,
            LWA_ALPHA,
        );
        SetWindowPos(
            h,
            HWND_TOPMOST,
            x,
            y,
            width,
            height,
            SWP_NOACTIVATE | SWP_SHOWWINDOW,
        );
        let region = CreateRoundRectRgn(0, 0, width + 1, height + 1, height / 2, height / 2);
        if SetWindowRgn(h, region, 1) == 0 {
            DeleteObject(region);
        }
        InvalidateRect(h, null(), 1);
    }
}

pub fn serve(c: Config, demo: bool) -> Answer {
    use std::sync::mpsc;
    if !demo {
        bind(&c)?;
    }
    unsafe {
        SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        let name = if demo {
            wide("StudioMute.Preview")
        } else {
            wide(&host_class())
        };
        let wc = WNDCLASSW {
            lpfnWndProc: Some(proc),
            hInstance: GetModuleHandleW(null()),
            lpszClassName: name.as_ptr(),
            ..Default::default()
        };
        RegisterClassW(&wc);
        let h = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOPMOST,
            name.as_ptr(),
            null(),
            WS_POPUP,
            0,
            0,
            0,
            0,
            null_mut(),
            null_mut(),
            wc.hInstance,
            null(),
        );
        if h.is_null() {
            return Err("创建浮窗失败".into());
        }
        let (tx, rx) = mpsc::channel::<&'static str>();
        let (out, results) = mpsc::channel();
        if !demo {
            tray(h, true);
            ipc::listen(c.clone());
            let cc = c.clone();
            thread::spawn(move || {
                while let Ok(a) = rx.recv() {
                    if out.send((a, action(&cc, a))).is_err() {
                        break;
                    }
                }
            });
        }
        let mut state = "".to_string();
        let mut busy = false;
        let mut requested = Instant::now();
        let mut poll = Instant::now();
        let mut hide = None;
        let mut pending = None;
        let mut last_press = Instant::now();
        if demo {
            display(h, &c, "MUTED", true);
            hide = Some(Instant::now() + Duration::from_secs(3));
        }
        let mut msg = MSG::default();
        SetTimer(h, 1, 40, None);
        while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
            let now = Instant::now();
            let mut update = None;
            match msg.message {
                WM_HOTKEY if (100..103).contains(&msg.wParam) => {
                    last_press = now;
                    pending = Some(["toggle", "mute", "live"][msg.wParam - 100]);
                }
                CHANGE => {
                    update = Some(
                        match msg.wParam {
                            1 => "MUTED",
                            2 => "LIVE",
                            _ => "UNKNOWN",
                        }
                        .to_string(),
                    )
                }
                WM_TIMER => {
                    if hide.is_some_and(|t| now >= t) {
                        if demo {
                            break;
                        }
                        ShowWindow(h, SW_HIDE);
                        hide = None;
                    }
                    if let Ok((op, result)) = results.try_recv() {
                        busy = false;
                        let s = result.unwrap_or_else(|_| "UNKNOWN".into());
                        if op != "status" || s != state {
                            update = Some(s);
                        }
                        poll = now + Duration::from_secs(1);
                    }
                    if busy
                        && now.duration_since(requested) > Duration::from_millis(1200)
                        && state != "UNKNOWN"
                    {
                        update = Some("UNKNOWN".into());
                    }
                    if pending.is_some()
                        && now.duration_since(last_press) > Duration::from_millis(450)
                    {
                        pending = None;
                        update = Some("UNKNOWN".into());
                    }
                    if !busy && !demo && (pending.is_some() || now >= poll) {
                        let op = pending.take().unwrap_or("status");
                        requested = now;
                        busy = tx.send(op).is_ok();
                    }
                }
                WM_DISPLAYCHANGE => {
                    if !state.is_empty() && IsWindowVisible(h) != 0 {
                        display(h, &c, &state, demo);
                    }
                }
                _ => {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            }
            if let Some(s) = update {
                if state != s {
                    diagnostic(&format!(
                        "feedback {}",
                        match s.as_str() {
                            "LIVE" => "LIVE",
                            "MUTED" => "MUTED",
                            _ => "UNKNOWN",
                        }
                    ));
                }
                state = s;
                display(h, &c, &state, false);
                hide = if c.mode == "brief" {
                    Some(now + Duration::from_millis(2000))
                } else {
                    None
                };
            }
        }
        DestroyWindow(h);
    }
    Ok("已退出".into())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn parse_keys() {
        assert_eq!(key("Ctrl+Alt+F8").unwrap(), (0x4003, 119));
        for bad in ["F12", "Ctrl+", "A+B", "Ctrl+Ctrl+A", "F25", "NumPad10"] {
            assert!(key(bad).is_err())
        }
    }
    #[test]
    fn color() {
        assert_eq!(bg("#123456"), 0x563412)
    }
}
