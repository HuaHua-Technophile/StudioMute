//! Win32 indicator windows own no audio resources. Only the desktop
//! message thread touches window handles and GDI objects.
use super::*;
use std::{cell::RefCell, collections::HashMap};

#[derive(Clone)]
struct Row {
    text: String,
    status: String,
    state: String,
    color: u32,
}
#[derive(Clone)]
struct Card {
    ids: Vec<usize>,
    rows: Vec<Row>,
    detail: String,
    style: String,
    size: i32,
    background: u32,
    drag: bool,
    draft: Option<(std::rc::Rc<preview::DragSink>, String)>,
    through: bool,
}
struct SavedDrop {
    monitor: String,
    x: i32,
    y: i32,
}
impl SavedDrop {
    fn apply(&self, c: &mut Config, screen: &str) {
        c.position = "top-left".into();
        c.screen = match screen {
            "all" | "active" | "mouse" => screen.to_owned(),
            _ => self.monitor.clone(),
        };
        c.x = self.x;
        c.y = self.y;
    }

    fn apply_to_disk(&self, disk: &mut Config) {
        let screen = disk.screen.clone();
        self.apply(disk, &screen);
        for rule in &mut disk.rules {
            self.apply(rule, &screen);
        }
    }
}
thread_local! {
    static DROPS:RefCell<HashMap<usize,SavedDrop>>=RefCell::new(HashMap::new());
    static CARDS:RefCell<HashMap<usize,Card>>=RefCell::new(HashMap::new());
}
fn drop_position(h: HWND, screen: &str) -> Option<(String, i32, i32)> {
    unsafe {
        let mut rect = RECT::default();
        if GetWindowRect(h, &mut rect) == 0 {
            return None;
        }
        let monitor = MonitorFromWindow(h, MONITOR_DEFAULTTONEAREST);
        let mut info = MONITORINFOEXW::default();
        info.monitorInfo.cbSize = std::mem::size_of_val(&info) as u32;
        if GetMonitorInfoW(monitor, &mut info.monitorInfo) == 0 {
            return None;
        }
        let name = String::from_utf16_lossy(&info.szDevice)
            .trim_end_matches('\0')
            .to_string();
        let area = info.monitorInfo.rcWork;
        let selected = if matches!(screen, "all" | "active" | "mouse") {
            screen.to_owned()
        } else {
            name
        };
        Some((
            selected,
            (rect.left - area.left).clamp(0, 8192),
            (rect.top - area.top).clamp(0, 8192),
        ))
    }
}

// Capture while the native move loop is exiting. An intervening timer or
// preview-stop can otherwise restore the old rect before DRAG is processed.
pub(super) fn capture_drop(h: HWND) -> bool {
    let Some(card) = CARDS.with(|cards| cards.borrow().get(&(h as usize)).cloned()) else {
        return false;
    };
    if !card.drag {
        return false;
    }
    if let Some((sink, screen)) = card.draft {
        if let Some((name, x, y)) = drop_position(h, &screen) {
            sink.record(name, x, y);
        }
        return false;
    }
    // Window handles are recycled between rules after a visibility change.
    // Keep the shared drop coordinates until the save message
    // runs. A repeated drop on this HWND supersedes the older one.
    let Some((monitor, x, y)) = drop_position(h, "") else {
        return false;
    };
    DROPS.with(|drops| {
        drops
            .borrow_mut()
            .insert(h as usize, SavedDrop { monitor, x, y })
    });
    true
}
fn rgb(s: &str) -> u32 {
    u32::from_str_radix(s.trim_start_matches('#'), 16)
        .unwrap_or(0xbc3348)
        .swap_bytes()
        >> 8
}
fn contrast(c: u32) -> u32 {
    if (c & 255) * 299 + ((c >> 8) & 255) * 587 + ((c >> 16) & 255) * 114 > 145_000 {
        0x19120b
    } else {
        0xffffff
    }
}
fn state_info<'a>(s: &str, c: &'a Config) -> (&'static str, &'a str) {
    match s {
        "MUTED" => ("已静音", &c.color),
        "LIVE" => ("未静音", &c.live_color),
        "MIXED" => ("部分静音", &c.warn_color),
        "DISABLED" => ("控制未启用", &c.warn_color),
        _ => ("静音状态未知", &c.warn_color),
    }
}
fn visible(c: &Config, state: &str, until: Option<Instant>) -> bool {
    if !c.enabled || state.is_empty() || state == "DISABLED" {
        return false;
    }
    match c.mode.as_str() {
        "off" => false,
        "brief" => until.is_some(),
        "error" => state == "UNKNOWN",
        "muted" => state != "LIVE",
        "live" => state != "MUTED",
        _ => true,
    }
}

