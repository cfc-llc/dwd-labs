import argparse
import gc
import io
import json
import os
import pathlib
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import librosa
import numpy as np
import psutil
import sherpa_onnx
import soundfile as sf

KOKORO_DIR = r"C:\Dwd\audio_runtime\models\kokoro-multi-lang-v1_1"
QWEN_BASE_DIR = r"C:\Dwd\audio_runtime\models\Qwen3-TTS-12Hz-1.7B-Base"
QWEN_VD_DIR = r"C:\Dwd\audio_runtime\models\Qwen3-TTS-12Hz-1.7B-VoiceDesign"
REFS_MANIFEST = pathlib.Path(r"C:\Dwd\audio_runtime\real_refs\refs_manifest.json")

KOKORO_SPEAKERS = {
    0: (58, "kokoro_sid58_veteran"),
    1: (45, "kokoro_sid45_spotter_f"),
    2: (75, "kokoro_sid75_assault"),
    3: (99, "kokoro_sid99_tanker"),
}

KOKORO_SPEED = {
    "calm": 0.96,
    "alert": 1.06,
    "panic": 1.18,
    "desperate": 1.12,
    "victory": 1.06,
}

QWEN_VD_ROLES = {
    0: "35岁普通中国男性，标准普通话毫无方言口音，男中低音音色稳定干实，像一线军官对着对讲机直接说话，绝对不要播音腔或朗诵腔。",
    1: "28岁普通中国女性，标准普通话毫无方言口音，清晰偏中性的正常成年女声，像前线观察员现场对讲，绝对不要播音腔或演戏感。",
    2: "24岁普通中国青年男性，标准普通话毫无方言口音，标准青年男声偏硬朗，实战急促说话，绝无朗诵腔或舞台腔。",
    3: "33岁普通中国男性，标准普通话毫无方言口音，声线略粗哑厚实低沉，像装甲车长在噪音环境压低咽喉发话，绝无播音腔。",
}

QWEN_VD_EMOTIONS = {
    "calm": "平淡简短汇报，语速略偏快，咬字务实直白，像例行无线电报平安，不拖腔不朗诵。",
    "alert": "专注急促通报敌情，语速较快，干脆利落不拖音，保持克制实战口吻。",
    "panic": "现场突然遭重火力袭击，语速很快、语气紧绷急迫、字句贴在一起往外冲，像真人在炮火边抓着话筒急呼，绝不拖音朗诵、不夸张哭腔。",
    "desperate": "防线濒危、喘气偏短、嗓音压紧微哑，语速快而急迫地求援，写实克制不拉长音。",
    "victory": "短暂确认敌车击毁，语速轻快、简短笃定，不拖腔不喊口号。",
}

EMO_RATE = {
    "calm": 1.00,
    "alert": 1.12,
    "panic": 1.26,
    "desperate": 1.20,
    "victory": 1.08,
}

EMO_SEED_OFFSET = {"calm": 0, "alert": 1, "panic": 2, "desperate": 3, "victory": 4}

QWEN_VD_EN_ROLE = "30 year old American male soldier speaking fast on tactical VHF radio, terse urgent military cadence, zero theatrical narration."


def trim_silence(arr: np.ndarray, sr: int, thresh: float = 0.008, pad_ms: int = 50) -> np.ndarray:
    if arr.size == 0:
        return arr
    idx = np.where(np.abs(arr) > thresh)[0]
    if idx.size == 0:
        return arr
    pad = int(sr * pad_ms / 1000)
    return arr[max(0, int(idx[0]) - pad):min(arr.size, int(idx[-1]) + pad)]


