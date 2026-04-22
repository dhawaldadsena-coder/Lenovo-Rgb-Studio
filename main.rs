use std::{
    fs,
    path::PathBuf,
    sync::{
        Arc, Mutex,
        mpsc::{self, Receiver, Sender},
    },
    thread,
    time::Duration,
};

use directories::ProjectDirs;
use eframe::{
    NativeOptions,
    egui::{
        self, Align, Button, Color32, ComboBox, Context, CornerRadius, Frame, Grid, Layout, Margin,
        RichText, ScrollArea, Slider, Stroke, TextEdit, Ui, Vec2,
    },
};
use hidapi::{HidApi, HidDevice};
use serde::{Deserialize, Serialize};
use thiserror::Error;

fn main() -> eframe::Result<()> {
    let settings = AppSettings::load();
    let native_options = NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_inner_size([1180.0, 760.0])
            .with_min_inner_size([980.0, 680.0]),
        ..Default::default()
    };

    eframe::run_native(
        "LOQ RGB Studio",
        native_options,
        Box::new(move |cc| Ok(Box::new(LoqRgbStudioApp::new(cc, settings.clone())))),
    )
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
struct RgbColor {
    r: u8,
    g: u8,
    b: u8,
}

impl RgbColor {
    const fn new(r: u8, g: u8, b: u8) -> Self {
        Self { r, g, b }
    }

    const fn from_hex_const(hex: &str) -> Self {
        let bytes = hex.as_bytes();
        Self {
            r: decode_pair(bytes[1], bytes[2]),
            g: decode_pair(bytes[3], bytes[4]),
            b: decode_pair(bytes[5], bytes[6]),
        }
    }

    fn to_color32(self) -> Color32 {
        Color32::from_rgb(self.r, self.g, self.b)
    }

    fn to_hex(self) -> String {
        format!("#{:02X}{:02X}{:02X}", self.r, self.g, self.b)
    }

    fn as_triplet(self) -> [u8; 3] {
        [self.r, self.g, self.b]
    }

    fn blend(self, other: Self, t: f32) -> Self {
        let t = t.clamp(0.0, 1.0);
        let lerp = |a: u8, b: u8| -> u8 { (a as f32 + (b as f32 - a as f32) * t).round() as u8 };
        Self::new(
            lerp(self.r, other.r),
            lerp(self.g, other.g),
            lerp(self.b, other.b),
        )
    }

    fn scale(self, factor: f32) -> Self {
        let factor = factor.max(0.0);
        Self::new(
            (self.r as f32 * factor).round().clamp(0.0, 255.0) as u8,
            (self.g as f32 * factor).round().clamp(0.0, 255.0) as u8,
            (self.b as f32 * factor).round().clamp(0.0, 255.0) as u8,
        )
    }
}

const fn decode_nibble(byte: u8) -> u8 {
    match byte {
        b'0'..=b'9' => byte - b'0',
        b'a'..=b'f' => byte - b'a' + 10,
        b'A'..=b'F' => byte - b'A' + 10,
        _ => 0,
    }
}

const fn decode_pair(high: u8, low: u8) -> u8 {
    (decode_nibble(high) << 4) | decode_nibble(low)
}

fn parse_hex_color(input: &str) -> Option<RgbColor> {
    let trimmed = input.trim();
    let normalized = trimmed
        .strip_prefix('#')
        .or_else(|| trimmed.strip_prefix("0x"))
        .or_else(|| trimmed.strip_prefix("0X"))
        .unwrap_or(trimmed);

    match normalized.len() {
        3 => {
            let mut chars = normalized.chars();
            let r = chars.next()?.to_digit(16)? as u8;
            let g = chars.next()?.to_digit(16)? as u8;
            let b = chars.next()?.to_digit(16)? as u8;
            Some(RgbColor::new(r * 17, g * 17, b * 17))
        }
        6 => {
            let r = u8::from_str_radix(&normalized[0..2], 16).ok()?;
            let g = u8::from_str_radix(&normalized[2..4], 16).ok()?;
            let b = u8::from_str_radix(&normalized[4..6], 16).ok()?;
            Some(RgbColor::new(r, g, b))
        }
        _ => None,
    }
}

#[derive(Clone, Copy)]
struct NamedColor {
    name: &'static str,
    color: RgbColor,
}

