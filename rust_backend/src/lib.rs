use cpal::traits::{DeviceTrait, HostTrait, StreamTrait};
use hidapi::{HidApi, HidDevice};
use std::ffi::CString;
use std::os::raw::c_char;
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};
use std::sync::{Arc, Mutex, OnceLock};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};
use windows::Media::Control::GlobalSystemMediaTransportControlsSessionManager;
use windows::Storage::Streams::DataReader;

// Hardware IDs for BY Tech / SinoWealth / Compx keyboards
const WIRED_VID: u16 = 0x258A;

const DONGLE_VID: u16 = 0x3554;
const DONGLE_PID: u16 = 0xFA09;
const DONGLE_USAGE_PAGE: u16 = 0xFF02;

// Wired 520-byte feature report constants (read-only discovery + volatile RAM live RGB only)
const WIRED_REPORT_ID: u8 = 0x06;
const WIRED_REPORT_LEN: usize = 520;
const WIRED_CMD_LIVE_RGB: u8 = 0x08;
const WIRED_CMD_READ_CONFIG: u8 = 0x84;

// Wireless 20-byte output report constants
const DONGLE_REPORT_ID: u8 = 0x13;
const DONGLE_REPORT_LEN: usize = 20;
const DONGLE_CMD_LIVE_RGB: u8 = 0x88;

// Safe pacing floors to avoid starving the 8051 key-scan loop
const VIRTUAL_FRAME_INTERVAL_MS: u64 = 22; // ~45 FPS for Live Preview / Mock
const WIRED_MIN_HW_GAP_MS: u64 = 45; // ~22 FPS max on physical USB-C (vendor floor: 44.7 ms)
const DONGLE_CHUNK_GAP_MS: u64 = 13;
const DONGLE_MIN_HW_GAP_MS: u64 = 95; // ~10.5 FPS max on physical 2.4GHz

const MAX_KEYS: usize = 126;
const ACTIVE_KEY_COUNT: usize = 96; // 16 cols * 6 rows

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
#[repr(i32)]
pub enum ConnectionMode {
    Disconnected = 0,
    Wired = 1,
    Wireless24G = 2,
    VirtualMock = 3,
    UnsupportedMock = 4,
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum HwProtocol {
    None,
    ByTech520,
    Compx20,
    Sonix65,
}

struct DeviceState {
    api: Option<HidApi>,
    device: Option<HidDevice>,
    mode: ConnectionMode,
    hw_protocol: HwProtocol,
    device_name: String,
    last_error: String,
    virtual_frame: [[u8; 3]; MAX_KEYS],
}

impl DeviceState {
    fn new() -> Self {
        Self {
            api: None,
            device: None,
            mode: ConnectionMode::Disconnected,
            hw_protocol: HwProtocol::None,
            device_name: "Chưa kết nối".to_string(),
            last_error: String::new(),
            virtual_frame: [[0u8; 3]; MAX_KEYS],
        }
    }

    fn set_error(&mut self, msg: impl Into<String>) {
        self.last_error = msg.into();
    }
}

struct AnimState {
    stop_flag: Arc<AtomicBool>,
    thread: Option<JoinHandle<()>>,
}

static DEVICE_STATE: OnceLock<Mutex<DeviceState>> = OnceLock::new();
static ANIM_STATE: OnceLock<Mutex<AnimState>> = OnceLock::new();
static SNOW_GRID: OnceLock<Mutex<[[u8; 6]; 16]>> = OnceLock::new();
static LAST_CONNECT_TIME: OnceLock<Mutex<Instant>> = OnceLock::new();
static LAST_RGB_CMD_TIME: OnceLock<Mutex<Instant>> = OnceLock::new();
static AUDIO_LEVEL_BITS: AtomicU32 = AtomicU32::new(0);
static SMOOTH_AUDIO_LEVEL_BITS: AtomicU32 = AtomicU32::new(0);
static VENDOR_CONFLICT_FLAG: AtomicBool = AtomicBool::new(false);
static VENDOR_CONFLICT_NAME: OnceLock<Mutex<String>> = OnceLock::new();
static CONFLICT_WATCHER_STARTED: AtomicBool = AtomicBool::new(false);
static AUDIO_FOCUS: AtomicU32 = AtomicU32::new(0);
static AUDIO_STYLE: AtomicU32 = AtomicU32::new(4);
static AUDIO_GRAD_DIR: AtomicU32 = AtomicU32::new(0);
static AUDIO_COLOR_MODE: AtomicU32 = AtomicU32::new(0);
static AUDIO_SENS: AtomicU32 = AtomicU32::new(5);
static AUDIO_BRI: AtomicU32 = AtomicU32::new(90);
static AUDIO_C1: AtomicU32 = AtomicU32::new(0x00B4FF);
static AUDIO_C2: AtomicU32 = AtomicU32::new(0xFF3CA0);
static SPECTRUM_BITS: [AtomicU32; 16] = [
    AtomicU32::new(0), AtomicU32::new(0), AtomicU32::new(0), AtomicU32::new(0),
    AtomicU32::new(0), AtomicU32::new(0), AtomicU32::new(0), AtomicU32::new(0),
    AtomicU32::new(0), AtomicU32::new(0), AtomicU32::new(0), AtomicU32::new(0),
    AtomicU32::new(0), AtomicU32::new(0), AtomicU32::new(0), AtomicU32::new(0),
];

fn set_audio_level(v: f32) {
    AUDIO_LEVEL_BITS.store(v.clamp(0.0, 1.0).to_bits(), Ordering::SeqCst);
}

fn get_audio_level() -> f32 {
    f32::from_bits(AUDIO_LEVEL_BITS.load(Ordering::SeqCst))
}

fn set_smooth_audio_level(v: f32) {
    SMOOTH_AUDIO_LEVEL_BITS.store(v.clamp(0.0, 1.0).to_bits(), Ordering::Relaxed);
}

fn get_smooth_audio_level() -> f32 {
    f32::from_bits(SMOOTH_AUDIO_LEVEL_BITS.load(Ordering::Relaxed))
}

fn set_spectrum_bands(bands: &[f32; 16]) {
    for (i, &b) in bands.iter().enumerate() {
        SPECTRUM_BITS[i].store(b.clamp(0.0, 1.0).to_bits(), Ordering::Relaxed);
    }
}

fn get_spectrum_bands() -> [f32; 16] {
    let mut out = [0.0f32; 16];
    for i in 0..16 {
        out[i] = f32::from_bits(SPECTRUM_BITS[i].load(Ordering::Relaxed));
    }
    out
}

fn state() -> &'static Mutex<DeviceState> {
    DEVICE_STATE.get_or_init(|| Mutex::new(DeviceState::new()))
}

fn anim_state() -> &'static Mutex<AnimState> {
    ANIM_STATE.get_or_init(|| {
        Mutex::new(AnimState {
            stop_flag: Arc::new(AtomicBool::new(false)),
            thread: None,
        })
    })
}

fn snow_grid() -> &'static Mutex<[[u8; 6]; 16]> {
    SNOW_GRID.get_or_init(|| Mutex::new([[0u8; 6]; 16]))
}

fn stop_animation_sync() {
    ACTIVE_INTERACTIVE_MODE.store(0, Ordering::Relaxed);
    let handle = {
        let mut anim = anim_state().lock().unwrap();
        anim.stop_flag.store(true, Ordering::SeqCst);
        anim.thread.take()
    };
    if let Some(h) = handle {
        let _ = h.join();
    }
}

fn copy_str_to_buf(s: &str, buf: *mut c_char, buf_len: i32) -> i32 {
    if buf.is_null() || buf_len <= 0 {
        return 0;
    }
    let cstr = CString::new(s.replace('\0', " ")).unwrap_or_else(|_| CString::new("error").unwrap());
    let bytes = cstr.as_bytes_with_nul();
    let copy_len = bytes.len().min(buf_len as usize);
    unsafe {
        std::ptr::copy_nonoverlapping(bytes.as_ptr(), buf as *mut u8, copy_len);
        if copy_len == buf_len as usize {
            *((buf as *mut u8).add(copy_len - 1)) = 0;
        }
    }
    (copy_len.saturating_sub(1)) as i32
}

// ---------------- Wired 520-byte Feature Report Helpers ----------------

fn build_wired_packet(cmd: u8, payload_len: u16, payload: &[u8]) -> [u8; WIRED_REPORT_LEN] {
    let mut pkt = [0u8; WIRED_REPORT_LEN];
    pkt[0] = WIRED_REPORT_ID;
    pkt[1] = cmd;
    // Address 00 00 01 00
    pkt[2] = 0x00;
    pkt[3] = 0x00;
    pkt[4] = 0x01;
    pkt[5] = 0x00;
    let le = payload_len.to_le_bytes();
    pkt[6] = le[0];
    pkt[7] = le[1];
    let n = payload.len().min(WIRED_REPORT_LEN - 8);
    pkt[8..8 + n].copy_from_slice(&payload[..n]);
    pkt
}

fn wired_read_config(dev: &HidDevice) -> Result<[u8; 128], String> {
    let req = build_wired_packet(WIRED_CMD_READ_CONFIG, 128, &[]);
    dev.send_feature_report(&req)
        .map_err(|e| format!("send_feature_report(0x84) failed: {e}"))?;

    thread::sleep(Duration::from_millis(20));

    let mut resp = [0u8; WIRED_REPORT_LEN];
    resp[0] = WIRED_REPORT_ID;
    let n = dev
        .get_feature_report(&mut resp)
        .map_err(|e| format!("get_feature_report(0x84) failed: {e}"))?;

    if n < 8 + 128 {
        return Err(format!("Config reply too short: {n} bytes"));
    }
    let mut cfg = [0u8; 128];
    cfg.copy_from_slice(&resp[8..8 + 128]);
    if cfg[126] != 0x5A || cfg[127] != 0xA5 {
        return Err(format!(
            "Invalid config signature: {:02X} {:02X} (expected 5A A5)",
            cfg[126], cfg[127]
        ));
    }
    Ok(cfg)
}

fn hw_gamma(v: u8) -> u8 {
    if v == 0 {
        0
    } else {
        ((v as u32 * v as u32 + 127) / 255).max(1) as u8
    }
}

fn wired_send_live_frame(dev: &HidDevice, rgb: &[[u8; 3]; MAX_KEYS]) -> Result<(), String> {
    // Interleaved RGB: 126 * 3 = 378 bytes (volatile RAM only, never writes to flash)
    let mut payload = [0u8; 378];
    for (i, c) in rgb.iter().enumerate() {
        payload[i * 3] = hw_gamma(c[0]);
        payload[i * 3 + 1] = hw_gamma(c[1]);
        payload[i * 3 + 2] = hw_gamma(c[2]);
    }
    let pkt = build_wired_packet(WIRED_CMD_LIVE_RGB, 378, &payload);
    dev.send_feature_report(&pkt)
        .map_err(|e| format!("send_feature_report(0x08) failed: {e}"))
}

// ---------------- Sonix 65-byte Feature Report (AULA S75 PRO 0C45:800A) ----------------

const SONIX_S75PRO_VID: u16 = 0x0C45;
const SONIX_S75PRO_PID: u16 = 0x800A;
const SONIX_S75PRO_DONGLE_VID: u16 = 0x05AC;
const SONIX_S75PRO_DONGLE_PID: u16 = 0x024F;
const SONIX_USAGE_PAGE: u16 = 0xFF13;

fn s75pro_light_slot(led_idx: usize) -> Option<usize> {
    // Maps 16x6 grid (col * 6 + row) to 0-based light_index from S75Pro/layouts/rgb-keyboard.xml
    let col = led_idx / 6;
    let row = led_idx % 6;
    let light_idx_1based = match (row, col) {
        (0, 0..=12) => Some(1 + col),
        (0, 13) => Some(119),
        (1, 0..=12) => Some(19 + col),
        (1, 13) => Some(103),
        (1, 15) => Some(117),
        (2, 0..=12) => Some(37 + col),
        (2, 13) => Some(67),
        (2, 15) => Some(120),
        (3, 0..=11) => Some(55 + col),
        (3, 13) => Some(85),
        (4, 0) => Some(73),
        (4, 1..=10) => Some(73 + col),
        (4, 11) => Some(84),
        (4, 13) => Some(101),
        (5, 0..=2) => Some(91 + col),
        (5, 3..=8) => Some(94),
        (5, 9) => Some(95),
        (5, 10) => Some(96),
        (5, 11) => Some(98),
        (5, 12) => Some(99),
        (5, 13) => Some(100),
        (5, 14) => Some(102),
        _ => None,
    }?;
    Some(light_idx_1based - 1)
}

fn sonix_send_live_frame(dev: &HidDevice, rgb: &[[u8; 3]; MAX_KEYS]) -> Result<(), String> {
    // 1. Start volatile RGB stream: 04 20 ... [8] = 08 (8 * 64 = 512 bytes) + GetFeature ACK
    let mut start_pkt = [0u8; 65];
    start_pkt[1] = 0x04;
    start_pkt[2] = 0x20;
    start_pkt[9] = 0x08;
    dev.send_feature_report(&start_pkt)
        .map_err(|e| format!("Sonix start(0x04 0x20) failed: {e}"))?;
    thread::sleep(Duration::from_millis(5));
    let mut ack = [0u8; 65];
    for _ in 0..3 {
        let _ = dev.get_feature_report(&mut ack);
        if ack[4] == 0x01 {
            break;
        }
        if ack[4] == 0xFF {
            thread::sleep(Duration::from_millis(10));
            dev.send_feature_report(&start_pkt)
                .map_err(|e| format!("Sonix start retry failed: {e}"))?;
            thread::sleep(Duration::from_millis(6));
            ack = [0u8; 65];
        } else {
            break;
        }
    }

    // 2. Build 512-byte (128 * 4: [light_id, R, G, B]) per-key buffer
    let mut buf = [0u8; 512];
    for idx in 0..ACTIVE_KEY_COUNT {
        if let Some(slot) = s75pro_light_slot(idx) {
            if slot < 127 {
                let light_id = (slot + 1) as u8; // 1-based light_index from rgb-keyboard.xml
                let off = (slot + 1) * 4;
                buf[off] = light_id;
                buf[off + 1] = hw_gamma(rgb[idx][0]);
                buf[off + 2] = hw_gamma(rgb[idx][1]);
                buf[off + 3] = hw_gamma(rgb[idx][2]);
            }
        }
    }

    // 3. Send 8 x 64-byte Feature Reports
    for chunk_idx in 0..8 {
        let mut pkt = [0u8; 65];
        pkt[1..65].copy_from_slice(&buf[chunk_idx * 64..(chunk_idx + 1) * 64]);
        dev.send_feature_report(&pkt)
            .map_err(|e| format!("Sonix chunk {chunk_idx} failed: {e}"))?;
        thread::sleep(Duration::from_millis(1));
    }

    // 4. Commit frame: 04 02 + GetFeature ACK
    let mut end_pkt = [0u8; 65];
    end_pkt[1] = 0x04;
    end_pkt[2] = 0x02;
    dev.send_feature_report(&end_pkt)
        .map_err(|e| format!("Sonix commit(0x04 0x02) failed: {e}"))?;
    thread::sleep(Duration::from_millis(5));
    ack = [0u8; 65];
    let _ = dev.get_feature_report(&mut ack);
    Ok(())
}

