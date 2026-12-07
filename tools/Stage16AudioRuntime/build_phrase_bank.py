import json
import pathlib
import time
import librosa
import numpy as np
import soundfile as sf
import torch
from faster_qwen3_tts import FasterQwen3TTS

BASE_MODEL = r"C:\Dwd\audio_runtime\models\Qwen3-TTS-12Hz-1.7B-Base"
MANIFEST_P = pathlib.Path(r"C:\Dwd\audio_runtime\real_refs\refs_manifest.json")
OUT_ROOT = pathlib.Path(r"C:\Dwd\DwdRender\work\neon-step1-unity\Assets\StreamingAssets\Stage16Audio\PhraseBank")
STITCH_DIR = pathlib.Path(r"C:\Dwd\DwdRender\work\neon-step1-unity\out_16_audio\r6_track_b")

ROLE_CALL = {
    0: ("洞幺呼叫", "呼叫呼叫呼叫"),
    1: ("洞两汇报", "洞两紧急呼叫"),
    2: ("拐两汇报", "呼叫呼叫，拐两告急"),
    3: ("拐四汇报", "拐四紧急呼叫"),
}

SLOTS_NORMAL = {
    "sector_close": "东侧阵地",
    "sector_mid": "坐标洞两拐",
    "sector_flank": "北侧高地",
    "tgt_armor": "发现敌装甲集群突进",
    "tgt_arty": "发现敌炮兵阵地",
    "tgt_clear": "目前一切正常",
    "tgt_kill": "敌指挥车已击毁",
    "act_hold": "继续警戒观察，完毕。",
    "act_smoke": "请求指示，完毕。",
    "act_fire": "请求炮火校准，完毕。",
    "act_push": "防线稳住，完毕。",
}

SLOTS_URGENT = {
    "sector_close": "我们遭遇袭击",
    "sector_mid": "重复，我们遭遇袭击",
    "sector_flank": "这边，呃，左翼防线",
    "tgt_armor": "大批敌重坦向我阵地突进",
    "tgt_arty": "我部遭敌重炮覆盖",
    "tgt_clear": "大批敌军正往阵地压进",
    "tgt_kill": "击毁敌先锋车一辆",
    "act_hold": "全员隐蔽，完毕！",
    "act_smoke": "请求炮火拦截，完毕！",
    "act_fire": "立刻火力覆盖，完毕！",
    "act_push": "弹药见底请求增援，完毕！",
}


