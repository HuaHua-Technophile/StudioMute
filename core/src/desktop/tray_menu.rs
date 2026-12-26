//! Keep USER32's menu loop, keyboard navigation, dismissal and accessible
//! names. Only paint the two rows; contrast themes use standard menus.
use super::*;
use std::{cell::Cell, io::Read, mem::size_of};
use windows_sys::Win32::{
    System::Registry::*,
    UI::{Accessibility::*, Controls::*},
};

const ITEMS: [&str; 3] = ["打开 StudioMute 设置", "反馈与日志", "退出后台"];
#[derive(Clone, Copy, PartialEq, Debug)]
struct Palette {
    background: COLORREF,
    selected: COLORREF,
    foreground: COLORREF,
    accent: COLORREF,
}
const LIGHT: Palette = Palette {
    background: 0xfffbf8,
    selected: 0xf9e9d8,
    foreground: 0x271d16,
    accent: 0xbb6000,
};
const DARK: Palette = Palette {
    background: 0x2b2420,
    selected: 0x483a30,
    foreground: 0xfffaf6,
    accent: 0xffc782,
};
const OLED: Palette = Palette {
    background: 0,
    selected: 0x252525,
    foreground: 0xffffff,
    accent: 0xffceb0,
};

fn system_dark() -> bool {
    let mut val = 1u32;
    let mut len = size_of::<u32>() as u32;
    unsafe {
        RegGetValueW(
            HKEY_CURRENT_USER,
            wide(r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize").as_ptr(),
            wide("AppsUseLightTheme").as_ptr(),
            RRF_RT_REG_DWORD,
            null_mut(),
            (&mut val as *mut u32).cast(),
            &mut len,
        ) == ERROR_SUCCESS
            && val == 0
    }
}
fn choose(bytes: &[u8], dark: bool) -> Palette {
    #[derive(Deserialize)]
    struct Appearance {
        theme: String,
    }
    let value =
        serde_json::from_slice::<Appearance>(bytes.strip_prefix(b"\xef\xbb\xbf").unwrap_or(bytes))
            .ok();
    match value.as_ref().map(|v| v.theme.as_str()) {
        Some("light") => LIGHT,
        Some("dark") => DARK,
        Some("oled") => OLED,
        _ if dark => DARK,
        _ => LIGHT,
    }
}
fn palette() -> Option<Palette> {
    unsafe {
        let mut hc = HIGHCONTRASTW {
            cbSize: size_of::<HIGHCONTRASTW>() as u32,
            ..Default::default()
        };
        let mut reader = 0i32;
        if SystemParametersInfoW(
            SPI_GETHIGHCONTRAST,
            hc.cbSize,
            (&mut hc as *mut HIGHCONTRASTW).cast(),
            0,
        ) == 0
            || hc.dwFlags & HCF_HIGHCONTRASTON != 0
            || SystemParametersInfoW(SPI_GETSCREENREADER, 0, (&mut reader as *mut i32).cast(), 0)
                == 0
            || reader != 0
        {
            return None;
        }
    }
    let mut bytes = Vec::new();
    if let Ok(p) = path()
        && let Ok(file) = fs::File::open(p.with_file_name("preferences.json"))
    {
        let _ = file.take(256 * 1024).read_to_end(&mut bytes);
    }
    Some(choose(&bytes, system_dark()))
}

#[derive(Clone, Copy)]
struct Paint {
    owner: HWND,
    menu: HMENU,
    palette: Palette,
    font: HFONT,
    dpi: i32,
    size: SIZE,
}
thread_local! {static ACTIVE: Cell<Option<Paint>> = const {Cell::new(None)};}

fn metrics(pt: POINT) -> (i32, HFONT, SIZE) {
    unsafe {
        let (mut x, mut y) = (0, 0);
        if GetDpiForMonitor(
            MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST),
            MDT_EFFECTIVE_DPI,
            &mut x,
            &mut y,
        ) < 0
            || x == 0
        {
            x = GetDpiForSystem();
        }
        let mut metrics = NONCLIENTMETRICSW {
            cbSize: size_of::<NONCLIENTMETRICSW>() as u32,
            ..Default::default()
        };
        let mut font = null_mut();
        let mut size = SIZE::default();
        if SystemParametersInfoForDpi(
            SPI_GETNONCLIENTMETRICS,
            metrics.cbSize,
            (&mut metrics as *mut NONCLIENTMETRICSW).cast(),
            0,
            x,
        ) != 0
        {
            font = CreateFontIndirectW(&metrics.lfMenuFont);
            let dc = GetDC(null_mut());
            if !dc.is_null() {
                let old = SelectObject(dc, font);
                for name in ITEMS {
                    let text = wide(name);
                    let mut bounds = SIZE::default();
                    GetTextExtentPoint32W(dc, text.as_ptr(), text.len() as i32 - 1, &mut bounds);
                    size.cx = size.cx.max(bounds.cx);
                    size.cy = size.cy.max(bounds.cy);
                }
                SelectObject(dc, old);
                ReleaseDC(null_mut(), dc);
            }
        }
        (x as i32, font, size)
    }
}