fn sonix_restore_default_lighting(dev: &HidDevice) {
    // 04 F0 tells the Sonix MCU to exit live PC RGB mode and resume onboard lighting
    let mut pkt = [0u8; 65];
    pkt[1] = 0x04;
    pkt[2] = 0xF0;
    let _ = dev.send_feature_report(&pkt);
    thread::sleep(Duration::from_millis(10));
}

// ---------------- Wireless 2.4GHz 20-byte Output Report Helpers ----------------

fn dongle_send_chunks(dev: &HidDevice, cmd: u8, payload: &[u8]) -> Result<(), String> {
    let total_chunks = payload.len().div_ceil(14).max(1) as u8;
    for idx in 0..total_chunks {
        let start = idx as usize * 14;
        let end = (start + 14).min(payload.len());
        let chunk = &payload[start..end];

        let mut pkt = [0u8; DONGLE_REPORT_LEN];
        pkt[0] = DONGLE_REPORT_ID;
        pkt[1] = cmd;
        pkt[2] = total_chunks;
        pkt[3] = idx;
        pkt[4] = if cmd == DONGLE_CMD_LIVE_RGB {
            0x10 + (chunk.len() as u8)
        } else {
            chunk.len() as u8
        };
        pkt[5..5 + chunk.len()].copy_from_slice(chunk);
        let sum: u32 = pkt[0..19].iter().map(|&b| b as u32).sum();
        pkt[19] = (sum & 0xFF) as u8;

        dev.write(&pkt)
            .map_err(|e| format!("2.4G write failed: {e}"))?;

        if idx + 1 < total_chunks {
            thread::sleep(Duration::from_millis(DONGLE_CHUNK_GAP_MS));
        }
    }
    Ok(())
}

fn dongle_send_solid(dev: &HidDevice, r: u8, g: u8, b: u8) -> Result<(), String> {
    let mut payload = Vec::with_capacity(4 + ACTIVE_KEY_COUNT);
    payload.push(r);
    payload.push(g);
    payload.push(b);
    payload.push(ACTIVE_KEY_COUNT as u8);
    for idx in 0..ACTIVE_KEY_COUNT {
        payload.push(idx as u8);
    }
    dongle_send_chunks(dev, DONGLE_CMD_LIVE_RGB, &payload)
}

fn quantize_channel(v: u8) -> u8 {
    // Coarse palette to keep wireless group counts small; floor non-zero at 0x33
    if v == 0 {
        0
    } else if v < 0x33 {
        0x33
    } else if v < 0x66 {
        0x66
    } else if v < 0x99 {
        0x80
    } else if v < 0xCC {
        0xB2
    } else {
        0xFF
    }
}

fn dongle_send_per_key(dev: &HidDevice, rgb: &[[u8; 3]; MAX_KEYS]) -> Result<(), String> {
    // Group keys by quantized RGB to stay within the wireless 84-112 byte frame budget
    let mut groups: Vec<([u8; 3], Vec<u8>)> = Vec::new();
    for (idx, c) in rgb.iter().take(ACTIVE_KEY_COUNT).enumerate() {
        let qc = [
            quantize_channel(c[0]),
            quantize_channel(c[1]),
            quantize_channel(c[2]),
        ];
        if qc == [0, 0, 0] {
            continue;
        }
        if let Some((_, list)) = groups.iter_mut().find(|(col, _)| *col == qc) {
            list.push(idx as u8);
        } else {
            groups.push((qc, vec![idx as u8]));
        }
    }

    if groups.is_empty() {
        return dongle_send_solid(dev, 0, 0, 0);
    }

    let mut payload = Vec::new();
    for (col, list) in groups {
        if payload.len() + 4 + list.len() > 126 {
            break;
        }
        payload.push(col[0]);
        payload.push(col[1]);
        payload.push(col[2]);
        payload.push(list.len() as u8);
        payload.extend_from_slice(&list);
    }
    dongle_send_chunks(dev, DONGLE_CMD_LIVE_RGB, &payload)
}

// ---------------- Color & Animation Math ----------------

fn hsv_to_rgb(h: f32, s: f32, v: f32) -> [u8; 3] {
    let h = (h.rem_euclid(1.0)) * 6.0;
    let i = h.floor() as i32;
    let f = h - (i as f32);
    let p = v * (1.0 - s);
    let q = v * (1.0 - s * f);
    let t = v * (1.0 - s * (1.0 - f));
    let (r, g, b) = match i % 6 {
        0 => (v, t, p),
        1 => (q, v, p),
        2 => (p, v, t),
        3 => (p, q, v),
        4 => (t, p, v),
        _ => (v, p, q),
    };
    [
        (r.clamp(0.0, 1.0) * 255.0) as u8,
        (g.clamp(0.0, 1.0) * 255.0) as u8,
        (b.clamp(0.0, 1.0) * 255.0) as u8,
    ]
}

fn sample_color_mode(
    color_mode: u8,
    pos_t: f32,
    time_t: f32,
    bri: f32,
    c1: [u8; 3],
    c2: [u8; 3],
) -> [u8; 3] {
    match color_mode {
        // 1: Gradient (c1 -> c2)
        1 => {
            let g = lerp_rgb(c1, c2, pos_t);
            [
                (g[0] as f32 * bri) as u8,
                (g[1] as f32 * bri) as u8,
                (g[2] as f32 * bri) as u8,
            ]
        }
        // 2: Colorful (rainbow)
        2 => hsv_to_rgb(pos_t + time_t * 0.12, 1.0, bri),
        // 0: Single color (c1)
        _ => [
            (c1[0] as f32 * bri) as u8,
            (c1[1] as f32 * bri) as u8,
            (c1[2] as f32 * bri) as u8,
        ],
    }
}

fn pseudo_hash(n: u32) -> f32 {
    let mut x = n.wrapping_mul(0x27d4_eb2d);
    x ^= x >> 15;
    x = x.wrapping_mul(0x85eb_ca6b);
    x ^= x >> 13;
    (x & 0xFFFF) as f32 / 65535.0
}

fn physical_col_x(col: usize, row: usize) -> f32 {
    match row {
        // Row 0: Esc, F1..F4, F5..F8, F9..F12, Del, Knob
        0 => match col {
            0 => 0.00,
            1..=4 => 0.50 + col as f32,
            5..=8 => 0.75 + col as f32,
            9..=12 => 1.00 + col as f32,
            13 => 14.25,
            _ => 15.50,
        },
        // Row 1: `, 1..=, Backspace, Home
        1 => match col {
            0..=12 => col as f32,
            13 => 13.50,
            _ => 15.50,
        },
        // Row 2: Tab, Q..], \, PgUp
        2 => match col {
            0 => 0.25,
            1..=12 => 0.50 + col as f32,
            13 => 13.75,
            _ => 15.50,
        },
        // Row 3: Caps, A..', Enter, PgDn
        3 => match col {
            0 => 0.35,
            1..=11 => 0.75 + col as f32,
            12 | 13 => 13.40,
            _ => 15.50,
        },
        // Row 4: LShift, Z../, RShift, Up, End
        4 => match col {
            0 => 0.60,
            1..=10 => 1.25 + col as f32,
            11 | 12 => 12.90,
            13 => 14.25,
            _ => 15.50,
        },
        // Row 5: Ctrl, Win, Alt, Space, Alt, Fn, Ctrl, Left, Down, Right
        _ => match col {
            0 => 0.10,
            1 => 1.35,
            2 => 2.60,
            3..=8 => 6.25,
            9 => 10.25,
            10 => 11.50,
            11 => 12.75,
            12 | 13 => 13.75,
            14 => 14.75,
            _ => 15.75,
        },
    }
}

fn render_animation_frame_ex(
    anim_id: u8,
    color_mode: u8,
    direction: u8,
    t: f32,
    speed: u8,
    brightness: u8,
    c1: [u8; 3],
    c2: [u8; 3],
) -> [[u8; 3]; MAX_KEYS] {
    let mut frame = [[0u8; 3]; MAX_KEYS];
    let spd = (speed.clamp(1, 10) as f32) * 0.25;
    let bri = (brightness.clamp(0, 100) as f32) / 100.0;

    for (idx, cell) in frame.iter_mut().take(ACTIVE_KEY_COUNT).enumerate() {
        let col_idx = (idx / 6).min(15);
        let row_idx = idx % 6;
        let col = physical_col_x(col_idx, row_idx);
        let row = row_idx as f32;
        let pos_x = (col / 15.5).clamp(0.0, 1.0);
        let pos_y = (row / 5.0).clamp(0.0, 1.0);
        let axis_pos = match direction {
            1 => 1.0 - pos_x, // Phải -> Trái
            2 => pos_y,       // Trên -> Dưới
            3 => 1.0 - pos_y, // Dưới -> Trên
            _ => pos_x,       // Trái -> Phải
        };

        *cell = match anim_id {
            // 1: Wave (4 directions)
            1 => {
                if color_mode == 0 {
                    let wave = 0.2 + 0.8 * (0.5 + 0.5 * ((axis_pos * 6.5) - t * spd * 3.0).sin());
                    sample_color_mode(0, axis_pos, t * spd, bri * wave, c1, c2)
                } else if color_mode == 1 {
                    let wave = 0.5 + 0.5 * ((axis_pos * 5.0) - t * spd * 2.5).sin();
                    sample_color_mode(1, wave, t * spd, bri, c1, c2)
                } else {
                    let hue = axis_pos - t * spd * 0.4;
                    hsv_to_rgb(hue, 1.0, bri)
                }
            }
            // 2: Breathing
            2 => {
                let pulse = 0.5 - 0.5 * (t * spd * 2.0).cos();
                let scale = bri * (0.08 + 0.92 * pulse);
                let p = if color_mode == 2 {
                    (axis_pos + t * spd * 0.15).rem_euclid(1.0)
                } else {
                    axis_pos
                };
                sample_color_mode(color_mode, p, t * spd, scale, c1, c2)
            }
            // 3: Spectrum Cycle
            3 => {
                if color_mode == 1 {
                    let blend = 0.5 + 0.5 * (t * spd * 1.4).sin();
                    sample_color_mode(1, blend, t * spd, bri, c1, c2)
                } else {
                    let hue = t * spd * 0.2;
                    hsv_to_rgb(hue, 1.0, bri)
                }
            }
            // 4: Diagonal Neon Wave
            4 => {
                let diag = ((axis_pos * 0.7 + pos_y * 0.3)).clamp(0.0, 1.0);
                if color_mode == 0 {
                    let wave = 0.2 + 0.8 * (0.5 + 0.5 * ((diag * 6.0) - t * spd * 3.0).sin());
                    sample_color_mode(0, diag, t * spd, bri * wave, c1, c2)
                } else if color_mode == 1 {
                    let wave = 0.5 + 0.5 * ((diag * 4.5) - t * spd * 2.6).sin();
                    sample_color_mode(1, wave, t * spd, bri, c1, c2)
                } else {
                    let hue = diag - t * spd * 0.45;
                    hsv_to_rgb(hue, 0.95, bri)
                }
            }
            // 5: Center Pulse
            5 => {
                let dist = match direction {
                    2 | 3 => ((row - 2.5).abs()) / 2.5,
                    _ => ((col - 7.5).abs()) / 7.5,
                };
                let phase = if direction == 1 || direction == 3 {
                    (dist * 4.0) + t * spd * 3.0
                } else {
                    (dist * 4.0) - t * spd * 3.0
                };
                let wave = 0.5 + 0.5 * phase.cos();
                let scale = bri * (0.15 + 0.85 * wave);
                sample_color_mode(color_mode, dist, t * spd, scale, c1, c2)
            }
            // 6: Twinkle / Starlight
            6 => {
                let phase = pseudo_hash(idx as u32 + 11) * 6.283;
                let freq = 1.2 + pseudo_hash(idx as u32 + 97) * 2.5;
                let tw = (0.5 + 0.5 * (t * spd * freq + phase).sin()).powf(3.0);
                let p = if color_mode == 2 {
                    pseudo_hash(idx as u32 + 211)
                } else {
                    axis_pos
                };
                sample_color_mode(color_mode, p, t * spd, bri * (0.05 + 0.95 * tw), c1, c2)
            }
            // 7: Raindrops / Matrix
            7 => {
                let col_seed = pseudo_hash((idx / 6) as u32 + 31);
                let drop_spd = 2.5 + col_seed * 2.2;
                let head = (t * spd * drop_spd + col_seed * 12.0) % 8.0;
                let mut dist = head - row;
                if dist < 0.0 {
                    dist += 8.0;
                }
                let trail = if dist < 3.5 {
                    (1.0 - dist / 3.5).powf(1.5)
                } else {
                    0.04
                };
                sample_color_mode(color_mode, pos_y, t * spd, bri * trail, c1, c2)
            }
            // 8: Scanner / Radar Sweep
            8 => {
                let head = (t * spd * 4.0) % 16.0;
                let pos = axis_pos * 15.0;
                let mut dist = head - pos;
                if dist < 0.0 {
                    dist += 16.0;
                }
                let trail = if dist < 1.0 {
                    1.0
                } else if dist < 6.0 {
                    (1.0 - dist / 6.0).powf(1.6)
                } else {
                    0.05
                };
                sample_color_mode(color_mode, axis_pos, t * spd, bri * trail, c1, c2)
            }
            // 9: Fire / Ember
            9 => {
                let n = pseudo_hash((idx as u32).wrapping_add((t * spd * 9.0) as u32 * 37));
                let height_falloff = (pos_y * 0.75 + 0.25).clamp(0.0, 1.0);
                let heat = (height_falloff * (0.55 + 0.45 * n)).clamp(0.0, 1.0);
                if color_mode == 2 {
                    // Classic flame hue: deep red -> orange -> yellow
                    hsv_to_rgb(heat * 0.11, 1.0, bri * heat)
                } else {
                    sample_color_mode(color_mode, heat, t * spd, bri * heat, c1, c2)
                }
            }
            // 10: Aurora Borealis
            10 => {
                let w1 = (col * 0.35 + t * spd * 1.3).sin();
                let w2 = (row * 0.7 - t * spd * 1.1).cos();
                let blend = (0.5 + 0.25 * (w1 + w2)).clamp(0.0, 1.0);
                if color_mode == 2 {
                    hsv_to_rgb(0.32 + blend * 0.45, 0.9, bri * (0.4 + 0.6 * blend))
                } else {
                    sample_color_mode(color_mode, blend, t * spd, bri * (0.35 + 0.65 * blend), c1, c2)
                }
            }
            // 11: Police / Strobe
            11 => {
                let left = col < 8.0;
                let phase = (t * spd * 4.5) % 2.0;
                let active_left = phase < 1.0;
                let sub_flash = ((phase % 1.0) * 4.0) as i32 % 2 == 0;
                if (left == active_left) && sub_flash {
                    if left {
                        [(255.0 * bri) as u8, 0, (20.0 * bri) as u8]
                    } else {
                        [0, (90.0 * bri) as u8, (255.0 * bri) as u8]
                    }
                } else {
                    [0, 0, 0]
                }
            }
            // 17: Cyber Matrix (neon digital rain with bright white-cyan heads)
            17 => {
                let col_seed = pseudo_hash((idx / 6) as u32 + 73);
                let drop_spd = 3.0 + col_seed * 2.8;
                let head = (t * spd * drop_spd + col_seed * 15.0) % 9.0;
                let mut dist = head - row;
                if dist < 0.0 {
                    dist += 9.0;
                }
                if dist < 0.75 {
                    let head_col = if color_mode == 2 { [210, 255, 240] } else { [240, 255, 255] };
                    [(head_col[0] as f32 * bri) as u8, (head_col[1] as f32 * bri) as u8, (head_col[2] as f32 * bri) as u8]
                } else if dist < 4.2 {
                    let trail = (1.0 - dist / 4.2).powf(1.8);
                    let base = if color_mode == 2 { [0, 255, 130] } else { c1 };
                    [(base[0] as f32 * bri * trail) as u8, (base[1] as f32 * bri * trail) as u8, (base[2] as f32 * bri * trail) as u8]
                } else {
                    [0, 0, 0]
                }
            }
            // 18: Heartbeat / ECG (double lub-dub pulse)
            18 => {
                let cycle = (t * spd * 0.95).fract();
                let lub = (-((cycle - 0.18) * 18.0).powi(2)).exp();
                let dub = (-((cycle - 0.34) * 22.0).powi(2)).exp() * 0.75;
                let beat = (lub + dub).clamp(0.0, 1.0);
                let sweep = (-(((pos_x - cycle * 1.4).abs()) * 6.0).powi(2)).exp();
                let level = (0.06 + 0.94 * (beat * 0.75 + sweep * 0.55)).clamp(0.0, 1.0);
                sample_color_mode(color_mode, pos_x, t * spd, bri * level, c1, c2)
            }
            // 19: Ocean Tide (swelling dual-sine wave with bright crest)
            19 => {
                let w1 = (axis_pos * 5.0 - t * spd * 2.2).sin();
                let w2 = (axis_pos * 2.8 + pos_y * 1.6 - t * spd * 1.3).cos();
                let tide = (0.5 + 0.25 * (w1 + w2)).clamp(0.0, 1.0);
                let level = 0.15 + 0.85 * tide.powf(1.5);
                let base = if color_mode == 2 {
                    lerp_rgb([0, 90, 210], [180, 245, 255], tide)
                } else {
                    sample_color_mode(color_mode, tide, t * spd, 1.0, c1, c2)
                };
                [(base[0] as f32 * bri * level) as u8, (base[1] as f32 * bri * level) as u8, (base[2] as f32 * bri * level) as u8]
            }
            // 20: Plasma Nebula (organic 2D interference)
            20 => {
                let v1 = (col * 0.45 + t * spd * 1.4).sin();
                let v2 = (row * 0.75 - t * spd * 1.1).sin();
                let v3 = ((col * 0.35 + row * 0.55) + t * spd * 0.9).sin();
                let p = ((v1 + v2 + v3) / 3.0 * 0.5 + 0.5).clamp(0.0, 1.0);
                sample_color_mode(color_mode, p, t * spd * 0.6, bri * (0.35 + 0.65 * p), c1, c2)
            }
            // 21: Lightning Storm (moody sky + random bolt flashes)
            21 => {
                let bucket = (t * spd * 5.5) as u32;
                let bolt_col = (pseudo_hash(bucket * 19 + 7) * 16.0) as usize;
                let flash_gate = pseudo_hash(bucket * 43 + 13);
                let is_bolt = flash_gate > 0.72 && ((idx / 6) as i32 - bolt_col as i32).abs() <= 1;
                if is_bolt {
                    let core = if (idx / 6) == bolt_col { 1.0 } else { 0.45 };
                    let col_bolt = if color_mode == 0 { c1 } else { [210, 235, 255] };
                    [(col_bolt[0] as f32 * bri * core) as u8, (col_bolt[1] as f32 * bri * core) as u8, (col_bolt[2] as f32 * bri * core) as u8]
                } else {
                    sample_color_mode(color_mode, pos_x, t * spd * 0.2, bri * 0.08, c1, c2)
                }
            }
            // 22: Candy Carousel (rotating pinwheel around keyboard center)
            22 => {
                let dx = col - 7.75;
                let dy = (row - 2.5) * 1.6;
                let angle = dy.atan2(dx) / (2.0 * std::f32::consts::PI) + 0.5;
                let dir_sign = if direction == 1 || direction == 3 { -1.0 } else { 1.0 };
                let spin = (angle + dir_sign * t * spd * 0.45).rem_euclid(1.0);
                sample_color_mode(color_mode, spin, t * spd, bri, c1, c2)
            }
            // 23: Meteor Shower (diagonal shooting streaks)
            23 => {
                let lane = ((col + row * 1.4) * 0.65).floor() as u32;
                let seed = pseudo_hash(lane + 91);
                let head = (t * spd * (5.0 + seed * 3.0) + seed * 20.0) % 22.0;
                let pos = (15.5 - col) + row * 1.3;
                let mut dist = head - pos;
                if dist < 0.0 {
                    dist += 22.0;
                }
                let trail = if dist < 4.5 { (1.0 - dist / 4.5).powf(1.8) } else { 0.03 };
                sample_color_mode(color_mode, (1.0 - dist / 4.5).clamp(0.0, 1.0), t * spd, bri * trail, c1, c2)
            }
            // 24: Candlelight (warm organic flicker)
            24 => {
                let n = pseudo_hash((idx as u32).wrapping_add((t * spd * 6.0) as u32 * 53));
                let breath = 0.72 + 0.28 * (t * spd * 2.1 + pseudo_hash(idx as u32) * 6.28).sin();
                let level = (breath * (0.65 + 0.35 * n)).clamp(0.0, 1.0);
                let warm = if color_mode == 2 { [255, 145, 45] } else { c1 };
                [(warm[0] as f32 * bri * level) as u8, (warm[1] as f32 * bri * level) as u8, (warm[2] as f32 * bri * level) as u8]
            }
            // 25: DNA Helix (two intertwining sine strands)
            _ => {
                let s1_y = 2.5 + 2.2 * (col * 0.55 - t * spd * 2.4).sin();
                let s2_y = 2.5 - 2.2 * (col * 0.55 - t * spd * 2.4).sin();
                let d1 = (-(row - s1_y).powi(2) * 1.4).exp();
                let d2 = (-(row - s2_y).powi(2) * 1.4).exp();
                let p1 = if color_mode == 2 { hsv_to_rgb(col / 15.5 + t * 0.2, 1.0, 1.0) } else { c1 };
                let p2 = if color_mode == 2 { hsv_to_rgb(col / 15.5 + t * 0.2 + 0.5, 1.0, 1.0) } else { c2 };
                let r = ((p1[0] as f32 * d1 + p2[0] as f32 * d2).min(255.0) * bri) as u8;
                let g = ((p1[1] as f32 * d1 + p2[1] as f32 * d2).min(255.0) * bri) as u8;
                let b = ((p1[2] as f32 * d1 + p2[2] as f32 * d2).min(255.0) * bri) as u8;
                [r.max((c1[0] as f32 * bri * 0.04) as u8), g.max((c1[1] as f32 * bri * 0.04) as u8), b.max((c1[2] as f32 * bri * 0.04) as u8)]
            }
        };
    }
    frame
}