const NAMED_COLORS: &[NamedColor] = &[
    NamedColor {
        name: "Scarlet",
        color: RgbColor::from_hex_const("#FF2400"),
    },
    NamedColor {
        name: "Signal Red",
        color: RgbColor::from_hex_const("#D7263D"),
    },
    NamedColor {
        name: "Neon Orange",
        color: RgbColor::from_hex_const("#FF6B00"),
    },
    NamedColor {
        name: "Amber",
        color: RgbColor::from_hex_const("#FFBF00"),
    },
    NamedColor {
        name: "Laser Lemon",
        color: RgbColor::from_hex_const("#F5FF5B"),
    },
    NamedColor {
        name: "Lime Punch",
        color: RgbColor::from_hex_const("#9EF01A"),
    },
    NamedColor {
        name: "Matrix Green",
        color: RgbColor::from_hex_const("#00FF7F"),
    },
    NamedColor {
        name: "Aqua",
        color: RgbColor::from_hex_const("#00D1FF"),
    },
    NamedColor {
        name: "Glacier",
        color: RgbColor::from_hex_const("#90E0EF"),
    },
    NamedColor {
        name: "Cobalt",
        color: RgbColor::from_hex_const("#0047AB"),
    },
    NamedColor {
        name: "Electric Blue",
        color: RgbColor::from_hex_const("#1F6BFF"),
    },
    NamedColor {
        name: "Purple Haze",
        color: RgbColor::from_hex_const("#7B2CBF"),
    },
    NamedColor {
        name: "Magenta",
        color: RgbColor::from_hex_const("#FF00C8"),
    },
    NamedColor {
        name: "Pink Glow",
        color: RgbColor::from_hex_const("#FF5DA2"),
    },
    NamedColor {
        name: "Rose Gold",
        color: RgbColor::from_hex_const("#B76E79"),
    },
    NamedColor {
        name: "Ivory",
        color: RgbColor::from_hex_const("#FFF8E7"),
    },
    NamedColor {
        name: "Steel",
        color: RgbColor::from_hex_const("#708090"),
    },
    NamedColor {
        name: "Cloud",
        color: RgbColor::from_hex_const("#DDEAF6"),
    },
    NamedColor {
        name: "Arctic White",
        color: RgbColor::from_hex_const("#F8F9FA"),
    },
    NamedColor {
        name: "Off",
        color: RgbColor::from_hex_const("#000000"),
    },
];

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
enum EffectKind {
    Static,
    Breath,
    Smooth,
    LeftWave,
    RightWave,
    SpectrumCycle,
    PulseBlend,
    ZoneWave,
    Strobe,
    RandomFlash,
    GradientDrift,
}

impl EffectKind {
    const ALL: [Self; 11] = [
        Self::Static,
        Self::Breath,
        Self::Smooth,
        Self::LeftWave,
        Self::RightWave,
        Self::SpectrumCycle,
        Self::PulseBlend,
        Self::ZoneWave,
        Self::Strobe,
        Self::RandomFlash,
        Self::GradientDrift,
    ];

    fn label(self) -> &'static str {
        match self {
            Self::Static => "Static",
            Self::Breath => "Breath",
            Self::Smooth => "Smooth",
            Self::LeftWave => "Left Wave",
            Self::RightWave => "Right Wave",
            Self::SpectrumCycle => "Spectrum Cycle",
            Self::PulseBlend => "Pulse Blend",
            Self::ZoneWave => "Zone Wave",
            Self::Strobe => "Strobe",
            Self::RandomFlash => "Random Flash",
            Self::GradientDrift => "Gradient Drift",
        }
    }

    fn description(self) -> &'static str {
        match self {
            Self::Static => "Solid colors with exact per-zone control.",
            Self::Breath => "Firmware breathing effect using your selected colors.",
            Self::Smooth => "Firmware rainbow fade handled by the keyboard.",
            Self::LeftWave => "Firmware wave moving left across the zones.",
            Self::RightWave => "Firmware wave moving right across the zones.",
            Self::SpectrumCycle => "Software rainbow sweep tuned for four zones.",
            Self::PulseBlend => "Smoothly blends each zone into the next color.",
            Self::ZoneWave => "Rotates your four zone colors like a marquee.",
            Self::Strobe => "High-contrast flash between your colors and black.",
            Self::RandomFlash => "Random highlight bursts using your current palette.",
            Self::GradientDrift => "Layered gradients that drift between adjacent zones.",
        }
    }

    fn is_hardware(self) -> bool {
        matches!(
            self,
            Self::Static | Self::Breath | Self::Smooth | Self::LeftWave | Self::RightWave
        )
    }

    fn frame_delay_ms(self, speed: u8) -> u64 {
        let index = (speed.clamp(1, 4) - 1) as usize;
        match self {
            Self::SpectrumCycle => [140_u64, 100, 70, 45][index],
            Self::PulseBlend => [70_u64, 50, 35, 24][index],
            Self::ZoneWave => [240_u64, 180, 120, 80][index],
            Self::Strobe => [180_u64, 120, 80, 40][index],
            Self::RandomFlash => [260_u64, 180, 110, 70][index],
            Self::GradientDrift => [90_u64, 60, 40, 28][index],
            _ => 350,
        }
    }
}

#[derive(Clone, Debug, Serialize, Deserialize)]
struct LightingConfig {
    effect: EffectKind,
    speed: u8,
    brightness: u8,
    zone_colors: [RgbColor; 4],
}

impl Default for LightingConfig {
    fn default() -> Self {
        Self {
            effect: EffectKind::Static,
            speed: 2,
            brightness: 2,
            zone_colors: [
                RgbColor::from_hex_const("#FF6B00"),
                RgbColor::from_hex_const("#F5FF5B"),
                RgbColor::from_hex_const("#00D1FF"),
                RgbColor::from_hex_const("#FF00C8"),
            ],
        }
    }
}