class TtsRuntime:
    def __init__(self, preload_qwen: bool = False):
        self.kokoro_lock = threading.Lock()
        self.qwen_lock = threading.Lock()
        self.kokoro = None
        self.kokoro_ready = False
        self.qwen = None
        self.qwen_mode = None  # "clone" | "vd"
        self.clone_prompts = {}
        self.qwen_ready = False
        self.qwen_loading = False
        self.qwen_error = ""
        self.torch = None
        self.last_stream_stats = {
            "ttfa_ms": 0.0,
            "total_ms": 0.0,
            "audio_sec": 0.0,
            "rtf": 0.0,
            "vram_mb": 0.0,
            "speaker": "-",
            "engine": "-",
        }

        self._load_kokoro()
        if preload_qwen:
            self.qwen_loading = True
            threading.Thread(target=lambda: self._ensure_qwen("clone"), daemon=True).start()

    def _load_kokoro(self):
        cfg = sherpa_onnx.OfflineTtsConfig(
            model=sherpa_onnx.OfflineTtsModelConfig(
                kokoro=sherpa_onnx.OfflineTtsKokoroModelConfig(
                    model=os.path.join(KOKORO_DIR, "model.onnx"),
                    voices=os.path.join(KOKORO_DIR, "voices.bin"),
                    tokens=os.path.join(KOKORO_DIR, "tokens.txt"),
                    data_dir=os.path.join(KOKORO_DIR, "espeak-ng-data"),
                    dict_dir=os.path.join(KOKORO_DIR, "dict"),
                    lexicon=f"{os.path.join(KOKORO_DIR, 'lexicon-us-en.txt')},{os.path.join(KOKORO_DIR, 'lexicon-zh.txt')}",
                ),
                num_threads=4,
                provider="cpu",
            ),
            rule_fsts=(
                f"{os.path.join(KOKORO_DIR, 'date-zh.fst')},"
                f"{os.path.join(KOKORO_DIR, 'number-zh.fst')},"
                f"{os.path.join(KOKORO_DIR, 'phone-zh.fst')}"
            ),
        )
        self.kokoro = sherpa_onnx.OfflineTts(cfg)
        self.kokoro_ready = True
        print(f"[tts_server] Kokoro ready: speakers={self.kokoro.num_speakers}, sr={self.kokoro.sample_rate}", flush=True)

    def _ensure_qwen(self, target_mode: str = "clone"):
        target_mode = "vd" if target_mode == "vd" else "clone"
        with self.qwen_lock:
            if self.qwen_ready and self.qwen is not None and self.qwen_mode == target_mode:
                self.qwen_loading = False
                return
            self.qwen_loading = True
            self.qwen_ready = False
            try:
                import torch
                from faster_qwen3_tts import FasterQwen3TTS

                torch.backends.cuda.matmul.allow_tf32 = True
                torch.backends.cudnn.benchmark = False
                self.torch = torch

                if self.qwen is not None:
                    self.clone_prompts.clear()
                    del self.qwen
                    self.qwen = None
                    gc.collect()
                    if torch.cuda.is_available():
                        torch.cuda.empty_cache()

                t0 = time.perf_counter()
                model_dir = QWEN_BASE_DIR if target_mode == "clone" else QWEN_VD_DIR
                self.qwen = FasterQwen3TTS.from_pretrained(
                    model_dir,
                    device="cuda",
                    dtype=torch.bfloat16,
                    attn_implementation="sdpa",
                )

                if target_mode == "clone":
                    manifest = json.loads(REFS_MANIFEST.read_text(encoding="utf-8"))
                    self.clone_prompts = {}
                    for rk in ["r0", "r1", "r2", "r3", "en"]:
                        meta = manifest[rk]
                        self.clone_prompts[rk] = self.qwen.model.create_voice_clone_prompt(
                            ref_audio=meta["wav"],
                            ref_text=meta["ref_text"],
                            x_vector_only_mode=False,
                        )
                    # Warmup predictor + talker CUDA graphs in streaming mode
                    for _c, _sr, _tm in self.qwen.generate_voice_clone_streaming(
                        text="收到，明白。",
                        language="Chinese",
                        voice_clone_prompt=self.clone_prompts["r0"],
                        chunk_size=8,
                        temperature=0.60,
                        top_p=0.88,
                        repetition_penalty=1.06,
                    ):
                        pass
                else:
                    for _c, _sr, _tm in self.qwen.generate_voice_design_streaming(
                        text="收到，明白。",
                        language="Chinese",
                        instruct=f"{QWEN_VD_ROLES[0]} {QWEN_VD_EMOTIONS['alert']}",
                        chunk_size=8,
                        temperature=0.46,
                        top_p=0.80,
                        repetition_penalty=1.06,
                    ):
                        pass

                # Pre-compile numba/librosa time_stretch once at load so Chunk #1 pays zero JIT delay
                _ = librosa.effects.time_stretch(np.zeros(4096, dtype=np.float32), rate=1.20, n_fft=1024, hop_length=256)

                self.qwen_mode = target_mode
                vram_mb = torch.cuda.max_memory_allocated() / 1e6 if torch.cuda.is_available() else 0.0
                self.qwen_ready = True
                self.qwen_error = ""
                print(
                    f"[tts_server] Qwen3-1.7B ({target_mode}) CUDA-Graph ready in {time.perf_counter() - t0:.2f}s (VRAM={vram_mb:.1f} MB)",
                    flush=True,
                )
            except Exception as ex:
                self.qwen_error = str(ex)
                self.qwen_ready = False
                print(f"[tts_server] Qwen3-1.7B ({target_mode}) load FAILED: {ex}", flush=True)
                raise
            finally:
                self.qwen_loading = False

    def _normalize_engine(self, engine: str) -> str:
        e = (engine or "qwen_clone").lower()
        if e in ("qwen", "qwen_clone", "clone", "base"):
            return "qwen_clone"
        if e in ("qwen_vd", "vd", "voicedesign"):
            return "qwen_vd"
        return "kokoro"

    def stream_chunks(self, engine: str, role_id: int, emotion: str, text: str, lang: str = "Chinese"):
        eng = self._normalize_engine(engine)
        role_id = max(0, min(3, int(role_id)))
        emo = emotion if emotion in QWEN_VD_EMOTIONS else "alert"
        use_en = str(lang or "").lower().startswith("en")
        text = (text or "").strip() or ("Copy, moving out." if use_en else "收到，报告完毕。")

        if eng == "kokoro":
            sid, spk_tag = KOKORO_SPEAKERS[role_id]
            spd = KOKORO_SPEED.get(emo, 1.06)
            with self.kokoro_lock:
                t0 = time.perf_counter()
                audio = self.kokoro.generate(text, sid=sid, speed=spd)
                lat_ms = (time.perf_counter() - t0) * 1000.0
            sr = int(audio.sample_rate)
            arr = trim_silence(np.asarray(audio.samples, dtype=np.float32), sr)
            arr = np.clip(arr, -0.95, 0.95)
            yield arr, sr, lat_ms, spk_tag, "kokoro", 0.0
            return

        target_mode = "clone" if eng == "qwen_clone" else "vd"
        self._ensure_qwen(target_mode)
        rate = EMO_RATE.get(emo, 1.0)
        with self.qwen_lock:
            t0 = time.perf_counter()
            if target_mode == "clone":
                rk = "en" if use_en else f"r{role_id}"
                spk_tag = f"qwen17b_clone_{rk}"
                used_engine = "qwen17b_clone"
                gen = self.qwen.generate_voice_clone_streaming(
                    text=text,
                    language="English" if use_en else "Chinese",
                    voice_clone_prompt=self.clone_prompts[rk],
                    chunk_size=8,
                    temperature=0.55,
                    top_p=0.84,
                    repetition_penalty=1.06,
                )
            else:
                # Deterministic role+emotion seed stabilizes VoiceDesign across repeated playbacks
                seed = 1600 + role_id * 101 + (EMO_SEED_OFFSET.get(emo, 1) & 1)
                self.torch.manual_seed(seed)
                if self.torch.cuda.is_available():
                    self.torch.cuda.manual_seed_all(seed)
                spk_tag = "qwen17b_vd_en" if use_en else f"qwen17b_vd_r{role_id}"
                used_engine = "qwen17b_vd"
                instr = QWEN_VD_EN_ROLE if use_en else f"{QWEN_VD_ROLES[role_id]} {QWEN_VD_EMOTIONS[emo]}"
                gen = self.qwen.generate_voice_design_streaming(
                    text=text,
                    language="English" if use_en else "Chinese",
                    instruct=instr,
                    chunk_size=8,
                    temperature=0.46,
                    top_p=0.80,
                    repetition_penalty=1.06,
                )

            vram_mb = self.torch.cuda.max_memory_allocated() / 1e6 if self.torch.cuda.is_available() else 0.0
            for chunk, sr, _timing in gen:
                arr = np.asarray(chunk, dtype=np.float32)
                if arr.size == 0:
                    continue
                if rate != 1.0 and len(arr) >= 3072:
                    arr = np.nan_to_num(librosa.effects.time_stretch(arr, rate=rate, n_fft=1024, hop_length=256)).astype(np.float32)
                    fade = min(len(arr) // 10, int(sr * 0.002))
                    if fade > 1:
                        r_fade = np.linspace(0.0, 1.0, fade, dtype=np.float32)
                        arr[:fade] *= r_fade
                        arr[-fade:] *= r_fade[::-1]
                arr = np.clip(arr, -0.95, 0.95)
                if arr.size == 0:
                    continue
                elapsed_ms = (time.perf_counter() - t0) * 1000.0
                yield arr, int(sr), elapsed_ms, spk_tag, used_engine, vram_mb

    def synthesize(self, engine: str, role_id: int, emotion: str, text: str, lang: str = "Chinese"):
        t0 = time.perf_counter()
        chunks = []
        ttfa_ms = None
        sr = 24000
        speaker_tag = "-"
        used_engine = "-"
        vram_mb = 0.0
        for arr, s_sr, elapsed_ms, spk_tag, u_eng, vm in self.stream_chunks(engine, role_id, emotion, text, lang):
            if ttfa_ms is None:
                ttfa_ms = elapsed_ms
            sr = s_sr
            speaker_tag = spk_tag
            used_engine = u_eng
            vram_mb = vm
            chunks.append(arr)
        total_ms = (time.perf_counter() - t0) * 1000.0
        if ttfa_ms is None:
            ttfa_ms = total_ms
        full = np.concatenate(chunks) if chunks else np.zeros(int(0.1 * sr), dtype=np.float32)
        full = trim_silence(full, sr)
        full = np.clip(full, -0.95, 0.95)
        audio_sec = max(0.05, float(len(full)) / float(sr))
        rtf = (total_ms / 1000.0) / audio_sec

        buf = io.BytesIO()
        sf.write(buf, full, sr, format="WAV", subtype="PCM_16")
        return {
            "wav_bytes": buf.getvalue(),
            "ttfa_ms": ttfa_ms,
            "latency_ms": total_ms,
            "rtf": rtf,
            "audio_sec": audio_sec,
            "speaker": speaker_tag,
            "vram_mb": vram_mb,
            "engine": used_engine,
            "samples": full,
            "sr": sr,
        }


def make_handler(runtime: TtsRuntime, server_ref):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, fmt, *args):
            pass

        def _send_json(self, code: int, obj: dict):
            raw = json.dumps(obj, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(raw)))
            self.end_headers()
            self.wfile.write(raw)

        def do_GET(self):
            if self.path == "/health":
                self._send_json(200, {
                    "kokoro_ready": bool(runtime.kokoro_ready),
                    "qwen_ready": bool(runtime.qwen_ready),
                    "qwen_mode": runtime.qwen_mode or "",
                    "qwen_loading": bool(runtime.qwen_loading),
                    "qwen_error": runtime.qwen_error,
                    "last_stream": runtime.last_stream_stats,
                })
                return
            self._send_json(404, {"error": "not found"})

        def do_POST(self):
            if self.path == "/shutdown":
                self._send_json(200, {"status": "shutting_down"})
                threading.Thread(target=server_ref[0].shutdown, daemon=True).start()
                return

            length = int(self.headers.get("Content-Length", "0"))
            raw = self.rfile.read(length) if length > 0 else b"{}"
            req = json.loads(raw.decode("utf-8"))
            engine = str(req.get("engine", "qwen_clone"))
            role_id = int(req.get("role_id", 0))
            emotion = str(req.get("emotion", "alert")).lower()
            text = str(req.get("text", ""))
            lang = str(req.get("lang", req.get("language", "Chinese")))

            if self.path == "/synthesize_stream":
                try:
                    t0 = time.perf_counter()
                    headers_sent = False
                    ttfa_ms = None
                    total_samples = 0
                    sr = 24000
                    speaker_tag = "-"
                    used_engine = "-"
                    vram_mb = 0.0

                    for arr, s_sr, _em, spk_tag, u_eng, vm in runtime.stream_chunks(engine, role_id, emotion, text, lang):
                        sr = s_sr
                        speaker_tag = spk_tag
                        used_engine = u_eng
                        vram_mb = vm
                        if not headers_sent:
                            self.send_response(200)
                            self.send_header("Content-Type", "application/octet-stream")
                            self.send_header("X-Sample-Rate", str(sr))
                            self.send_header("X-Tts-Speaker", speaker_tag)
                            self.send_header("X-Tts-Engine", used_engine)
                            self.send_header("X-Tts-Vram-Mb", f"{vram_mb:.1f}")
                            self.send_header("Connection", "close")
                            self.end_headers()
                            headers_sent = True

                        pcm16 = (np.clip(arr, -0.98, 0.98) * 32767.0).astype("<i2").tobytes()
                        self.wfile.write(pcm16)
                        self.wfile.flush()
                        total_samples += len(arr)
                        if ttfa_ms is None:
                            ttfa_ms = (time.perf_counter() - t0) * 1000.0

                    total_ms = (time.perf_counter() - t0) * 1000.0
                    audio_sec = max(0.05, total_samples / float(sr))
                    rtf = (total_ms / 1000.0) / audio_sec
                    runtime.last_stream_stats = {
                        "ttfa_ms": round(ttfa_ms or total_ms, 1),
                        "total_ms": round(total_ms, 1),
                        "audio_sec": round(audio_sec, 3),
                        "rtf": round(rtf, 4),
                        "vram_mb": round(vram_mb, 1),
                        "speaker": speaker_tag,
                        "engine": used_engine,
                    }
                    self.close_connection = True
                except Exception as ex:
                    print(f"[tts_server] /synthesize_stream ERROR: {ex}", flush=True)
                    if not locals().get("headers_sent", False):
                        self._send_json(500, {"error": str(ex)})
                return

            if self.path == "/synthesize":
                try:
                    res = runtime.synthesize(engine, role_id, emotion, text, lang)
                    wav_bytes = res["wav_bytes"]
                    self.send_response(200)
                    self.send_header("Content-Type", "audio/wav")
                    self.send_header("Content-Length", str(len(wav_bytes)))
                    self.send_header("X-Tts-Ttfa-Ms", f"{res['ttfa_ms']:.2f}")
                    self.send_header("X-Tts-Latency-Ms", f"{res['latency_ms']:.2f}")
                    self.send_header("X-Tts-Rtf", f"{res['rtf']:.4f}")
                    self.send_header("X-Tts-Audio-Sec", f"{res['audio_sec']:.3f}")
                    self.send_header("X-Tts-Speaker", res["speaker"])
                    self.send_header("X-Tts-Vram-Mb", f"{res['vram_mb']:.1f}")
                    self.send_header("X-Tts-Engine", res["engine"])
                    self.end_headers()
                    self.wfile.write(wav_bytes)
                except Exception as ex:
                    self._send_json(500, {"error": str(ex)})
                return

            self._send_json(404, {"error": "not found"})

    return Handler


