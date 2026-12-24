//! Opt-in multicast discovery never connects to advertised addresses.
//! SSH remains the only control transport and performs its own host key check.
use super::{Link, script, system_tool};
use mdns_sd::{IfKind, ServiceDaemon, ServiceEvent, ServiceInfo};
use std::{
    env,
    net::IpAddr,
    sync::OnceLock,
    thread,
    time::{Duration, Instant},
};
const SERVICE: &str = "_studiomute._tcp.local.";
const INTERFACES: &str = r#"
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$idx=@(Get-NetConnectionProfile | Where-Object { $_.NetworkCategory -eq 'Private' -or $_.NetworkCategory -eq 'DomainAuthenticated' } | Select-Object -ExpandProperty InterfaceIndex)
$ips=@(Get-NetIPAddress | Where-Object { $_.InterfaceIndex -in $idx -and $_.AddressState -eq 'Preferred' -and !$_.SkipAsSource } | Select-Object -ExpandProperty IPAddress)
[Console]::WriteLine('IP '+($ips -join ','))
"#;

fn eligible(addr: IpAddr) -> bool {
    match addr {
        IpAddr::V4(v) => {
            v.is_private() || (v.octets()[0] == 100 && (64..=127).contains(&v.octets()[1]))
        }
        IpAddr::V6(v) => v.is_unique_local(),
    }
}
fn interfaces() -> Vec<IpAddr> {
    let Ok(mut ps) = system_tool(r"WindowsPowerShell\v1.0\powershell.exe") else {
        return Vec::new();
    };
    script(&mut ps, INTERFACES);
    let Ok(list) = Link::start(ps).and_then(|l| l.line()) else {
        return Vec::new();
    };
    list.strip_prefix("IP ")
        .unwrap_or("")
        .split(',')
        .filter_map(|s| s.parse().ok())
        .filter(|v| eligible(*v))
        .collect()
}
fn network(local: &[IpAddr]) -> Option<ServiceDaemon> {
    if local.is_empty() {
        return None;
    }
    let mdns = ServiceDaemon::new().ok()?;
    mdns.disable_interface(IfKind::All).ok()?;
    for &ip in local {
        mdns.enable_interface(IfKind::Addr(ip)).ok()?;
    }
    Some(mdns)
}
pub(super) fn advertise() {
    static RUNNING: OnceLock<()> = OnceLock::new();
    if RUNNING.set(()).is_err() {
        return;
    }
    thread::spawn(|| {
        let Ok(host) = env::var("COMPUTERNAME") else {
            return;
        };
        let label = host
            .chars()
            .map(|c| {
                if c.is_ascii_alphanumeric() || c == '-' {
                    c
                } else {
                    '-'
                }
            })
            .collect::<String>();
        let label = label.trim_matches('-');
        if label.is_empty() {
            return;
        }
        let local = interfaces();
        let Some(mdns) = network(&local) else { return };
        let ips = local
            .iter()
            .map(IpAddr::to_string)
            .collect::<Vec<_>>()
            .join(",");
        let Ok(service) = ServiceInfo::new(
            SERVICE,
            label,
            &format!("{label}.local."),
            ips.as_str(),
            22,
            &[("v", "1")][..],
        ) else {
            return;
        };
        if mdns.register(service).is_ok() {
            // The daemon object is deliberately held until the controller exits.
            // Restart the listener after changing the network profile.
            loop {
                thread::park();
            }
        }
    });
}
pub(super) fn discover() -> Vec<String> {
    let local = interfaces();
    let Some(mdns) = network(&local) else {
        return Vec::new();
    };
    let mut hosts = Vec::new();
    if let Ok(events) = mdns.browse(SERVICE) {
        let end = Instant::now() + Duration::from_millis(2200);
        while Instant::now() < end {
            let Ok(event) = events.recv_timeout(end.saturating_duration_since(Instant::now()))
            else {
                break;
            };
            if let ServiceEvent::ServiceResolved(info) = event {
                if info.port != 22 || !info.ty_domain.eq_ignore_ascii_case(SERVICE) {
                    continue;
                }
                for addr in &info.addresses {
                    let ip = addr.to_ip_addr();
                    if eligible(ip) && !local.contains(&ip) {
                        hosts.push(ip.to_string())
                    }
                }
                if hosts.len() >= 128 {
                    break;
                }
            }
        }
        let _ = mdns.stop_browse(SERVICE);
    }
    let _ = mdns.shutdown();
    hosts.sort();
    hosts.dedup();
    hosts.truncate(128);
    hosts
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn public_and_local_addresses_are_excluded() {
        for s in ["127.0.0.1", "::1", "8.8.8.8", "239.0.0.1", "169.254.1.2"] {
            assert!(!eligible(s.parse().unwrap()));
        }
        for s in ["10.0.0.1", "192.168.0.2", "100.64.1.1", "fd12::1"] {
            assert!(eligible(s.parse().unwrap()));
        }
    }
}
