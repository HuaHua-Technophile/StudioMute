//! ABI for the pinned Microsoft Windows.Devices.Midi2 Preview 15 WinRT SDK.
//! IDs + vtable order: microsoft/MIDI tag inbox-preview-15, src/in-box/
//! Inc/midi_sdk_idl_defs.h and Client/WinRT/core/Midi{Api,Loopback*}.idl.
use std::{ffi::c_void, os::windows::ffi::OsStrExt, ptr::null_mut};
use windows_sys::{Win32::System::LibraryLoader::*, core::GUID};
type P = *mut c_void;
type Result<T> = std::result::Result<T, String>;
#[link(name = "combase", kind = "raw-dylib")]
unsafe extern "system" {
    fn RoInitialize(kind: u32) -> i32;
    fn RoUninitialize();
    fn WindowsCreateString(src: *const u16, len: u32, out: *mut P) -> i32;
    fn WindowsDeleteString(s: P) -> i32;
}
struct Apt;
impl Drop for Apt {
    fn drop(&mut self) {
        unsafe { RoUninitialize() }
    }
}
fn check(hr: i32) -> Result<()> {
    if hr < 0 {
        Err(format!("Windows MIDI Services: HRESULT 0x{hr:08X}"))
    } else {
        Ok(())
    }
}
struct H(P);
impl H {
    fn new(s: &str) -> Result<Self> {
        let v: Vec<_> = s.encode_utf16().collect();
        let mut p = null_mut();
        check(unsafe { WindowsCreateString(v.as_ptr(), v.len() as _, &mut p) })?;
        Ok(Self(p))
    }
}
impl Drop for H {
    fn drop(&mut self) {
        unsafe {
            WindowsDeleteString(self.0);
        }
    }
}
struct Obj(P);
impl Obj {
    fn from(hr: i32, p: P) -> Result<Self> {
        check(hr)?;
        if p.is_null() {
            Err("MIDI SDK 返回了空对象".into())
        } else {
            Ok(Self(p))
        }
    }
    unsafe fn slot(&self, index: usize) -> P {
        unsafe { *(*(self.0 as *const *const P)).add(index) }
    }
    fn flag(&self) -> Result<bool> {
        let f: unsafe extern "system" fn(P, *mut u8) -> i32 =
            unsafe { std::mem::transmute(self.slot(6)) };
        let mut v = 0;
        check(unsafe { f(self.0, &mut v) })?;
        Ok(v != 0)
    }
}
impl Drop for Obj {
    fn drop(&mut self) {
        unsafe {
            let f: unsafe extern "system" fn(P) -> u32 = std::mem::transmute(self.slot(2));
            f(self.0);
        }
    }
}
type GetFactory = unsafe extern "system" fn(P, *mut P) -> i32;
fn factory(get: GetFactory, name: &str, id: u128) -> Result<Obj> {
    let s = H::new(&format!("Windows.Devices.Midi2.{name}"))?;
    let mut p = null_mut();
    let obj = Obj::from(unsafe { get(s.0, &mut p) }, p)?;
    let qi: unsafe extern "system" fn(P, *const GUID, *mut P) -> i32 =
        unsafe { std::mem::transmute(obj.slot(0)) };
    let mut v = null_mut();
    Obj::from(unsafe { qi(obj.0, &GUID::from_u128(id), &mut v) }, v)
}
fn endpoint(factory: &Obj, n: &str, id: &str) -> Result<Obj> {
    let ctor: unsafe extern "system" fn(P, P, P, P, *mut P) -> i32 =
        unsafe { std::mem::transmute(factory.slot(8)) };
    let mut p = null_mut();
    let name = H::new(n)?;
    let desc = H::new("StudioMute")?;
    let uid = H::new(id)?;
    Obj::from(unsafe { ctor(factory.0, name.0, desc.0, uid.0, &mut p) }, p)
}
fn sha256(data: &[u8]) -> Result<String> {
    use windows_sys::Win32::Security::Cryptography::{BCRYPT_SHA256_ALG_HANDLE, BCryptHash};
    let mut digest = [0u8; 32];
    let len = data.len().try_into().map_err(|_| "MIDI SDK 文件过大")?;
    let status = unsafe {
        BCryptHash(
            BCRYPT_SHA256_ALG_HANDLE,
            std::ptr::null(),
            0,
            data.as_ptr(),
            len,
            digest.as_mut_ptr(),
            32,
        )
    };
    if status < 0 {
        return Err(format!("MIDI SDK 校验失败 (0x{status:08X})"));
    }
    Ok(digest.iter().map(|b| format!("{b:02X}")).collect())
}
// The vtable offsets above are valid only for the Preview 15 x64 build
// pinned in Prepare-Midi.ps1. Deny writes/deletes throughout loading.
fn verified_sdk(path: &std::path::Path) -> Result<std::fs::File> {
    use std::{io::Read, os::windows::fs::OpenOptionsExt};
    const SHA256: &str = "3FFFEBB5809C2621C27D21ACEA5F778E5A691850189D8750AD5CFBE218A24D94";
    let mut file = std::fs::OpenOptions::new()
        .read(true)
        .share_mode(1)
        .open(path)
        .map_err(|e| format!("无法读取 Windows.Devices.Midi2.dll: {e}"))?;
    let mut bytes = Vec::new();
    (&mut file)
        .take(7_177_545)
        .read_to_end(&mut bytes)
        .map_err(|e| e.to_string())?;
    if bytes.len() != 7_177_544 || sha256(&bytes)? != SHA256 {
        return Err("MIDI SDK 文件与 x64 Preview 15 不匹配，请重新安装 StudioMute".into());
    }
    Ok(file)
}
#[test]
fn sdk_digest_matches_known_sha256() {
    assert_eq!(
        sha256(b"abc").unwrap(),
        "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD"
    );
}
pub(super) fn provision() -> Result<()> {
    let path = std::env::current_exe()
        .map_err(|e| e.to_string())?
        .with_file_name("Windows.Devices.Midi2.dll");
    let _file = verified_sdk(&path)?;
    let path: Vec<_> = path.as_os_str().encode_wide().chain([0]).collect();
    // Retain the module for the lifetime of the process. WinRT may retain internal callbacks.
    static SDK: std::sync::OnceLock<usize> = std::sync::OnceLock::new();
    let lib = *SDK.get_or_init(|| unsafe {
        LoadLibraryExW(path.as_ptr(), null_mut(), LOAD_LIBRARY_SEARCH_SYSTEM32) as usize
    });
    if lib == 0 {
        return Err(
            "请在核心程序旁部署 Windows.Devices.Midi2.dll (x64 Preview 15) 后重新启动".into(),
        );
    }
    unsafe {
        check(RoInitialize(1))?;
        let _guard = Apt;
        let get: GetFactory = std::mem::transmute(
            GetProcAddress(lib as P, c"DllGetActivationFactory".as_ptr().cast())
                .ok_or("MIDI SDK 缺少 WinRT 工厂")?,
        );
        if !factory(get, "MidiApi", 0x8087b3030519c0de31d1ee0010000000)?.flag()? {
            return Err("Windows MIDI Services 不可用".into());
        }
        let manager = factory(
            get,
            "Transports.Loopback.MidiLoopbackManager",
            0x8087b3030519c0de31d1ee00f0201000,
        )?;
        if !manager.flag()? {
            return Err("需要支持 Loopback 的 Windows MIDI Services".into());
        }
        // SDK Preview 15 MidiLoopbackManager.GetSavedLoopbackEntries. Inspect
        // saved entries even when WinMM already sees the older runtime-only pair.
        let already_saved = saved(&manager)?;
        let a_active = exists(&manager, 13, ID_A)?;
        let b_active = exists(&manager, 14, ID_B)?;
        if a_active != b_active || a_active != super::ready() || super::name_collision() {
            return Err(
                "检测到 MIDI 端口名称冲突或单侧连接；未修改配置，请检查端口或重启后再试。".into(),
            );
        }

        if already_saved {
            return Ok(());
        }
        let def = factory(
            get,
            "Transports.Loopback.MidiLoopbackEndpointDefinition",
            0x8087b3030519c0de31d1ff00f0209000,
        )?;
        let a = endpoint(&def, super::A, "StudioMute-A")?;
        let b = endpoint(&def, super::B, "StudioMute-B")?;
        let cfg = factory(
            get,
            "Transports.Loopback.MidiLoopbackCreationConfig",
            0x8087b3030519c0de31d1ff00f0202000,
        )?;
        let ctor: unsafe extern "system" fn(P, P, P, *mut P) -> i32 =
            std::mem::transmute(cfg.slot(6));
        let mut p = null_mut();
        let config = Obj::from(ctor(cfg.0, a.0, b.0, &mut p), p)?;
        let pm = factory(
            get,
            "ServiceConfig.MidiServiceTransportPluginConfigManager",
            0x8087b3030519c0de31d1ee0060001000,
        )?;
        // Query IMidiServiceTransportPluginConfig; it is not the default interface.
        let qi: unsafe extern "system" fn(P, *const GUID, *mut P) -> i32 =
            std::mem::transmute(config.slot(0));
        let mut out = null_mut();
        let iface = Obj::from(
            qi(
                config.0,
                &GUID::from_u128(0x8087b3030519c0de31d1cc0060006000),
                &mut out,
            ),
            out,
        )?;
        report("EnsureConfigurationFile", &pm.get(14)?)?;
        if saved(&manager)? {
            return Ok(());
        }
        let save: unsafe extern "system" fn(P, P, *mut P) -> i32 = std::mem::transmute(pm.slot(11));
        let mut data = null_mut();
        let response = Obj::from(save(pm.0, iface.0, &mut data), data)?;
        report("SaveUpdate", &response)?;
        if !saved(&manager)? {
            return Err(
                "保存后的回读未确认唯一的 StudioMute 端口对，请检查 Windows MIDI Services。".into(),
            );
        }
        if !a_active {
            // Apply that exact saved association to this service session. Never
            // create a fresh GUID on retry. WinMM readiness is checked by the caller.
            let send: unsafe extern "system" fn(P, P, *mut P) -> i32 =
                std::mem::transmute(pm.slot(6));
            let mut p = null_mut();
            let _response = Obj::from(send(pm.0, iface.0, &mut p), p);
        }
        Ok(())
    }
}
const ID_A: &str = "StudioMute-A";
const ID_B: &str = "StudioMute-B";
#[link(name = "combase", kind = "raw-dylib")]
unsafe extern "system" {
    fn WindowsGetStringRawBuffer(s: P, len: *mut u32) -> *const u16;
}
impl Obj {
    unsafe fn bool_at(&self, index: usize) -> Result<bool> {
        unsafe {
            let f: unsafe extern "system" fn(P, *mut u8) -> i32 =
                std::mem::transmute(self.slot(index));
            let mut v = 0;
            check(f(self.0, &mut v))?;
            Ok(v != 0)
        }
    }
    unsafe fn get(&self, index: usize) -> Result<Obj> {
        unsafe {
            let f: unsafe extern "system" fn(P, *mut P) -> i32 =
                std::mem::transmute(self.slot(index));
            let mut p = null_mut();
            Obj::from(f(self.0, &mut p), p)
        }
    }
    unsafe fn text(&self, index: usize) -> Result<String> {
        unsafe {
            let f: unsafe extern "system" fn(P, *mut P) -> i32 =
                std::mem::transmute(self.slot(index));
            let mut p = null_mut();
            check(f(self.0, &mut p))?;
            let h = H(p);
            let mut len = 0;
            let ptr = WindowsGetStringRawBuffer(h.0, &mut len);
            if len == 0 || ptr.is_null() {
                return Ok(String::new());
            }
            Ok(String::from_utf16_lossy(std::slice::from_raw_parts(
                ptr,
                len as usize,
            )))
        }
    }
}
fn exists(manager: &Obj, index: usize, id: &str) -> Result<bool> {
    unsafe {
        let id = H::new(id)?;
        let f: unsafe extern "system" fn(P, P, *mut u8) -> i32 =
            std::mem::transmute(manager.slot(index));
        let mut v = 0;
        check(f(manager.0, id.0, &mut v))?;
        Ok(v != 0)
    }
}
fn saved(manager: &Obj) -> Result<bool> {
    unsafe {
        let list = manager.get(21)?;
        let size: unsafe extern "system" fn(P, *mut u32) -> i32 = std::mem::transmute(list.slot(7));
        let mut n = 0;
        check(size(list.0, &mut n))?;
        let at: unsafe extern "system" fn(P, u32, *mut P) -> i32 =
            std::mem::transmute(list.slot(6));
        let mut matched = false;
        for i in 0..n {
            let mut p = null_mut();
            let entry = Obj::from(at(list.0, i, &mut p), p)?;
            let a = entry.get(7)?;
            let b = entry.get(8)?;
            let ports = (a.text(6)?, a.text(8)?, b.text(6)?, b.text(8)?);
            matched = inspect(matched, &ports.0, &ports.1, &ports.2, &ports.3)?;
            if matched && (ports.1 == ID_A || ports.3 == ID_B) {
                if a.bool_at(14)? || b.bool_at(14)? {
                    return Err(
                        "已保存的 StudioMute 端口仅支持 UMP，无法用作 WinMM 控制器。".into(),
                    );
                }
            }
        }
        Ok(matched)
    }
}
fn inspect(found: bool, name_a: &str, id_a: &str, name_b: &str, id_b: &str) -> Result<bool> {
    if !found && (name_a, id_a, name_b, id_b) == (super::A, ID_A, super::B, ID_B) {
        return Ok(true);
    }
    if [name_a, name_b]
        .iter()
        .any(|s| s.eq_ignore_ascii_case(super::A) || s.eq_ignore_ascii_case(super::B))
        || [id_a, id_b]
            .iter()
            .any(|s| s.eq_ignore_ascii_case(ID_A) || s.eq_ignore_ascii_case(ID_B))
    {
        return Err("已保存的 MIDI 端口名称或标识冲突，未覆盖现有配置。".into());
    }
    Ok(found)
}

fn report(op: &str, r: &Obj) -> Result<()> {
    unsafe {
        if r.bool_at(7)? {
            return Ok(());
        }
        let get: unsafe extern "system" fn(P, *mut i32) -> i32 = std::mem::transmute(r.slot(6));
        let mut code = 0;
        check(get(r.0, &mut code))?;
        Err(format!(
            "Windows MIDI Services {op} 失败（{code}）：{}",
            r.text(8)?
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn saved_pair_identity() {
        assert!(!inspect(false, "foo", "1", "bar", "2").unwrap());
        assert!(inspect(false, super::super::A, ID_A, super::super::B, ID_B).unwrap());
        assert!(inspect(true, "foo", "1", "bar", "2").unwrap());
        assert!(inspect(true, super::super::A, ID_A, super::super::B, ID_B).is_err());
        assert!(inspect(false, "StudioMute A", "wrong", "bar", "2").is_err());
        assert!(inspect(false, "foo", ID_A, "bar", "2").is_err());
        assert!(inspect(false, "foo", "1", "bar", "studiomute-b").is_err());
    }
}