fn software_frame(config: &LightingConfig, tick: u64) -> [RgbColor; 4] {
    match config.effect {
        EffectKind::SpectrumCycle => {
            std::array::from_fn(|index| wheel(((tick as usize * 7) + index * 48) % 256))
        }
        EffectKind::PulseBlend => std::array::from_fn(|index| {
            let next = config.zone_colors[(index + 1) % 4];
            let mix = ((tick as f32 / 10.0).sin() + 1.0) * 0.5;
            config.zone_colors[index].blend(next, mix)
        }),
        EffectKind::ZoneWave => {
            let shift = (tick as usize) % 4;
            std::array::from_fn(|index| config.zone_colors[(index + 4 - shift) % 4])
        }
        EffectKind::Strobe => {
            if tick % 2 == 0 {
                config.zone_colors
            } else {
                [RgbColor::default(); 4]
            }
        }
        EffectKind::RandomFlash => {
            let hot = (tick % 4) as usize;
            std::array::from_fn(|index| {
                if index == hot {
                    config.zone_colors[index]
                } else {
                    config.zone_colors[index].scale(0.18)
                }
            })
        }
        EffectKind::GradientDrift => std::array::from_fn(|index| {
            let phase = ((tick as f32 / 14.0) + index as f32 * 0.9).sin();
            let mix = (phase + 1.0) * 0.5;
            config.zone_colors[index].blend(config.zone_colors[(index + 1) % 4], mix)
        }),
        _ => config.zone_colors,
    }
}

fn wheel(position: usize) -> RgbColor {
    let position = 255 - position as u8;
    if position < 85 {
        return RgbColor::new(255 - position * 3, 0, position * 3);
    }
    if position < 170 {
        let position = position - 85;
        return RgbColor::new(0, position * 3, 255 - position * 3);
    }
    let position = position - 170;
    RgbColor::new(position * 3, 255 - position * 3, 0)
}

const KNOWN_DEVICE_INFOS: [(u16, u16, u16, u16); 11] = [
    (0x048d, 0xc995, 0xff89, 0x00cc),
    (0x048d, 0xc994, 0xff89, 0x00cc),
    (0x048d, 0xc993, 0xff89, 0x00cc),
    (0x048d, 0xc985, 0xff89, 0x00cc),
    (0x048d, 0xc984, 0xff89, 0x00cc),
    (0x048d, 0xc983, 0xff89, 0x00cc),
    (0x048d, 0xc975, 0xff89, 0x00cc),
    (0x048d, 0xc973, 0xff89, 0x00cc),
    (0x048d, 0xc965, 0xff89, 0x00cc),
    (0x048d, 0xc963, 0xff89, 0x00cc),
    (0x048d, 0xc955, 0xff89, 0x00cc),
];

#[derive(Debug, Error)]
enum DriverError {
    #[error("No supported Lenovo RGB keyboard was detected")]
    DeviceNotFound,
    #[error("HID error: {0}")]
    Hid(#[from] hidapi::HidError),
}

#[derive(Clone, Copy, Debug)]
enum BaseEffect {
    Static,
    Breath,
    Smooth,
    LeftWave,
    RightWave,
}

#[derive(Clone, Copy, Debug)]
struct LightingState {
    effect: BaseEffect,
    speed: u8,
    brightness: u8,
    rgb: [u8; 12],
}

struct Keyboard {
    hid: HidDevice,
    state: LightingState,
}

impl Keyboard {
    fn open() -> Result<Self, DriverError> {
        let api = HidApi::new()?;
        let info = api
            .device_list()
            .find(|device| {
                let tuple = (
                    device.vendor_id(),
                    device.product_id(),
                    device.usage_page(),
                    device.usage(),
                );
                KNOWN_DEVICE_INFOS.iter().any(|known| known == &tuple)
            })
            .ok_or(DriverError::DeviceNotFound)?;

        let hid = info.open_device(&api)?;
        Ok(Self {
            hid,
            state: LightingState {
                effect: BaseEffect::Static,
                speed: 1,
                brightness: 2,
                rgb: [0; 12],
            },
        })
    }

    fn apply_hardware_effect(
        &mut self,
        effect: EffectKind,
        speed: u8,
        brightness: u8,
        colors: [RgbColor; 4],
    ) -> Result<(), DriverError> {
        self.state.speed = speed.clamp(1, 4);
        self.state.brightness = brightness.clamp(1, 2);
        self.state.rgb = flatten_colors(colors);
        self.state.effect = match effect {
            EffectKind::Static => BaseEffect::Static,
            EffectKind::Breath => BaseEffect::Breath,
            EffectKind::Smooth => BaseEffect::Smooth,
            EffectKind::LeftWave => BaseEffect::LeftWave,
            EffectKind::RightWave => BaseEffect::RightWave,
            _ => BaseEffect::Static,
        };
        self.refresh()
    }

    fn apply_static_frame(
        &mut self,
        brightness: u8,
        colors: [RgbColor; 4],
    ) -> Result<(), DriverError> {
        self.state.effect = BaseEffect::Static;
        self.state.brightness = brightness.clamp(1, 2);
        self.state.rgb = flatten_colors(colors);
        self.refresh()
    }