fn lerp_rgb(c1: [u8; 3], c2: [u8; 3], t: f32) -> [u8; 3] {
    let t = t.clamp(0.0, 1.0);
    [
        (c1[0] as f32 + (c2[0] as f32 - c1[0] as f32) * t) as u8,
        (c1[1] as f32 + (c2[1] as f32 - c1[1] as f32) * t) as u8,
        (c1[2] as f32 + (c2[2] as f32 - c1[2] as f32) * t) as u8,
    ]
}

fn render_audio_gradient_frame(
    style: u8,
    grad_dir: u8,
    color_mode: u8,
    t: f32,
    audio_level: f32,
    bands: &[f32; 16],
    brightness: u8,
    c1: [u8; 3],
    c2: [u8; 3],
) -> [[u8; 3]; MAX_KEYS] {
    let mut frame = [[0u8; 3]; MAX_KEYS];
    let bri = (brightness.clamp(0, 100) as f32) / 100.0;
    let level = audio_level.clamp(0.0, 1.0);

    for (idx, cell) in frame.iter_mut().take(ACTIVE_KEY_COUNT).enumerate() {
        let col_idx = (idx / 6).min(15);
        let row_idx = idx % 6;
        let col = physical_col_x(col_idx, row_idx);
        let row_from_bottom = (5 - row_idx) as f32;

        let grad_t = match grad_dir {
            // 1: Dưới -> Trên
            1 => (row_from_bottom / 5.0).clamp(0.0, 1.0),
            // 2: Từ giữa tỏa ra
            2 => ((col - 7.75).abs() / 7.75).clamp(0.0, 1.0),
            // 3: Chéo (Trái dưới -> Phải trên)
            3 => (((col / 15.5) + (row_from_bottom / 5.0)) * 0.5).clamp(0.0, 1.0),
            // 0: Trái -> Phải
            _ => (col / 15.5).clamp(0.0, 1.0),
        };
        let grad_col = match color_mode {
            1 => lerp_rgb(c1, c2, grad_t),
            2 => hsv_to_rgb(grad_t + t * 0.15, 1.0, 1.0),
            _ => c1,
        };

        if style == 4 {
            // 4: 16-Band Spectrum Equalizer — use aligned matrix column so bars are strictly connected bottom-to-top
            let bar_col = if row_idx == 0 && (9..=13).contains(&col_idx) {
                col_idx + 1
            } else {
                col_idx
            };
            let bar_h = bands[bar_col] * 6.0;
            let fill = (bar_h - row_from_bottom).clamp(0.0, 1.0);
            let smooth_fill = fill * fill * (3.0 - 2.0 * fill);
            let tip_mix = if fill > 0.05 && fill < 0.95 { 0.40 * smooth_fill } else { 0.0 };
            let base_col = lerp_rgb(grad_col, [255, 255, 255], tip_mix);
            let scale = bri * smooth_fill;
            *cell = [
                (base_col[0] as f32 * scale) as u8,
                (base_col[1] as f32 * scale) as u8,
                (base_col[2] as f32 * scale) as u8,
            ];
            continue;
        }

        let active_gate = (level * 12.0).clamp(0.0, 1.0);
        let scale = match style {
            // 1: Gradient VU Meter (left -> right) with smooth soft-knee edge
            1 => {
                let pos = level * 15.5;
                let edge = ((pos - col + 1.2) / 1.6).clamp(0.0, 1.0);
                let soft = edge * edge * (3.0 - 2.0 * edge);
                bri * soft * (0.35 + 0.65 * level) * active_gate
            }
            // 2: Gradient Center Pulse with smooth radial feather
            2 => {
                let dist_cols = (col - 7.5).abs();
                let pos = level * 8.0;
                let edge = ((pos - dist_cols + 1.2) / 1.6).clamp(0.0, 1.0);
                let soft = edge * edge * (3.0 - 2.0 * edge);
                bri * soft * (0.35 + 0.65 * level) * active_gate
            }
            // 3: Gradient Beat Wave
            _ => {
                let wave = 0.5 + 0.5 * ((col * 0.45) - t * 2.4).sin();
                let shift_col = lerp_rgb(c1, c2, wave);
                let pulse = bri * level;
                *cell = [
                    (shift_col[0] as f32 * pulse) as u8,
                    (shift_col[1] as f32 * pulse) as u8,
                    (shift_col[2] as f32 * pulse) as u8,
                ];
                continue;
            }
        };

        *cell = [
            (grad_col[0] as f32 * scale) as u8,
            (grad_col[1] as f32 * scale) as u8,
            (grad_col[2] as f32 * scale) as u8,
        ];
    }
    frame
}

struct AudioAnalyzer {
    low_pass: f32,
    mid_pass_lp: f32,
    sum_sq_full: f32,
    sum_sq_bass: f32,
    sum_sq_vocal: f32,
    sum_sq_treble: f32,
    chunk_count: usize,
    envelope: f32,
    ring: Vec<f32>,
    hann: Vec<f32>,
    ring_pos: usize,
    bands: [f32; 16],
    coeffs: [f32; 16],
    band_gains: [f32; 16],
}

impl AudioAnalyzer {
    fn new(sample_rate: f32, sensitivity: u8) -> Self {
        AUDIO_SENS.store(sensitivity as u32, Ordering::Relaxed);
        const RING_LEN: usize = 1024;
        let mut coeffs = [0.0f32; 16];
        let mut band_gains = [1.0f32; 16];
        let min_f = 75.0f32;
        let max_f = 6000.0f32;
        for b in 0..16 {
            let freq = min_f * (max_f / min_f).powf(b as f32 / 15.0);
            let omega = 2.0 * std::f32::consts::PI * freq / sample_rate.max(8000.0);
            coeffs[b] = 2.0 * omega.cos();
            // Compensate 1/f music spectrum slope so mids & highs on center/right match bass on left
            band_gains[b] = (freq / 120.0).powf(0.58).max(0.75);
        }
        let mut hann = Vec::with_capacity(RING_LEN);
        for i in 0..RING_LEN {
            let w = 0.5 - 0.5 * (2.0 * std::f32::consts::PI * (i as f32) / ((RING_LEN - 1) as f32)).cos();
            hann.push(w);
        }
        Self {
            low_pass: 0.0,
            mid_pass_lp: 0.0,
            sum_sq_full: 0.0,
            sum_sq_bass: 0.0,
            sum_sq_vocal: 0.0,
            sum_sq_treble: 0.0,
            chunk_count: 0,
            envelope: 0.0,
            ring: vec![0.0f32; RING_LEN],
            hann,
            ring_pos: 0,
            bands: [0.0f32; 16],
            coeffs,
            band_gains,
        }
    }

    fn process_sample(&mut self, s: f32) {
        self.low_pass = self.low_pass * 0.94 + s * 0.06;       // ~<250Hz bass
        self.mid_pass_lp = self.mid_pass_lp * 0.68 + s * 0.32; // ~<2.5kHz
        let bass = self.low_pass;
        let vocal = self.mid_pass_lp - self.low_pass;
        let treble = s - self.mid_pass_lp;
        let full = bass * 1.2 + s * 0.85;

        self.sum_sq_full += full * full;
        self.sum_sq_bass += bass * bass;
        self.sum_sq_vocal += vocal * vocal;
        self.sum_sq_treble += treble * treble;
        self.chunk_count += 1;

        self.ring[self.ring_pos] = s;
        self.ring_pos = (self.ring_pos + 1) % self.ring.len();
    }

