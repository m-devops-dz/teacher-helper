use base64::engine::general_purpose::STANDARD as B64;
use base64::Engine;
use jpeg_encoder::{ColorType, Encoder};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;

use crate::config::log_info;
use crate::crypto;
use crate::protocol::{ThumbStartPayload, ThumbnailPayload};

#[derive(Clone)]
pub struct ThumbnailSender {
    stop_flag: Arc<Mutex<Option<Arc<AtomicBool>>>>,
}

impl ThumbnailSender {
    pub fn new() -> Self {
        Self {
            stop_flag: Arc::new(Mutex::new(None)),
        }
    }

    pub fn start<F, P>(&self, req: ThumbStartPayload, paused: P, send: F)
    where
        F: Fn(ThumbnailPayload) + Send + 'static,
        P: Fn() -> bool + Send + 'static,
    {
        self.stop();
        let stop = Arc::new(AtomicBool::new(false));
        *self.stop_flag.lock().unwrap() = Some(stop.clone());

        let width = req.width.clamp(120, 640) as u32;
        let interval = Duration::from_millis(req.interval_ms.max(1000) as u64);

        thread::Builder::new()
            .name("thumbnails".into())
            .spawn(move || {
                let mut last_hash = String::new();
                let mut logged_err = false;
                while !stop.load(Ordering::Relaxed) {
                    if !paused() {
                        match capture_jpeg(width) {
                            Ok(jpeg) => {
                                logged_err = false;
                                let hash = crypto::sha256_hex(&jpeg);
                                if hash != last_hash && !stop.load(Ordering::Relaxed) {
                                    last_hash = hash;
                                    send(ThumbnailPayload {
                                        data: B64.encode(&jpeg),
                                    });
                                }
                            }
                            Err(e) => {
                                if !logged_err {
                                    log_info(&format!("Thumbnail capture skipped: {e}"));
                                    logged_err = true;
                                }
                            }
                        }
                    }
                    let mut slept = Duration::ZERO;
                    while slept < interval && !stop.load(Ordering::Relaxed) {
                        let step = Duration::from_millis(200).min(interval - slept);
                        thread::sleep(step);
                        slept += step;
                    }
                }
            })
            .ok();
    }

    pub fn stop(&self) {
        if let Some(flag) = self.stop_flag.lock().unwrap().take() {
            flag.store(true, Ordering::Relaxed);
        }
    }
}

/// Captures primary screen via GDI CreateDIBSection + StretchBlt (HALFTONE) directly into target width x height,
/// then encodes to JPEG (quality 60) in pure Rust. Works on Windows 7 SP0 with zero GDI+ / .NET.
fn capture_jpeg(target_w: u32) -> Result<Vec<u8>, String> {
    use windows_sys::Win32::Foundation::GetLastError;
    use windows_sys::Win32::Graphics::Gdi::{
        CreateCompatibleDC, CreateDIBSection, DeleteDC, DeleteObject, GdiFlush, GetDC, ReleaseDC,
        SelectObject, SetBrushOrgEx, SetStretchBltMode, StretchBlt, BITMAPINFO, BITMAPINFOHEADER,
        BI_RGB, DIB_RGB_COLORS, HALFTONE, SRCCOPY,
    };
    use windows_sys::Win32::UI::WindowsAndMessaging::{GetSystemMetrics, SM_CXSCREEN, SM_CYSCREEN};

    unsafe {
        let src_w = GetSystemMetrics(SM_CXSCREEN);
        let src_h = GetSystemMetrics(SM_CYSCREEN);
        if src_w <= 0 || src_h <= 0 {
            return Err("zero screen size".into());
        }
        let dst_w = target_w as i32;
        let dst_h = (((src_h as f64) * (dst_w as f64) / (src_w as f64)).round() as i32).max(1);

        let hdc_screen = GetDC(0);
        if hdc_screen == 0 {
            return Err(format!("GetDC failed (err {})", GetLastError()));
        }
        let hdc_mem = CreateCompatibleDC(hdc_screen);
        if hdc_mem == 0 {
            ReleaseDC(0, hdc_screen);
            return Err(format!("CreateCompatibleDC failed (err {})", GetLastError()));
        }

        let mut bmi: BITMAPINFO = std::mem::zeroed();
        bmi.bmiHeader.biSize = std::mem::size_of::<BITMAPINFOHEADER>() as u32;
        bmi.bmiHeader.biWidth = dst_w;
        bmi.bmiHeader.biHeight = -dst_h; // top-down
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32; // BGRA, 4-byte aligned rows
        bmi.bmiHeader.biCompression = BI_RGB as u32;

        let mut bits_ptr: *mut core::ffi::c_void = std::ptr::null_mut();
        let hbm = CreateDIBSection(hdc_screen, &bmi, DIB_RGB_COLORS, &mut bits_ptr, 0, 0);
        if hbm == 0 || bits_ptr.is_null() {
            let err = GetLastError();
            if hbm != 0 { DeleteObject(hbm); }
            DeleteDC(hdc_mem);
            ReleaseDC(0, hdc_screen);
            return Err(format!("CreateDIBSection failed (err {err})"));
        }

        let old = SelectObject(hdc_mem, hbm);
        SetStretchBltMode(hdc_mem, HALFTONE);
        SetBrushOrgEx(hdc_mem, 0, 0, std::ptr::null_mut());
        let ok = StretchBlt(
            hdc_mem, 0, 0, dst_w, dst_h,
            hdc_screen, 0, 0, src_w, src_h,
            SRCCOPY,
        );
        let blt_err = if ok == 0 { GetLastError() } else { 0 };
        GdiFlush();

        let pixel_bytes = (dst_w * dst_h * 4) as usize;
        let rgb = if ok != 0 {
            let bgra = std::slice::from_raw_parts(bits_ptr as *const u8, pixel_bytes);
            let mut rgb = Vec::with_capacity((dst_w * dst_h * 3) as usize);
            for px in bgra.chunks_exact(4) {
                rgb.push(px[2]); // R
                rgb.push(px[1]); // G
                rgb.push(px[0]); // B
            }
            Some(rgb)
        } else {
            None
        };

        SelectObject(hdc_mem, old);
        DeleteObject(hbm);
        DeleteDC(hdc_mem);
        ReleaseDC(0, hdc_screen);

        let Some(rgb) = rgb else {
            return Err(format!("StretchBlt failed (err {blt_err})"));
        };

        let mut out = Vec::new();
        let encoder = Encoder::new(&mut out, 60);
        encoder
            .encode(&rgb, dst_w as u16, dst_h as u16, ColorType::Rgb)
            .map_err(|e| format!("jpeg encode failed: {e}"))?;
        Ok(out)
    }
}
