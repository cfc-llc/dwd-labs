import os
import numpy as np
import soundfile as sf
from scipy import signal

RAW_DIR = r"C:\Users\gu011\.gemini\antigravity\brain\9ba60b02-3dbd-4092-9cf8-b22a9586a9b5\scratch\cc0_raw"
OUT_DIR = r"C:\Dwd\DwdRender\work\neon-step1-unity\Assets\StreamingAssets\Stage16Audio"
TARGET_SR = 44100


def load_mono_44k(rel_path: str) -> np.ndarray:
    path = os.path.join(RAW_DIR, rel_path)
    arr, sr = sf.read(path, dtype="float32", always_2d=True)
    m = arr.mean(axis=1)
    if sr != TARGET_SR:
        m = signal.resample_poly(m, TARGET_SR, sr).astype(np.float32)
    return m


def trim_head_and_cap(m: np.ndarray, max_sec: float = 2.2, head_thresh: float = 0.02) -> np.ndarray:
    pk = float(np.max(np.abs(m))) if len(m) else 0.0
    if pk <= 1e-6:
        return m
    idx = np.where(np.abs(m) > pk * head_thresh)[0]
    start = max(0, int(idx[0]) - int(0.004 * TARGET_SR)) if len(idx) else 0
    end = min(len(m), start + int(max_sec * TARGET_SR))
    out = m[start:end].copy()
    # Trim trailing dead silence (< 0.5% peak) keeping 80ms fade
    tail_idx = np.where(np.abs(out) > pk * 0.005)[0]
    if len(tail_idx):
        tend = min(len(out), int(tail_idx[-1]) + int(0.08 * TARGET_SR))
        out = out[:tend]
    fade = min(int(0.03 * TARGET_SR), len(out) // 4)
    if fade > 0:
        out[-fade:] *= np.linspace(1.0, 0.0, fade, dtype=np.float32)
    out = out / (float(np.max(np.abs(out))) + 1e-9) * 0.89
    return out


def check_broadband_fft(name: str, m: np.ndarray):
    # Measure tail spectral flatness (after 60ms) in 400-4500 Hz to verify zero pure-sine chirps
    tail = m[int(0.06 * TARGET_SR):] if len(m) > int(0.12 * TARGET_SR) else m
    spec = np.abs(np.fft.rfft(tail * np.hanning(len(tail)))) + 1e-12
    freqs = np.fft.rfftfreq(len(tail), 1.0 / TARGET_SR)
    mask = (freqs >= 400) & (freqs <= 4500)
    band = spec[mask]
    flat = float(np.exp(np.mean(np.log(band))) / np.mean(band))
    p2m = float(20.0 * np.log10(np.max(band) / (np.median(band) + 1e-12)))
    rms = float(np.sqrt(np.mean(m * m)))
    dur = len(m) / TARGET_SR
    print(f"CURATED {name:24s} dur={dur:.2f}s sr={TARGET_SR} rms={rms:.4f} tail_flat={flat:.3f} tail_p2m={p2m:.1f}dB")
    assert dur >= 0.15 and rms > 0.02, f"{name} invalid"
    assert flat >= 0.25 and p2m < 45.0, f"{name} failed broadband check (flat={flat:.3f}, p2m={p2m:.1f}dB)"


def main():
    os.makedirs(OUT_DIR, exist_ok=True)

    # Curate 4 ordnance blasts + 3 physical debris recordings (100% CC0 / Public Domain)
    # 1. 30mm autocannon crack: cannon_04.ogg (flat=0.790, p2m=15.9dB — crisp broadband blast)
    b30 = trim_head_and_cap(load_mono_44k(r"25-CC0-bang-sfx\cannon_04.ogg"), max_sec=0.95)
    # 2. 125mm tank cannon: cannon_01.ogg (flat=0.758, p2m=20.8dB)
    b125 = trim_head_and_cap(load_mono_44k(r"25-CC0-bang-sfx\cannon_01.ogg"), max_sec=1.35)
    # 3. 155mm howitzer: cannon_fire.ogg (real cannon discharge boom + tail, flat=0.428, p2m=29.7dB)
    b155 = trim_head_and_cap(load_mono_44k("cannon_fire.ogg"), max_sec=2.10)
    # 4. Fuel depot cook-off: cannon_hit.ogg layered with chunky rumble (flat=0.683, p2m=23.5dB)
    hit_raw = trim_head_and_cap(load_mono_44k("cannon_hit.ogg"), max_sec=2.35)
    chunk_raw = trim_head_and_cap(load_mono_44k("Chunky_Explosion.mp3"), max_sec=2.35)
    n_fuel = max(len(hit_raw), len(chunk_raw))
    bfuel = np.zeros(n_fuel, dtype=np.float32)
    bfuel[:len(hit_raw)] += hit_raw * 0.72
    bfuel[:len(chunk_raw)] += chunk_raw * 0.55
    bfuel = trim_head_and_cap(bfuel, max_sec=2.35)

    # 5. Steel ricochet/shrapnel clatter: 100-CC0-SFX_0/metal_02.ogg + metal_11.ogg staggered (both flat>0.72, p2m<=20.5)
    m2 = trim_head_and_cap(load_mono_44k(r"100-CC0-SFX_0\metal_02.ogg"), max_sec=0.45)
    m11 = trim_head_and_cap(load_mono_44k(r"100-CC0-SFX_0\metal_11.ogg"), max_sec=0.45)
    dsteel = np.zeros(len(m2) + int(0.14 * TARGET_SR) + len(m11), dtype=np.float32)
    dsteel[:len(m2)] += m2 * 0.85
    off_s = int(0.11 * TARGET_SR)
    dsteel[off_s:off_s + len(m11)] += m11 * 0.60
    dsteel = trim_head_and_cap(dsteel, max_sec=0.75)

    # 6. Concrete rubble scatter: hit_01.ogg + hit_02.ogg + hit_03.ogg staggered (real broadband impacts)
    h1 = trim_head_and_cap(load_mono_44k(r"100-CC0-SFX_0\hit_01.ogg"), max_sec=0.35)
    h2 = trim_head_and_cap(load_mono_44k(r"100-CC0-SFX_0\hit_02.ogg"), max_sec=0.35)
    h3 = trim_head_and_cap(load_mono_44k(r"100-CC0-SFX_0\hit_03.ogg"), max_sec=0.45)
    dconc = np.zeros(int(0.65 * TARGET_SR) + len(h3), dtype=np.float32)
    dconc[:len(h1)] += h1 * 0.85
    dconc[int(0.09 * TARGET_SR):int(0.09 * TARGET_SR) + len(h2)] += h2 * 0.72
    dconc[int(0.23 * TARGET_SR):int(0.23 * TARGET_SR) + len(h3)] += h3 * 0.55
    dconc = trim_head_and_cap(dconc, max_sec=0.90)

    # 7. Water splash cascade: CC0 splash_01.ogg + staggered splash_02.ogg + splash_01 pitch-varied tail
    sp1 = trim_head_and_cap(load_mono_44k(r"100-CC0-SFX_0\splash_01.ogg"), max_sec=0.80)
    sp2 = trim_head_and_cap(load_mono_44k(r"100-CC0-SFX_0\splash_02.ogg"), max_sec=0.75)
    sp3 = trim_head_and_cap(signal.resample_poly(sp1, 5, 4).astype(np.float32), max_sec=0.85)
    n_wat = max(len(sp1) + int(0.45 * TARGET_SR), int(0.32 * TARGET_SR) + len(sp3))
    dwater = np.zeros(n_wat, dtype=np.float32)
    dwater[:len(sp1)] += sp1 * 0.78
    if int(0.14 * TARGET_SR) + len(sp2) <= n_wat:
        dwater[int(0.14 * TARGET_SR):int(0.14 * TARGET_SR) + len(sp2)] += sp2 * 0.68
    if int(0.32 * TARGET_SR) + len(sp3) <= n_wat:
        dwater[int(0.32 * TARGET_SR):int(0.32 * TARGET_SR) + len(sp3)] += sp3 * 0.45
    dwater = trim_head_and_cap(dwater, max_sec=1.25)

    outputs = [
        ("cc0_blast_30mm.wav", b30),
        ("cc0_blast_125mm.wav", b125),
        ("cc0_blast_155mm.wav", b155),
        ("cc0_blast_fuel.wav", bfuel),
        ("cc0_debris_steel.wav", dsteel),
        ("cc0_debris_concrete.wav", dconc),
        ("cc0_debris_water.wav", dwater),
    ]
    for fn, pcm in outputs:
        check_broadband_fft(fn, pcm)
        sf.write(os.path.join(OUT_DIR, fn), pcm, TARGET_SR, format="WAV", subtype="PCM_16")

    licenses_txt = """Stage 16 Physical Audio Lab - Curated CC0 / Public Domain Dry Samples (44100 Hz PCM16 Mono)
All sources below are verified CC0 1.0 Universal (Public Domain Dedication) or Public Domain:

1. cc0_blast_30mm.wav / cc0_blast_125mm.wav:
   Source: https://opengameart.org/content/25-cc0-bang-sfx (cannon_04.ogg, cannon_01.ogg)
   License: CC0 1.0 Public Domain

2. cc0_blast_155mm.wav:
   Source: https://opengameart.org/content/cannon-fire (cannon_fire.ogg)
   License: CC0 1.0 Public Domain

3. cc0_blast_fuel.wav:
   Source: https://opengameart.org/content/cannon-hit (cannon_hit.ogg) + https://opengameart.org/content/chunky-explosion (Chunky Explosion.mp3)
   License: CC0 1.0 Public Domain

4. cc0_debris_steel.wav / cc0_debris_concrete.wav:
   Source: https://opengameart.org/content/100-cc0-sfx (metal_02.ogg, metal_11.ogg, hit_01..03.ogg)
   License: CC0 1.0 Public Domain

5. cc0_debris_water.wav:
   Source: https://opengameart.org/content/100-cc0-sfx (splash_01.ogg, splash_02.ogg)
   License: CC0 1.0 Public Domain
"""
    with open(os.path.join(OUT_DIR, "LICENSES.txt"), "w", encoding="utf-8") as f:
        f.write(licenses_txt)
    print("ALL_CURATED_OK", len(outputs))


if __name__ == "__main__":
    main()