def start_parent_watchdog(parent_pid: int):
    if parent_pid <= 0:
        return

    def _watch():
        while True:
            time.sleep(0.5)
            try:
                if not psutil.pid_exists(parent_pid):
                    print(f"[tts_server] parent pid {parent_pid} exited; exiting.", flush=True)
                    os._exit(0)
            except Exception:
                os._exit(0)

    threading.Thread(target=_watch, daemon=True).start()


def run_self_bench(out_dir: str):
    os.makedirs(out_dir, exist_ok=True)
    rt = TtsRuntime(preload_qwen=False)
    rt._ensure_qwen("vd")
    vd_cases = [
        ("qwen_vd", 0, "calm",      "Chinese", "洞幺洞幺，这里是拐两，东侧阵地一切正常，完毕。", "self_vd_r0_calm.wav"),
        ("qwen_vd", 0, "panic",     "Chinese", "呼叫呼叫呼叫！拐两遭遇袭击，重复，我们遭遇袭击！大批敌重坦向我阵地突进，完毕！", "self_vd_r0_panic.wav"),
        ("qwen_vd", 2, "desperate", "Chinese", "洞幺洞幺！拐两弹药见底，左翼防线快破，立刻朝坐标洞两拐覆盖，完毕！", "self_vd_r2_desp.wav"),
    ]
    for eng, role, emo, lang, txt, fn in vd_cases:
        res = rt.synthesize(eng, role, emo, txt, lang)
        path = os.path.join(out_dir, fn)
        with open(path, "wb") as f:
            f.write(res["wav_bytes"])
        cps = len(txt) / max(0.1, res["audio_sec"])
        print(
            f"SELF_BENCH {res['engine']} role={role} emo={emo} spk={res['speaker']} "
            f"ttfa={res['ttfa_ms']:.1f}ms total={res['latency_ms']:.1f}ms dur={res['audio_sec']:.2f}s cps={cps:.2f} rtf={res['rtf']:.3f} vram={res['vram_mb']:.1f}MB"
        )
    res_clone = rt.synthesize("qwen_clone", 0, "panic", "呼叫呼叫呼叫！大批敌重坦向我阵地突进，请求炮火拦截，完毕！", "Chinese")
    with open(os.path.join(out_dir, "self_clone_r0_panic.wav"), "wb") as f:
        f.write(res_clone["wav_bytes"])
    print(
        f"SELF_BENCH {res_clone['engine']} role=0 emo=panic ttfa={res_clone['ttfa_ms']:.1f}ms total={res_clone['latency_ms']:.1f}ms "
        f"dur={res_clone['audio_sec']:.2f}s rtf={res_clone['rtf']:.3f} vram={res_clone['vram_mb']:.1f}MB"
    )


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=18160)
    parser.add_argument("--preload-qwen", action="store_true")
    parser.add_argument("--parent-pid", type=int, default=0)
    parser.add_argument("--self-bench", type=str, default="")
    args = parser.parse_args()

    if args.self_bench:
        run_self_bench(args.self_bench)
        return

    start_parent_watchdog(args.parent_pid)
    rt = TtsRuntime(preload_qwen=args.preload_qwen)
    server_ref = [None]
    httpd = ThreadingHTTPServer(("127.0.0.1", args.port), make_handler(rt, server_ref))
    server_ref[0] = httpd
    print(f"[tts_server] listening on http://127.0.0.1:{args.port}", flush=True)
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        httpd.server_close()


if __name__ == "__main__":
    main()