    fn finish_chunk(&mut self) {
        let count = self.chunk_count.max(1) as f32;
        let focus = AUDIO_FOCUS.load(Ordering::Relaxed);
        let rms = match focus {
            1 => (self.sum_sq_bass / count).sqrt() * 2.1,   // Bass / Drum
            2 => (self.sum_sq_vocal / count).sqrt() * 2.7,  // Vocal / Mid
            3 => (self.sum_sq_treble / count).sqrt() * 3.4, // Treble / Hi-hat
            _ => (self.sum_sq_full / count).sqrt(),         // Balanced Full
        };
        self.sum_sq_full = 0.0;
        self.sum_sq_bass = 0.0;
        self.sum_sq_vocal = 0.0;
        self.sum_sq_treble = 0.0;
        self.chunk_count = 0;

        // Noise gate + direct volume-sensitive scaling (no AGC flattening)
        if rms < 0.0015 {
            self.envelope = 0.0;
            set_audio_level(0.0);
            self.bands = [0.0f32; 16];
            set_spectrum_bands(&self.bands);
            return;
        }

        let live_sens = 0.50 + (AUDIO_SENS.load(Ordering::Relaxed).clamp(1, 10) as f32 / 10.0) * 2.10;
        self.envelope = (rms * 7.5 * live_sens).clamp(0.0, 1.0);
        set_audio_level(self.envelope);

        // 16-band Hann-windowed Goertzel spectrum with focus weighting
        let len = self.ring.len();
        let n = len as f32;
        for b in 0..16 {
            let coeff = self.coeffs[b];
            let mut q1 = 0.0f32;
            let mut q2 = 0.0f32;
            for i in 0..len {
                let x = self.ring[(self.ring_pos + i) % len] * self.hann[i];
                let q0 = coeff * q1 - q2 + x;
                q2 = q1;
                q1 = q0;
            }
            let mag2 = (q1 * q1 + q2 * q2 - q1 * q2 * coeff).max(0.0);
            let mag = mag2.sqrt() / (n * 0.25);
            let focus_mul = match focus {
                1 => if b <= 4 { 1.60 } else if b <= 6 { 0.85 } else { 0.22 },
                2 => if (5..=11).contains(&b) { 1.75 } else { 0.25 },
                3 => if b >= 11 { 1.85 } else if b >= 9 { 0.85 } else { 0.20 },
                _ => 1.0,
            };
            self.bands[b] = (mag * 9.5 * live_sens * self.band_gains[b] * focus_mul).clamp(0.0, 1.0);
        }
        set_spectrum_bands(&self.bands);
    }
}

fn spawn_wasapi_loopback(
    stop_flag: Arc<AtomicBool>,
    sensitivity: u8,
) -> Option<cpal::Stream> {
    let host = cpal::default_host();
    let device = host.default_output_device()?;
    let config = device.default_output_config().ok()?;
    let sample_rate = config.sample_rate().0 as f32;
    let channels = config.channels().max(1) as usize;
    let sample_format = config.sample_format();
    let stream_cfg: cpal::StreamConfig = config.into();

    let analyzer = Arc::new(Mutex::new(AudioAnalyzer::new(sample_rate, sensitivity)));
    let stop_clone = stop_flag.clone();

    let err_fn = |err| {
        let _ = err;
    };

    let stream = match sample_format {
        cpal::SampleFormat::F32 => {
            let an = analyzer.clone();
            device.build_input_stream(
                &stream_cfg,
                move |data: &[f32], _| {
                    if stop_clone.load(Ordering::Relaxed) {
                        return;
                    }
                    if let Ok(mut guard) = an.lock() {
                        for frame in data.chunks(channels) {
                            let mono = frame.iter().copied().sum::<f32>() / (frame.len() as f32);
                            guard.process_sample(mono);
                        }
                        guard.finish_chunk();
                    }
                },
                err_fn,
                None,
            )
        }
        cpal::SampleFormat::I16 => {
            let an = analyzer.clone();
            device.build_input_stream(
                &stream_cfg,
                move |data: &[i16], _| {
                    if stop_clone.load(Ordering::Relaxed) {
                        return;
                    }
                    if let Ok(mut guard) = an.lock() {
                        for frame in data.chunks(channels) {
                            let mono = frame.iter().map(|&s| s as f32 / 32768.0).sum::<f32>()
                                / (frame.len() as f32);
                            guard.process_sample(mono);
                        }
                        guard.finish_chunk();
                    }
                },
                err_fn,
                None,
            )
        }
        _ => return None,
    }
    .ok()?;

    if stream.play().is_ok() {
        Some(stream)
    } else {
        None
    }
}

// ---------------- Device Discovery ----------------

fn vendor_brand_name(vid: u16) -> Option<&'static str> {
    match vid {
        0x258A => Some("AULA / BY Tech"),
        0x0C45 => Some("AULA / Sonix"),
        0x3554 => Some("AULA / Compx / Xingmeng"),
        0x320F => Some("Leobog / Ajazz"),
        0x248A => Some("Royal Kludge"),
        0x3434 => Some("Keychron"),
        0x3151 => Some("Akko / MonsGeek"),
        0x1532 => Some("Razer"),
        0x046D => Some("Logitech"),
        0x1B1C => Some("Corsair"),
        0x1038 => Some("SteelSeries"),
        _ => None,
    }
}

fn probe_wired(api: &HidApi) -> Option<(HidDevice, String, HwProtocol)> {
    // 1. Auto-detect BY Tech / Sinowealth (VID 258A) via read-only 0x84 -> 5A A5
    for info in api.device_list() {
        if info.vendor_id() == WIRED_VID {
            if let Ok(dev) = info.open_device(api) {
                if wired_read_config(&dev).is_ok() {
                    let prod = info
                        .product_string()
                        .filter(|s| !s.trim().is_empty())
                        .unwrap_or("BY Tech Keyboard");
                    return Some((dev, format!("{prod} (Wired USB-C)"), HwProtocol::ByTech520));
                }
            }
        }
    }
    // 2. Sonix AULA S75 PRO (0C45:800A, UsagePage 0xFF13, 65-byte Feature Report)
    for info in api.device_list() {
        if info.vendor_id() == SONIX_S75PRO_VID
            && info.product_id() == SONIX_S75PRO_PID
            && info.usage_page() == SONIX_USAGE_PAGE
        {
            if let Ok(dev) = info.open_device(api) {
                let prod = info
                    .product_string()
                    .filter(|s| !s.trim().is_empty())
                    .unwrap_or("AULA S75 PRO");
                return Some((dev, format!("{prod} (Sonix USB-C)"), HwProtocol::Sonix65));
            }
        }
    }
    None
}

fn probe_dongle(api: &HidApi) -> Option<(HidDevice, String, HwProtocol)> {
    const DONGLE_PIDS: &[u16] = &[DONGLE_PID, 0xFA0A];
    for info in api.device_list() {
        if info.vendor_id() == DONGLE_VID
            && DONGLE_PIDS.contains(&info.product_id())
            && info.usage_page() == DONGLE_USAGE_PAGE
        {
            if let Ok(dev) = info.open_device(api) {
                let prod = info
                    .product_string()
                    .filter(|s| !s.trim().is_empty())
                    .unwrap_or("2.4GHz Wireless Keyboard");
                return Some((dev, format!("{prod} (2.4GHz Receiver)"), HwProtocol::Compx20));
            }
        }
    }
    None
}

fn probe_unsupported_keyboard(api: &HidApi) -> Option<String> {
    for info in api.device_list() {
        let vid = info.vendor_id();
        let pid = info.product_id();
        let prod_raw = info.product_string().unwrap_or("").trim();
        let lower = prod_raw.to_ascii_lowercase();
        if lower.contains("mouse") || lower.contains("tablet") || lower.contains("i2c") {
            continue;
        }
        // Skip internal laptop keyboard/ITE RGB controller
        if vid == 0x048D || vid == 0x04F3 || vid == 0x00FF {
            continue;
        }
        // AULA S75 PRO 2.4GHz Receiver (temporarily treated as unsupported / virtual preview only)
        if vid == SONIX_S75PRO_DONGLE_VID && pid == SONIX_S75PRO_DONGLE_PID && info.usage_page() == 0x01 && info.usage() == 0x06 {
            return Some("AULA S75 PRO (2.4GHz Receiver - 05AC:024F)".to_string());
        }
        // AULA Bluetooth
        if vid == 0x3554 && (pid == 0xFA07 || pid == 0xFA08) {
            let name = if prod_raw.is_empty() { "Bluetooth Keyboard" } else { prod_raw };
            return Some(format!("{name} (Bluetooth)"));
        }
        // Any other external HID keyboard (Usage Page 0x01 / Usage 0x06)
        if info.usage_page() == 0x01 && info.usage() == 0x06 {
            let brand = vendor_brand_name(vid);
            let label = if !prod_raw.is_empty() {
                if let Some(b) = brand {
                    format!("{b} - {prod_raw} ({vid:04X}:{pid:04X})")
                } else {
                    format!("{prod_raw} ({vid:04X}:{pid:04X})")
                }
            } else if let Some(b) = brand {
                format!("{b} ({vid:04X}:{pid:04X})")
            } else {
                format!("Keyboard ({vid:04X}:{pid:04X})")
            };
            return Some(label);
        }
    }
    None
}

// ---------------- C FFI Exports for C# WinForms ----------------

#[no_mangle]
pub extern "C" fn aula_init() -> i32 {
    if !CONFLICT_WATCHER_STARTED.swap(true, Ordering::SeqCst) {
        let initial = detect_vendor_app_process();
        if let Ok(mut name_guard) = VENDOR_CONFLICT_NAME.get_or_init(|| Mutex::new(String::new())).lock() {
            *name_guard = initial.clone().unwrap_or_default();
        }
        VENDOR_CONFLICT_FLAG.store(initial.is_some(), Ordering::Relaxed);
        thread::spawn(|| loop {
            let found = detect_vendor_app_process();
            if let Ok(mut name_guard) = VENDOR_CONFLICT_NAME.get_or_init(|| Mutex::new(String::new())).lock() {
                *name_guard = found.clone().unwrap_or_default();
            }
            VENDOR_CONFLICT_FLAG.store(found.is_some(), Ordering::Relaxed);
            thread::sleep(Duration::from_millis(2000));
        });
    }
    start_raw_input_listener();
    let mut st = state().lock().unwrap();
    match HidApi::new() {
        Ok(api) => {
            st.api = Some(api);
            st.last_error.clear();
            0
        }
        Err(e) => {
            st.set_error(format!("HidApi init error: {e}"));
            -1
        }
    }
}

fn restore_default_lighting_if_needed(st: &DeviceState) {
    if st.hw_protocol == HwProtocol::Sonix65 {
        if let Some(dev) = st.device.as_ref() {
            sonix_restore_default_lighting(dev);
        }
    }
}

fn apply_vendor_conflict_hint(st: &mut DeviceState) {
    if let Some(proc_name) = detect_vendor_app_process() {
        st.set_error(format!(
            "Xung đột: App hãng ({proc_name}) đang chạy! Hãy tắt hẳn app hãng (kể cả dưới khay hệ thống) để tránh xung đột LED."
        ));
    } else {
        st.last_error.clear();
    }
}

fn stop_on_vendor_conflict(mode: ConnectionMode) -> bool {
    if (mode != ConnectionMode::Wired && mode != ConnectionMode::Wireless24G)
        || !VENDOR_CONFLICT_FLAG.load(Ordering::Relaxed)
    {
        return false;
    }
    let proc_name = VENDOR_CONFLICT_NAME
        .get()
        .and_then(|m| m.lock().ok().map(|s| s.clone()))
        .filter(|s| !s.is_empty())
        .unwrap_or_else(|| "Vendor App".to_string());
    let mut guard = state().lock().unwrap();
    guard.set_error(format!(
        "Đã tự dừng do phát hiện app hãng ({proc_name}) đang chạy!"
    ));
    true
}

#[no_mangle]
pub extern "C" fn aula_shutdown() {
    stop_animation_sync();
    let mut st = state().lock().unwrap();
    restore_default_lighting_if_needed(&st);
    st.device = None;
    st.api = None;
    st.hw_protocol = HwProtocol::None;
    st.mode = ConnectionMode::Disconnected;
}

#[no_mangle]
pub extern "C" fn aula_connect() -> i32 {
    {
        let lock = LAST_CONNECT_TIME.get_or_init(|| Mutex::new(Instant::now() - Duration::from_secs(10)));
        if let Ok(mut last) = lock.lock() {
            if last.elapsed() < Duration::from_millis(300) {
                return state().lock().map(|s| s.mode as i32).unwrap_or(0);
            }
            *last = Instant::now();
        }
    }
    stop_animation_sync();
    let mut st = state().lock().unwrap();
    st.device = None;
    st.mode = ConnectionMode::Disconnected;
    st.device_name = "Chưa kết nối".to_string();

    if st.api.is_none() {
        match HidApi::new() {
            Ok(api) => st.api = Some(api),
            Err(e) => {
                st.set_error(format!("HidApi init error: {e}"));
                return -1;
            }
        }
    }

    let api = st.api.as_mut().unwrap();
    if let Err(e) = api.refresh_devices() {
        st.set_error(format!("HID refresh error: {e}"));
        return -1;
    }

    if let Some((dev, name, proto)) = probe_wired(api) {
        st.device = Some(dev);
        st.mode = ConnectionMode::Wired;
        st.hw_protocol = proto;
        st.device_name = name;
        apply_vendor_conflict_hint(&mut st);
        return ConnectionMode::Wired as i32;
    }

    if let Some((dev, name, proto)) = probe_dongle(api) {
        st.device = Some(dev);
        st.mode = ConnectionMode::Wireless24G;
        st.hw_protocol = proto;
        st.device_name = name;
        apply_vendor_conflict_hint(&mut st);
        return ConnectionMode::Wireless24G as i32;
    }

    if let Some(name) = probe_unsupported_keyboard(api) {
        st.device = None;
        st.mode = ConnectionMode::UnsupportedMock;
        st.device_name = format!("{name} [Chưa hỗ trợ - Giả lập]");
        st.set_error(format!(
            "Bàn phím \"{name}\" chưa được hỗ trợ điều khiển RGB. Chỉ chạy chế độ Giả lập (không nạp lệnh xuống phím)."
        ));
        return ConnectionMode::UnsupportedMock as i32;
    }

    st.set_error(
        "Chưa tìm thấy bàn phím hỗ trợ RGB (Wired 258A:010C hoặc 2.4GHz 3554:FA09). \
         Hãy tắt phần mềm driver của hãng nếu đang chạy nền.",
    );
    ConnectionMode::Disconnected as i32
}

#[no_mangle]
pub extern "C" fn aula_connect_virtual() -> i32 {
    stop_animation_sync();
    let mut st = state().lock().unwrap();
    st.device = None;
    st.mode = ConnectionMode::VirtualMock;
    st.device_name = "Giả lập".to_string();
    st.last_error.clear();
    ConnectionMode::VirtualMock as i32
}

#[no_mangle]
pub extern "C" fn aula_get_device_name(buf: *mut c_char, buf_len: i32) -> i32 {
    let st = state().lock().unwrap();
    copy_str_to_buf(&st.device_name, buf, buf_len)
}

#[no_mangle]
pub extern "C" fn aula_get_frame_buffer(out_ptr: *mut u8, key_count: i32) -> i32 {
    if out_ptr.is_null() || key_count <= 0 {
        return -1;
    }
    let count = (key_count as usize).min(MAX_KEYS);
    let st = state().lock().unwrap();
    unsafe {
        for i in 0..count {
            let c = st.virtual_frame[i];
            *out_ptr.add(i * 3) = c[0];
            *out_ptr.add(i * 3 + 1) = c[1];
            *out_ptr.add(i * 3 + 2) = c[2];
        }
    }
    count as i32
}

const VENDOR_APP_KEYWORDS: &[&str] = &[
    "aula",
    "devicedriver",
    "s75pro",
    "oemdrv",
    "bykeyboard",
    "bytech",
    "sinowealth",
    "epomaker",
    "xingmeng",
    "leobog",
    "ajazz",
    "monsgeek",
    "akko",
    "rkgaming",
    "rkkeyboard",
    "gamingkeyboard",
];

#[repr(C)]
struct ProcessEntry32W {
    dw_size: u32,
    cnt_usage: u32,
    th32_process_id: u32,
    th32_default_heap_id: usize,
    th32_module_id: u32,
    cnt_threads: u32,
    th32_parent_process_id: u32,
    pc_pri_class_base: i32,
    dw_flags: u32,
    sz_exe_file: [u16; 260],
}

