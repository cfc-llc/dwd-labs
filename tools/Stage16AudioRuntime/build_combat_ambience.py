import json
import pathlib
import time
import librosa
import numpy as np
import scipy.signal as sps
import soundfile as sf
import torch
from faster_qwen3_tts import FasterQwen3TTS

BASE_MODEL = r"C:\Dwd\audio_runtime\models\Qwen3-TTS-12Hz-1.7B-Base"
MANIFEST_P = pathlib.Path(r"C:\Dwd\audio_runtime\real_refs\refs_manifest.json")
STAGE16_DIR = pathlib.Path(r"C:\Dwd\DwdRender\work\neon-step1-unity\Assets\StreamingAssets\Stage16Audio")
OUT_DIR = STAGE16_DIR / "Ambience"
OUT_DIR.mkdir(parents=True, exist_ok=True)

SR = 24000
LOOP_SEC = 8.0
N_SAMPLES = int(SR * LOOP_SEC)

SHOUTS = [
    ("r2", "快压制右边！", 0.55),
    ("r3", "趴下！迫击炮！", 1.95),
    ("r1", "左翼有车！快打烟！", 3.35),
    ("r2", "换弹！掩护我！", 4.65),
    ("r3", "别露头！机枪压过来了！", 5.85),
    ("r1", "快隐蔽！", 7.05),
]


def trim_tight(arr: np.ndarray, sr: int, thresh: float = 0.012) -> np.ndarray:
    idx = np.where(np.abs(arr) > thresh)[0]
    if idx.size == 0:
        return arr
    return arr[max(0, int(idx[0]) - 240):min(len(arr), int(idx[-1]) + 360)]


def butter_lp(x: np.ndarray, sr: int, cutoff: float, order: int = 3) -> np.ndarray:
    sos = sps.butter(order, min(cutoff, sr * 0.45) / (sr * 0.5), btype="low", output="sos")
    return sps.sosfilt(sos, x).astype(np.float32)


def butter_hp(x: np.ndarray, sr: int, cutoff: float, order: int = 2) -> np.ndarray:
    sos = sps.butter(order, max(20.0, cutoff) / (sr * 0.5), btype="high", output="sos")
    return sps.sosfilt(sos, x).astype(np.float32)


def synth_broadband_shot(rng: np.random.Generator, sr: int, distant: bool = False) -> np.ndarray:
    """Purely broadband gunshot crack + chamber thump + canyon scatter (zero sine tones)."""
    dur = 0.24 if not distant else 0.34
    n = int(sr * dur)
    t = np.arange(n, dtype=np.float32) / sr
    w = rng.normal(0.0, 1.0, size=n).astype(np.float32)
    # 1. Supersonic broadband crack (~3ms decay)
    crack_env = np.exp(-t * (420.0 if not distant else 180.0))
    crack = butter_hp(w * crack_env, sr, 950.0) * (1.10 if not distant else 0.45)
    # 2. Muzzle/breech broadband thump (~25ms)
    thump_env = np.exp(-t * (55.0 if not distant else 32.0))
    thump = butter_lp(w * thump_env, sr, 720.0 if not distant else 460.0) * 1.45
    # 3. Short outdoor tail scatter
    tail_env = np.exp(-t * (14.0 if not distant else 9.0)) * np.clip(t / 0.015, 0.0, 1.0)
    tail = butter_lp(rng.normal(0.0, 1.0, size=n).astype(np.float32) * tail_env, sr, 2400.0 if not distant else 1200.0) * 0.38
    shot = crack + thump + tail
    pk = float(np.max(np.abs(shot))) + 1e-6
    return (shot / pk).astype(np.float32)


def add_at(dst: np.ndarray, src: np.ndarray, start_idx: int, gain: float):
    n = len(dst)
    for i in range(len(src)):
        dst[(start_idx + i) % n] += src[i] * gain