    fn refresh(&mut self) -> Result<(), DriverError> {
        let mut payload = [0_u8; 33];
        payload[0] = 0xcc;
        payload[1] = 0x16;
        payload[2] = match self.state.effect {
            BaseEffect::Static => 0x01,
            BaseEffect::Breath => 0x03,
            BaseEffect::Smooth => 0x06,
            BaseEffect::LeftWave => {
                payload[19] = 0x01;
                0x04
            }
            BaseEffect::RightWave => {
                payload[18] = 0x01;
                0x04
            }
        };
        payload[3] = self.state.speed.clamp(1, 4);
        payload[4] = self.state.brightness.clamp(1, 2);
        if matches!(self.state.effect, BaseEffect::Static | BaseEffect::Breath) {
            payload[5..17].copy_from_slice(&self.state.rgb);
        }
        self.hid.send_feature_report(&payload)?;
        Ok(())
    }
}

fn flatten_colors(colors: [RgbColor; 4]) -> [u8; 12] {
    let mut out = [0_u8; 12];
    for (index, color) in colors.iter().enumerate() {
        let offset = index * 3;
        out[offset..offset + 3].copy_from_slice(&color.as_triplet());
    }
    out
}

#[derive(Clone, Debug, Default)]
struct DeviceStatus {
    connected: bool,
    status_line: String,
    last_error: Option<String>,
}

#[derive(Clone)]
struct SharedStatus(Arc<Mutex<DeviceStatus>>);

impl SharedStatus {
    fn new() -> Self {
        Self(Arc::new(Mutex::new(DeviceStatus {
            connected: false,
            status_line: "Searching for supported Lenovo RGB hardware".to_owned(),
            last_error: None,
        })))
    }

    fn set(&self, next: DeviceStatus) {
        if let Ok(mut guard) = self.0.lock() {
            *guard = next;
        }
    }

    fn snapshot(&self) -> DeviceStatus {
        self.0
            .lock()
            .map(|status| status.clone())
            .unwrap_or_default()
    }
}

enum ServiceCommand {
    SetConfig(LightingConfig),
    Refresh,
    Shutdown,
}

struct KeyboardService {
    tx: Sender<ServiceCommand>,
    status: SharedStatus,
}

impl KeyboardService {
    fn spawn(initial: LightingConfig) -> Self {
        let (tx, rx) = mpsc::channel();
        let status = SharedStatus::new();
        let status_clone = status.clone();
        thread::spawn(move || worker_loop(rx, status_clone, initial));
        Self { tx, status }
    }

    fn apply(&self, config: LightingConfig) {
        let _ = self.tx.send(ServiceCommand::SetConfig(config));
    }

    fn refresh(&self) {
        let _ = self.tx.send(ServiceCommand::Refresh);
    }

    fn status(&self) -> DeviceStatus {
        self.status.snapshot()
    }
}

impl Drop for KeyboardService {
    fn drop(&mut self) {
        let _ = self.tx.send(ServiceCommand::Shutdown);
    }
}

fn worker_loop(rx: Receiver<ServiceCommand>, status: SharedStatus, mut config: LightingConfig) {
    let mut keyboard: Option<Keyboard> = None;
    let mut tick = 0_u64;
    let mut needs_apply = true;

    loop {
        let wait = Duration::from_millis(config.effect.frame_delay_ms(config.speed));
        match rx.recv_timeout(wait) {
            Ok(ServiceCommand::SetConfig(next)) => {
                config = next;
                tick = 0;
                needs_apply = true;
                continue;
            }
            Ok(ServiceCommand::Refresh) => {
                keyboard = None;
                tick = 0;
                needs_apply = true;
                continue;
            }
            Ok(ServiceCommand::Shutdown) => return,
            Err(mpsc::RecvTimeoutError::Disconnected) => return,
            Err(mpsc::RecvTimeoutError::Timeout) => {}
        }

        if keyboard.is_none() {
            match Keyboard::open() {
                Ok(found) => {
                    keyboard = Some(found);
                    status.set(DeviceStatus {
                        connected: true,
                        status_line: "Keyboard connected and ready".to_owned(),
                        last_error: None,
                    });
                    needs_apply = true;
                    tick = 0;
                }
                Err(err) => {
                    status.set(DeviceStatus {
                        connected: false,
                        status_line: "Waiting for a supported Lenovo 4-zone RGB keyboard"
                            .to_owned(),
                        last_error: Some(err.to_string()),
                    });
                    continue;
                }
            }
        }

        let Some(device) = keyboard.as_mut() else {
            continue;
        };

        let result = if config.effect.is_hardware() {
            if needs_apply {
                device.apply_hardware_effect(
                    config.effect,
                    config.speed,
                    config.brightness,
                    config.zone_colors,
                )
            } else {
                Ok(())
            }
        } else {
            let frame = software_frame(&config, tick);
            tick = tick.wrapping_add(1);
            device.apply_static_frame(config.brightness, frame)
        };

        match result {
            Ok(()) => {
                needs_apply = false;
                status.set(DeviceStatus {
                    connected: true,
                    status_line: format!("{} active", config.effect.label()),
                    last_error: None,
                });
            }
            Err(err) => {
                keyboard = None;
                status.set(DeviceStatus {
                    connected: false,
                    status_line: "Lost connection to the keyboard, retrying".to_owned(),
                    last_error: Some(err.to_string()),
                });
            }
        }
    }
}

#[derive(Clone, Debug, Serialize, Deserialize)]
struct Preset {
    name: String,
    lighting: LightingConfig,
}

#[derive(Clone, Debug, Serialize, Deserialize)]
struct AppSettings {
    current: LightingConfig,
    presets: Vec<Preset>,
}

impl Default for AppSettings {
    fn default() -> Self {
        Self {
            current: LightingConfig::default(),
            presets: vec![
                Preset {
                    name: "Warm Sweep".to_owned(),
                    lighting: LightingConfig::default(),
                },
                Preset {
                    name: "Matrix".to_owned(),
                    lighting: LightingConfig {
                        effect: EffectKind::ZoneWave,
                        speed: 3,
                        brightness: 2,
                        zone_colors: [
                            RgbColor::from_hex_const("#032B00"),
                            RgbColor::from_hex_const("#0B6E04"),
                            RgbColor::from_hex_const("#35D60A"),
                            RgbColor::from_hex_const("#9EF01A"),
                        ],
                    },
                },
                Preset {
                    name: "Blue Pulse".to_owned(),
                    lighting: LightingConfig {
                        effect: EffectKind::PulseBlend,
                        speed: 2,
                        brightness: 2,
                        zone_colors: [
                            RgbColor::from_hex_const("#0A1128"),
                            RgbColor::from_hex_const("#001F54"),
                            RgbColor::from_hex_const("#034078"),
                            RgbColor::from_hex_const("#1282A2"),
                        ],
                    },
                },
            ],
        }
    }
}

impl AppSettings {
    fn load() -> Self {
        let path = settings_path();
        let Ok(raw) = fs::read_to_string(path) else {
            return Self::default();
        };
        serde_json::from_str(&raw).unwrap_or_default()
    }