extern "system" {
    fn CreateToolhelp32Snapshot(dw_flags: u32, th32_process_id: u32) -> isize;
    fn Process32FirstW(h_snapshot: isize, lppe: *mut ProcessEntry32W) -> i32;
    fn Process32NextW(h_snapshot: isize, lppe: *mut ProcessEntry32W) -> i32;
    fn CloseHandle(h_object: isize) -> i32;
}

fn detect_vendor_app_process() -> Option<String> {
    const TH32CS_SNAPPROCESS: u32 = 0x00000002;
    const INVALID_HANDLE_VALUE: isize = -1;

    let snap = unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) };
    if snap == INVALID_HANDLE_VALUE || snap == 0 {
        return None;
    }

    let mut entry = ProcessEntry32W {
        dw_size: std::mem::size_of::<ProcessEntry32W>() as u32,
        cnt_usage: 0,
        th32_process_id: 0,
        th32_default_heap_id: 0,
        th32_module_id: 0,
        cnt_threads: 0,
        th32_parent_process_id: 0,
        pc_pri_class_base: 0,
        dw_flags: 0,
        sz_exe_file: [0u16; 260],
    };

    let mut found = None;
    let mut ok = unsafe { Process32FirstW(snap, &mut entry) };
    while ok != 0 {
        let len = entry.sz_exe_file.iter().position(|&c| c == 0).unwrap_or(260);
        let name = String::from_utf16_lossy(&entry.sz_exe_file[..len]);
        let lower = name.to_ascii_lowercase();
        if !lower.contains("kahoii") && VENDOR_APP_KEYWORDS.iter().any(|kw| lower.contains(kw)) {
            found = Some(name);
            break;
        }
        ok = unsafe { Process32NextW(snap, &mut entry) };
    }

    unsafe {
        CloseHandle(snap);
    }
    found
}

fn ensure_rgb_ready() -> Result<ConnectionMode, i32> {
    {
        let lock = LAST_RGB_CMD_TIME.get_or_init(|| Mutex::new(Instant::now() - Duration::from_secs(10)));
        if let Ok(mut last) = lock.lock() {
            let elapsed = last.elapsed();
            if elapsed < Duration::from_millis(45) {
                thread::sleep(Duration::from_millis(45) - elapsed);
            }
            *last = Instant::now();
        }
    }
    stop_animation_sync();
    let mut st = state().lock().unwrap();
    let mode = st.mode;
    if mode == ConnectionMode::Disconnected
        || (mode != ConnectionMode::VirtualMock
            && mode != ConnectionMode::UnsupportedMock
            && st.device.is_none())
    {
        st.set_error("Chưa kết nối bàn phím.");
        return Err(-1);
    }
    if mode == ConnectionMode::Wired || mode == ConnectionMode::Wireless24G {
        if let Some(proc_name) = detect_vendor_app_process() {
            st.set_error(format!(
                "Xung đột: App hãng ({proc_name}) đang chạy! Hãy tắt hẳn app hãng (kể cả dưới khay hệ thống) để tránh xung đột LED."
            ));
            return Err(-2);
        }
    }
    st.last_error.clear();
    Ok(mode)
}

fn send_hw_frame_or_disconnect(
    guard: &mut DeviceState,
    mode: ConnectionMode,
    frame: &[[u8; 3]; MAX_KEYS],
    consecutive_errors: &mut u8,
) -> bool {
    if mode == ConnectionMode::VirtualMock || mode == ConnectionMode::UnsupportedMock {
        return true;
    }
    let Some(dev) = guard.device.as_ref() else {
        return false;
    };
    let res = match guard.hw_protocol {
        HwProtocol::ByTech520 => wired_send_live_frame(dev, frame),
        HwProtocol::Compx20 => dongle_send_per_key(dev, frame),
        HwProtocol::Sonix65 => sonix_send_live_frame(dev, frame),
        HwProtocol::None => Ok(()),
    };
    match res {
        Ok(()) => {
            *consecutive_errors = 0;
            true
        }
        Err(_) => {
            *consecutive_errors = consecutive_errors.saturating_add(1);
            if *consecutive_errors >= 5 {
                guard.device = None;
                guard.mode = ConnectionMode::Disconnected;
                guard.device_name = "Chưa kết nối".to_string();
                guard.set_error("Mất kết nối HID (dây chập chờn) — đang tự kết nối lại...");
                false
            } else {
                true
            }
        }
    }
}

fn spawn_frame_worker<F>(mode: ConnectionMode, render_fn: F)
where
    F: FnMut(f32, f32) -> [[u8; 3]; MAX_KEYS] + Send + 'static,
{
    spawn_frame_worker_with_init(mode, move |_| render_fn);
}

fn spawn_frame_worker_with_init<I, F>(mode: ConnectionMode, init_fn: I)
where
    I: FnOnce(Arc<AtomicBool>) -> F + Send + 'static,
    F: FnMut(f32, f32) -> [[u8; 3]; MAX_KEYS],
{
    let stop_flag = Arc::new(AtomicBool::new(false));
    let thread_stop = stop_flag.clone();

    let handle = thread::spawn(move || {
        let mut render_fn = init_fn(thread_stop.clone());
        let start = Instant::now();
        let interval = Duration::from_millis(VIRTUAL_FRAME_INTERVAL_MS);
        let hw_proto = state().lock().map(|s| s.hw_protocol).unwrap_or(HwProtocol::None);
        let hw_min_gap = match hw_proto {
            HwProtocol::ByTech520 => Duration::from_millis(WIRED_MIN_HW_GAP_MS),
            HwProtocol::Sonix65 => Duration::from_millis(50),
            HwProtocol::Compx20 => Duration::from_millis(DONGLE_MIN_HW_GAP_MS),
            HwProtocol::None => Duration::ZERO,
        };
        let mut last_hw_write = Instant::now() - hw_min_gap;
        let mut last_tick = Instant::now();
        let mut consecutive_hw_errors: u8 = 0;

        while !thread_stop.load(Ordering::SeqCst) {
            if stop_on_vendor_conflict(mode) {
                break;
            }
            let tick_start = Instant::now();
            let dt = last_tick.elapsed().as_secs_f32().min(0.1);
            last_tick = tick_start;
            let t = start.elapsed().as_secs_f32();
            let frame = render_fn(t, dt);

            {
                let mut guard = state().lock().unwrap();
                guard.virtual_frame = frame;
                if mode == ConnectionMode::VirtualMock || mode == ConnectionMode::UnsupportedMock {
                } else if guard.device.is_none() {
                    break;
                } else if last_hw_write.elapsed() >= hw_min_gap {
                    let ok = send_hw_frame_or_disconnect(&mut guard, mode, &frame, &mut consecutive_hw_errors);
                    last_hw_write = Instant::now();
                    if !ok {
                        break;
                    }
                }
            }

            let elapsed = tick_start.elapsed();
            if elapsed < interval {
                thread::sleep(interval - elapsed);
            }
        }
        set_audio_level(0.0);
        set_spectrum_bands(&[0.0f32; 16]);
    });

    let mut anim = anim_state().lock().unwrap();
    anim.stop_flag = stop_flag;
    anim.thread = Some(handle);
}

#[no_mangle]
pub extern "C" fn aula_disconnect() {
    stop_animation_sync();
    let mut st = state().lock().unwrap();
    restore_default_lighting_if_needed(&st);
    st.device = None;
    st.hw_protocol = HwProtocol::None;
    st.mode = ConnectionMode::Disconnected;
    st.device_name = "Chưa kết nối".to_string();
}

#[no_mangle]
pub extern "C" fn aula_get_connection_mode() -> i32 {
    let st = state().lock().unwrap();
    st.mode as i32
}

#[no_mangle]
pub extern "C" fn aula_get_last_error(buf: *mut c_char, buf_len: i32) -> i32 {
    let st = state().lock().unwrap();
    copy_str_to_buf(&st.last_error, buf, buf_len)
}

#[no_mangle]
pub extern "C" fn aula_check_vendor_conflict(buf: *mut c_char, buf_len: i32) -> i32 {
    if let Some(proc_name) = detect_vendor_app_process() {
        copy_str_to_buf(&proc_name, buf, buf_len);
        1
    } else {
        copy_str_to_buf("", buf, buf_len);
        0
    }
}

#[no_mangle]
pub extern "C" fn aula_list_hid_devices(buf: *mut c_char, buf_len: i32) -> i32 {
    let mut st = state().lock().unwrap();
    if st.api.is_none() {
        if let Ok(api) = HidApi::new() {
            st.api = Some(api);
        }
    }
    let Some(api) = st.api.as_mut() else {
        return copy_str_to_buf("HidApi unavailable", buf, buf_len);
    };
    let _ = api.refresh_devices();

    let mut lines = Vec::new();
    for d in api.device_list() {
        let name = d.product_string().unwrap_or("Unknown");
        lines.push(format!(
            "VID={:04X} PID={:04X} UsagePage={:04X} Usage={:04X} IF={} | {}",
            d.vendor_id(),
            d.product_id(),
            d.usage_page(),
            d.usage(),
            d.interface_number(),
            name
        ));
    }
    let out = lines.join("\r\n");
    copy_str_to_buf(&out, buf, buf_len)
}

fn start_volatile_static_loop(mode: ConnectionMode, rgb: [[u8; 3]; MAX_KEYS]) {
    let stop_flag = Arc::new(AtomicBool::new(false));
    let thread_stop = stop_flag.clone();

    let handle = thread::spawn(move || {
        // Refresh gently every 500ms in RAM so the board holds the color without touching flash
        let refresh_interval = Duration::from_millis(500);
        let mut consecutive_hw_errors: u8 = 0;
        while !thread_stop.load(Ordering::SeqCst) {
            if stop_on_vendor_conflict(mode) {
                break;
            }
            {
                let mut guard = state().lock().unwrap();
                guard.virtual_frame = rgb;
                if !send_hw_frame_or_disconnect(&mut guard, mode, &rgb, &mut consecutive_hw_errors) {
                    break;
                }
            }
            let slept = Instant::now();
            while slept.elapsed() < refresh_interval {
                if thread_stop.load(Ordering::SeqCst) {
                    break;
                }
                thread::sleep(Duration::from_millis(50));
            }
        }
    });

    let mut anim = anim_state().lock().unwrap();
    anim.stop_flag = stop_flag;
    anim.thread = Some(handle);
}

fn send_static_frame(rgb: [[u8; 3]; MAX_KEYS]) -> i32 {
    let mode = match ensure_rgb_ready() {
        Ok(m) => m,
        Err(e) => return e,
    };
    {
        let mut st = state().lock().unwrap();
        st.virtual_frame = rgb;

        let res = match st.hw_protocol {
            HwProtocol::ByTech520 => match st.device.as_ref() {
                Some(dev) => wired_send_live_frame(dev, &rgb),
                None => Err("Chưa kết nối bàn phím.".to_string()),
            },
            HwProtocol::Compx20 => match st.device.as_ref() {
                Some(dev) => dongle_send_per_key(dev, &rgb),
                None => Err("Chưa kết nối bàn phím.".to_string()),
            },
            HwProtocol::Sonix65 => match st.device.as_ref() {
                Some(dev) => sonix_send_live_frame(dev, &rgb),
                None => Err("Chưa kết nối bàn phím.".to_string()),
            },
            HwProtocol::None => match mode {
                ConnectionMode::VirtualMock | ConnectionMode::UnsupportedMock => Ok(()),
                _ => Err("Chưa kết nối bàn phím.".to_string()),
            },
        };

        if let Err(e) = res {
            st.set_error(e);
            return -1;
        }
        st.last_error.clear();
    };

    start_volatile_static_loop(mode, rgb);
    0
}

#[no_mangle]
pub extern "C" fn aula_set_solid_color(r: u8, g: u8, b: u8) -> i32 {
    aula_set_static_ex(0, 100, r, g, b, r, g, b)
}

#[no_mangle]
pub extern "C" fn aula_set_per_key_colors(rgb_ptr: *const u8, key_count: i32) -> i32 {
    if rgb_ptr.is_null() || key_count <= 0 {
        return -1;
    }
    let count = (key_count as usize).min(MAX_KEYS);
    let slice = unsafe { std::slice::from_raw_parts(rgb_ptr, count * 3) };
    let mut rgb = [[0u8; 3]; MAX_KEYS];
    for i in 0..count {
        rgb[i] = [slice[i * 3], slice[i * 3 + 1], slice[i * 3 + 2]];
    }
    send_static_frame(rgb)
}

#[no_mangle]
pub extern "C" fn aula_set_static_ex(
    color_mode: u8,
    brightness: u8,
    r1: u8,
    g1: u8,
    b1: u8,
    r2: u8,
    g2: u8,
    b2: u8,
) -> i32 {
    let bri = (brightness.clamp(0, 100) as f32) / 100.0;
    let c1 = [r1, g1, b1];
    let c2 = [r2, g2, b2];
    let mut rgb = [[0u8; 3]; MAX_KEYS];
    for (idx, cell) in rgb.iter_mut().take(ACTIVE_KEY_COUNT).enumerate() {
        let pos_x = ((idx / 6) as f32 / 15.0).clamp(0.0, 1.0);
        *cell = sample_color_mode(color_mode, pos_x, 0.0, bri, c1, c2);
    }
    send_static_frame(rgb)
}

fn eval_per_key_effect(base_col: [u8; 3], fx: u8, t: f32, spd: f32, col: f32, idx: usize) -> [u8; 3] {
    match fx {
        // 1: Fade In/Out (Breathing)
        1 => {
            let s = 0.08 + 0.92 * (0.5 - 0.5 * (t * spd * 1.4).cos());
            [
                (base_col[0] as f32 * s) as u8,
                (base_col[1] as f32 * s) as u8,
                (base_col[2] as f32 * s) as u8,
            ]
        }
        // 2: Fade In (Sáng dần)
        2 => {
            let s = (t * spd * 0.45) % 1.0;
            [
                (base_col[0] as f32 * s) as u8,
                (base_col[1] as f32 * s) as u8,
                (base_col[2] as f32 * s) as u8,
            ]
        }
        // 3: Fade Out (Tắt dần)
        3 => {
            let s = 1.0 - ((t * spd * 0.45) % 1.0);
            [
                (base_col[0] as f32 * s) as u8,
                (base_col[1] as f32 * s) as u8,
                (base_col[2] as f32 * s) as u8,
            ]
        }
        // 4: Blink (Nhấp nháy)
        4 => {
            let on = ((t * spd * 1.2) % 1.0) < 0.5;
            if on { base_col } else { [0, 0, 0] }
        }
        // 5: Rainbow (Đổi màu đa sắc)
        5 => {
            let bri = (base_col[0].max(base_col[1]).max(base_col[2]) as f32) / 255.0;
            if bri <= 0.01 {
                [0, 0, 0]
            } else {
                hsv_to_rgb(col / 15.0 + t * spd * 0.18, 1.0, bri)
            }
        }
        // 6: Twinkle (Lấp lánh)
        6 => {
            let phase = pseudo_hash(idx as u32 + 19) * 6.283;
            let freq = 1.0 + pseudo_hash(idx as u32 + 83) * 2.2;
            let s = 0.1 + 0.9 * (0.5 + 0.5 * (t * spd * freq + phase).sin()).powf(3.0);
            [
                (base_col[0] as f32 * s) as u8,
                (base_col[1] as f32 * s) as u8,
                (base_col[2] as f32 * s) as u8,
            ]
        }
        // 7: Strobe (Chớp nhanh)
        7 => {
            let cyc = (t * spd * 2.8) % 1.0;
            let on = cyc < 0.18 || (cyc > 0.30 && cyc < 0.48);
            if on { base_col } else { [0, 0, 0] }
        }
        // 8: Heartbeat (Nhịp đôi lub-dub)
        8 => {
            let cyc = (t * spd * 0.8) % 1.0;
            let p1 = (-((cyc - 0.18) * 14.0).powi(2)).exp();
            let p2 = 0.75 * (-((cyc - 0.36) * 14.0).powi(2)).exp();
            let s = (0.08 + 0.92 * (p1 + p2)).clamp(0.0, 1.0);
            [
                (base_col[0] as f32 * s) as u8,
                (base_col[1] as f32 * s) as u8,
                (base_col[2] as f32 * s) as u8,
            ]
        }
        // 9: Glitch (Nhiễu điện tử)
        9 => {
            let tick = (t * spd * 6.0) as u32;
            let r = pseudo_hash((idx as u32).wrapping_mul(31).wrapping_add(tick));
            let s = if r < 0.15 { 0.1 } else if r < 0.3 { 0.5 } else { 1.0 };
            [
                (base_col[0] as f32 * s) as u8,
                (base_col[1] as f32 * s) as u8,
                (base_col[2] as f32 * s) as u8,
            ]
        }
        // 0: Static
        _ => base_col,
    }
}

