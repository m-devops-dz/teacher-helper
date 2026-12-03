use std::env;
use std::fs;
use std::path::{Path, PathBuf};
use std::process::Command;

fn main() {
    let manifest_dir = PathBuf::from(env::var("CARGO_MANIFEST_DIR").unwrap());
    let ico_path = manifest_dir.join("..").join("..").join("assets").join("student.ico");
    println!("cargo:rerun-if-changed={}", ico_path.display());
    println!("cargo:rerun-if-changed=build.rs");

    if !ico_path.exists() {
        return;
    }

    let target_os = env::var("CARGO_CFG_TARGET_OS").unwrap_or_default();
    if target_os != "windows" {
        return;
    }

    let arch = env::var("CARGO_CFG_TARGET_ARCH").unwrap_or_default();
    let (windres, format) = match arch.as_str() {
        "x86" => (pick_windres(&[r"H:\msys64\mingw32\bin\windres.exe", "windres"]), "pe-i386"),
        _ => (pick_windres(&[r"H:\msys64\mingw64\bin\windres.exe", "windres"]), "pe-x86-64"),
    };

    let Some(windres) = windres else {
        println!("cargo:warning=windres not found; skipping embedded application icon");
        return;
    };

    let out_dir = PathBuf::from(env::var("OUT_DIR").unwrap());
    let rc_path = out_dir.join("app_icon.rc");
    let obj_path = out_dir.join("app_icon.o");
    let ico_fwd = ico_path
        .canonicalize()
        .unwrap_or(ico_path)
        .to_string_lossy()
        .replace(r"\\?\", "")
        .replace('\\', "/");

    let rc_content = format!("1 ICON \"{ico_fwd}\"\n");
    fs::write(&rc_path, rc_content).expect("Failed to write app_icon.rc");

    let mut cmd = Command::new(&windres);
    if let Some(dir) = Path::new(&windres).parent() {
        if !dir.as_os_str().is_empty() {
            let cur_path = env::var_os("PATH").unwrap_or_default();
            let mut new_path = dir.as_os_str().to_os_string();
            new_path.push(";");
            new_path.push(cur_path);
            cmd.env("PATH", new_path);
        }
    }
    let status = cmd
        .args(["--use-temp-file", "-F", format, "-i"])
        .arg(&rc_path)
        .arg("-o")
        .arg(&obj_path)
        .status()
        .expect("Failed to execute windres");

    if !status.success() {
        panic!("windres failed with status {status}");
    }

    println!(
        "cargo:rustc-link-arg-bin=teacher-helper-student={}",
        obj_path.display()
    );
}

fn pick_windres(candidates: &[&str]) -> Option<String> {
    for &c in candidates {
        if Path::new(c).exists() {
            return Some(c.to_string());
        }
        if !c.contains('\\') && !c.contains('/') {
            if Command::new(c).arg("--version").output().is_ok() {
                return Some(c.to_string());
            }
        }
    }
    None
}