    fn save(&self) {
        let path = settings_path();
        if let Some(parent) = path.parent() {
            let _ = fs::create_dir_all(parent);
        }
        if let Ok(serialized) = serde_json::to_string_pretty(self) {
            let _ = fs::write(path, serialized);
        }
    }
}

fn settings_path() -> PathBuf {
    if let Some(project_dirs) = ProjectDirs::from("com", "codex", "LoqRgbStudio") {
        project_dirs.config_dir().join("settings.json")
    } else {
        PathBuf::from("loq-rgb-studio-settings.json")
    }
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum ApplyTarget {
    AllZones,
    Zone(usize),
}

impl ApplyTarget {
    fn label(self) -> &'static str {
        match self {
            Self::AllZones => "All zones",
            Self::Zone(0) => "Zone 1",
            Self::Zone(1) => "Zone 2",
            Self::Zone(2) => "Zone 3",
            Self::Zone(3) => "Zone 4",
            Self::Zone(_) => "Zone",
        }
    }
}

struct LoqRgbStudioApp {
    service: KeyboardService,
    settings: AppSettings,
    hex_inputs: [String; 4],
    global_hex: String,
    library_search: String,
    apply_target: ApplyTarget,
    preset_name: String,
}

impl LoqRgbStudioApp {
    fn new(cc: &eframe::CreationContext<'_>, settings: AppSettings) -> Self {
        configure_theme(&cc.egui_ctx);
        cc.egui_ctx.set_pixels_per_point(1.1);

        let service = KeyboardService::spawn(settings.current.clone());
        Self {
            service,
            hex_inputs: settings.current.zone_colors.map(|color| color.to_hex()),
            global_hex: settings.current.zone_colors[0].to_hex(),
            settings,
            library_search: String::new(),
            apply_target: ApplyTarget::AllZones,
            preset_name: "My preset".to_owned(),
        }
    }

    fn sync_hex_inputs(&mut self) {
        self.hex_inputs = self
            .settings
            .current
            .zone_colors
            .map(|color| color.to_hex());
        self.global_hex = self.settings.current.zone_colors[0].to_hex();
    }

    fn push_update(&mut self) {
        self.service.apply(self.settings.current.clone());
        self.settings.save();
    }

    fn set_all_zones(&mut self, color: RgbColor) {
        self.settings.current.zone_colors.fill(color);
        self.sync_hex_inputs();
        self.push_update();
    }

    fn apply_library_color(&mut self, color: RgbColor) {
        match self.apply_target {
            ApplyTarget::AllZones => self.set_all_zones(color),
            ApplyTarget::Zone(index) => {
                self.settings.current.zone_colors[index] = color;
                self.hex_inputs[index] = color.to_hex();
                self.push_update();
            }
        }
    }

    fn save_preset(&mut self) {
        let name = self.preset_name.trim();
        if name.is_empty() {
            return;
        }

        if let Some(existing) = self
            .settings
            .presets
            .iter_mut()
            .find(|preset| preset.name.eq_ignore_ascii_case(name))
        {
            existing.lighting = self.settings.current.clone();
        } else {
            self.settings.presets.push(Preset {
                name: name.to_owned(),
                lighting: self.settings.current.clone(),
            });
        }
        self.settings.save();
    }