def trim_tight(arr: np.ndarray, sr: int, thresh: float = 0.012, head_ms: int = 12, tail_ms: int = 20) -> np.ndarray:
    if arr.size == 0:
        return arr
    idx = np.where(np.abs(arr) > thresh)[0]
    if idx.size == 0:
        return arr
    s = max(0, int(idx[0]) - int(sr * head_ms / 1000))
    e = min(arr.size, int(idx[-1]) + int(sr * tail_ms / 1000))
    out = arr[s:e].copy()
    fade = min(len(out) // 4, int(sr * 0.005))
    if fade > 1:
        ramp = np.linspace(0.0, 1.0, fade, dtype=np.float32)
        out[:fade] *= ramp
        out[-fade:] *= ramp[::-1]
    return out


def stitch_test(files: list[pathlib.Path], gap_ms: int, crossfade_ms: int, out_wav: pathlib.Path):
    sr = 24000
    gap_n = int(sr * gap_ms / 1000)
    cf_n = int(sr * crossfade_ms / 1000)
    rng = np.random.default_rng(1606)
    room_gain = 0.004

    parts = []
    for i, fp in enumerate(files):
        seg, s_sr = sf.read(str(fp), dtype="float32")
        if s_sr != sr:
            seg = librosa.resample(seg, orig_sr=s_sr, target_sr=sr)
        if i == 0:
            parts.append(seg)
            continue
        prev = parts[-1]
        gap_buf = rng.normal(0.0, room_gain, size=gap_n).astype(np.float32)
        ov = min(cf_n, len(prev) // 3, len(gap_buf) // 2)
        if ov > 1:
            t = np.linspace(0.0, np.pi * 0.5, ov, dtype=np.float32)
            prev[-ov:] = prev[-ov:] * np.cos(t) + gap_buf[:ov] * np.sin(t)
            gap_buf = gap_buf[ov:]
        parts.append(gap_buf)

        ov2 = min(cf_n, len(gap_buf) // 2, len(seg) // 3)
        if ov2 > 1:
            t = np.linspace(0.0, np.pi * 0.5, ov2, dtype=np.float32)
            gap_buf[-ov2:] = gap_buf[-ov2:] * np.cos(t) + seg[:ov2] * np.sin(t)
            seg = seg[ov2:]
        parts.append(seg)

    full = np.concatenate(parts)
    pk = float(np.max(np.abs(full))) if len(full) else 1.0
    if pk > 1e-4:
        full = full * (0.82 / pk)
    out_wav.parent.mkdir(parents=True, exist_ok=True)
    sf.write(str(out_wav), full, sr, format="WAV", subtype="PCM_16")


def main():
    torch.backends.cuda.matmul.allow_tf32 = True
    torch.backends.cudnn.benchmark = False

    manifest = json.loads(MANIFEST_P.read_text(encoding="utf-8"))
    t0 = time.perf_counter()
    model = FasterQwen3TTS.from_pretrained(
        BASE_MODEL,
        device="cuda",
        dtype=torch.bfloat16,
        attn_implementation="sdpa",
    )

    prompts = {}
    for rk in ["r0", "r1", "r2", "r3"]:
        meta = manifest[rk]
        prompts[int(rk[1:])] = model.model.create_voice_clone_prompt(
            ref_audio=meta["wav"],
            ref_text=meta["ref_text"],
            x_vector_only_mode=False,
        )

    model.generate_voice_clone(
        text="收到。",
        language="Chinese",
        voice_clone_prompt=prompts[0],
        temperature=0.52,
        top_p=0.84,
        repetition_penalty=1.06,
    )
    print(f"PHRASE_BANK_WARMUP_OK sec={time.perf_counter()-t0:.2f}", flush=True)

    OUT_ROOT.mkdir(parents=True, exist_ok=True)
    total_files = 0
    total_bytes = 0
    for role_id in range(4):
        call_norm, call_urg = ROLE_CALL[role_id]
        for mood, slot_dict, call_text, stretch in [
            ("normal", SLOTS_NORMAL, call_norm, 1.06),
            ("urgent", SLOTS_URGENT, call_urg, 1.24),
        ]:
            folder = OUT_ROOT / f"r{role_id}_{mood}"
            folder.mkdir(parents=True, exist_ok=True)
            items = [("call", call_text)] + list(slot_dict.items())
            for slot_name, txt in items:
                out_p = folder / f"{slot_name}.wav"
                wavs, sr = model.generate_voice_clone(
                    text=txt,
                    language="Chinese",
                    voice_clone_prompt=prompts[role_id],
                    temperature=0.52,
                    top_p=0.84,
                    repetition_penalty=1.06,
                )
                arr = np.asarray(wavs[0], dtype=np.float32)
                arr = trim_tight(arr, sr)
                if stretch != 1.0 and len(arr) >= 2048:
                    arr = np.nan_to_num(librosa.effects.time_stretch(arr, rate=stretch))
                    arr = trim_tight(arr, sr)
                pk = float(np.max(np.abs(arr))) if len(arr) else 1.0
                if pk > 1e-4:
                    arr = arr * (0.78 / pk)
                sf.write(str(out_p), arr, sr, format="WAV", subtype="PCM_16")
                total_files += 1
                total_bytes += out_p.stat().st_size
            print(f"BAKED r{role_id}_{mood}: 12 clips", flush=True)

    readme_p = OUT_ROOT / "README_DROPIN_HUMAN.txt"
    readme_p.write_text(
        "Stage 16 R6 Track B PhraseBank (4 roles x 2 moods x 12 PLA proword slots = 96 WAVs, 24kHz Mono PCM16)\n"
        "Zero-VRAM (<5ms rule / ~500ms CPU LLM JSON slot-fill) modular tactical radio speech!\n"
        "Urgent tier baked at 1.24x pitch-preserving pace with 28ms gap splice.\n"
        "To upgrade to 100% real-human recordings with zero code edits, overwrite r{0..3}_{normal|urgent}/*.wav.\n",
        encoding="utf-8",
    )

    stitch_test(
        [
            OUT_ROOT / "r0_normal/call.wav",
            OUT_ROOT / "r0_normal/sector_close.wav",
            OUT_ROOT / "r0_normal/tgt_clear.wav",
            OUT_ROOT / "r0_normal/act_hold.wav",
        ],
        gap_ms=68,
        crossfade_ms=18,
        out_wav=STITCH_DIR / "stitch_test_normal.wav",
    )
    stitch_test(
        [
            OUT_ROOT / "r0_urgent/call.wav",
            OUT_ROOT / "r0_urgent/sector_close.wav",
            OUT_ROOT / "r0_urgent/tgt_armor.wav",
            OUT_ROOT / "r0_urgent/act_smoke.wav",
        ],
        gap_ms=28,
        crossfade_ms=16,
        out_wav=STITCH_DIR / "stitch_test_urgent.wav",
    )
    print(f"PHRASE_BANK_R6_DONE files={total_files} bytes={total_bytes} MB={total_bytes/1e6:.2f}", flush=True)


if __name__ == "__main__":
    main()