// The active menu lives on this thread for the duration of TrackPopupMenu.
// Never follow an itemData pointer supplied by a message sender.
pub(super) unsafe fn render(h: HWND, m: u32, l: LPARAM) -> bool {
    let Some(p) = ACTIVE.get() else { return false };
    if h != p.owner || l == 0 {
        return false;
    }
    let px = |n: i32| (p.dpi * n + 48) / 96;
    unsafe {
        if m == WM_MEASUREITEM {
            let item = &mut *(l as *mut MEASUREITEMSTRUCT);
            if item.CtlType != ODT_MENU || !(1..=ITEMS.len() as u32).contains(&item.itemID) {
                return false;
            }
            item.itemWidth = (p.size.cx + px(36)) as u32;
            item.itemHeight = (p.size.cy + px(14)).max(px(34)) as u32;
            return true;
        }
        let item = &*(l as *const DRAWITEMSTRUCT);
        if item.CtlType != ODT_MENU
            || item.hwndItem != p.menu
            || !(1..=ITEMS.len() as u32).contains(&item.itemID)
            || item.hDC.is_null()
        {
            return false;
        }
        let dc = item.hDC;
        let saved = SaveDC(dc);
        if saved == 0 {
            return false;
        }
        let mut r = item.rcItem;
        let brush = GetStockObject(DC_BRUSH);
        SelectObject(dc, brush);
        SelectObject(dc, GetStockObject(NULL_PEN));
        SetDCBrushColor(dc, p.palette.background);
        FillRect(dc, &r, brush);
        if item.itemState & ODS_SELECTED != 0 {
            SetDCBrushColor(dc, p.palette.selected);
            RoundRect(
                dc,
                r.left + px(4),
                r.top + px(1),
                r.right - px(3),
                r.bottom - px(1),
                px(9),
                px(9),
            );
            SetDCBrushColor(dc, p.palette.accent);
            RoundRect(
                dc,
                r.left + px(7),
                r.top + px(9),
                r.left + px(11),
                r.bottom - px(9),
                px(4),
                px(4),
            );
        }
        SelectObject(dc, p.font);
        SetBkMode(dc, TRANSPARENT as i32);
        SetTextColor(dc, p.palette.foreground);
        r.left += px(19);
        let mut name = wide(ITEMS[item.itemID as usize - 1]);
        DrawTextW(
            dc,
            name.as_mut_ptr(),
            -1,
            &mut r,
            DT_LEFT | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX,
        );
        RestoreDC(dc, saved);
        true
    }
}

pub(super) fn show(owner: HWND, pt: POINT) -> i32 {
    if ACTIVE.get().is_some() {
        return 0;
    }
    unsafe {
        let menu = CreatePopupMenu();
        if menu.is_null() {
            return 0;
        }
        let (dpi, font, size) = metrics(pt);
        let mut brush = null_mut();
        let mut names = ITEMS.map(wide);
        let info = names.each_mut().map(|text| MSAAMENUINFO {
            dwMSAASignature: MSAA_MENU_SIG as u32,
            cchWText: text.len() as u32 - 1,
            pszWText: text.as_mut_ptr(),
        });
        let custom = palette().filter(|colors| {
            if font.is_null() || size.cx == 0 || size.cy == 0 {
                return false;
            }
            brush = CreateSolidBrush(colors.background);
            let style = MENUINFO {
                cbSize: size_of::<MENUINFO>() as u32,
                fMask: MIM_BACKGROUND | MIM_STYLE,
                dwStyle: MNS_NOCHECK,
                hbrBack: brush,
                ..Default::default()
            };
            !brush.is_null() && SetMenuInfo(menu, &style) != 0
        });
        ACTIVE.set(custom.map(|palette| Paint {
            owner,
            menu,
            palette,
            font,
            dpi,
            size,
        }));
        let ok = info.iter().enumerate().all(|(index, item)| {
            let entry = MENUITEMINFOW {
                cbSize: size_of::<MENUITEMINFOW>() as u32,
                fMask: MIIM_ID | MIIM_STRING | MIIM_FTYPE | MIIM_DATA,
                fType: if custom.is_some() {
                    MFT_OWNERDRAW
                } else {
                    MFT_STRING
                },
                wID: index as u32 + 1,
                dwItemData: item as *const _ as usize,
                dwTypeData: item.pszWText,
                cch: item.cchWText,
                ..Default::default()
            };
            InsertMenuItemW(menu, index as u32, 1, &entry) != 0
        });
        let result = if ok {
            SetForegroundWindow(owner);
            TrackPopupMenu(
                menu,
                TPM_RETURNCMD | TPM_RIGHTBUTTON,
                pt.x,
                pt.y,
                0,
                owner,
                null(),
            )
        } else {
            0
        };
        DestroyMenu(menu);
        ACTIVE.set(None);
        if !brush.is_null() {
            DeleteObject(brush);
        }
        if !font.is_null() {
            DeleteObject(font);
        }
        PostMessageW(owner, WM_NULL, 0, 0);
        result
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn preference_overrides_system_and_falls_back() {
        for dark in [false, true] {
            let auto = if dark { DARK } else { LIGHT };
            assert_eq!(choose(br#"{"theme":"dark"}"#, dark), DARK);
            assert_eq!(choose(br#"{"theme":"light"}"#, dark), LIGHT);
            assert_eq!(
                choose(b"\xef\xbb\xbf{\"theme\":\"oled\",\"extra\":true}", dark),
                OLED
            );
            for bytes in ["", "bad", r#"{"theme":"default"}"#, r#"{"theme":"future"}"#] {
                assert_eq!(choose(bytes.as_bytes(), dark), auto);
            }
        }
    }
}