def main():
    torch.backends.cuda.matmul.allow_tf32 = True
    torch.backends.cudnn.benchmark = False

    manifest = json.loads(MANIFEST_P.read_text(encoding="utf-8"))
    model = FasterQwen3TTS.from_pretrained(
        BASE_MODEL,
        device="cuda",
        dtype=torch.bfloat16,
        attn_implementation="sdpa",
    )
    prompts = {}
    for rk in ["r1", "r2", "r3"]:
        meta = manifest[rk]
        prompts[rk] = model.model.create_voice_clone_prompt(
            ref_audio=meta["wav"],
            ref_text=meta["ref_text"],
            x_vector_only_mode=False,
        )
    model.generate_voice_clone(text="快！", language="Chinese", voice_clone_prompt=prompts["r2"], temperature=0.55)

    offaxis_clips = []
    for rk, txt, pos_sec in SHOUTS:
        wavs, sr = model.generate_voice_clone(
            text=txt,
            language="Chinese",
            voice_clone_prompt=prompts[rk],
            temperature=0.58,
            top_p=0.88,
            repetition_penalty=1.06,
        )
        arr = trim_tight(np.asarray(wavs[0], dtype=np.float32), sr)
        if len(arr) > int(0.15 * sr):
            arr = librosa.effects.time_stretch(arr, rate=1.22)
        if sr != SR:
            arr = librosa.resample(arr, orig_sr=sr, target_sr=SR)
        # Off-axis muffled room smear (18ms short reflection + 1750 Hz LPF)
        arr = butter_lp(arr, SR, 1750.0, order=3)
        arr = butter_hp(arr, SR, 280.0, order=2)
        d_n = int(0.018 * SR)
        padded = np.zeros(len(arr) + d_n, dtype=np.float32)
        padded[:len(arr)] += arr
        padded[d_n:] += arr * 0.28
        pk = float(np.max(np.abs(padded))) + 1e-6
        offaxis_clips.append((padded / pk, pos_sec, txt))
        print(f"OFFAXIS_SHOUT {rk} '{txt}' dur={len(padded)/SR:.2f}s", flush=True)

    # Extra cabin crew shout
    wavs_c, sr_c = model.generate_voice_clone(
        text="装填好了！",
        language="Chinese",
        voice_clone_prompt=prompts["r3"],
        temperature=0.55,
    )
    crew_arr = trim_tight(np.asarray(wavs_c[0], dtype=np.float32), sr_c)
    crew_arr = librosa.effects.time_stretch(crew_arr, rate=1.18)
    crew_arr = butter_lp(crew_arr, SR, 1500.0, order=3)
    crew_arr = crew_arr / (float(np.max(np.abs(crew_arr))) + 1e-6)

    rng = np.random.default_rng(1606)

    # 1. amb_patrol_wind.wav: calm desert breeze + faint distant engine rumble
    wind_raw = rng.normal(0.0, 1.0, size=N_SAMPLES).astype(np.float32)
    wind = butter_lp(wind_raw, SR, 480.0, order=2) * 0.08
    # Slow gust modulation (period 4s/8s exact integer harmonics -> seamless loop!)
    tt = np.arange(N_SAMPLES, dtype=np.float32) / SR
    gust = 0.65 + 0.35 * np.sin(2.0 * np.pi * tt / 4.0)
    wind = wind * gust
    sf.write(str(OUT_DIR / "amb_patrol_wind.wav"), np.clip(wind, -0.8, 0.8), SR, format="WAV", subtype="PCM_16")

    # 2. amb_firefight_panic.wav: realistic automatic bursts + distant muffled CC0 artillery + off-axis squad chatter
    ff = butter_lp(rng.normal(0.0, 1.0, size=N_SAMPLES).astype(np.float32), SR, 650.0) * 0.035

    # Rifle & MG bursts (non-tonal broadband shots at 620-680 RPM spacing)
    burst_starts = [0.15, 1.25, 2.35, 3.80, 5.10, 6.45]
    for bs in burst_starts:
        rounds = int(rng.integers(4, 8))
        step_s = float(rng.uniform(0.086, 0.102))
        distant = rng.random() < 0.45
        gain = float(rng.uniform(0.22, 0.40) if distant else rng.uniform(0.42, 0.62))
        for r in range(rounds):
            sh = synth_broadband_shot(rng, SR, distant=distant)
            idx = int((bs + r * step_s) * SR)
            add_at(ff, sh, idx, gain * float(rng.uniform(0.85, 1.10)))

    # 2 distant muffled CC0 artillery thumps from cc0_blast_155mm.wav
    cc0_path = STAGE16_DIR / "cc0_blast_155mm.wav"
    if cc0_path.exists():
        b_pcm, b_sr = sf.read(str(cc0_path), dtype="float32")
        if b_pcm.ndim > 1:
            b_pcm = b_pcm[:, 0]
        if b_sr != SR:
            b_pcm = librosa.resample(b_pcm, orig_sr=b_sr, target_sr=SR)
        b_muffled = butter_lp(b_pcm[:int(2.0 * SR)], SR, 440.0, order=3)
        b_muffled = b_muffled / (float(np.max(np.abs(b_muffled))) + 1e-6)
        add_at(ff, b_muffled, int(1.60 * SR), 0.58)
        add_at(ff, b_muffled, int(5.40 * SR), 0.44)

    # Layer staggered off-axis muffled teammate shouts
    for clip, pos_sec, _txt in offaxis_clips:
        add_at(ff, clip, int(pos_sec * SR), 0.42)

    pk_ff = float(np.max(np.abs(ff))) + 1e-6
    ff = (ff / pk_ff) * 0.72
    sf.write(str(OUT_DIR / "amb_firefight_panic.wav"), np.clip(ff, -0.95, 0.95), SR, format="WAV", subtype="PCM_16")

    # 3. amb_armored_cabin.wav: heavy armored diesel rumble + turret servo + crew shouts
    cab_n = rng.normal(0.0, 1.0, size=N_SAMPLES).astype(np.float32)
    diesel = butter_lp(cab_n, SR, 180.0, order=3) * 0.55
    # Broadband-modulated chug at ~14 Hz (integer loop frequency -> seamless)
    chug = 0.65 + 0.35 * np.sin(2.0 * np.pi * 14.0 * tt)
    cab = diesel * chug + butter_lp(rng.normal(0.0, 1.0, size=N_SAMPLES).astype(np.float32), SR, 1200.0) * 0.04
    add_at(cab, crew_arr, int(1.8 * SR), 0.32)
    add_at(cab, offaxis_clips[0][0], int(5.2 * SR), 0.28)
    cab = (cab / (float(np.max(np.abs(cab))) + 1e-6)) * 0.65
    sf.write(str(OUT_DIR / "amb_armored_cabin.wav"), np.clip(cab, -0.95, 0.95), SR, format="WAV", subtype="PCM_16")

    for fn in ["amb_patrol_wind.wav", "amb_firefight_panic.wav", "amb_armored_cabin.wav"]:
        x, _ = sf.read(str(OUT_DIR / fn), dtype="float32")
        rms = float(np.sqrt(np.mean(x * x)))
        print(f"BAKED_AMB {fn}: dur={len(x)/SR:.2f}s rms={rms:.4f} peak={np.max(np.abs(x)):.3f}", flush=True)


if __name__ == "__main__":
    main()