#[no_mangle]
pub extern "C" fn aula_start_multi_layers(
    rgb_ptr: *const u8,
    layer_count: i32,
    key_count: i32,
    fx_ptr: *const u8,
    motion_ptr: *const u8,
    speed_ptr: *const u8,
) -> i32 {
    if rgb_ptr.is_null() || layer_count <= 0 || key_count <= 0 {
        return -1;
    }
    let layers = (layer_count as usize).min(4);
    let keys = (key_count as usize).min(MAX_KEYS);

    let rgb_slice = unsafe { std::slice::from_raw_parts(rgb_ptr, layers * keys * 3) };
    let fx_slice = if fx_ptr.is_null() {
        &[]
    } else {
        unsafe { std::slice::from_raw_parts(fx_ptr, layers) }
    };
    let motion_slice = if motion_ptr.is_null() {
        &[]
    } else {
        unsafe { std::slice::from_raw_parts(motion_ptr, layers) }
    };
    let speed_slice = if speed_ptr.is_null() {
        &[]
    } else {
        unsafe { std::slice::from_raw_parts(speed_ptr, layers) }
    };

    let mut layer_buf = vec![[[0u8; 3]; MAX_KEYS]; layers];
    let mut layer_fx = vec![0u8; layers];
    let mut layer_motion = vec![0u8; layers];
    let mut layer_speed = vec![5u8; layers];

    for l in 0..layers {
        for k in 0..keys {
            let off = (l * keys + k) * 3;
            layer_buf[l][k] = [rgb_slice[off], rgb_slice[off + 1], rgb_slice[off + 2]];
        }
        if l < fx_slice.len() {
            layer_fx[l] = fx_slice[l];
        }
        if l < motion_slice.len() {
            layer_motion[l] = motion_slice[l];
        }
        if l < speed_slice.len() {
            layer_speed[l] = speed_slice[l].clamp(1, 10);
        }
    }

    let mode = match ensure_rgb_ready() {
        Ok(m) => m,
        Err(e) => return e,
    };

    spawn_frame_worker(mode, move |t, _dt| {
        let mut frame = [[0u8; 3]; MAX_KEYS];

        for (idx, cell) in frame.iter_mut().take(ACTIVE_KEY_COUNT).enumerate() {
            let col = (idx / 6) as i32;
            let row = (idx % 6) as i32;

            // Priority: Layer 0 (Lớp 1) -> Layer 1 -> Layer 2 -> Layer 3
            for l in 0..layers {
                let spd = (layer_speed[l] as f32) * 1.4;
                let step = (t * spd) as i32;
                let motion = layer_motion[l];

                let src_idx = match motion {
                    1 => ((col - step).rem_euclid(16) as usize * 6 + row as usize).min(keys - 1),
                    2 => ((col + step).rem_euclid(16) as usize * 6 + row as usize).min(keys - 1),
                    3 => (col as usize * 6 + (row - step).rem_euclid(6) as usize).min(keys - 1),
                    4 => (col as usize * 6 + (row + step).rem_euclid(6) as usize).min(keys - 1),
                    6 => {
                        // Ping-Pong bounce (0..15..0)
                        let p = step.rem_euclid(30);
                        let bounce = if p < 15 { p } else { 30 - p };
                        let sc = (col - bounce).rem_euclid(16) as usize;
                        (sc * 6 + row as usize).min(keys - 1)
                    }
                    _ => idx.min(keys - 1),
                };

                let base_col = layer_buf[l][src_idx];
                if base_col == [0, 0, 0] {
                    continue; // Transparent on this layer -> fall through to lower layer
                }

                let mut c = eval_per_key_effect(base_col, layer_fx[l], t, spd, col as f32, idx);

                if motion == 5 {
                    let head = (t * spd * 1.2) % 16.0;
                    let mut dist = head - (col as f32);
                    if dist < 0.0 {
                        dist += 16.0;
                    }
                    let trail = if dist < 0.9 {
                        1.0
                    } else if dist < 6.5 {
                        (1.0 - (dist / 6.5)).powf(1.6)
                    } else {
                        0.06
                    };
                    c = [
                        (c[0] as f32 * trail) as u8,
                        (c[1] as f32 * trail) as u8,
                        (c[2] as f32 * trail) as u8,
                    ];
                } else if motion == 7 {
                    // Raindrop fall mask over the layer's painted keys
                    let col_seed = pseudo_hash(col as u32 + 41);
                    let head = (t * spd * (1.2 + col_seed) + col_seed * 8.0) % 7.0;
                    let mut dist = head - (row as f32);
                    if dist < 0.0 {
                        dist += 7.0;
                    }
                    let trail = if dist < 3.0 { (1.0 - dist / 3.0).powf(1.5) } else { 0.08 };
                    c = [
                        (c[0] as f32 * trail) as u8,
                        (c[1] as f32 * trail) as u8,
                        (c[2] as f32 * trail) as u8,
                    ];
                }

                *cell = c;
                break; // Top-most claimed layer wins; lower layers cannot steal this LED
            }
        }
        frame
    });
    0
}

#[repr(C)]
struct WndClassW {
    style: u32,
    lpfn_wnd_proc: Option<unsafe extern "system" fn(isize, u32, usize, isize) -> isize>,
    cb_cls_extra: i32,
    cb_wnd_extra: i32,
    h_instance: isize,
    h_icon: isize,
    h_cursor: isize,
    hbr_background: isize,
    lpsz_menu_name: *const u16,
    lpsz_class_name: *const u16,
}

#[repr(C)]
struct WinMsg {
    hwnd: isize,
    message: u32,
    w_param: usize,
    l_param: isize,
    time: u32,
    pt_x: i32,
    pt_y: i32,
}

#[repr(C)]
struct RawInputDevice {
    us_usage_page: u16,
    us_usage: u16,
    dw_flags: u32,
    hwnd_target: isize,
}

#[repr(C)]
struct RawInputHeader {
    dw_type: u32,
    dw_size: u32,
    h_device: isize,
    w_param: usize,
}

#[repr(C)]
struct RawKeyboard {
    make_code: u16,
    flags: u16,
    reserved: u16,
    vkey: u16,
    message: u32,
    extra_information: u32,
}

#[repr(C)]
struct RawInputKeyboardData {
    header: RawInputHeader,
    keyboard: RawKeyboard,
}

#[link(name = "user32")]
extern "system" {
    fn GetAsyncKeyState(v_key: i32) -> i16;
    fn RegisterClassW(lp_wnd_class: *const WndClassW) -> u16;
    fn CreateWindowExW(
        dw_ex_style: u32,
        lp_class_name: *const u16,
        lp_window_name: *const u16,
        dw_style: u32,
        x: i32,
        y: i32,
        n_width: i32,
        n_height: i32,
        h_wnd_parent: isize,
        h_menu: isize,
        h_instance: isize,
        lp_param: *const u8,
    ) -> isize;
    fn DefWindowProcW(h_wnd: isize, msg: u32, w_param: usize, l_param: isize) -> isize;
    fn GetMessageW(lp_msg: *mut WinMsg, h_wnd: isize, msg_filter_min: u32, msg_filter_max: u32) -> i32;
    fn TranslateMessage(lp_msg: *const WinMsg) -> i32;
    fn DispatchMessageW(lp_msg: *const WinMsg) -> isize;
    fn RegisterRawInputDevices(p_raw_input_devices: *const RawInputDevice, ui_num_devices: u32, cb_size: u32) -> i32;
    fn GetRawInputData(
        h_raw_input: isize,
        ui_command: u32,
        p_data: *mut u8,
        pcb_size: *mut u32,
        cb_size_header: u32,
    ) -> u32;
}

#[link(name = "kernel32")]
extern "system" {
    fn GetModuleHandleW(lp_module_name: *const u16) -> isize;
}

static RAW_INPUT_STARTED: AtomicBool = AtomicBool::new(false);
static RAW_INPUT_ACTIVE: AtomicBool = AtomicBool::new(false);
static ACTIVE_INTERACTIVE_MODE: AtomicU32 = AtomicU32::new(0);
static REACTIVE_PULSES: OnceLock<Mutex<Vec<(f32, f32, f32)>>> = OnceLock::new();
static RAW_PRESSED_SLOTS: OnceLock<Mutex<[bool; 512]>> = OnceLock::new();

fn reactive_pulses() -> &'static Mutex<Vec<(f32, f32, f32)>> {
    REACTIVE_PULSES.get_or_init(|| Mutex::new(Vec::new()))
}

fn scancode_to_led(make_code: u16, e0: bool) -> Option<usize> {
    if e0 {
        match make_code {
            0x53 => Some(78), // Del
            0x47 => Some(91), // Home
            0x49 => Some(92), // PgUp
            0x51 => Some(93), // PgDn
            0x4F => Some(94), // End
            0x48 => Some(82), // Up
            0x5B => Some(11), // LWin
            0x38 => Some(59), // RAlt
            0x1D => Some(71), // RCtrl
            0x5D => Some(71), // Menu fallback
            0x4B => Some(77), // Left
            0x50 => Some(83), // Down
            0x4D => Some(89), // Right
            _ => None,
        }
    } else {
        match make_code {
            // Row 0
            0x01 => Some(0),  // Esc
            0x3B => Some(6),  // F1
            0x3C => Some(12), // F2
            0x3D => Some(18), // F3
            0x3E => Some(24), // F4
            0x3F => Some(30), // F5
            0x40 => Some(36), // F6
            0x41 => Some(42), // F7
            0x42 => Some(48), // F8
            0x43 => Some(54), // F9
            0x44 => Some(60), // F10
            0x57 => Some(66), // F11
            0x58 => Some(72), // F12
            // Row 1
            0x29 => Some(1),  // `~
            0x02 => Some(7),  // 1
            0x03 => Some(13), // 2
            0x04 => Some(19), // 3
            0x05 => Some(25), // 4
            0x06 => Some(31), // 5
            0x07 => Some(37), // 6
            0x08 => Some(43), // 7
            0x09 => Some(49), // 8
            0x0A => Some(55), // 9
            0x0B => Some(61), // 0
            0x0C => Some(67), // -
            0x0D => Some(73), // =
            0x0E => Some(79), // Backspace
            // Row 2
            0x0F => Some(2),  // Tab
            0x10 => Some(8),  // Q
            0x11 => Some(14), // W
            0x12 => Some(20), // E
            0x13 => Some(26), // R
            0x14 => Some(32), // T
            0x15 => Some(38), // Y
            0x16 => Some(44), // U
            0x17 => Some(50), // I
            0x18 => Some(56), // O
            0x19 => Some(62), // P
            0x1A => Some(68), // [
            0x1B => Some(74), // ]
            0x2B => Some(80), // \
            // Row 3
            0x3A => Some(3),  // CapsLock
            0x1E => Some(9),  // A
            0x1F => Some(15), // S
            0x20 => Some(21), // D
            0x21 => Some(27), // F
            0x22 => Some(33), // G
            0x23 => Some(39), // H
            0x24 => Some(45), // J
            0x25 => Some(51), // K
            0x26 => Some(57), // L
            0x27 => Some(63), // ;
            0x28 => Some(69), // '
            0x1C => Some(81), // Enter
            // Row 4
            0x2A => Some(4),  // LShift
            0x2C => Some(10), // Z
            0x2D => Some(16), // X
            0x2E => Some(22), // C
            0x2F => Some(28), // V
            0x30 => Some(34), // B
            0x31 => Some(40), // N
            0x32 => Some(46), // M
            0x33 => Some(52), // ,
            0x34 => Some(58), // .
            0x35 => Some(64), // /
            0x36 => Some(76), // RShift
            // Row 5
            0x1D => Some(5),  // LCtrl
            0x38 => Some(17), // LAlt
            0x39 => Some(35), // Space
            _ => None,
        }
    }
}

fn vk_to_led(vkey: u16) -> Option<usize> {
    if vkey == 0 || vkey == 0xE5 || vkey == 0xE7 || vkey == 0xFF {
        return None;
    }
    let vk_i32 = vkey as i32;
    VK_TO_LED.iter().find(|&&(vk, _)| vk == vk_i32).map(|&(_, led)| led)
}

fn handle_physical_key_down(led_idx: usize) {
    match ACTIVE_INTERACTIVE_MODE.load(Ordering::Relaxed) {
        13 => snow_clear_on_key(led_idx),
        14 | 15 | 16 => push_reactive_pulse(led_idx),
        _ => {}
    }
}

unsafe extern "system" fn raw_input_wndproc(hwnd: isize, msg: u32, w_param: usize, l_param: isize) -> isize {
    const WM_INPUT: u32 = 0x00FF;
    const RID_INPUT: u32 = 0x10000003;
    const RIM_TYPEKEYBOARD: u32 = 1;
    const RI_KEY_BREAK: u16 = 0x01;
    const RI_KEY_E0: u16 = 0x02;

    if msg == WM_INPUT {
        let mut pkt: RawInputKeyboardData = std::mem::zeroed();
        let mut size = std::mem::size_of::<RawInputKeyboardData>() as u32;
        let hdr_size = std::mem::size_of::<RawInputHeader>() as u32;
        let copied = GetRawInputData(
            l_param,
            RID_INPUT,
            (&mut pkt as *mut RawInputKeyboardData) as *mut u8,
            &mut size,
            hdr_size,
        );
        if copied != u32::MAX
            && pkt.header.dw_type == RIM_TYPEKEYBOARD
            && pkt.header.h_device != 0
            && pkt.keyboard.make_code != 0
            && pkt.keyboard.make_code < 256
            && pkt.keyboard.vkey != 0xFF
        {
            let is_break = (pkt.keyboard.flags & RI_KEY_BREAK) != 0;
            let is_e0 = (pkt.keyboard.flags & RI_KEY_E0) != 0;
            let slot = ((is_e0 as usize) << 8) | (pkt.keyboard.make_code as usize);

            if let Ok(mut pressed) = RAW_PRESSED_SLOTS.get_or_init(|| Mutex::new([false; 512])).lock() {
                if is_break {
                    pressed[slot] = false;
                } else if !pressed[slot] {
                    pressed[slot] = true;
                    drop(pressed);
                    if let Some(led_idx) = scancode_to_led(pkt.keyboard.make_code, is_e0)
                        .or_else(|| vk_to_led(pkt.keyboard.vkey))
                    {
                        handle_physical_key_down(led_idx);
                    }
                }
            }
        }
        return 0;
    }
    DefWindowProcW(hwnd, msg, w_param, l_param)
}