fn monitor_target(mouse: bool) -> String {
    unsafe {
        let monitor = if mouse {
            let mut pt = POINT::default();
            GetCursorPos(&mut pt);
            MonitorFromPoint(pt, MONITOR_DEFAULTTOPRIMARY)
        } else {
            MonitorFromWindow(GetForegroundWindow(), MONITOR_DEFAULTTOPRIMARY)
        };
        let mut info = MONITORINFOEXW::default();
        info.monitorInfo.cbSize = std::mem::size_of_val(&info) as u32;
        if GetMonitorInfoW(monitor, &mut info.monitorInfo) == 0 {
            return String::new();
        }
        String::from_utf16_lossy(&info.szDevice)
            .trim_end_matches('\0')
            .to_string()
    }
}
fn row(c: &Config, state: &str, demo: bool) -> Row {
    let (label, color) = state_info(state, c);
    let name = c.label.chars().take(40).collect::<String>();
    let text = format!(
        "{name}{}{}",
        if c.style == "list" {
            String::new()
        } else {
            format!("  ·  {label}")
        },
        if demo { "  (预览)" } else { "" }
    );
    Row {
        text,
        status: label.into(),
        state: state.to_owned(),
        color: rgb(color),
    }
}
impl Card {
    fn new(id: usize, c: &Config, r: Row) -> Self {
        let host = if c.host.eq_ignore_ascii_case("local") {
            "本机"
        } else {
            &c.host
        };
        let tracks = std::iter::once(&c.track)
            .chain(c.tracks.iter())
            .map(|t| format!("{t:02}"))
            .collect::<Vec<_>>()
            .join(", ");
        let hint = if c.toggle_key.is_empty() {
            String::new()
        } else {
            format!("    {}", c.toggle_key)
        };
        Self {
            ids: vec![id],
            background: if c.style == "list" { 0x30251e } else { r.color },
            detail: format!("{host}   ·   {tracks}{hint}"),
            style: c.style.clone(),
            size: c.size.clamp(12, 64),
            rows: vec![r],
            draft: None,
            drag: c.draggable && !c.through && c.style != "edge",
            through: c.through || c.style == "edge",
        }
    }
    fn status_width(&self) -> i32 {
        // Reserve one aligned state column regardless of current feedback.
        width("静音状态未知", self.size, true).max(6 * self.size) + self.size
    }
    fn dimensions(&self, r: RECT) -> (i32, i32) {
        let z = self.size;
        let line = self
            .rows
            .iter()
            .map(|row| width(&row.text, z, true))
            .max()
            .unwrap_or(0)
            .max(4 * z);
        let (w, h) = match self.style.as_str() {
            "edge" => (r.right - r.left, r.bottom - r.top),
            "icon" => (z * 5 / 2, z * 5 / 2),
            "detail" => (
                (line + 7 * z / 2).max(width(&self.detail, (z * 3 / 4).max(11), false) + 7 * z / 2),
                z * 4,
            ),
            "list" => (
                line + 7 * z / 2 + self.status_width(),
                z * 2 * self.rows.len() as i32 + z / 2,
            ),
            _ => (line + 7 * z / 2, z * 5 / 2),
        };
        (
            w.clamp(1, (r.right - r.left).max(1)),
            h.clamp(1, (r.bottom - r.top).max(1)),
        )
    }
}
fn width(value: &str, size: i32, bold: bool) -> i32 {
    unsafe {
        let dc = GetDC(null_mut());
        if dc.is_null() {
            return value.chars().count() as i32 * size;
        }
        let font = CreateFontW(
            -size,
            0,
            0,
            0,
            if bold { 600 } else { 400 },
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
        let s = wide(value);
        let mut measured = SIZE::default();
        let ok = GetTextExtentPoint32W(dc, s.as_ptr(), (s.len() - 1) as i32, &mut measured);
        SelectObject(dc, old);
        DeleteObject(font);
        ReleaseDC(null_mut(), dc);
        if ok != 0 {
            measured.cx
        } else {
            value.chars().count() as i32 * size
        }
    }
}
pub(super) fn hit(h: HWND) -> isize {
    CARDS.with(|cards| match cards.borrow().get(&(h as usize)) {
        Some(c) if c.drag => HTCAPTION as isize,
        Some(c) if !c.through => HTCLIENT as isize,
        _ => HTTRANSPARENT as isize,
    })
}
unsafe fn region(h: HWND, c: &Card, w: i32, y: i32, radius: i32) -> bool {
    unsafe {
        let region = if c.style == "edge" {
            let outer = CreateRectRgn(0, 0, w, y);
            let b = (c.size / 4).clamp(3, 16);
            let inner = CreateRectRgn(b, b, w - b, y - b);
            if outer.is_null() || inner.is_null() || CombineRgn(outer, outer, inner, RGN_DIFF) == 0
            {
                if !inner.is_null() {
                    DeleteObject(inner);
                }
                if !outer.is_null() {
                    DeleteObject(outer);
                }
                return false;
            }
            DeleteObject(inner);
            outer
        } else {
            let diameter = if c.style == "icon" {
                w.min(y)
            } else {
                (radius.clamp(0, 128) * 2).min(y).min(w)
            };
            if diameter < 2 {
                CreateRectRgn(0, 0, w, y)
            } else {
                CreateRoundRectRgn(0, 0, w + 1, y + 1, diameter, diameter)
            }
        };
        if region.is_null() {
            return false;
        }
        if SetWindowRgn(h, region, 1) == 0 {
            DeleteObject(region);
            return false;
        }
        true
    }
}
unsafe fn text(dc: HDC, t: &str, z: i32, color: u32, r: RECT, bold: bool) {
    unsafe {
        let font = CreateFontW(
            -z,
            0,
            0,
            0,
            if bold { 600 } else { 400 },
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
        SetTextColor(dc, color);
        let mut bounds = r;
        DrawTextW(
            dc,
            wide(t).as_ptr(),
            -1,
            &mut bounds,
            DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX,
        );
        SelectObject(dc, old);
        DeleteObject(font);
    }
}
unsafe fn glyph(dc: HDC, x: i32, y: i32, s: i32, state: &str, color: u32) {
    // A monochrome microphone with a slash remains legible without an emoji font.
    unsafe {
        let pen = CreatePen(PS_SOLID, (s / 10).max(2), color);
        let brush = CreateSolidBrush(color);
        let oldp = SelectObject(dc, pen);
        let oldb = SelectObject(dc, brush);
        if matches!(state, "LIVE" | "MUTED") {
            let a = (s / 6).max(2);
            RoundRect(dc, x - a, y - s / 2, x + a + 1, y + a, a * 2, a * 2);
            Arc(
                dc,
                x - s * 3 / 8,
                y - s * 3 / 8,
                x + s * 3 / 8,
                y + s * 3 / 8,
                x - s / 2,
                y,
                x + s / 2,
                y,
            );
            MoveToEx(dc, x, y + s / 3, null_mut());
            LineTo(dc, x, y + s / 2);
            MoveToEx(dc, x - s / 5, y + s / 2, null_mut());
            LineTo(dc, x + s / 5, y + s / 2);
            if state == "MUTED" {
                MoveToEx(dc, x - s / 2, y - s / 2, null_mut());
                LineTo(dc, x + s / 2, y + s / 2);
            }
        } else {
            let a = s / 2;
            text(
                dc,
                if state == "MIXED" { "±" } else { "?" },
                s,
                color,
                RECT {
                    left: x - s / 3,
                    top: y - a - 2,
                    right: x + a,
                    bottom: y + a + 2,
                },
                true,
            );
        }
        SelectObject(dc, oldb);
        SelectObject(dc, oldp);
        DeleteObject(brush);
        DeleteObject(pen);
    }
}
pub(super) fn paint(h: HWND) {
    unsafe {
        let mut ps: PAINTSTRUCT = std::mem::zeroed();
        let dc = BeginPaint(h, &mut ps);
        let mut r = RECT::default();
        GetClientRect(h, &mut r);
        let card = CARDS.with(|all| all.borrow().get(&(h as usize)).cloned());
        if let Some(c) = card {
            let z = c.size;
            let brush = CreateSolidBrush(c.background);
            FillRect(dc, &r, brush);
            DeleteObject(brush);
            let ink = contrast(c.background);
            let line = |top, bottom| RECT {
                left: z * 5 / 2,
                top,
                right: r.right - z / 2,
                bottom,
            };
            match c.style.as_str() {
                "edge" => {}
                "list" => {
                    let split = (r.right - c.status_width()).max(z * 5 / 2);
                    for (i, row) in c.rows.iter().enumerate() {
                        let y = z / 4 + z * 2 * i as i32;
                        glyph(dc, z * 5 / 4, y + z, z, &row.state, row.color);
                        let mut name = line(y, y + 2 * z);
                        let mut status = line(y, y + 2 * z);
                        name.right = split - z / 2;
                        status.left = split;
                        text(dc, &row.text, z, ink, name, true);
                        text(dc, &row.status, z, ink, status, true);
                    }
                }
                "icon" => glyph(
                    dc,
                    r.right / 2,
                    r.bottom / 2,
                    z * 6 / 5,
                    &c.rows[0].state,
                    ink,
                ),
                _ => {
                    let detail = c.style == "detail";
                    glyph(
                        dc,
                        z * 5 / 4,
                        r.bottom / 2,
                        z * 6 / 5,
                        &c.rows[0].state,
                        ink,
                    );
                    text(
                        dc,
                        &c.rows[0].text,
                        z,
                        ink,
                        line(
                            if detail { z / 4 } else { 0 },
                            if detail {
                                r.bottom / 2 + z / 3
                            } else {
                                r.bottom
                            },
                        ),
                        true,
                    );
                    if detail {
                        text(
                            dc,
                            &c.detail,
                            (z * 3 / 4).max(11),
                            ink,
                            line(r.bottom / 2, r.bottom - z / 4),
                            false,
                        )
                    }
                }
            }
        }
        EndPaint(h, &ps);
    }
}

fn axis(min: i32, max: i32, size: i32, place: &str, low: &str, high: &str, offset: i32) -> i32 {
    let spare = (max - min - size).max(0);
    let margin = offset.clamp(0, spare);
    min + if place.contains(low) {
        margin
    } else if place.contains(high) {
        spare - margin
    } else {
        spare / 2
    }
}
fn overlaps(a: &RECT, b: &RECT) -> bool {
    a.left < b.right && a.right > b.left && a.top < b.bottom && a.bottom > b.top
}
fn location(c: &Config, bounds: RECT, w: i32, h: i32, occupied: &[RECT]) -> RECT {
    if c.style == "edge" {
        return bounds;
    }
    let mut x = axis(
        bounds.left,
        bounds.right,
        w,
        &c.position,
        "left",
        "right",
        c.x,
    );
    let mut y = axis(
        bounds.top,
        bounds.bottom,
        h,
        &c.position,
        "top",
        "bottom",
        c.y,
    );
    let upwards = c.position.starts_with("bottom");
    for _ in 0..=occupied.len() {
        let rect = RECT {
            left: x,
            top: y,
            right: x + w,
            bottom: y + h,
        };
        let Some(other) = occupied.iter().find(|r| overlaps(&rect, r)) else {
            return rect;
        };
        let next = if upwards {
            other.top - h - 6
        } else {
            other.bottom + 6
        };
        if next >= bounds.top && next + h <= bounds.bottom {
            y = next;
            continue;
        }
        let next = if x <= (bounds.left + bounds.right) / 2 {
            other.right + 6
        } else {
            other.left - w - 6
        };
        if next < bounds.left || next + w > bounds.right {
            break;
        }
        x = next;
        y = if upwards {
            bounds.bottom - h
        } else {
            bounds.top
        };
    }
    RECT {
        left: x,
        top: y,
        right: x + w,
        bottom: y + h,
    }
}

const FADE_MS: u64 = 180;

fn animations_enabled() -> bool {
    let mut enabled = 0i32;
    unsafe {
        SystemParametersInfoW(
            SPI_GETCLIENTAREAANIMATION,
            0,
            (&mut enabled as *mut i32).cast(),
            0,
        ) != 0
            && enabled != 0
    }
}

fn eased_alpha(alpha: u8, elapsed: Duration) -> u8 {
    let t = (elapsed.as_secs_f64() / (FADE_MS as f64 / 1000.0)).clamp(0.0, 1.0);
    (f64::from(alpha) * t * t * (3.0 - 2.0 * t))
        .round()
        .max(1.0) as u8
}

struct Surface {
    hwnd: HWND,
    alpha: u8,
    applied_alpha: Option<u8>,
    since: Option<Instant>,
    until: Option<Instant>,
    used: bool,
}
impl Surface {
    fn new(hwnd: HWND) -> Self {
        Self {
            hwnd,
            alpha: 255,
            applied_alpha: None,
            since: None,
            until: None,
            used: false,
        }
    }
    fn present(&mut self, c: &Config, card: Card, r: RECT, animate: bool) {
        unsafe {
            let h = self.hwnd;
            let ex = WS_EX_NOACTIVATE
                | WS_EX_LAYERED
                | WS_EX_TOOLWINDOW
                | if card.through { WS_EX_TRANSPARENT } else { 0 };
            if GetWindowLongW(h, GWL_EXSTYLE) as u32 & !WS_EX_TOPMOST != ex {
                SetWindowLongW(h, GWL_EXSTYLE, ex as i32);
            }
            let title = wide("StudioMute");
            SetWindowTextW(h, title.as_ptr());
            self.alpha = (c.opacity.clamp(20, 100) * 255 / 100) as u8;
            if !animate {
                self.since = None;
            } else if !self.used {
                self.since = Some(Instant::now())
            }
            self.fade(Instant::now());
            if SetWindowDisplayAffinity(
                h,
                if c.exclude_capture {
                    WDA_EXCLUDEFROMCAPTURE
                } else {
                    WDA_NONE
                },
            ) == 0
                && c.exclude_capture
            {
                diagnostic("overlay capture exclusion unavailable")
            }
            let w = r.right - r.left;
            let height = r.bottom - r.top;
            if !region(h, &card, w, height, c.radius) {
                // A failed edge mask must not cover the entire monitor.
                self.hide();
                diagnostic("overlay mask failed");
                return;
            }
            CARDS.with(|all| all.borrow_mut().insert(h as usize, card));
            if SetWindowPos(
                h,
                if c.topmost {
                    HWND_TOPMOST
                } else {
                    HWND_NOTOPMOST
                },
                r.left,
                r.top,
                w,
                height,
                SWP_NOACTIVATE | SWP_SHOWWINDOW,
            ) == 0
            {
                self.used = true;
                self.hide();
                diagnostic("overlay placement failed");
                return;
            }
            InvalidateRect(h, null(), 1);
            self.used = true;
        }
    }
    fn fade(&mut self, now: Instant) {
        let opacity = if let Some(start) = self.since {
            let elapsed = now.saturating_duration_since(start);
            if elapsed >= Duration::from_millis(FADE_MS) {
                self.since = None;
            }
            eased_alpha(self.alpha, elapsed)
        } else {
            self.alpha
        };
        let opacity = if let Some(end) = self.until {
            eased_alpha(opacity, end.saturating_duration_since(now))
        } else {
            opacity
        };
        if self.applied_alpha != Some(opacity) {
            unsafe {
                if SetLayeredWindowAttributes(self.hwnd, 0, opacity, LWA_ALPHA) != 0 {
                    self.applied_alpha = Some(opacity);
                }
            }
        }
    }
    fn hide(&mut self) {
        self.since = None;
        self.until = None;
        self.applied_alpha = None;
        if self.used {
            self.used = false;
            unsafe {
                ShowWindow(self.hwnd, SW_HIDE);
            }
            CARDS.with(|all| all.borrow_mut().remove(&(self.hwnd as usize)));
        }
    }
}
struct Status {
    value: String,
    until: Option<Instant>,
}
pub(super) struct Overlays {
    status: Vec<Status>,
    windows: Vec<Surface>,
    mouse: String,
    active: String,
    dynamic: Instant,
    dirty: bool,
    preview: Option<preview::Session>,
    preview_windows: Vec<Surface>,
}
impl Drop for Overlays {
    fn drop(&mut self) {
        self.clear_preview();
        for (i, w) in self.windows.iter_mut().enumerate() {
            w.hide();
            if i > 0 {
                unsafe {
                    DestroyWindow(w.hwnd);
                }
            }
        }
    }
}
impl Overlays {
    pub(super) fn new(h: HWND, rules: &[Config]) -> Self {
        let status = rules
            .iter()
            .map(|_| Status {
                value: String::new(),
                until: None,
            })
            .collect();
        Self {
            status,
            windows: vec![Surface::new(h)],
            mouse: monitor_target(true),
            active: monitor_target(false),
            dynamic: Instant::now(),
            dirty: true,
            preview: None,
            preview_windows: vec![],
        }
    }
    pub(super) fn preview(
        &mut self,
        request: preview::Request,
        rules: &[Config],
        now: Instant,
    ) -> Answer {
        let read_only = request.is_probe();
        let response = preview::Session::change(&mut self.preview, request, now)?;
        if read_only {
            return Ok(response);
        }
        if self.preview.is_none() {
            self.clear_preview();
        }
        self.dynamic = now;
        self.dirty = true;
        if let Err(e) = self.tick(rules, now) {
            self.clear_preview();
            let _ = self.paint_all(rules);
            return Err(e);
        }
        if response == "PREVIEW" && !self.previewing() {
            return Err("预览已被实际状态更新取代".into());
        }
        Ok(response)
    }
    pub(super) fn previewing(&self) -> bool {
        self.preview.is_some()
    }
    pub(super) fn is_preview_window(&self, h: HWND) -> bool {
        self.preview_windows.iter().any(|w| w.hwnd == h)
    }
    pub(super) fn clear_preview(&mut self) {
        if self.preview.take().is_some() || !self.preview_windows.is_empty() {
            for mut surface in self.preview_windows.drain(..) {
                surface.hide();
                unsafe {
                    DestroyWindow(surface.hwnd);
                }
            }
            self.dirty = true;
        }
    }
    pub(super) fn invalidate(&mut self) {
        self.dirty = true
    }
    pub(super) fn needs_frame(&self, now: Instant) -> bool {
        self.dirty
            || self.windows.iter().chain(&self.preview_windows).any(|w| {
                w.since.is_some()
                    || w.until.is_some_and(|end| {
                        end.saturating_duration_since(now) <= Duration::from_millis(FADE_MS)
                    })
            })
    }
    pub(super) fn next_check(&self) -> Instant {
        // Wake for visible fades and expirations without polling every frame
        // throughout the preceding maintenance interval.
        self.status
            .iter()
            .filter_map(|s| s.until)
            .chain(
                self.windows
                    .iter()
                    .filter_map(|w| w.until)
                    .filter_map(|end| end.checked_sub(Duration::from_millis(FADE_MS))),
            )
            .fold(self.dynamic, Instant::min)
    }
    pub(super) fn update(&mut self, i: usize, c: &Config, next: &str, manual: bool, now: Instant) {
        if manual || (!self.status[i].value.is_empty() && self.status[i].value != next) {
            self.clear_preview();
        }
        let s = &mut self.status[i];
        if !manual && s.value == next {
            return;
        }
        let was_visible = visible(c, &s.value, s.until);
        s.value.clear();
        s.value.push_str(next);
        s.until = if c.mode == "brief" {
            Some(now + Duration::from_millis(c.duration.clamp(300, 60000) as u64))
        } else {
            None
        };
        self.dirty |= was_visible || visible(c, &s.value, s.until);
    }
    pub(super) fn tick(&mut self, rules: &[Config], now: Instant) -> Result<(), String> {
        if self
            .preview
            .as_mut()
            .is_some_and(preview::Session::apply_drag)
        {
            self.dirty = true;
        }
        if self.preview.as_ref().is_some_and(|p| p.expired(now)) {
            self.clear_preview();
        }
        for s in &mut self.status {
            if s.until.is_some_and(|until| now >= until) {
                s.until = None;
                self.dirty = true
            }
        }
        if now >= self.dynamic {
            self.dynamic = now + Duration::from_millis(u64::from(MAINTENANCE_MS));
            // An IPC action against a different rule can invalidate this
            // rule's aggregate before its next worker poll. The same applies
            // to expired feedback after a long modal move or suspend.
            for (i, c) in rules.iter().enumerate() {
                if c.mode != "off"
                    && matches!(self.status[i].value.as_str(), "LIVE" | "MUTED" | "MIXED")
                    && cached_state(c) == "UNKNOWN"
                {
                    self.update(i, c, "UNKNOWN", false, now);
                }
            }
            let all = rules
                .iter()
                .chain(self.preview.iter().flat_map(|p| p.rules.iter()));
            if all.clone().any(|c| c.screen == "mouse") {
                let m = monitor_target(true);
                if self.mouse != m {
                    self.mouse = m;
                    self.dirty = true
                }
            }
            if all.clone().any(|c| c.screen == "active") {
                let a = monitor_target(false);
                if self.active != a {
                    self.active = a;
                    self.dirty = true
                }
            }
        }
        if self.dirty
            && let Err(e) = self.paint_all(rules)
        {
            if self.preview.is_none() {
                return Err(e);
            }
            // A lost display during a preview must never stop working hotkeys.
            self.clear_preview();
            self.paint_all(rules)?;
            diagnostic("preview cancelled: display unavailable");
        }
        for w in self.windows.iter_mut().chain(&mut self.preview_windows) {
            if w.since.is_some()
                || w.until.is_some_and(|end| {
                    end.saturating_duration_since(now) <= Duration::from_millis(FADE_MS)
                })
            {
                w.fade(now)
            }
        }
        Ok(())
    }
    fn paint_all(&mut self, rules: &[Config]) -> Result<(), String> {
        self.dirty = false;
        // A global preview replaces every real card, even when the user is
        // editing a draft whose IDs do not match the saved configuration.
        let mock = self
            .preview
            .as_ref()
            .map(|p| p.rules.as_slice())
            .unwrap_or_default();
        if mock.is_empty()
            && !rules
                .iter()
                .zip(&self.status)
                .any(|(c, s)| visible(c, &s.value, s.until))
        {
            for w in &mut self.windows {
                w.hide();
            }
            return Ok(());
        }
        let mut used = 0;
        let mut demos = 0;
        let screens = displays();
        let allow_motion = animations_enabled();
        for (screen_idx, (name, area)) in screens.iter().enumerate() {
            let mut occupied = Vec::new();
            {
                let demo = !mock.is_empty();
                let rows = if demo { mock } else { rules };
                let mut cards: Vec<Card> = Vec::new();
                for (i, c) in rows.iter().enumerate() {
                    let state = if demo {
                        ["MUTED", "LIVE", "UNKNOWN"][i % 3]
                    } else {
                        let s = &self.status[i];
                        if !visible(c, &s.value, s.until) {
                            continue;
                        }
                        &s.value
                    };
                    let target = match c.screen.as_str() {
                        "active" => &self.active,
                        "mouse" => &self.mouse,
                        _ => &c.screen,
                    };
                    if target != "all"
                        && target != name
                        && (screen_idx != 0 || screens.iter().any(|v| v.0 == *target))
                    {
                        continue;
                    }
                    let r = row(c, state, demo);
                    if c.style == "list"
                        && let Some(card) = cards.last_mut()
                        && (card.rows.len() as i32 + 1) * card.size * 2 + card.size / 2
                            <= area.bottom - area.top
                    {
                        card.ids.push(i);
                        card.rows.push(r);
                    } else {
                        cards.push(Card::new(i, c, r))
                    }
                }
                for mut card in cards {
                    let c = &rows[card.ids[0]];
                    let (w, h) = card.dimensions(*area);
                    let r = location(c, *area, w, h, &occupied);
                    if card.style != "edge" {
                        occupied.push(r)
                    }
                    let (windows, offset, class) = if demo {
                        (&mut self.preview_windows, &mut demos, "StudioMute.Preview")
                    } else {
                        (&mut self.windows, &mut used, "StudioMute.Indicator")
                    };
                    if *offset == windows.len() {
                        windows.push(Surface::new(make_window(class)?));
                    }
                    let surface = &mut windows[*offset];
                    let animate = allow_motion && c.animate;
                    surface.until = if !demo
                        && animate
                        && card.ids.iter().all(|&id| self.status[id].until.is_some())
                    {
                        card.ids
                            .iter()
                            .filter_map(|&id| self.status[id].until)
                            .max()
                    } else {
                        None
                    };
                    if demo
                        && card.drag
                        && let Some(session) = &self.preview
                    {
                        card.draft = Some((session.drag.clone(), c.screen.clone()));
                    }
                    surface.present(c, card, r, animate);
                    if demo && !surface.used {
                        return Err("无法显示预览浮窗".into());
                    }
                    *offset += 1;
                }
            }
        }
        for w in self.windows.iter_mut().skip(used) {
            w.hide();
        }
        for mut w in self.preview_windows.drain(demos..) {
            w.hide();
            unsafe {
                DestroyWindow(w.hwnd);
            }
        }
        if self.preview.is_some() && demos == 0 {
            return Err("找不到预览显示器".into());
        }
        Ok(())
    }
    pub(super) fn moved(&mut self, h: HWND, rules: &mut [Config]) {
        let Some(drop) = DROPS.with(|drops| drops.borrow_mut().remove(&(h as usize))) else {
            return;
        };
        self.dirty = true;
        let Ok(_save) = Claim::take("Save") else {
            return;
        };
        let Ok(mut disk) = read_config() else {
            return;
        };
        if serde_json::to_value(disk.bindings()).ok() != serde_json::to_value(&rules).ok() {
            diagnostic("overlay save skipped: configuration changed");
            return;
        }
        // Preserve all non-position fields on disk so dragging a legacy
        // profile cannot invalidate the listener's configuration check.
        drop.apply_to_disk(&mut disk);
        if encode_config(&disk)
            .and_then(|bytes| replace_config(&path()?, &bytes))
            .is_err()
        {
            diagnostic("overlay save failed")
        } else {
            for rule in rules {
                drop.apply(rule, &disk.screen);
            }
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn fade_is_monotonic_and_settles_at_exact_opacity() {
        let frames: Vec<_> = (0..=FADE_MS)
            .map(|ms| eased_alpha(168, Duration::from_millis(ms)))
            .collect();
        assert_eq!(frames[0], 1);
        assert_eq!(frames[FADE_MS as usize / 2], 84);
        assert_eq!(frames.last(), Some(&168));
        assert!(frames.windows(2).all(|pair| pair[0] <= pair[1]));
        assert_eq!(eased_alpha(168, Duration::from_secs(3)), 168);
    }
    #[test]
    fn shared_drop_preserves_monitor_policy_and_original_rule_styles() {
        for (old, new) in [
            ("old", "new"),
            ("mouse", "mouse"),
            ("active", "active"),
            ("all", "all"),
        ] {
            let mut c = Config {
                screen: old.into(),
                rules: vec![Config {
                    style: "icon".into(),
                    ..Config::default()
                }],
                ..Config::default()
            };
            SavedDrop {
                monitor: "new".into(),
                x: 362,
                y: 245,
            }
            .apply_to_disk(&mut c);
            for row in c.bindings_ref() {
                assert_eq!(
                    (row.screen.as_str(), row.position.as_str(), row.x, row.y),
                    (new, "top-left", 362, 245)
                );
            }
            assert_eq!(c.rules[0].style, "icon");
        }
    }
    #[test]
    fn shared_overlay_keeps_targets_and_single_style() {
        let mut c = Config {
            style: "edge".into(),
            enabled: false,
            mode: "error".into(),
            screen: "mouse".into(),
            opacity: 40,
            ..Config::default()
        };
        assert_eq!(c.bindings()[0].style, "edge");
        c.rules.push(Config {
            label: "origin".into(),
            track: 3,
            toggle_key: "F9".into(),
            ..Config::default()
        });
        let rules = c.bindings();
        for row in &rules {
            assert_eq!(
                (
                    row.style.as_str(),
                    row.mode.as_str(),
                    row.screen.as_str(),
                    row.opacity
                ),
                ("list", "error", "mouse", 40)
            );
        }
        assert!(rules[1].enabled);
        assert_eq!(
            (
                rules[1].label.as_str(),
                rules[1].track,
                rules[1].toggle_key.as_str()
            ),
            ("origin", 3, "F9")
        );
        assert_eq!(c.style, "edge");
    }
    #[test]
    fn placement() {
        assert_eq!(axis(-1920, 0, 100, "top-right", "left", "right", 15), -115);
        assert_eq!(axis(0, 1920, 100, "top-left", "left", "right", 5000), 1820);
        let a = RECT {
            left: 0,
            top: 0,
            right: 1920,
            bottom: 1080,
        };
        let c = Config::default();
        let first = location(&c, a, 220, 50, &[]);
        let second = location(&c, a, 220, 50, &[first]);
        assert!(!overlaps(&first, &second))
    }
    #[test]
    fn visibility() {
        let mut c = Config::default();
        for (mode, s, want) in [
            ("muted", "LIVE", false),
            ("live", "MUTED", false),
            ("muted", "UNKNOWN", true),
            ("off", "MUTED", false),
            ("error", "UNKNOWN", true),
            ("error", "LIVE", false),
            ("brief", "LIVE", false),
        ] {
            c.mode = mode.into();
            assert_eq!(visible(&c, s, None), want);
        }
        assert_eq!(rgb("#123456"), 0x563412)
    }
}