    fn show_header(&mut self, ui: &mut Ui) {
        let status = self.service.status();
        Frame::new()
            .fill(Color32::from_rgb(18, 24, 32))
            .stroke(Stroke::new(1.0, Color32::from_rgb(45, 62, 78)))
            .corner_radius(CornerRadius::same(18))
            .inner_margin(Margin::same(18))
            .show(ui, |ui| {
                ui.horizontal(|ui| {
                    ui.vertical(|ui| {
                        ui.label(RichText::new("LOQ RGB Studio").size(30.0).strong().color(Color32::from_rgb(245, 247, 250)));
                        ui.label(
                            RichText::new(
                                "Modern control for Lenovo 4-zone RGB keyboards with reliable hex colors and extra software effects.",
                            )
                            .color(Color32::from_rgb(173, 184, 194)),
                        );
                    });
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        if ui.button("Reconnect keyboard").clicked() {
                            self.service.refresh();
                        }
                        let chip_color = if status.connected {
                            Color32::from_rgb(101, 214, 135)
                        } else {
                            Color32::from_rgb(255, 159, 67)
                        };
                        ui.add(
                            Button::new(RichText::new(if status.connected { "Connected" } else { "Waiting" }).color(Color32::BLACK))
                                .fill(chip_color)
                                .corner_radius(CornerRadius::same(12))
                                .stroke(Stroke::NONE),
                        );
                    });
                });
                ui.add_space(10.0);
                ui.label(RichText::new(status.status_line).color(Color32::from_rgb(207, 218, 228)));
                if let Some(error) = status.last_error {
                    ui.label(RichText::new(format!("Device note: {error}")).color(Color32::from_rgb(255, 159, 67)));
                }
            });
    }

    fn show_effect_controls(&mut self, ui: &mut Ui) {
        section_frame(
            ui,
            "Effects",
            "Built-in Lenovo modes plus software animations for a 4-zone board.",
            |ui| {
                Grid::new("effect_grid")
                    .num_columns(2)
                    .spacing([14.0, 10.0])
                    .show(ui, |ui| {
                        ui.label("Mode");
                        ComboBox::from_id_salt("effect_mode")
                            .selected_text(self.settings.current.effect.label())
                            .width(200.0)
                            .show_ui(ui, |ui| {
                                for effect in EffectKind::ALL {
                                    ui.selectable_value(
                                        &mut self.settings.current.effect,
                                        effect,
                                        effect.label(),
                                    );
                                }
                            });
                        ui.end_row();

                        ui.label("Brightness");
                        ui.add(
                            Slider::new(&mut self.settings.current.brightness, 1..=2).text("Level"),
                        );
                        ui.end_row();

                        ui.label("Speed");
                        ui.add(Slider::new(&mut self.settings.current.speed, 1..=4).text("Level"));
                        ui.end_row();
                    });

                ui.add_space(10.0);
                ui.label(
                    RichText::new(self.settings.current.effect.description())
                        .color(Color32::from_rgb(173, 184, 194)),
                );
                ui.add_space(10.0);
                ui.horizontal_wrapped(|ui| {
                    badge(ui, "Built-in", self.settings.current.effect.is_hardware());
                    badge(ui, "Software", !self.settings.current.effect.is_hardware());
                    badge(ui, "Hex-ready", true);
                    badge(ui, "4-zone", true);
                });
                ui.add_space(10.0);
                if ui.button("Apply blackout").clicked() {
                    self.settings.current.effect = EffectKind::Static;
                    self.set_all_zones(RgbColor::default());
                }
            },
        );
    }

    fn show_keyboard_preview(&mut self, ui: &mut Ui) {
        section_frame(
            ui,
            "Preview",
            "A quick visual map of the four zones before they hit the keyboard.",
            |ui| {
                ui.horizontal(|ui| {
                    for (index, color) in self.settings.current.zone_colors.iter().enumerate() {
                        Frame::new()
                            .fill(color.to_color32())
                            .stroke(Stroke::new(1.0, Color32::from_black_alpha(24)))
                            .corner_radius(CornerRadius::same(14))
                            .inner_margin(Margin::same(12))
                            .show(ui, |ui| {
                                ui.set_width(120.0);
                                ui.set_min_height(140.0);
                                ui.vertical_centered(|ui| {
                                    ui.add_space(38.0);
                                    ui.label(
                                        RichText::new(format!("Zone {}", index + 1))
                                            .strong()
                                            .color(text_on(color.to_color32())),
                                    );
                                    ui.label(
                                        RichText::new(color.to_hex())
                                            .color(text_on(color.to_color32())),
                                    );
                                });
                            });
                    }
                });
            },
        );
    }

    fn show_zone_editor(&mut self, ui: &mut Ui) {
        section_frame(
            ui,
            "Zones",
            "Hex accepts #RGB, #RRGGBB, or 0xRRGGBB and updates the device with the exact parsed value.",
            |ui| {
                for zone_index in 0..4 {
                    let mut zone = self.settings.current.zone_colors[zone_index];
                    let mut changed = false;
                    Frame::new()
                        .fill(Color32::from_rgb(21, 29, 39))
                        .stroke(Stroke::new(1.0, Color32::from_rgb(45, 62, 78)))
                        .corner_radius(CornerRadius::same(14))
                        .inner_margin(Margin::same(14))
                        .show(ui, |ui| {
                            ui.horizontal(|ui| {
                                ui.label(
                                    RichText::new(format!("Zone {}", zone_index + 1))
                                        .strong()
                                        .size(18.0),
                                );
                                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                                    if ui.button("Use for library target").clicked() {
                                        self.apply_target = ApplyTarget::Zone(zone_index);
                                    }
                                });
                            });

                            let mut srgb = zone.as_triplet();
                            if ui.color_edit_button_srgb(&mut srgb).changed() {
                                zone = RgbColor::new(srgb[0], srgb[1], srgb[2]);
                                self.hex_inputs[zone_index] = zone.to_hex();
                                changed = true;
                            }

                            let response = ui.add(
                                TextEdit::singleline(&mut self.hex_inputs[zone_index])
                                    .hint_text("#FF6B00"),
                            );
                            if response.changed() {
                                if let Some(parsed) = parse_hex_color(&self.hex_inputs[zone_index])
                                {
                                    zone = parsed;
                                    changed = true;
                                }
                            }

                            let valid = parse_hex_color(&self.hex_inputs[zone_index]).is_some();
                            ui.label(
                                RichText::new(if valid {
                                    format!("Parsed as {}", zone.to_hex())
                                } else {
                                    "Invalid hex code".to_owned()
                                })
                                .color(if valid {
                                    Color32::from_rgb(101, 214, 135)
                                } else {
                                    Color32::from_rgb(255, 107, 107)
                                }),
                            );
                        });
                    if changed {
                        self.settings.current.zone_colors[zone_index] = zone;
                        self.push_update();
                    }
                    ui.add_space(8.0);
                }

                ui.separator();
                ui.label(RichText::new("Fill all zones").strong());
                ui.horizontal(|ui| {
                    let mut srgb = self.settings.current.zone_colors[0].as_triplet();
                    if ui.color_edit_button_srgb(&mut srgb).changed() {
                        self.set_all_zones(RgbColor::new(srgb[0], srgb[1], srgb[2]));
                    }

                    let response =
                        ui.add(TextEdit::singleline(&mut self.global_hex).hint_text("#00D1FF"));
                    if response.changed() {
                        if let Some(parsed) = parse_hex_color(&self.global_hex) {
                            self.set_all_zones(parsed);
                        }
                    }
                });
            },
        );
    }

    fn show_color_library(&mut self, ui: &mut Ui) {
        section_frame(
            ui,
            "Hex Library",
            "Named color swatches for quick picks, then exact hex entry for fine control.",
            |ui| {
                ui.horizontal(|ui| {
                    ui.add(
                        TextEdit::singleline(&mut self.library_search)
                            .hint_text("Search color names or hex"),
                    );
                    ComboBox::from_id_salt("library_target")
                        .selected_text(self.apply_target.label())
                        .show_ui(ui, |ui| {
                            ui.selectable_value(
                                &mut self.apply_target,
                                ApplyTarget::AllZones,
                                ApplyTarget::AllZones.label(),
                            );
                            for zone in 0..4 {
                                ui.selectable_value(
                                    &mut self.apply_target,
                                    ApplyTarget::Zone(zone),
                                    ApplyTarget::Zone(zone).label(),
                                );
                            }
                        });
                });
                ui.add_space(8.0);

                ScrollArea::vertical().max_height(260.0).show(ui, |ui| {
                    for named in filtered_colors(&self.library_search) {
                        color_library_row(ui, named, || self.apply_library_color(named.color));
                    }
                });
            },
        );
    }

    fn show_presets(&mut self, ui: &mut Ui) {
        section_frame(
            ui,
            "Presets",
            "Save the current effect and all four zone colors, then reload them with one click.",
            |ui| {
                ui.horizontal(|ui| {
                    ui.add(TextEdit::singleline(&mut self.preset_name).hint_text("Preset name"));
                    if ui.button("Save current preset").clicked() {
                        self.save_preset();
                    }
                });

                ui.add_space(8.0);
                let presets = self.settings.presets.clone();
                let mut remove_index = None;
                for (index, preset) in presets.into_iter().enumerate() {
                    Frame::new()
                        .fill(Color32::from_rgb(21, 29, 39))
                        .stroke(Stroke::new(1.0, Color32::from_rgb(45, 62, 78)))
                        .corner_radius(CornerRadius::same(12))
                        .inner_margin(Margin::same(12))
                        .show(ui, |ui| {
                            ui.horizontal(|ui| {
                                ui.vertical(|ui| {
                                    ui.label(RichText::new(preset.name.clone()).strong());
                                    ui.label(
                                        RichText::new(format!(
                                            "{} | speed {} | brightness {}",
                                            preset.lighting.effect.label(),
                                            preset.lighting.speed,
                                            preset.lighting.brightness
                                        ))
                                        .color(Color32::from_rgb(173, 184, 194)),
                                    );
                                });
                                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                                    if ui.button("Delete").clicked() {
                                        remove_index = Some(index);
                                    }
                                    if ui.button("Load").clicked() {
                                        self.settings.current = preset.lighting.clone();
                                        self.sync_hex_inputs();
                                        self.push_update();
                                    }
                                });
                            });
                        });
                    ui.add_space(8.0);
                }

                if let Some(index) = remove_index {
                    self.settings.presets.remove(index);
                    self.settings.save();
                }
            },
        );
    }
}