fn start_raw_input_listener() {
    if RAW_INPUT_STARTED.swap(true, Ordering::SeqCst) {
        return;
    }
    thread::spawn(|| unsafe {
        const HWND_MESSAGE: isize = -3;
        const RIDEV_INPUTSINK: u32 = 0x00000100;

        let class_name: Vec<u16> = "AulaRawInputSink\0".encode_utf16().collect();
        let h_inst = GetModuleHandleW(std::ptr::null());
        let wc = WndClassW {
            style: 0,
            lpfn_wnd_proc: Some(raw_input_wndproc),
            cb_cls_extra: 0,
            cb_wnd_extra: 0,
            h_instance: h_inst,
            h_icon: 0,
            h_cursor: 0,
            hbr_background: 0,
            lpsz_menu_name: std::ptr::null(),
            lpsz_class_name: class_name.as_ptr(),
        };
        RegisterClassW(&wc);
        let hwnd = CreateWindowExW(
            0,
            class_name.as_ptr(),
            class_name.as_ptr(),
            0,
            0,
            0,
            0,
            0,
            HWND_MESSAGE,
            0,
            h_inst,
            std::ptr::null(),
        );
        if hwnd == 0 {
            return;
        }
        let rid = RawInputDevice {
            us_usage_page: 0x01,
            us_usage: 0x06,
            dw_flags: RIDEV_INPUTSINK,
            hwnd_target: hwnd,
        };
        if RegisterRawInputDevices(&rid, 1, std::mem::size_of::<RawInputDevice>() as u32) == 0 {
            return;
        }
        RAW_INPUT_ACTIVE.store(true, Ordering::Relaxed);
        let mut msg: WinMsg = std::mem::zeroed();
        while GetMessageW(&mut msg, 0, 0, 0) > 0 {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        RAW_INPUT_ACTIVE.store(false, Ordering::Relaxed);
    });
}

const VK_TO_LED: &[(i32, usize)] = &[
    // Row 0: Esc, F1..F12, Del
    (0x1B, 0), (0x70, 6), (0x71, 12), (0x72, 18), (0x73, 24),
    (0x74, 30), (0x75, 36), (0x76, 42), (0x77, 48),
    (0x78, 54), (0x79, 60), (0x7A, 66), (0x7B, 72), (0x2E, 78),
    // Row 1: `, 1..0, -, =, Backspace, Home
    (0xC0, 1), (0x31, 7), (0x32, 13), (0x33, 19), (0x34, 25), (0x35, 31),
    (0x36, 37), (0x37, 43), (0x38, 49), (0x39, 55), (0x30, 61), (0xBD, 67),
    (0xBB, 73), (0x08, 79), (0x24, 91),
    // Row 2: Tab, Q..], \, PgUp
    (0x09, 2), (0x51, 8), (0x57, 14), (0x45, 20), (0x52, 26), (0x54, 32),
    (0x59, 38), (0x55, 44), (0x49, 50), (0x4F, 56), (0x50, 62), (0xDB, 68),
    (0xDD, 74), (0xDC, 80), (0x21, 92),
    // Row 3: Caps, A..', Enter, PgDn
    (0x14, 3), (0x41, 9), (0x53, 15), (0x44, 21), (0x46, 27), (0x47, 33),
    (0x48, 39), (0x4A, 45), (0x4B, 51), (0x4C, 57), (0xBA, 63), (0xDE, 69),
    (0x0D, 81), (0x22, 93),
    // Row 4: LShift, Z../, RShift, Up, End
    (0xA0, 4), (0x5A, 10), (0x58, 16), (0x43, 22), (0x56, 28), (0x42, 34),
    (0x4E, 40), (0x4D, 46), (0xBC, 52), (0xBE, 58), (0xBF, 64), (0xA1, 76),
    (0x26, 82), (0x23, 94),
    // Row 5: LCtrl, LWin, LAlt, Space, RAlt, RCtrl, Left, Down, Right
    (0xA2, 5), (0x5B, 11), (0xA4, 17), (0x20, 35), (0xA5, 59), (0xA3, 71),
    (0x25, 77), (0x28, 83), (0x27, 89),
];

fn push_reactive_pulse(led_idx: usize) {
    let col = (led_idx / 6).min(15);
    let row = led_idx % 6;
    let px = physical_col_x(col, row);
    if let Ok(mut q) = reactive_pulses().lock() {
        q.push((px, row as f32, 0.0));
        if q.len() > 28 {
            let excess = q.len() - 28;
            q.drain(0..excess);
        }
    }
}

#[no_mangle]
pub extern "C" fn aula_trigger_reactive_key(led_idx: i32) -> i32 {
    if led_idx < 0 || led_idx >= 96 {
        return -1;
    }
    push_reactive_pulse(led_idx as usize);
    0
}

fn snow_clear_on_key(led_idx: usize) {
    let col = (led_idx / 6).min(15);
    let row = led_idx % 6;
    if let Ok(mut g) = snow_grid().lock() {
        g[col][row] = g[col][row].saturating_sub(1);
    }
}

#[no_mangle]
pub extern "C" fn aula_snow_clear_key(led_idx: i32) -> i32 {
    if led_idx < 0 || led_idx >= 96 {
        return -1;
    }
    snow_clear_on_key(led_idx as usize);
    0
}

#[no_mangle]
pub extern "C" fn aula_start_effect_ex(
    anim_id: u8,
    color_mode: u8,
    direction: u8,
    speed: u8,
    brightness: u8,
    r1: u8,
    g1: u8,
    b1: u8,
    r2: u8,
    g2: u8,
    b2: u8,
) -> i32 {
    let mode = match ensure_rgb_ready() {
        Ok(m) => m,
        Err(e) => return e,
    };

    let c1 = [r1, g1, b1];
    let c2 = [r2, g2, b2];

    if anim_id == 13 {
        // Reset snow grid on fresh start
        if let Ok(mut g) = snow_grid().lock() {
            *g = [[0u8; 6]; 16];
        }
        ACTIVE_INTERACTIVE_MODE.store(13, Ordering::Relaxed);
    } else if (14..=16).contains(&anim_id) {
        if let Ok(mut q) = reactive_pulses().lock() {
            q.clear();
        }
        ACTIVE_INTERACTIVE_MODE.store(anim_id as u32, Ordering::Relaxed);
    } else {
        ACTIVE_INTERACTIVE_MODE.store(0, Ordering::Relaxed);
    }

    let mut prev_vk_down = vec![false; VK_TO_LED.len()];

    // Snowfall state (used when anim_id == 13)
    struct Flake {
        col: usize,
        y: f32,
        spd: f32,
    }
    let mut flakes: Vec<Flake> = Vec::new();
    let mut rng_seed: u32 = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.subsec_nanos() ^ (d.as_secs() as u32))
        .unwrap_or(12345);
    let mut spawn_accum = 0.0f32;

    // Water Droplet state (used when anim_id == 26)
    struct WaterDrop {
        x: f32,
        y: f32,
        age: f32,
        max_r: f32,
        hue: f32,
    }
    let mut drops: Vec<WaterDrop> = Vec::new();
    let mut next_drop_in = 0.05f32;
    let mut burst_left: u8 = 0;
    let mut last_drop_vk_idx: usize = usize::MAX;

    spawn_frame_worker(mode, move |t, dt| {
        if anim_id == 13 {
            if !RAW_INPUT_ACTIVE.load(Ordering::Relaxed) {
                for (i, &(vk, led_idx)) in VK_TO_LED.iter().enumerate() {
                    let down = (unsafe { GetAsyncKeyState(vk) } as u16 & 0x8000) != 0;
                    if down && !prev_vk_down[i] {
                        snow_clear_on_key(led_idx);
                    }
                    prev_vk_down[i] = down;
                }
            }
            let bri = (brightness.clamp(0, 100) as f32) / 100.0;
            let spd_mul = 0.35 + (speed.clamp(1, 10) as f32) * 0.22;
            spawn_accum += dt * (1.8 * spd_mul);

            let mut grid = snow_grid().lock().unwrap();

            if spawn_accum >= 1.0 && flakes.len() < 12 {
                spawn_accum -= 1.0;
                rng_seed = rng_seed.wrapping_add(1);
                let col = (pseudo_hash(rng_seed) * 16.0) as usize % 16;
                if grid[col][0] < 5 {
                    rng_seed = rng_seed.wrapping_add(7);
                    let fspd = (0.7 + pseudo_hash(rng_seed) * 0.8) * spd_mul;
                    flakes.push(Flake { col, y: 0.0, spd: fspd });
                }
            }

            // Advance flakes & accumulate 5 hits per row from bottom (row 5) up to row 0
            let mut i = 0;
            while i < flakes.len() {
                flakes[i].y += flakes[i].spd * dt;
                let col = flakes[i].col;
                let landing = (0..6).rev().find(|&r| grid[col][r] < 5);
                if let Some(target_row) = landing {
                    if flakes[i].y >= target_row as f32 {
                        grid[col][target_row] = (grid[col][target_row] + 1).min(5);
                        flakes.remove(i);
                        continue;
                    }
                } else {
                    flakes.remove(i);
                    continue;
                }
                i += 1;
            }

            let mut out = [[0u8; 3]; MAX_KEYS];
            for (idx, cell) in out.iter_mut().take(ACTIVE_KEY_COUNT).enumerate() {
                let col = idx / 6;
                let row = idx % 6;
                let acc_level = (grid[col][row] as f32) / 5.0; // 0.0, 0.2, 0.4, 0.6, 0.8, 1.0

                let mut flake_glow = 0.0f32;
                for fl in &flakes {
                    if fl.col == col {
                        let d = (fl.y - row as f32).abs();
                        if d < 0.85 {
                            flake_glow = flake_glow.max(1.0 - d);
                        }
                    }
                }

                let level = (acc_level + flake_glow * 0.85).clamp(0.0, 1.0);
                let snow_base = if color_mode == 2 {
                    [215, 238, 255] // Crisp icy white-blue in Colorful mode
                } else if color_mode == 1 {
                    lerp_rgb(c1, c2, (row as f32) / 5.0)
                } else {
                    c1
                };
                *cell = [
                    (snow_base[0] as f32 * bri * level) as u8,
                    (snow_base[1] as f32 * bri * level) as u8,
                    (snow_base[2] as f32 * bri * level) as u8,
                ];
            }
            out
        } else if (14..=16).contains(&anim_id) {
            if !RAW_INPUT_ACTIVE.load(Ordering::Relaxed) {
                for (i, &(vk, led_idx)) in VK_TO_LED.iter().enumerate() {
                    let down = (unsafe { GetAsyncKeyState(vk) } as u16 & 0x8000) != 0;
                    if down && !prev_vk_down[i] {
                        push_reactive_pulse(led_idx);
                    }
                    prev_vk_down[i] = down;
                }
            }

            let bri = (brightness.clamp(0, 100) as f32) / 100.0;
            let spd_mul = 0.55 + (speed.clamp(1, 10) as f32) * 0.22;
            let max_age = 1.8 / spd_mul.max(0.5);

            let mut pulses = reactive_pulses().lock().unwrap();
            for p in pulses.iter_mut() {
                p.2 += dt;
            }
            pulses.retain(|p| p.2 <= max_age);

            let mut out = [[0u8; 3]; MAX_KEYS];
            for (idx, cell) in out.iter_mut().take(ACTIVE_KEY_COUNT).enumerate() {
                let col_idx = idx / 6;
                let row_idx = idx % 6;
                let kx = physical_col_x(col_idx, row_idx);
                let ky = row_idx as f32;

                let mut energy = 0.0f32;
                let mut best_age = 0.0f32;
                for &(px, py, age) in pulses.iter() {
                    let fade = (1.0 - (age / max_age)).clamp(0.0, 1.0);
                    let dx = (kx - px).abs();
                    let dy = (ky - py).abs();
                    let hit = match anim_id {
                        // 14: Reactive Ripple (expanding circular wave)
                        14 => {
                            let dist = (dx * dx + dy * dy * 1.4).sqrt();
                            let radius = age * 14.0 * spd_mul;
                            let ring = (-((dist - radius) * 1.35).powi(2)).exp();
                            ring * fade
                        }
                        // 15: Reactive Fade (single key glow + soft neighbor halo)
                        15 => {
                            let dist2 = dx * dx + dy * dy;
                            (-dist2 * 2.2).exp() * fade.powf(1.3)
                        }
                        // 16: Reactive Laser (0=Horizontal, 1=Vertical, 2=Cross)
                        _ => {
                            let beam_len = age * 18.0 * spd_mul;
                            let h_beam = if direction != 1 && dy < 0.65 && dx <= beam_len {
                                (1.0 - dx / (beam_len + 0.5)).powf(0.6)
                            } else {
                                0.0
                            };
                            let v_beam = if direction != 0 && dx < 0.75 && dy <= beam_len * 0.6 {
                                (1.0 - dy / (beam_len * 0.6 + 0.5)).powf(0.6)
                            } else {
                                0.0
                            };
                            h_beam.max(v_beam) * fade
                        }
                    };
                    if hit > energy {
                        energy = hit;
                        best_age = age;
                    }
                }

                let level = (0.04 + 0.96 * energy).clamp(0.0, 1.0);
                let base = if color_mode == 2 {
                    hsv_to_rgb((kx / 15.5) * 0.6 + best_age * 0.5 + t * 0.08, 1.0, 1.0)
                } else if color_mode == 1 {
                    lerp_rgb(c1, c2, (1.0 - energy).clamp(0.0, 1.0))
                } else {
                    c1
                };
                *cell = [
                    (base[0] as f32 * bri * level) as u8,
                    (base[1] as f32 * bri * level) as u8,
                    (base[2] as f32 * bri * level) as u8,
                ];
            }
            out
        } else if anim_id == 26 {
            let bri = (brightness.clamp(0, 100) as f32) / 100.0;
            let spd_mul = 0.28 + (speed.clamp(1, 10) as f32) * 0.11;
            let max_age = 2.45 / spd_mul.max(0.35);
            next_drop_in -= dt;

            if next_drop_in <= 0.0 && drops.len() < 4 {
                rng_seed = rng_seed.wrapping_mul(1664525).wrapping_add(1013904223);
                let mut vk_i = (pseudo_hash(rng_seed) * VK_TO_LED.len() as f32) as usize % VK_TO_LED.len();
                if vk_i == last_drop_vk_idx {
                    vk_i = (vk_i + 7) % VK_TO_LED.len();
                }
                last_drop_vk_idx = vk_i;
                let led_idx = VK_TO_LED[vk_i].1;
                let col_idx = (led_idx / 6).min(15);
                let row_idx = led_idx % 6;

                rng_seed = rng_seed.wrapping_mul(1664525).wrapping_add(1013904223);
                let max_r = 5.5 + pseudo_hash(rng_seed) * 4.5;
                rng_seed = rng_seed.wrapping_mul(1664525).wrapping_add(1013904223);
                let hue = 0.48 + pseudo_hash(rng_seed) * 0.36;

                drops.push(WaterDrop {
                    x: physical_col_x(col_idx, row_idx),
                    y: row_idx as f32,
                    age: 0.0,
                    max_r,
                    hue,
                });

                // Occasional natural 1-or-2 droplet cadence separated by calm pauses
                if burst_left > 0 {
                    burst_left -= 1;
                    rng_seed = rng_seed.wrapping_mul(1664525).wrapping_add(1013904223);
                    next_drop_in = (1.35 + pseudo_hash(rng_seed) * 2.15) / spd_mul.max(0.35);
                } else {
                    rng_seed = rng_seed.wrapping_mul(1664525).wrapping_add(1013904223);
                    if pseudo_hash(rng_seed) > 0.62 {
                        burst_left = 1;
                        rng_seed = rng_seed.wrapping_mul(1664525).wrapping_add(1013904223);
                        next_drop_in = (0.30 + pseudo_hash(rng_seed) * 0.40) / spd_mul.max(0.35);
                    } else {
                        rng_seed = rng_seed.wrapping_mul(1664525).wrapping_add(1013904223);
                        next_drop_in = (1.35 + pseudo_hash(rng_seed) * 2.15) / spd_mul.max(0.35);
                    }
                }
            }

            for d in drops.iter_mut() {
                d.age += dt;
            }
            drops.retain(|d| d.age <= max_age);

            let mut out = [[0u8; 3]; MAX_KEYS];
            let pond_base = if color_mode == 2 {
                [0u8, 65u8, 120u8]
            } else {
                c1
            };

            for (idx, cell) in out.iter_mut().take(ACTIVE_KEY_COUNT).enumerate() {
                let col_idx = idx / 6;
                let row_idx = idx % 6;
                let kx = physical_col_x(col_idx, row_idx);
                let ky = row_idx as f32;

                let mut r_acc = pond_base[0] as f32 * 0.025;
                let mut g_acc = pond_base[1] as f32 * 0.025;
                let mut b_acc = pond_base[2] as f32 * 0.025;

                for d in drops.iter() {
                    let progress = (d.age / max_age).clamp(0.0, 1.0);
                    let dx = kx - d.x;
                    let dy = (ky - d.y) * 1.45;
                    let dist = (dx * dx + dy * dy).sqrt();

                    // Phase 1: gentle flash on the impacted random key
                    let splash_win = 0.34 / spd_mul.max(0.45);
                    let splash = if d.age < splash_win && dist < 0.75 {
                        (1.0 - dist / 0.75) * (1.0 - d.age / splash_win).powf(0.65)
                    } else {
                        0.0
                    };

                    // Phase 2 & 3: unhurried primary & secondary pond ripples
                    let ring_r1 = progress * d.max_r;
                    let ring1 = (-((dist - ring_r1) * 1.18).powi(2)).exp() * (1.0 - progress).powf(0.9);
                    let ring2 = if progress > 0.16 {
                        let ring_r2 = (progress - 0.16) * d.max_r * 0.88;
                        (-((dist - ring_r2) * 1.28).powi(2)).exp() * 0.48 * (1.0 - progress)
                    } else {
                        0.0
                    };

                    let wave = splash.max(ring1).max(ring2);
                    if wave < 0.008 {
                        continue;
                    }

                    let col_wave = if color_mode == 2 {
                        hsv_to_rgb(d.hue + dist * 0.025, 0.86, 1.0)
                    } else if color_mode == 1 {
                        lerp_rgb(c1, c2, (dist / d.max_r).clamp(0.0, 1.0))
                    } else {
                        c1
                    };
                    let drop_col = lerp_rgb(col_wave, [225, 248, 255], splash * 0.65);
                    r_acc += drop_col[0] as f32 * wave;
                    g_acc += drop_col[1] as f32 * wave;
                    b_acc += drop_col[2] as f32 * wave;
                }

                *cell = [
                    (r_acc.min(255.0) * bri) as u8,
                    (g_acc.min(255.0) * bri) as u8,
                    (b_acc.min(255.0) * bri) as u8,
                ];
            }
            out
        } else {
            render_animation_frame_ex(
                anim_id, color_mode, direction, t, speed, brightness, c1, c2,
            )
        }
    });
    0
}

