// Provisioning is explicitly requested by the installer, UI or administrator.
// No elevation or service configuration is attempted on startup, control or removal.
use super::Answer;
use std::ptr::{null, null_mut};
use windows_sys::Win32::System::Services::*;
struct Handle(SC_HANDLE);
impl Drop for Handle {
    fn drop(&mut self) {
        unsafe {
            CloseServiceHandle(self.0);
        }
    }
}
fn last_error() -> String {
    format!(
        "Windows MIDI 服务配置失败：{}",
        std::io::Error::last_os_error()
    )
}

pub fn provision() -> Answer {
    let name: Vec<_> = "midisrv".encode_utf16().chain([0]).collect();
    unsafe {
        let scm = Handle(OpenSCManagerW(null(), null(), SC_MANAGER_CONNECT));
        if scm.0.is_null() {
            return Err(last_error());
        }
        let service = Handle(OpenServiceW(
            scm.0,
            name.as_ptr(),
            SERVICE_QUERY_CONFIG | SERVICE_QUERY_STATUS | SERVICE_START | SERVICE_CHANGE_CONFIG,
        ));
        if service.0.is_null() {
            return Err(last_error());
        }
        let mut status = SERVICE_STATUS::default();
        if QueryServiceStatus(service.0, &mut status) == 0 {
            return Err(last_error());
        }
        if status.dwCurrentState == SERVICE_STOPPED
            && StartServiceW(service.0, 0, null()) == 0
            && std::io::Error::last_os_error().raw_os_error() != Some(1056)
        {
            return Err(last_error());
        }
        for _ in 0..100 {
            if QueryServiceStatus(service.0, &mut status) == 0 {
                return Err(last_error());
            }
            if status.dwCurrentState == SERVICE_RUNNING {
                break;
            }
            std::thread::sleep(std::time::Duration::from_millis(100));
        }
        if status.dwCurrentState != SERVICE_RUNNING {
            return Err("Windows MIDI 服务未就绪".into());
        }
        let state = super::midi::provision()?;
        if ChangeServiceConfigW(
            service.0,
            SERVICE_NO_CHANGE,
            SERVICE_AUTO_START,
            SERVICE_NO_CHANGE,
            null(),
            null(),
            null_mut(),
            null(),
            null(),
            null(),
            null(),
        ) == 0
        {
            return Err(last_error());
        }
        // Automatic (Delayed Start) can leave a DAW racing endpoint enumeration.
        let mut delayed = SERVICE_DELAYED_AUTO_START_INFO::default();
        let mut needed = 0;
        if QueryServiceConfig2W(
            service.0,
            SERVICE_CONFIG_DELAYED_AUTO_START_INFO,
            (&mut delayed as *mut SERVICE_DELAYED_AUTO_START_INFO).cast(),
            std::mem::size_of_val(&delayed) as u32,
            &mut needed,
        ) == 0
        {
            return Err(last_error());
        }
        if delayed.fDelayedAutostart != 0 {
            delayed.fDelayedAutostart = 0;
            if ChangeServiceConfig2W(
                service.0,
                SERVICE_CONFIG_DELAYED_AUTO_START_INFO,
                (&delayed as *const SERVICE_DELAYED_AUTO_START_INFO).cast(),
            ) == 0
            {
                return Err(last_error());
            }
            if QueryServiceConfig2W(
                service.0,
                SERVICE_CONFIG_DELAYED_AUTO_START_INFO,
                (&mut delayed as *mut SERVICE_DELAYED_AUTO_START_INFO).cast(),
                std::mem::size_of_val(&delayed) as u32,
                &mut needed,
            ) == 0
            {
                return Err(last_error());
            }
        }
        // QUERY_SERVICE_CONFIGW includes pointers into its trailing buffer.
        // Reserve the SCM maximum (8 KiB) with pointer alignment.
        let mut storage = [0usize; 8192 / std::mem::size_of::<usize>()];
        let config = storage.as_mut_ptr().cast::<QUERY_SERVICE_CONFIGW>();
        if QueryServiceConfigW(
            service.0,
            config,
            std::mem::size_of_val(&storage) as u32,
            &mut needed,
        ) == 0
            || QueryServiceStatus(service.0, &mut status) == 0
        {
            return Err(last_error());
        }
        if (*config).dwStartType != SERVICE_AUTO_START
            || delayed.fDelayedAutostart != 0
            || status.dwCurrentState != SERVICE_RUNNING
        {
            return Err("Windows MIDI 服务未处于自动启动和运行状态".into());
        }
        Ok(state)
    }
}