impl eframe::App for LoqRgbStudioApp {
    fn update(&mut self, ctx: &Context, _frame: &mut eframe::Frame) {
        ctx.request_repaint_after(Duration::from_millis(16));

        let before = self.settings.current.clone();
        eframe::egui::CentralPanel::default()
            .frame(
                Frame::new()
                    .fill(Color32::from_rgb(10, 15, 21))
                    .inner_margin(Margin::same(18)),
            )
            .show(ctx, |ui| {
                self.show_header(ui);
                ui.add_space(16.0);
                ui.columns(2, |columns| {
                    columns[0].vertical(|ui| {
                        self.show_effect_controls(ui);
                        ui.add_space(14.0);
                        self.show_keyboard_preview(ui);
                        ui.add_space(14.0);
                        self.show_presets(ui);
                    });
                    columns[1].vertical(|ui| {
                        self.show_zone_editor(ui);
                        ui.add_space(14.0);
                        self.show_color_library(ui);
                    });
                });
            });

        if self.settings.current.effect != before.effect
            || self.settings.current.speed != before.speed
            || self.settings.current.brightness != before.brightness
        {
            self.push_update();
        }
    }
}

fn configure_theme(ctx: &Context) {
    let mut style = (*ctx.style()).clone();
    style.spacing.item_spacing = Vec2::new(10.0, 10.0);
    style.spacing.button_padding = Vec2::new(14.0, 10.0);
    style.visuals.widgets.noninteractive.bg_fill = Color32::from_rgb(20, 27, 36);
    style.visuals.widgets.inactive.bg_fill = Color32::from_rgb(24, 33, 43);
    style.visuals.widgets.hovered.bg_fill = Color32::from_rgb(34, 45, 58);
    style.visuals.widgets.active.bg_fill = Color32::from_rgb(239, 122, 59);
    style.visuals.widgets.open.bg_fill = Color32::from_rgb(34, 45, 58);
    style.visuals.selection.bg_fill = Color32::from_rgb(239, 122, 59);
    style.visuals.selection.stroke = Stroke::new(1.0, Color32::from_rgb(22, 28, 34));
    style.visuals.panel_fill = Color32::from_rgb(10, 15, 21);
    style.visuals.window_fill = Color32::from_rgb(14, 19, 26);
    style.visuals.extreme_bg_color = Color32::from_rgb(14, 19, 26);
    style.visuals.faint_bg_color = Color32::from_rgb(21, 29, 39);
    style.visuals.override_text_color = Some(Color32::from_rgb(232, 238, 242));
    ctx.set_style(style);
}

