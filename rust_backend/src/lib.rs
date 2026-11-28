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

// Hardware IDs for AULA S75 PRO / F75 (BY Tech / SinoWealth / Compx)
const WIRED_VID: u16 = 0x258A;
const WIRED_PID: u16 = 0x010C;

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
const ACTIVE_KEY_COUNT: usize = 80;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
#[repr(i32)]
pub enum ConnectionMode {
    Disconnected = 0,
    Wired = 1,
    Wireless24G = 2,
    VirtualMock = 3,
    BluetoothReadOnly = 4,
    OtherDeviceReadOnly = 5,
}

struct DeviceState {
    api: Option<HidApi>,
    device: Option<HidDevice>,
    mode: ConnectionMode,
    device_name: String,
    last_error: String,
    virtual_frame: [[u8; 3]; MAX_KEYS],
    last_packet_hex: String,
}

impl DeviceState {
    fn new() -> Self {
        Self {
            api: None,
            device: None,
            mode: ConnectionMode::Disconnected,
            device_name: "Chưa kết nối".to_string(),
            last_error: String::new(),
            virtual_frame: [[0u8; 3]; MAX_KEYS],
            last_packet_hex: String::new(),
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
static AUDIO_LEVEL_BITS: AtomicU32 = AtomicU32::new(0);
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

fn stop_animation_sync() {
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

fn wired_send_live_frame(dev: &HidDevice, rgb: &[[u8; 3]; MAX_KEYS]) -> Result<(), String> {
    // Interleaved RGB: 126 * 3 = 378 bytes (volatile RAM only, never writes to flash)
    let mut payload = [0u8; 378];
    for (i, c) in rgb.iter().enumerate() {
        payload[i * 3] = c[0];
        payload[i * 3 + 1] = c[1];
        payload[i * 3 + 2] = c[2];
    }
    let pkt = build_wired_packet(WIRED_CMD_LIVE_RGB, 378, &payload);
    dev.send_feature_report(&pkt)
        .map_err(|e| format!("send_feature_report(0x08) failed: {e}"))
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

fn render_animation_frame(
    anim_id: u8,
    t: f32,
    speed: u8,
    brightness: u8,
    base_rgb: [u8; 3],
) -> [[u8; 3]; MAX_KEYS] {
    let mut frame = [[0u8; 3]; MAX_KEYS];
    let spd = (speed.clamp(1, 10) as f32) * 0.25;
    let bri = (brightness.clamp(0, 100) as f32) / 100.0;

    for (idx, cell) in frame.iter_mut().take(ACTIVE_KEY_COUNT).enumerate() {
        // Approximate 75% column-major grid: 16 cols x 6 rows
        let col = (idx / 6) as f32;
        let row = (idx % 6) as f32;
        *cell = match anim_id {
            // 1: Rainbow Wave
            1 => {
                let hue = (col / 15.0) - t * spd * 0.4;
                hsv_to_rgb(hue, 1.0, bri)
            }
            // 2: Breathing
            2 => {
                let pulse = 0.5 - 0.5 * (t * spd * 2.0).cos();
                let scale = bri * (0.08 + 0.92 * pulse);
                [
                    (base_rgb[0] as f32 * scale) as u8,
                    (base_rgb[1] as f32 * scale) as u8,
                    (base_rgb[2] as f32 * scale) as u8,
                ]
            }
            // 3: Spectrum Color Cycle
            3 => {
                let hue = t * spd * 0.2;
                hsv_to_rgb(hue, 1.0, bri)
            }
            // 4: Diagonal Neon Wave
            4 => {
                let hue = ((col * 0.7 + row * 0.5) / 14.0) - t * spd * 0.45;
                hsv_to_rgb(hue, 0.95, bri)
            }
            // 5: Dual Pulse / Center Wave
            _ => {
                let dist = ((col - 7.5).abs()) / 7.5;
                let wave = 0.5 + 0.5 * ((dist * 4.0) - t * spd * 3.0).cos();
                let scale = bri * (0.15 + 0.85 * wave);
                [
                    (base_rgb[0] as f32 * scale) as u8,
                    (base_rgb[1] as f32 * scale) as u8,
                    (base_rgb[2] as f32 * scale) as u8,
                ]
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
        let col = col_idx as f32;
        let row_from_bottom = (5 - row_idx) as f32;

        let grad_t = match grad_dir {
            // 1: Dưới -> Trên
            1 => (row_from_bottom / 5.0).clamp(0.0, 1.0),
            // 2: Từ giữa tỏa ra
            2 => ((col - 7.5).abs() / 7.5).clamp(0.0, 1.0),
            // 3: Chéo (Trái dưới -> Phải trên)
            3 => (((col / 15.0) + (row_from_bottom / 5.0)) * 0.5).clamp(0.0, 1.0),
            // 0: Trái -> Phải
            _ => (col / 15.0).clamp(0.0, 1.0),
        };
        let grad_col = lerp_rgb(c1, c2, grad_t);

        if style == 4 {
            // 4: 16-Band Spectrum Equalizer (bottom row 5 -> top row 0)
            let bar_h = bands[col_idx] * 6.0;
            if row_from_bottom < bar_h {
                let frac = (bar_h - row_from_bottom).clamp(0.25, 1.0);
                // Bright peak tip like classic equalizer bars
                let is_tip = (bar_h - row_from_bottom) < 1.0;
                let base_col = if is_tip {
                    lerp_rgb(grad_col, [255, 255, 255], 0.45)
                } else {
                    grad_col
                };
                let scale = bri * frac;
                *cell = [
                    (base_col[0] as f32 * scale) as u8,
                    (base_col[1] as f32 * scale) as u8,
                    (base_col[2] as f32 * scale) as u8,
                ];
            } else {
                *cell = [
                    (grad_col[0] as f32 * bri * 0.04) as u8,
                    (grad_col[1] as f32 * bri * 0.04) as u8,
                    (grad_col[2] as f32 * bri * 0.04) as u8,
                ];
            }
            continue;
        }

        let scale = match style {
            // 1: Gradient VU Meter (left -> right)
            1 => {
                let threshold = col / 15.0;
                if level >= threshold {
                    bri * (0.45 + 0.55 * level)
                } else {
                    bri * 0.08
                }
            }
            // 2: Gradient Center Pulse
            2 => {
                let dist = (col - 7.5).abs() / 7.5;
                if level >= dist {
                    bri * (0.45 + 0.55 * level)
                } else {
                    bri * 0.08
                }
            }
            // 3: Gradient Beat Wave
            _ => {
                let wave = 0.5 + 0.5 * ((col * 0.45) - t * 2.4).sin();
                let shift_col = lerp_rgb(c1, c2, wave);
                let pulse = bri * (0.18 + 0.82 * level);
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
    envelope: f32,
    agc_peak: f32,
    ring: Vec<f32>,
    ring_pos: usize,
    bands: [f32; 16],
    coeffs: [f32; 16],
    sens: f32,
}

impl AudioAnalyzer {
    fn new(sample_rate: f32, sensitivity: u8) -> Self {
        let mut coeffs = [0.0f32; 16];
        let min_f = 55.0f32;
        let max_f = 10000.0f32;
        for b in 0..16 {
            let freq = min_f * (max_f / min_f).powf(b as f32 / 15.0);
            let omega = 2.0 * std::f32::consts::PI * freq / sample_rate.max(8000.0);
            coeffs[b] = 2.0 * omega.cos();
        }
        Self {
            low_pass: 0.0,
            envelope: 0.0,
            agc_peak: 0.08,
            ring: vec![0.0f32; 512],
            ring_pos: 0,
            bands: [0.0f32; 16],
            coeffs,
            sens: 0.55 + (sensitivity.clamp(1, 10) as f32) * 0.14,
        }
    }

    fn process_sample(&mut self, s: f32) {
        self.low_pass = self.low_pass * 0.85 + s * 0.15;
        self.ring[self.ring_pos] = s;
        self.ring_pos = (self.ring_pos + 1) % self.ring.len();
    }

    fn finish_chunk(&mut self, sum_sq: f32, count: usize) {
        let rms = (sum_sq / (count.max(1) as f32)).sqrt();

        // Noise gate + Automatic Gain Control (AGC) so any YouTube volume works smoothly
        if rms < 0.0025 {
            self.envelope *= 0.80;
            set_audio_level(self.envelope);
            for b in 0..16 {
                self.bands[b] *= 0.75;
            }
            set_spectrum_bands(&self.bands);
            return;
        }

        if rms > self.agc_peak {
            self.agc_peak = self.agc_peak * 0.75 + rms * 0.25;
        } else {
            self.agc_peak = (self.agc_peak * 0.996 + rms * 0.004).max(0.015);
        }

        let norm_rms = (rms / self.agc_peak) * self.sens;
        let target = norm_rms.clamp(0.0, 1.0);
        if target > self.envelope {
            self.envelope = self.envelope * 0.35 + target * 0.65;
        } else {
            self.envelope = self.envelope * 0.84 + target * 0.16;
        }
        set_audio_level(self.envelope);

        // 16-band Goertzel spectrum normalized by AGC peak
        let n = self.ring.len() as f32;
        for b in 0..16 {
            let coeff = self.coeffs[b];
            let mut q1 = 0.0f32;
            let mut q2 = 0.0f32;
            for &x in &self.ring {
                let q0 = coeff * q1 - q2 + x;
                q2 = q1;
                q1 = q0;
            }
            let mag2 = (q1 * q1 + q2 * q2 - q1 * q2 * coeff).max(0.0);
            let mag = mag2.sqrt() / (n * 0.5);
            let tilt = 1.0 + (b as f32) * 0.20;
            let b_target = ((mag / self.agc_peak) * self.sens * 1.45 * tilt).clamp(0.0, 1.0);
            if b_target > self.bands[b] {
                self.bands[b] = self.bands[b] * 0.30 + b_target * 0.70;
            } else {
                self.bands[b] = self.bands[b] * 0.78 + b_target * 0.22;
            }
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
                        let mut sum_sq = 0.0f32;
                        let mut n = 0usize;
                        for frame in data.chunks(channels) {
                            let mono = frame.iter().copied().sum::<f32>() / (frame.len() as f32);
                            guard.process_sample(mono);
                            let emph = guard.low_pass * 1.8 + mono * 0.4;
                            sum_sq += emph * emph;
                            n += 1;
                        }
                        guard.finish_chunk(sum_sq, n);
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
                        let mut sum_sq = 0.0f32;
                        let mut n = 0usize;
                        for frame in data.chunks(channels) {
                            let mono = frame.iter().map(|&s| s as f32 / 32768.0).sum::<f32>()
                                / (frame.len() as f32);
                            guard.process_sample(mono);
                            let emph = guard.low_pass * 1.8 + mono * 0.4;
                            sum_sq += emph * emph;
                            n += 1;
                        }
                        guard.finish_chunk(sum_sq, n);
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
        0x3554 => Some("AULA / Compx"),
        0x3434 => Some("Keychron"),
        0x3151 => Some("Akko / MonsGeek"),
        0x1532 => Some("Razer"),
        0x046D => Some("Logitech"),
        0x1B1C => Some("Corsair"),
        0x1038 => Some("SteelSeries"),
        _ => None,
    }
}

fn probe_wired(api: &HidApi) -> Option<(HidDevice, String)> {
    for info in api.device_list() {
        if info.vendor_id() == WIRED_VID && info.product_id() == WIRED_PID {
            if let Ok(dev) = info.open_device(api) {
                if wired_read_config(&dev).is_ok() {
                    let prod = info
                        .product_string()
                        .filter(|s| !s.trim().is_empty())
                        .unwrap_or("BY Tech Keyboard");
                    return Some((dev, format!("{prod} (Wired USB-C)")));
                }
            }
        }
    }
    None
}

fn probe_dongle(api: &HidApi) -> Option<(HidDevice, String)> {
    for info in api.device_list() {
        if info.vendor_id() == DONGLE_VID
            && info.product_id() == DONGLE_PID
            && info.usage_page() == DONGLE_USAGE_PAGE
        {
            if let Ok(dev) = info.open_device(api) {
                let prod = info
                    .product_string()
                    .filter(|s| !s.trim().is_empty())
                    .unwrap_or("2.4GHz Wireless Keyboard");
                return Some((dev, format!("{prod} (2.4GHz Receiver)")));
            }
        }
    }
    None
}

fn probe_readonly_brand(api: &HidApi) -> Option<(ConnectionMode, String)> {
    for info in api.device_list() {
        let vid = info.vendor_id();
        let pid = info.product_id();
        let prod_raw = info.product_string().unwrap_or("");
        if prod_raw.to_ascii_lowercase().contains("mouse") {
            continue;
        }
        // AULA Bluetooth
        if vid == 0x3554 && (pid == 0xFA07 || pid == 0xFA08) {
            let prod = if prod_raw.trim().is_empty() {
                "Bluetooth Keyboard"
            } else {
                prod_raw
            };
            return Some((
                ConnectionMode::BluetoothReadOnly,
                format!("{prod} (Bluetooth - Chỉ xem)"),
            ));
        }
        // Other known keyboard brands (Usage Page 0x01 / Usage 0x06 = Keyboard)
        if info.usage_page() == 0x01 && info.usage() == 0x06 {
            if let Some(brand) = vendor_brand_name(vid) {
                let prod = if prod_raw.trim().is_empty() {
                    brand
                } else {
                    prod_raw
                };
                return Some((
                    ConnectionMode::OtherDeviceReadOnly,
                    format!("{brand} - {prod} ({vid:04X}:{pid:04X})"),
                ));
            }
        }
    }
    None
}

// ---------------- C FFI Exports for C# WinForms ----------------

#[no_mangle]
pub extern "C" fn aula_init() -> i32 {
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

#[no_mangle]
pub extern "C" fn aula_shutdown() {
    stop_animation_sync();
    let mut st = state().lock().unwrap();
    st.device = None;
    st.api = None;
    st.mode = ConnectionMode::Disconnected;
}

#[no_mangle]
pub extern "C" fn aula_connect() -> i32 {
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

    if let Some((dev, name)) = probe_wired(api) {
        st.device = Some(dev);
        st.mode = ConnectionMode::Wired;
        st.device_name = name;
        st.last_error.clear();
        return ConnectionMode::Wired as i32;
    }

    if let Some((dev, name)) = probe_dongle(api) {
        st.device = Some(dev);
        st.mode = ConnectionMode::Wireless24G;
        st.device_name = name;
        st.last_error.clear();
        return ConnectionMode::Wireless24G as i32;
    }

    if let Some((ro_mode, name)) = probe_readonly_brand(api) {
        st.mode = ro_mode;
        st.device_name = name;
        st.set_error(
            "Đã nhận diện bàn phím, nhưng chế độ Bluetooth/hãng này không hỗ trợ chỉnh RGB qua HID. \
             Hãy cắm cáp USB-C hoặc đầu thu 2.4GHz của AULA S75 PRO.",
        );
        return ro_mode as i32;
    }

    st.set_error(
        "Chưa tìm thấy bàn phím hỗ trợ RGB (Wired 258A:010C hoặc 2.4GHz 3554:FA09). \
         Hãy tắt phần mềm driver của hãng nếu đang chạy nền.",
    );
    ConnectionMode::Disconnected as i32
}

fn format_wired_live_hex(rgb: &[[u8; 3]; MAX_KEYS]) -> String {
    let mut payload = [0u8; 378];
    for (i, c) in rgb.iter().enumerate() {
        payload[i * 3] = c[0];
        payload[i * 3 + 1] = c[1];
        payload[i * 3 + 2] = c[2];
    }
    let pkt = build_wired_packet(WIRED_CMD_LIVE_RGB, 378, &payload);
    let preview: Vec<String> = pkt[..32].iter().map(|b| format!("{:02X}", b)).collect();
    format!("HID 0x06/0x08 (520B RAM-only): {} ...", preview.join(" "))
}

#[no_mangle]
pub extern "C" fn aula_connect_virtual() -> i32 {
    stop_animation_sync();
    let mut st = state().lock().unwrap();
    st.device = None;
    st.mode = ConnectionMode::VirtualMock;
    st.device_name = "Giả lập".to_string();
    st.last_error.clear();
    st.last_packet_hex = "Virtual Mock Mode ready (RAM-only 0x08 / 0x88)".to_string();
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

#[no_mangle]
pub extern "C" fn aula_get_last_packet_hex(buf: *mut c_char, buf_len: i32) -> i32 {
    let st = state().lock().unwrap();
    copy_str_to_buf(&st.last_packet_hex, buf, buf_len)
}

#[no_mangle]
pub extern "C" fn aula_disconnect() {
    stop_animation_sync();
    let mut st = state().lock().unwrap();
    st.device = None;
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
        while !thread_stop.load(Ordering::SeqCst) {
            {
                let mut guard = state().lock().unwrap();
                guard.virtual_frame = rgb;
                guard.last_packet_hex = format_wired_live_hex(&rgb);
                if mode == ConnectionMode::VirtualMock {
                    // Mock mode: no physical HID write needed
                } else if let Some(dev) = guard.device.as_ref() {
                    let _ = match mode {
                        ConnectionMode::Wired => wired_send_live_frame(dev, &rgb),
                        ConnectionMode::Wireless24G => dongle_send_per_key(dev, &rgb),
                        _ => Ok(()),
                    };
                } else {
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

#[no_mangle]
pub extern "C" fn aula_set_solid_color(r: u8, g: u8, b: u8) -> i32 {
    stop_animation_sync();
    let mode = {
        let mut st = state().lock().unwrap();
        let mode = st.mode;
        if mode == ConnectionMode::Disconnected {
            st.set_error("Chưa kết nối bàn phím.");
            return -1;
        }

        let mut rgb = [[0u8; 3]; MAX_KEYS];
        for c in rgb.iter_mut().take(ACTIVE_KEY_COUNT) {
            *c = [r, g, b];
        }
        st.virtual_frame = rgb;
        st.last_packet_hex = format_wired_live_hex(&rgb);

        let res = match mode {
            ConnectionMode::Wired => match st.device.as_ref() {
                Some(dev) => wired_send_live_frame(dev, &rgb),
                None => Err("Chưa kết nối bàn phím.".to_string()),
            },
            ConnectionMode::Wireless24G => match st.device.as_ref() {
                Some(dev) => dongle_send_solid(dev, r, g, b),
                None => Err("Chưa kết nối bàn phím.".to_string()),
            },
            ConnectionMode::VirtualMock => Ok(()),
            ConnectionMode::BluetoothReadOnly | ConnectionMode::OtherDeviceReadOnly => {
                Err("Chế độ Bluetooth/thiết bị này chỉ hỗ trợ nhận diện, không hỗ trợ chỉnh RGB.".to_string())
            }
            ConnectionMode::Disconnected => Err("Chưa kết nối bàn phím.".to_string()),
        };

        if let Err(e) = res {
            st.set_error(e);
            return -1;
        }
        st.last_error.clear();
        mode
    };

    let mut rgb = [[0u8; 3]; MAX_KEYS];
    for c in rgb.iter_mut().take(ACTIVE_KEY_COUNT) {
        *c = [r, g, b];
    }
    start_volatile_static_loop(mode, rgb);
    0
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

    stop_animation_sync();
    let mode = {
        let mut st = state().lock().unwrap();
        let mode = st.mode;
        if mode == ConnectionMode::Disconnected {
            st.set_error("Chưa kết nối bàn phím.");
            return -1;
        }
        st.virtual_frame = rgb;
        st.last_packet_hex = format_wired_live_hex(&rgb);

        let res = match mode {
            ConnectionMode::Wired => match st.device.as_ref() {
                Some(dev) => wired_send_live_frame(dev, &rgb),
                None => Err("Chưa kết nối bàn phím.".to_string()),
            },
            ConnectionMode::Wireless24G => match st.device.as_ref() {
                Some(dev) => dongle_send_per_key(dev, &rgb),
                None => Err("Chưa kết nối bàn phím.".to_string()),
            },
            ConnectionMode::VirtualMock => Ok(()),
            ConnectionMode::BluetoothReadOnly | ConnectionMode::OtherDeviceReadOnly => {
                Err("Chế độ Bluetooth/thiết bị này chỉ hỗ trợ nhận diện, không hỗ trợ chỉnh RGB.".to_string())
            }
            ConnectionMode::Disconnected => Err("Chưa kết nối bàn phím.".to_string()),
        };

        if let Err(e) = res {
            st.set_error(e);
            return -1;
        }
        st.last_error.clear();
        mode
    };

    start_volatile_static_loop(mode, rgb);
    0
}

#[no_mangle]
pub extern "C" fn aula_start_animation(
    anim_id: u8,
    speed: u8,
    brightness: u8,
    r: u8,
    g: u8,
    b: u8,
) -> i32 {
    stop_animation_sync();

    let mode = {
        let mut st = state().lock().unwrap();
        let mode = st.mode;
        if mode == ConnectionMode::Disconnected
            || mode == ConnectionMode::BluetoothReadOnly
            || mode == ConnectionMode::OtherDeviceReadOnly
            || (mode != ConnectionMode::VirtualMock && st.device.is_none())
        {
            st.set_error("Chưa kết nối bàn phím hỗ trợ RGB (Wired USB-C / 2.4GHz / Mock).");
            return -1;
        }
        st.last_error.clear();
        mode
    };

    let stop_flag = Arc::new(AtomicBool::new(false));
    let thread_stop = stop_flag.clone();
    let base_rgb = [r, g, b];

    let handle = thread::spawn(move || {
        let start = Instant::now();
        let interval = Duration::from_millis(VIRTUAL_FRAME_INTERVAL_MS); // 45 FPS preview/engine
        let hw_min_gap = match mode {
            ConnectionMode::Wired => Duration::from_millis(WIRED_MIN_HW_GAP_MS),
            ConnectionMode::Wireless24G => Duration::from_millis(DONGLE_MIN_HW_GAP_MS),
            _ => Duration::ZERO,
        };
        let mut last_hw_write = Instant::now() - hw_min_gap;

        while !thread_stop.load(Ordering::SeqCst) {
            let tick_start = Instant::now();
            let t = start.elapsed().as_secs_f32();
            let frame = render_animation_frame(anim_id, t, speed, brightness, base_rgb);

            {
                let mut guard = state().lock().unwrap();
                guard.virtual_frame = frame;
                guard.last_packet_hex = format_wired_live_hex(&frame);
                if mode == ConnectionMode::VirtualMock {
                    // Mock mode: render to virtual_frame at full 45 FPS
                } else if let Some(dev) = guard.device.as_ref() {
                    if last_hw_write.elapsed() >= hw_min_gap {
                        last_hw_write = Instant::now();
                        let _ = match mode {
                            ConnectionMode::Wired => wired_send_live_frame(dev, &frame),
                            ConnectionMode::Wireless24G => dongle_send_per_key(dev, &frame),
                            _ => Ok(()),
                        };
                    }
                } else {
                    break;
                }
            }

            let elapsed = tick_start.elapsed();
            if elapsed < interval {
                thread::sleep(interval - elapsed);
            }
        }
    });

    let mut anim = anim_state().lock().unwrap();
    anim.stop_flag = stop_flag;
    anim.thread = Some(handle);
    0
}

#[no_mangle]
pub extern "C" fn aula_stop_animation() -> i32 {
    stop_animation_sync();
    set_audio_level(0.0);
    0
}

#[no_mangle]
pub extern "C" fn aula_get_audio_level() -> f32 {
    get_audio_level()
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

#[no_mangle]
pub extern "C" fn aula_start_audio_gradient(
    style: u8,
    grad_dir: u8,
    sensitivity: u8,
    brightness: u8,
    r1: u8,
    g1: u8,
    b1: u8,
    r2: u8,
    g2: u8,
    b2: u8,
) -> i32 {
    stop_animation_sync();

    let mode = {
        let mut st = state().lock().unwrap();
        let mode = st.mode;
        if mode == ConnectionMode::Disconnected
            || mode == ConnectionMode::BluetoothReadOnly
            || mode == ConnectionMode::OtherDeviceReadOnly
            || (mode != ConnectionMode::VirtualMock && st.device.is_none())
        {
            st.set_error("Chưa kết nối bàn phím hỗ trợ RGB (Wired USB-C / 2.4GHz / Mock).");
            return -1;
        }
        st.last_error.clear();
        mode
    };

    let stop_flag = Arc::new(AtomicBool::new(false));
    let thread_stop = stop_flag.clone();
    let c1 = [r1, g1, b1];
    let c2 = [r2, g2, b2];

    let handle = thread::spawn(move || {
        // Keep WASAPI loopback stream alive inside this worker thread
        let _audio_stream = spawn_wasapi_loopback(thread_stop.clone(), sensitivity);
        let start = Instant::now();
        let interval = Duration::from_millis(VIRTUAL_FRAME_INTERVAL_MS); // 45 FPS preview/engine
        let hw_min_gap = match mode {
            ConnectionMode::Wired => Duration::from_millis(WIRED_MIN_HW_GAP_MS),
            ConnectionMode::Wireless24G => Duration::from_millis(DONGLE_MIN_HW_GAP_MS),
            _ => Duration::ZERO,
        };
        let mut last_hw_write = Instant::now() - hw_min_gap;

        while !thread_stop.load(Ordering::SeqCst) {
            let tick_start = Instant::now();
            let t = start.elapsed().as_secs_f32();
            let lvl = get_audio_level();
            let bands = get_spectrum_bands();
            let frame = render_audio_gradient_frame(style, grad_dir, t, lvl, &bands, brightness, c1, c2);

            {
                let mut guard = state().lock().unwrap();
                guard.virtual_frame = frame;
                guard.last_packet_hex = format_wired_live_hex(&frame);
                if mode == ConnectionMode::VirtualMock {
                    // Mock mode: render to virtual_frame at full 45 FPS
                } else if let Some(dev) = guard.device.as_ref() {
                    if last_hw_write.elapsed() >= hw_min_gap {
                        last_hw_write = Instant::now();
                        let _ = match mode {
                            ConnectionMode::Wired => wired_send_live_frame(dev, &frame),
                            ConnectionMode::Wireless24G => dongle_send_per_key(dev, &frame),
                            _ => Ok(()),
                        };
                    }
                } else {
                    break;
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
    0
}