#[no_mangle]
pub extern "C" fn aula_play_welcome_smiley() -> i32 {
    let mode = match ensure_rgb_ready() {
        Ok(m) => m,
        Err(e) => return e,
    };

    spawn_frame_worker(mode, move |t, _dt| {
        let mut frame = [[0u8; 3]; MAX_KEYS];

        let brand_blue = [88u8, 130u8, 255u8];
        let brand_pink = [255u8, 70u8, 175u8];

        // Phase 1 (0.0s - 3.5s): Each letter of K-A-H-O-I-I lights for 0.5s, spaced 0.6s apart
        let seq: &[(usize, usize, f32, [u8; 3])] = &[
            (8, 3, 0.0, brand_blue), // K: 0.0 - 0.5s
            (1, 3, 0.6, brand_pink), // A: 0.6 - 1.1s
            (6, 3, 1.2, brand_blue), // H: 1.2 - 1.7s
            (9, 2, 1.8, brand_pink), // O: 1.8 - 2.3s
            (8, 2, 2.4, brand_blue), // I: 2.4 - 2.9s
            (8, 2, 3.0, brand_pink), // I: 3.0 - 3.5s
        ];

        for &(c, r, start_t, col) in seq {
            if t >= start_t && t <= start_t + 0.5 {
                let local = t - start_t;
                let intensity = if local < 0.06 {
                    local / 0.06
                } else if local > 0.40 {
                    (0.50 - local) / 0.10
                } else {
                    1.0
                }
                .clamp(0.0, 1.0);
                frame[c * 6 + r] = [
                    (col[0] as f32 * intensity) as u8,
                    (col[1] as f32 * intensity) as u8,
                    (col[2] as f32 * intensity) as u8,
                ];
            }
        }

        // Phase 2 (3.5s - 5.0s): Pink wave leads outward, followed by a blue trail
        if t >= 3.50 {
            let wt = t - 3.50;
            let pink_radius = wt * 11.5;
            let blue_radius = (wt - 0.22).max(0.0) * 11.5;
            let tail_fade = if t > 4.65 {
                (1.0 - (t - 4.65) / 0.35).clamp(0.0, 1.0)
            } else {
                1.0
            };

            for (idx, cell) in frame.iter_mut().take(ACTIVE_KEY_COUNT).enumerate() {
                let col_idx = idx / 6;
                let row_idx = idx % 6;
                let kx = physical_col_x(col_idx, row_idx);
                let ky = row_idx as f32;
                let dx = kx - 7.75;
                let dy = (ky - 2.5) * 1.45;
                let dist = (dx * dx + dy * dy).sqrt();

                let pink_ring = (-((dist - pink_radius) * 0.95).powi(2)).exp() * tail_fade;
                let blue_ring = if wt >= 0.22 {
                    (-((dist - blue_radius) * 0.80).powi(2)).exp() * tail_fade
                } else {
                    0.0
                };

                let pr = brand_pink[0] as f32 * pink_ring;
                let pg = brand_pink[1] as f32 * pink_ring;
                let pb = brand_pink[2] as f32 * pink_ring;

                let br = brand_blue[0] as f32 * blue_ring;
                let bg = brand_blue[1] as f32 * blue_ring;
                let bb = brand_blue[2] as f32 * blue_ring;

                let r = (pr + br).min(255.0) as u8;
                let g = (pg + bg).min(255.0) as u8;
                let b = (pb + bb).min(255.0) as u8;
                *cell = [cell[0].max(r), cell[1].max(g), cell[2].max(b)];
            }
        }

        frame
    });
    0
}

#[no_mangle]
pub extern "C" fn aula_stop_animation() -> i32 {
    stop_animation_sync();
    set_audio_level(0.0);
    set_smooth_audio_level(0.0);
    0
}

#[no_mangle]
pub extern "C" fn aula_get_audio_level() -> f32 {
    get_smooth_audio_level()
}

#[no_mangle]
pub extern "C" fn aula_set_audio_focus(focus: u8) -> i32 {
    AUDIO_FOCUS.store(focus as u32, Ordering::Relaxed);
    0
}

fn read_smtc_now_playing() -> Result<Option<(String, Vec<u8>)>, String> {
    let mgr_op = GlobalSystemMediaTransportControlsSessionManager::RequestAsync()
        .map_err(|e| format!("SMTC RequestAsync failed: {e}"))?;
    let mgr = mgr_op
        .get()
        .map_err(|e| format!("SMTC Manager failed: {e}"))?;

    let session = match mgr.GetCurrentSession() {
        Ok(s) => s,
        Err(_) => return Ok(None),
    };

    let props_op = session
        .TryGetMediaPropertiesAsync()
        .map_err(|e| format!("TryGetMediaPropertiesAsync failed: {e}"))?;
    let props = props_op
        .get()
        .map_err(|e| format!("MediaProperties failed: {e}"))?;

    let title = props.Title().map(|h| h.to_string()).unwrap_or_default();
    let artist = props.Artist().map(|h| h.to_string()).unwrap_or_default();
    let display = if !title.is_empty() && !artist.is_empty() {
        format!("{title} — {artist}")
    } else if !title.is_empty() {
        title
    } else {
        artist
    };

    let mut img_bytes = Vec::new();
    if let Ok(thumb_ref) = props.Thumbnail() {
        if let Ok(stream_op) = thumb_ref.OpenReadAsync() {
            if let Ok(stream) = stream_op.get() {
                if let Ok(size) = stream.Size() {
                    let len = (size as usize).min(2 * 1024 * 1024);
                    if len > 0 {
                        if let Ok(input) = stream.GetInputStreamAt(0) {
                            if let Ok(reader) = DataReader::CreateDataReader(&input) {
                                if let Ok(load_op) = reader.LoadAsync(len as u32) {
                                    if let Ok(loaded) = load_op.get() {
                                        let mut buf = vec![0u8; loaded as usize];
                                        if reader.ReadBytes(&mut buf).is_ok() {
                                            img_bytes = buf;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    if display.is_empty() && img_bytes.is_empty() {
        return Ok(None);
    }
    Ok(Some((display, img_bytes)))
}

#[no_mangle]
pub extern "C" fn aula_poll_now_playing_thumbnail(
    title_buf: *mut c_char,
    title_len: i32,
    img_buf: *mut u8,
    img_max_len: i32,
    out_img_len: *mut i32,
) -> i32 {
    if !out_img_len.is_null() {
        unsafe { *out_img_len = 0 };
    }
    match read_smtc_now_playing() {
        Ok(Some((title, bytes))) => {
            copy_str_to_buf(&title, title_buf, title_len);
            if !img_buf.is_null() && img_max_len > 0 && !bytes.is_empty() {
                let n = bytes.len().min(img_max_len as usize);
                unsafe {
                    std::ptr::copy_nonoverlapping(bytes.as_ptr(), img_buf, n);
                }
                if !out_img_len.is_null() {
                    unsafe { *out_img_len = n as i32 };
                }
            }
            1
        }
        Ok(None) => 0,
        Err(_) => -1,
    }
}

fn store_audio_params(
    style: u8,
    grad_dir: u8,
    color_mode: u8,
    sensitivity: u8,
    brightness: u8,
    r1: u8,
    g1: u8,
    b1: u8,
    r2: u8,
    g2: u8,
    b2: u8,
) {
    AUDIO_STYLE.store(style as u32, Ordering::Relaxed);
    AUDIO_GRAD_DIR.store(grad_dir as u32, Ordering::Relaxed);
    AUDIO_COLOR_MODE.store(color_mode as u32, Ordering::Relaxed);
    AUDIO_SENS.store(sensitivity as u32, Ordering::Relaxed);
    AUDIO_BRI.store(brightness as u32, Ordering::Relaxed);
    AUDIO_C1.store(((r1 as u32) << 16) | ((g1 as u32) << 8) | (b1 as u32), Ordering::Relaxed);
    AUDIO_C2.store(((r2 as u32) << 16) | ((g2 as u32) << 8) | (b2 as u32), Ordering::Relaxed);
}

#[no_mangle]
pub extern "C" fn aula_update_audio_params(
    style: u8,
    grad_dir: u8,
    color_mode: u8,
    sensitivity: u8,
    brightness: u8,
    r1: u8,
    g1: u8,
    b1: u8,
    r2: u8,
    g2: u8,
    b2: u8,
) -> i32 {
    store_audio_params(
        style, grad_dir, color_mode, sensitivity, brightness, r1, g1, b1, r2, g2, b2,
    );
    0
}

#[no_mangle]
pub extern "C" fn aula_start_audio_gradient(
    style: u8,
    grad_dir: u8,
    color_mode: u8,
    sensitivity: u8,
    brightness: u8,
    r1: u8,
    g1: u8,
    b1: u8,
    r2: u8,
    g2: u8,
    b2: u8,
) -> i32 {
    let mode = match ensure_rgb_ready() {
        Ok(m) => m,
        Err(e) => return e,
    };

    store_audio_params(
        style, grad_dir, color_mode, sensitivity, brightness, r1, g1, b1, r2, g2, b2,
    );

    spawn_frame_worker_with_init(mode, move |thread_stop| {
        let _audio_stream = spawn_wasapi_loopback(thread_stop, sensitivity);
        let mut smooth_lvl = 0.0f32;
        let mut smooth_bands = [0.0f32; 16];
        move |t, dt| {
            let _keep_alive = &_audio_stream;
            let target_lvl = get_audio_level();
            let alpha_lvl = if target_lvl > smooth_lvl {
                1.0 - (-dt * 26.0).exp()
            } else {
                1.0 - (-dt * 8.5).exp()
            };
            smooth_lvl += (target_lvl - smooth_lvl) * alpha_lvl;
            set_smooth_audio_level(smooth_lvl);

            let raw_bands = get_spectrum_bands();
            for b in 0..16 {
                let left = if b > 0 { raw_bands[b - 1] } else { raw_bands[b] };
                let right = if b < 15 { raw_bands[b + 1] } else { raw_bands[b] };
                let blended = raw_bands[b] * 0.64 + (left + right) * 0.18;
                let a = if blended > smooth_bands[b] {
                    1.0 - (-dt * 26.0).exp()
                } else {
                    1.0 - (-dt * 9.0).exp()
                };
                smooth_bands[b] += (blended - smooth_bands[b]) * a;
            }

            let cur_style = AUDIO_STYLE.load(Ordering::Relaxed) as u8;
            let cur_dir = AUDIO_GRAD_DIR.load(Ordering::Relaxed) as u8;
            let cur_cm = AUDIO_COLOR_MODE.load(Ordering::Relaxed) as u8;
            let cur_bri = AUDIO_BRI.load(Ordering::Relaxed) as u8;
            let p1 = AUDIO_C1.load(Ordering::Relaxed);
            let p2 = AUDIO_C2.load(Ordering::Relaxed);
            let cur_c1 = [((p1 >> 16) & 0xFF) as u8, ((p1 >> 8) & 0xFF) as u8, (p1 & 0xFF) as u8];
            let cur_c2 = [((p2 >> 16) & 0xFF) as u8, ((p2 >> 8) & 0xFF) as u8, (p2 & 0xFF) as u8];

            render_audio_gradient_frame(
                cur_style, cur_dir, cur_cm, t, smooth_lvl, &smooth_bands, cur_bri, cur_c1, cur_c2,
            )
        }
    });
    0
}