fn section_frame(ui: &mut Ui, title: &str, subtitle: &str, add_contents: impl FnOnce(&mut Ui)) {
    Frame::new()
        .fill(Color32::from_rgb(14, 19, 26))
        .stroke(Stroke::new(1.0, Color32::from_rgb(45, 62, 78)))
        .corner_radius(CornerRadius::same(18))
        .inner_margin(Margin::same(16))
        .show(ui, |ui| {
            ui.label(RichText::new(title).size(24.0).strong());
            ui.label(RichText::new(subtitle).color(Color32::from_rgb(173, 184, 194)));
            ui.add_space(12.0);
            add_contents(ui);
        });
}

fn badge(ui: &mut Ui, label: &str, active: bool) {
    let fill = if active {
        Color32::from_rgb(239, 122, 59)
    } else {
        Color32::from_rgb(38, 46, 58)
    };
    let text = if active {
        Color32::BLACK
    } else {
        Color32::from_rgb(207, 218, 228)
    };
    ui.add(
        Button::new(RichText::new(label).color(text))
            .fill(fill)
            .corner_radius(CornerRadius::same(12))
            .stroke(Stroke::NONE),
    );
}

fn color_library_row(ui: &mut Ui, named: NamedColor, mut on_click: impl FnMut()) {
    Frame::new()
        .fill(Color32::from_rgb(21, 29, 39))
        .stroke(Stroke::new(1.0, Color32::from_rgb(45, 62, 78)))
        .corner_radius(CornerRadius::same(12))
        .inner_margin(Margin::same(10))
        .show(ui, |ui| {
            ui.horizontal(|ui| {
                let swatch = Button::new(" ")
                    .min_size(Vec2::new(28.0, 28.0))
                    .fill(named.color.to_color32())
                    .corner_radius(CornerRadius::same(8))
                    .stroke(Stroke::NONE);
                if ui.add(swatch).clicked() {
                    on_click();
                }
                ui.vertical(|ui| {
                    ui.label(RichText::new(named.name).strong());
                    ui.label(
                        RichText::new(named.color.to_hex()).color(Color32::from_rgb(173, 184, 194)),
                    );
                });
                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                    if ui.button("Apply").clicked() {
                        on_click();
                    }
                });
            });
        });
    ui.add_space(6.0);
}

fn filtered_colors(search: &str) -> Vec<NamedColor> {
    let needle = search.trim().to_ascii_lowercase();
    NAMED_COLORS
        .iter()
        .copied()
        .filter(|named| {
            if needle.is_empty() {
                true
            } else {
                named.name.to_ascii_lowercase().contains(&needle)
                    || named.color.to_hex().to_ascii_lowercase().contains(&needle)
            }
        })
        .collect()
}

fn text_on(color: Color32) -> Color32 {
    let [r, g, b, _] = color.to_array();
    let brightness = (r as u32 * 299 + g as u32 * 587 + b as u32 * 114) / 1000;
    if brightness > 130 {
        Color32::from_rgb(22, 28, 34)
    } else {
        Color32::from_rgb(244, 246, 248)
    }
}
