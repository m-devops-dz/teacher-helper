use std::ffi::c_void;
use std::sync::OnceLock;

use base64::Engine;
use windows_sys::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};

use crate::config::to_wide;

#[repr(C)]
struct GdiplusStartupInput {
    gdiplus_version: u32,
    debug_event_callback: usize,
    suppress_background_thread: i32,
    suppress_external_codecs: i32,
}

type FnGdiplusStartup =
    unsafe extern "system" fn(*mut usize, *const GdiplusStartupInput, *mut c_void) -> i32;
type FnCreateBitmapFromStream =
    unsafe extern "system" fn(*mut c_void, *mut *mut c_void) -> i32;
type FnGetImageDim = unsafe extern "system" fn(*mut c_void, *mut u32) -> i32;
type FnCreateHBitmap = unsafe extern "system" fn(*mut c_void, *mut isize, u32) -> i32;
type FnDisposeImage = unsafe extern "system" fn(*mut c_void) -> i32;
type FnCreateStreamOnHGlobal =
    unsafe extern "system" fn(*mut c_void, i32, *mut *mut c_void) -> i32;
type FnGlobalAlloc = unsafe extern "system" fn(u32, usize) -> *mut c_void;
type FnGlobalLock = unsafe extern "system" fn(*mut c_void) -> *mut c_void;
type FnGlobalUnlock = unsafe extern "system" fn(*mut c_void) -> i32;
type FnGlobalFree = unsafe extern "system" fn(*mut c_void) -> *mut c_void;

struct GdipApi {
    create_bitmap_from_stream: FnCreateBitmapFromStream,
    get_width: FnGetImageDim,
    get_height: FnGetImageDim,
    create_hbitmap: FnCreateHBitmap,
    dispose_image: FnDisposeImage,
    create_stream_on_hglobal: FnCreateStreamOnHGlobal,
    global_alloc: FnGlobalAlloc,
    global_lock: FnGlobalLock,
    global_unlock: FnGlobalUnlock,
    global_free: FnGlobalFree,
}

unsafe impl Send for GdipApi {}
unsafe impl Sync for GdipApi {}

static GDIP: OnceLock<Option<GdipApi>> = OnceLock::new();

unsafe fn load_sym<T>(hmod: isize, name: &[u8]) -> Option<T> {
    let p = GetProcAddress(hmod, name.as_ptr())?;
    Some(std::mem::transmute_copy(&p))
}

fn gdip() -> Option<&'static GdipApi> {
    GDIP.get_or_init(|| unsafe {
        let h_gdip = LoadLibraryW(to_wide("gdiplus.dll").as_ptr());
        let h_ole = LoadLibraryW(to_wide("ole32.dll").as_ptr());
        let h_k32 = LoadLibraryW(to_wide("kernel32.dll").as_ptr());
        if h_gdip == 0 || h_ole == 0 || h_k32 == 0 {
            return None;
        }
        let startup: FnGdiplusStartup = load_sym(h_gdip, b"GdiplusStartup\0")?;
        let mut token: usize = 0;
        let input = GdiplusStartupInput {
            gdiplus_version: 1,
            debug_event_callback: 0,
            suppress_background_thread: 0,
            suppress_external_codecs: 0,
        };
        if startup(&mut token, &input, std::ptr::null_mut()) != 0 {
            return None;
        }
        Some(GdipApi {
            create_bitmap_from_stream: load_sym(h_gdip, b"GdipCreateBitmapFromStream\0")?,
            get_width: load_sym(h_gdip, b"GdipGetImageWidth\0")?,
            get_height: load_sym(h_gdip, b"GdipGetImageHeight\0")?,
            create_hbitmap: load_sym(h_gdip, b"GdipCreateHBITMAPFromBitmap\0")?,
            dispose_image: load_sym(h_gdip, b"GdipDisposeImage\0")?,
            create_stream_on_hglobal: load_sym(h_ole, b"CreateStreamOnHGlobal\0")?,
            global_alloc: load_sym(h_k32, b"GlobalAlloc\0")?,
            global_lock: load_sym(h_k32, b"GlobalLock\0")?,
            global_unlock: load_sym(h_k32, b"GlobalUnlock\0")?,
            global_free: load_sym(h_k32, b"GlobalFree\0")?,
        })
    })
    .as_ref()
}

/// Decodes a base64 JPEG (from `ThumbnailPayload.data`) into a Win32 `HBITMAP` using
/// Windows 7 SP0+ native `gdiplus.dll` (zero external crates).
/// Caller owns the returned `HBITMAP` and must free it with `DeleteObject`.
pub fn decode_jpeg_b64_to_hbitmap(b64: &str) -> Option<(isize, i32, i32)> {
    let bytes = base64::engine::general_purpose::STANDARD.decode(b64).ok()?;
    if bytes.is_empty() {
        return None;
    }
    decode_bytes_to_hbitmap(&bytes)
}

pub fn decode_bytes_to_hbitmap(bytes: &[u8]) -> Option<(isize, i32, i32)> {
    let api = gdip()?;
    unsafe {
        const GMEM_MOVEABLE: u32 = 0x0002;
        let hmem = (api.global_alloc)(GMEM_MOVEABLE, bytes.len());
        if hmem.is_null() {
            return None;
        }
        let ptr = (api.global_lock)(hmem);
        if ptr.is_null() {
            (api.global_free)(hmem);
            return None;
        }
        std::ptr::copy_nonoverlapping(bytes.as_ptr(), ptr as *mut u8, bytes.len());
        (api.global_unlock)(hmem);

        let mut stream: *mut c_void = std::ptr::null_mut();
        if (api.create_stream_on_hglobal)(hmem, 1, &mut stream) != 0 || stream.is_null() {
            (api.global_free)(hmem);
            return None;
        }

        let mut gp_bmp: *mut c_void = std::ptr::null_mut();
        let st = (api.create_bitmap_from_stream)(stream, &mut gp_bmp);

        // Release COM IStream (vtable slot 2 = IUnknown::Release)
        let vtbl = *(stream as *const *const usize);
        let release: unsafe extern "system" fn(*mut c_void) -> u32 =
            std::mem::transmute(*vtbl.add(2));
        release(stream);

        if st != 0 || gp_bmp.is_null() {
            return None;
        }

        let mut w: u32 = 0;
        let mut h: u32 = 0;
        (api.get_width)(gp_bmp, &mut w);
        (api.get_height)(gp_bmp, &mut h);

        let mut hbm: isize = 0;
        let ok = (api.create_hbitmap)(gp_bmp, &mut hbm, 0xFF0F172A) == 0 && hbm != 0;
        (api.dispose_image)(gp_bmp);

        if ok {
            Some((hbm, w as i32, h as i32))
        } else {
            None
        }
    }
}
