using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Dwd.SimCore;
using UnityEngine;

public enum BlastAudioSourceMode { HybridRealDry = 0, PureProcedural = 1 }
public enum RadioPresetMode { AnalogVhfFm = 0, DigitalPrc152 = 1, VehicleIntercom = 2 }

/// <summary>
/// Stage 16 R5 Track B: Zero-VRAM modular breath-group PhraseBank loaded from
/// StreamingAssets/Stage16Audio/PhraseBank (24 kHz mono PCM16, drop-in replaceable with human recordings).
/// Stitches call + sector + target + action using mood-paced gaps, continuous -48 dBFS room bridge,
/// and 20 ms equal-power raised-cosine crossfades.
/// </summary>
public sealed class TacticalPhraseBank
{
    public const int BankSampleRate = 24000;
    readonly Dictionary<string, float[]> clips = new Dictionary<string, float[]>(128);
    bool attempted;

    public int LoadedCount => clips.Count;
    public bool IsReady => clips.Count >= 48;

    static readonly string[] RoleNormalCalls = { "洞幺呼叫", "洞两汇报", "拐两汇报", "拐四汇报" };
    static readonly string[] RoleUrgentCalls = { "呼叫呼叫呼叫", "洞两紧急呼叫", "呼叫呼叫，拐两告急", "拐四紧急呼叫" };

    public void EnsureLoaded()
    {
        if (attempted) return;
        attempted = true;
        string root = Path.Combine(Application.streamingAssetsPath, "Stage16Audio", "PhraseBank");
        if (!Directory.Exists(root)) return;

        foreach (string wavPath in Directory.GetFiles(root, "*.wav", SearchOption.AllDirectories))
        {
            string dirName = Path.GetFileName(Path.GetDirectoryName(wavPath)) ?? "";
            string fileKey = Path.GetFileNameWithoutExtension(wavPath);
            string key = $"{dirName}/{fileKey}";
            if (ProceduralAudioDsp.TryDecodeWav(File.ReadAllBytes(wavPath), out float[] pcm, out int ch, out int sr) && pcm != null && pcm.Length > 0)
            {
                if (ch > 1)
                {
                    int frames = pcm.Length / ch;
                    var m = new float[frames];
                    for (int i = 0; i < frames; i++) m[i] = pcm[i * ch];
                    pcm = m;
                }
                if (sr != BankSampleRate)
                    pcm = ResampleLinear(pcm, sr, BankSampleRate);
                clips[key] = pcm;
            }
        }
    }

    public float[] SynthesizeSpliced(
        int roleId,
        bool urgent,
        string sectorKey,
        string targetKey,
        string actionKey,
        out string assembledText)
    {
        EnsureLoaded();
        roleId = Mathf.Clamp(roleId, 0, 3);
        string folder = $"r{roleId}_{(urgent ? "urgent" : "normal")}";
        string secSlot = NormalizeSector(sectorKey);
        string tgtSlot = NormalizeTarget(targetKey);
        string actSlot = NormalizeAction(actionKey);

        assembledText = BuildAssembledText(roleId, urgent, secSlot, tgtSlot, actSlot);

        string[] keys =
        {
            $"{folder}/call",
            $"{folder}/sector_{secSlot}",
            $"{folder}/tgt_{tgtSlot}",
            $"{folder}/act_{actSlot}"
        };

        var segs = new List<float[]>(4);
        for (int i = 0; i < keys.Length; i++)
        {
            if (clips.TryGetValue(keys[i], out float[] pcm) && pcm != null && pcm.Length > 0)
                segs.Add(pcm);
        }
        if (segs.Count == 0)
            return new float[BankSampleRate / 5];

        int gapN = Mathf.RoundToInt((urgent ? 0.028f : 0.068f) * BankSampleRate);
        int cfN = Mathf.RoundToInt((urgent ? 0.016f : 0.018f) * BankSampleRate);
        uint rng = (uint)(0x5B1600u + roleId * 97 + (urgent ? 31 : 7));

        int maxCap = gapN * segs.Count + 256;
        for (int i = 0; i < segs.Count; i++) maxCap += segs[i].Length;
        var outList = new List<float>(maxCap);

        for (int s = 0; s < segs.Count; s++)
        {
            float[] seg = segs[s];
            if (s == 0)
            {
                outList.AddRange(seg);
                continue;
            }

            // Build mood gap with subtle -48 dBFS room-tone bridge
            var gap = new float[gapN];
            for (int g = 0; g < gapN; g++)
            {
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                gap[g] = (((rng & 0xFFFF) / 32767.5f) - 1f) * 0.0035f;
            }

            // Equal-power crossfade outList tail into gap head
            int ov1 = Mathf.Min(cfN, Mathf.Min(outList.Count / 3, gapN / 2));
            int tailStart = outList.Count - ov1;
            for (int i = 0; i < ov1; i++)
            {
                float th = (i / (float)Mathf.Max(1, ov1 - 1)) * (Mathf.PI * 0.5f);
                outList[tailStart + i] = outList[tailStart + i] * Mathf.Cos(th) + gap[i] * Mathf.Sin(th);
            }
            for (int i = ov1; i < gapN; i++) outList.Add(gap[i]);

            // Equal-power crossfade gap tail into next segment head
            int ov2 = Mathf.Min(cfN, Mathf.Min(outList.Count / 2, seg.Length / 3));
            int gTailStart = outList.Count - ov2;
            for (int i = 0; i < ov2; i++)
            {
                float th = (i / (float)Mathf.Max(1, ov2 - 1)) * (Mathf.PI * 0.5f);
                outList[gTailStart + i] = outList[gTailStart + i] * Mathf.Cos(th) + seg[i] * Mathf.Sin(th);
            }
            for (int i = ov2; i < seg.Length; i++) outList.Add(seg[i]);
        }

        float[] result = outList.ToArray();
        float peak = 0f;
        for (int i = 0; i < result.Length; i++)
        {
            float a = result[i] >= 0f ? result[i] : -result[i];
            if (a > peak) peak = a;
        }
        if (peak > 1e-4f)
        {
            float g = 0.82f / peak;
            for (int i = 0; i < result.Length; i++) result[i] *= g;
        }
        return result;
    }

    static string NormalizeSector(string s)
    {
        if (s == "close" || s == "mid" || s == "flank") return s;
        return "mid";
    }

    static string NormalizeTarget(string s)
    {
        if (s == "armor" || s == "arty" || s == "clear" || s == "kill") return s;
        return "armor";
    }

    static string NormalizeAction(string s)
    {
        if (s == "hold" || s == "smoke" || s == "fire" || s == "push") return s;
        return "hold";
    }

    static string BuildAssembledText(int roleId, bool urgent, string sec, string tgt, string act)
    {
        string call = urgent ? RoleUrgentCalls[roleId] : RoleNormalCalls[roleId];
        string sTxt = urgent
            ? (sec == "close" ? "我们遭遇袭击" : (sec == "mid" ? "重复，我们遭遇袭击" : "这边，呃，左翼防线"))
            : (sec == "close" ? "东侧阵地" : (sec == "mid" ? "坐标洞两拐" : "北侧高地"));
        string tTxt = urgent
            ? (tgt == "armor" ? "大批敌重坦向我阵地突进" : (tgt == "arty" ? "我部遭敌重炮覆盖" : (tgt == "clear" ? "大批敌军正往阵地压进" : "击毁敌先锋车一辆")))
            : (tgt == "armor" ? "发现敌装甲集群突进" : (tgt == "arty" ? "发现敌炮兵阵地" : (tgt == "clear" ? "目前一切正常" : "敌指挥车已击毁")));
        string aTxt = urgent
            ? (act == "hold" ? "全员隐蔽，完毕！" : (act == "smoke" ? "请求炮火拦截，完毕！" : (act == "fire" ? "立刻火力覆盖，完毕！" : "弹药见底请求增援，完毕！")))
            : (act == "hold" ? "继续警戒观察，完毕。" : (act == "smoke" ? "请求指示，完毕。" : (act == "fire" ? "请求炮火校准，完毕。" : "防线稳住，完毕。")));
        return $"{call}！{sTxt}，{tTxt}，{aTxt}";
    }

    static float[] ResampleLinear(float[] src, int srcSr, int dstSr)
    {
        int outLen = Mathf.Max(1, Mathf.RoundToInt(src.Length * (dstSr / (float)srcSr)));
        var dst = new float[outLen];
        float ratio = (src.Length - 1) / (float)Mathf.Max(1, outLen - 1);
        for (int i = 0; i < outLen; i++)
        {
            float idx = i * ratio;
            int i0 = Mathf.Clamp((int)idx, 0, src.Length - 1);
            int i1 = Mathf.Min(i0 + 1, src.Length - 1);
            dst[i] = Mathf.Lerp(src[i0], src[i1], idx - i0);
        }
        return dst;
    }
}

/// <summary>
/// Thread-safe streaming PCM buffer resampling 24 kHz TTS chunks smoothly into Unity's outputSampleRate.
/// Allows OnAudioFilterRead to start playing audio immediately on Chunk #1 arrival (~0.35-0.8s TTFA).
/// </summary>
public sealed class StreamingRadioBuffer
{
    readonly object sync = new object();
    readonly float[] ring = new float[48000 * 35];
    int readPos;
    int writePos;
    int count;
    int srcRate = 24000;
    int dstRate = 48000;
    bool hasPrevSrc;
    float prevSrcSample;
    float phase;
    bool endOfStream;

    public int BufferedCount { get { lock (sync) return count; } }
    public bool IsEndOfStream { get { lock (sync) return endOfStream; } }
    public bool IsFinishedAndEmpty { get { lock (sync) return endOfStream && count == 0; } }

    public void Reset(int sourceSampleRate, int unityOutputSampleRate)
    {
        lock (sync)
        {
            readPos = 0;
            writePos = 0;
            count = 0;
            srcRate = Mathf.Max(8000, sourceSampleRate);
            dstRate = Mathf.Max(8000, unityOutputSampleRate);
            hasPrevSrc = false;
            prevSrcSample = 0f;
            phase = 0f;
            endOfStream = false;
        }
    }

    public void PushPcm16Bytes(byte[] bytes, int byteCount, List<float> captureSrcMono)
    {
        int nSrc = byteCount / 2;
        if (nSrc <= 0) return;
        lock (sync)
        {
            float step = srcRate / (float)dstRate;
            for (int i = 0; i < nSrc; i++)
            {
                short s16 = (short)(bytes[i * 2] | (bytes[i * 2 + 1] << 8));
                float curr = s16 / 32768f;
                if (captureSrcMono != null) captureSrcMono.Add(curr);

                if (!hasPrevSrc)
                {
                    hasPrevSrc = true;
                    prevSrcSample = curr;
                    PushDstSampleNoLock(curr);
                    continue;
                }

                // Linearly resample from prevSrcSample -> curr
                while (phase < 1.0f)
                {
                    float v = prevSrcSample + (curr - prevSrcSample) * phase;
                    PushDstSampleNoLock(v);
                    phase += step;
                }
                phase -= 1.0f;
                prevSrcSample = curr;
            }
        }
    }

    void PushDstSampleNoLock(float v)
    {
        if (count >= ring.Length)
        {
            readPos = (readPos + 1) % ring.Length;
            count--;
        }
        ring[writePos] = v;
        writePos = (writePos + 1) % ring.Length;
        count++;
    }

    public void MarkEndOfStream()
    {
        lock (sync) endOfStream = true;
    }

    public int PopBlock(float[] dst, int maxSamples, out bool eosEmpty)
    {
        lock (sync)
        {
            int n = Mathf.Min(maxSamples, count);
            for (int i = 0; i < n; i++)
            {
                dst[i] = ring[readPos];
                readPos = (readPos + 1) % ring.Length;
            }
            count -= n;
            eosEmpty = endOfStream && count == 0;
            return n;
        }
    }
}

/// <summary>
/// Stage 16 R2: Cached CC0 / Public Domain real dry explosion & debris bank
/// loaded from StreamingAssets/Stage16Audio (44.1 kHz mono float[]).
/// </summary>
public sealed class DrySampleBank
{
    public float[] Blast30mm { get; private set; }
    public float[] Blast125mm { get; private set; }
    public float[] Blast155mm { get; private set; }
    public float[] BlastFuel { get; private set; }
    public float[] DebrisSteel { get; private set; }
    public float[] DebrisConcrete { get; private set; }
    public float[] DebrisWater { get; private set; }
    public int LoadedCount { get; private set; }
    public bool IsReady => LoadedCount >= 4;

    bool attempted;

    public void EnsureLoaded()
    {
        if (attempted) return;
        attempted = true;
        string dir = Path.Combine(Application.streamingAssetsPath, "Stage16Audio");
        if (!Directory.Exists(dir)) return;

        Blast30mm = LoadMono44k(Path.Combine(dir, "cc0_blast_30mm.wav"));
        Blast125mm = LoadMono44k(Path.Combine(dir, "cc0_blast_125mm.wav"));
        Blast155mm = LoadMono44k(Path.Combine(dir, "cc0_blast_155mm.wav"));
        BlastFuel = LoadMono44k(Path.Combine(dir, "cc0_blast_fuel.wav"));
        DebrisSteel = LoadMono44k(Path.Combine(dir, "cc0_debris_steel.wav"));
        DebrisConcrete = LoadMono44k(Path.Combine(dir, "cc0_debris_concrete.wav"));
        DebrisWater = LoadMono44k(Path.Combine(dir, "cc0_debris_water.wav"));

        int c = 0;
        if (Blast30mm != null) c++;
        if (Blast125mm != null) c++;
        if (Blast155mm != null) c++;
        if (BlastFuel != null) c++;
        if (DebrisSteel != null) c++;
        if (DebrisConcrete != null) c++;
        if (DebrisWater != null) c++;
        LoadedCount = c;
    }

    public float[] GetOrdnanceDry(AudioOrdnanceKind ord)
    {
        switch (ord)
        {
            case AudioOrdnanceKind.Autocannon30mm: return Blast30mm ?? Blast125mm;
            case AudioOrdnanceKind.TankApfsds125mm: return Blast125mm ?? Blast155mm;
            case AudioOrdnanceKind.Howitzer155mm: return Blast155mm ?? Blast125mm;
            default: return BlastFuel ?? Blast155mm;
        }
    }

    public float[] GetDebrisDry(AudioSurfaceMaterial mat)
    {
        switch (mat)
        {
            case AudioSurfaceMaterial.Steel: return DebrisSteel;
            case AudioSurfaceMaterial.Concrete: return DebrisConcrete;
            case AudioSurfaceMaterial.Water: return DebrisWater;
            default: return null; // Sand damps debris into low earth thud
        }
    }

    static float[] LoadMono44k(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (!ProceduralAudioDsp.TryDecodeWav(bytes, out float[] pcm, out int ch, out int sr) || pcm == null || pcm.Length == 0)
                return null;
            float[] mono = pcm;
            if (ch > 1)
            {
                int frames = pcm.Length / ch;
                mono = new float[frames];
                for (int i = 0; i < frames; i++)
                {
                    float acc = 0f;
                    for (int c = 0; c < ch; c++) acc += pcm[i * ch + c];
                    mono[i] = acc / ch;
                }
            }
            if (sr != ProceduralAudioDsp.SynthSampleRate)
            {
                int newLen = Mathf.Max(1, Mathf.RoundToInt(mono.Length * (ProceduralAudioDsp.SynthSampleRate / (float)sr)));
                float[] res = new float[newLen];
                float ratio = (mono.Length - 1) / (float)Mathf.Max(1, newLen - 1);
                for (int i = 0; i < newLen; i++)
                {
                    float fIdx = i * ratio;
                    int i0 = Mathf.Clamp((int)fIdx, 0, mono.Length - 1);
                    int i1 = Mathf.Min(i0 + 1, mono.Length - 1);
                    res[i] = Mathf.Lerp(mono[i0], mono[i1], fIdx - i0);
                }
                return res;
            }
            return mono;
        }
        catch { return null; }
    }
}

/// <summary>
/// Stage 16 R6: Cached mic-side battlefield ambience beds (24 kHz mono) mixed BEFORE radio bandpass & squelch gate:
/// 0 = patrol wind, 1 = firefight bursts + distant artillery + muffled off-axis squad chatter, 2 = armored hull cabin.
/// </summary>
public sealed class CombatAmbienceBank
{
    public const int AmbSampleRate = 24000;
    float[] windBed;
    float[] firefightBed;
    float[] cabinBed;
    bool attempted;

    public bool IsReady => firefightBed != null && firefightBed.Length > 0;

    public void EnsureLoaded()
    {
        if (attempted) return;
        attempted = true;
        string dir = Path.Combine(Application.streamingAssetsPath, "Stage16Audio", "Ambience");
        if (!Directory.Exists(dir)) return;
        windBed = LoadMono24k(Path.Combine(dir, "amb_patrol_wind.wav"));
        firefightBed = LoadMono24k(Path.Combine(dir, "amb_firefight_panic.wav"));
        cabinBed = LoadMono24k(Path.Combine(dir, "amb_armored_cabin.wav"));
    }

    public float SampleLinear(int moodIdx, double pos24k)
    {
        float[] src = moodIdx == 1 ? (firefightBed ?? windBed)
                    : (moodIdx == 2 ? (cabinBed ?? windBed) : (windBed ?? firefightBed));
        if (src == null || src.Length == 0) return 0f;
        int len = src.Length;
        double wrapped = pos24k % len;
        if (wrapped < 0) wrapped += len;
        int i0 = (int)wrapped;
        int i1 = (i0 + 1) % len;
        float frac = (float)(wrapped - i0);
        return src[i0] + (src[i1] - src[i0]) * frac;
    }

    static float[] LoadMono24k(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            if (ProceduralAudioDsp.TryDecodeWav(File.ReadAllBytes(path), out float[] pcm, out int ch, out int sr) && pcm != null && pcm.Length > 0)
            {
                if (ch <= 1) return pcm;
                int frames = pcm.Length / ch;
                var m = new float[frames];
                for (int i = 0; i < frames; i++) m[i] = pcm[i * ch];
                return m;
            }
        }
        catch { }
        return null;
    }
}

/// <summary>
/// Stage 16 R2-R6: Pure-sine-free Physics Explosion Synthesizer + Authentic Military Radio DSP
/// (Dual box-speaker resonance, enclosed 4-tap short slapback, peak cone rattle, FM squelch crash/tail,
///  Motorola MDC-1200 MSK chirp & P25 talk-permit tri-beep, plus mic-side combat ambience bleed).
/// </summary>
public static class ProceduralAudioDsp
{
    public const int SynthSampleRate = 44100;

    static float NextRand(ref uint rng)
    {
        rng ^= rng << 13;
        rng ^= rng >> 17;
        rng ^= rng << 5;
        return ((rng & 0xFFFF) / 32767.5f) - 1f;
    }

    public static AudioClip SynthesizeBlastClip(
        in AcousticPropagationEvent ev,
        BlastAudioSourceMode sourceMode,
        DrySampleBank bank,
        int listenerXMm,
        int listenerZMm)
    {
        float[] stereo = (sourceMode == BlastAudioSourceMode.HybridRealDry && bank != null && bank.IsReady)
            ? SynthesizeHybridBlastStereoPcm(in ev, bank, listenerXMm, listenerZMm)
            : SynthesizeBlastStereoPcm(in ev, listenerXMm, listenerZMm);

        var clip = AudioClip.Create($"Blast_{ev.EventId}_{sourceMode}_{ev.Ordnance}_{ev.Material}", stereo.Length / 2, 2, SynthSampleRate, false);
        clip.SetData(stereo, 0);
        return clip;
    }

    /// <summary>
    /// Hybrid real-dry (CC0 recordings) + physical acoustics:
    /// Layers real ordnance core + real material debris with speed-of-sound cutoff, early canyon reflections & azimuth panning.
    /// </summary>
    public static float[] SynthesizeHybridBlastStereoPcm(in AcousticPropagationEvent ev, DrySampleBank bank, int listenerXMm, int listenerZMm)
    {
        if (bank == null || !bank.IsReady)
            return SynthesizeBlastStereoPcm(in ev, listenerXMm, listenerZMm);

        bank.EnsureLoaded();
        float[] dryCore = bank.GetOrdnanceDry(ev.Ordnance);
        if (dryCore == null || dryCore.Length == 0)
            return SynthesizeBlastStereoPcm(in ev, listenerXMm, listenerZMm);

        int sr = SynthSampleRate;
        uint rng = ev.Seed != 0u ? ev.Seed : 0x16B007u;
        float rateJitter = 1f + NextRand(ref rng) * 0.055f;
        float baseSec = dryCore.Length / (sr * rateJitter);
        float duration = Mathf.Clamp(Mathf.Max(baseSec + 0.25f, 0.85f + ev.ReverbTailMs / 1000f), 0.9f, 2.5f);
        int frames = Mathf.CeilToInt(duration * sr);
        float[] mono = new float[frames];

        // 1. Real CC0 ordnance detonation body (with slight deterministic pitch jitter)
        for (int i = 0; i < frames; i++)
        {
            float srcIdx = i * rateJitter;
            int i0 = (int)srcIdx;
            if (i0 >= dryCore.Length - 1) break;
            float frac = srcIdx - i0;
            mono[i] = Mathf.Lerp(dryCore[i0], dryCore[i0 + 1], frac) * 0.92f;
        }

        // 2. Physical sub-sonic pressure punch (Friedlander N-wave, zero tonal sweep)
        float tntNorm = Mathf.Clamp01(Mathf.Log10(Mathf.Max(100f, ev.TntGrams)) / 4.6f);
        float subW = (ev.SubBassWeightPermille / 1000f) * (0.28f + 0.25f * tntNorm);
        float[] subArr = new float[frames];
        float brown = 0f;
        for (int i = 0; i < frames; i++)
        {
            float t = i / (float)sr;
            float n = NextRand(ref rng);
            brown = brown * 0.992f + n * 0.095f;
            float friedlander = (1f - t / 0.045f) * Mathf.Exp(-t * 28f);
            float thumpEnv = Mathf.Exp(-t * Mathf.Lerp(6.5f, 2.2f, tntNorm));
            subArr[i] = (friedlander * 0.35f + brown * thumpEnv * 1.4f) * subW;
        }
        ApplyBiquadLowPassInPlace(subArr, sr, 130f, 0.707f);
        for (int i = 0; i < frames; i++) mono[i] += subArr[i];

        // 3. Staggered CC0 material debris (or sand muffled damping)
        float debrisW = ev.DebrisWeightPermille / 1000f;
        float[] debDry = bank.GetDebrisDry(ev.Material);
        if (debDry != null && debDry.Length > 0 && ev.Material != AudioSurfaceMaterial.Sand)
        {
            float delaySec = ev.Material == AudioSurfaceMaterial.Steel ? 0.035f
                           : (ev.Material == AudioSurfaceMaterial.Concrete ? 0.085f : 0.165f);
            float debRate = 1f + NextRand(ref rng) * 0.07f;
            float debGain = (ev.Material == AudioSurfaceMaterial.Water ? 0.72f : 0.54f) * Mathf.Clamp(debrisW, 0.35f, 1.0f);
            int startFrame = Mathf.RoundToInt(delaySec * sr);
            for (int i = startFrame; i < frames; i++)
            {
                float sIdx = (i - startFrame) * debRate;
                int d0 = (int)sIdx;
                if (d0 >= debDry.Length - 1) break;
                mono[i] += Mathf.Lerp(debDry[d0], debDry[d0 + 1], sIdx - d0) * debGain;
            }
        }
        else if (ev.Material == AudioSurfaceMaterial.Sand)
        {
            // Loose dry sand swallows sharp highs into low earth displacement thud
            ApplyBiquadLowPassInPlace(mono, sr, 1950f, 0.707f);
        }

        return FinalizePhysicalBlastStereoPcm(mono, in ev, listenerXMm, listenerZMm);
    }

    /// <summary>
    /// 100% pure-sine-free procedural explosion synthesizer:
    /// Friedlander N-wave transient + low-passed pressure rumble + turbulent pink/brown fireball roar
    /// + strictly broadband band-limited material debris bursts (no pure tonal oscillators or water chirps).
    /// </summary>
    public static float[] SynthesizeBlastStereoPcm(in AcousticPropagationEvent ev, int listenerXMm, int listenerZMm)
    {
        int sr = SynthSampleRate;
        float duration = Mathf.Clamp(0.85f + ev.ReverbTailMs / 1000f, 0.9f, 2.5f);
        int frames = Mathf.CeilToInt(duration * sr);

        float crackW = ev.CrackWeightPermille / 1000f;
        float subW = ev.SubBassWeightPermille / 1000f;
        float roarW = ev.RoarWeightPermille / 1000f;
        float debrisW = ev.DebrisWeightPermille / 1000f;
        float tntNorm = Mathf.Clamp01(Mathf.Log10(Mathf.Max(100f, ev.TntGrams)) / 4.6f);

        uint rng = ev.Seed != 0u ? ev.Seed : 0x16A0D10u;

        float[] crackAndRoar = new float[frames];
        float[] subPressure = new float[frames];
        float[] debrisRaw = new float[frames];

        float b0 = 0f, b1 = 0f, b2 = 0f;
        float crackDecay = Mathf.Lerp(105f, 44f, tntNorm);
        float roarDecay = Mathf.Lerp(5.4f, 1.38f, tntNorm);

        int tapCount = ev.Material == AudioSurfaceMaterial.Sand ? 5 : 9;
        float[] tapTimes = new float[tapCount];
        float[] tapDecays = new float[tapCount];
        float[] tapAmps = new float[tapCount];
        for (int k = 0; k < tapCount; k++)
        {
            float r0 = (NextRand(ref rng) + 1f) * 0.5f;
            float r1 = (NextRand(ref rng) + 1f) * 0.5f;
            tapTimes[k] = (ev.Material == AudioSurfaceMaterial.Water ? 0.14f : 0.045f)
                        + r0 * (ev.Material == AudioSurfaceMaterial.Water ? 0.95f : 0.65f);
            tapDecays[k] = ev.Material == AudioSurfaceMaterial.Steel ? Mathf.Lerp(45f, 95f, r1)
                         : (ev.Material == AudioSurfaceMaterial.Concrete ? Mathf.Lerp(26f, 52f, r1)
                         : (ev.Material == AudioSurfaceMaterial.Water ? Mathf.Lerp(6.5f, 14f, r1)
                         : Mathf.Lerp(18f, 34f, r1)));
            tapAmps[k] = (0.35f + 0.65f * r1) * debrisW;
        }

        float brownSub = 0f;
        for (int i = 0; i < frames; i++)
        {
            float t = i / (float)sr;
            float n = NextRand(ref rng);

            // 1. Supersonic Friedlander shock transient + white/pink snap
            float friedlander = (1f - t / 0.024f) * Mathf.Exp(-t * 58f);
            float crackEnv = Mathf.Exp(-t * crackDecay);
            float crack = (n * crackEnv * 0.85f + friedlander * 0.45f) * crackW;

            // 2. Broadband sub-pressure shock body (filtered later at 115 Hz — zero tonal oscillator sweep)
            brownSub = brownSub * 0.989f + n * 0.14f;
            float subEnv = Mathf.Clamp01(t / 0.008f) * Mathf.Exp(-t * Mathf.Lerp(5.8f, 2.1f, tntNorm));
            subPressure[i] = (brownSub * 1.85f + n * 0.25f) * subEnv * subW;

            // 3. Fireball turbulent pink roar
            b0 = 0.996f * b0 + n * 0.055f;
            b1 = 0.982f * b1 + n * 0.085f;
            b2 = 0.935f * b2 + n * 0.155f;
            float roarEnv = Mathf.Clamp01(t / 0.018f) * Mathf.Exp(-t * roarDecay);
            float roar = (b0 + b1 + b2) * 1.45f * roarEnv * roarW;

            crackAndRoar[i] = crack * 0.72f + roar * 0.84f;

            // 4. Strictly broadband non-tonal debris noise envelopes
            float deb = 0f;
            for (int k = 0; k < tapCount; k++)
            {
                float dt = t - tapTimes[k];
                if (dt < 0f || dt > 0.45f) continue;
                deb += n * Mathf.Exp(-dt * tapDecays[k]) * tapAmps[k];
            }
            debrisRaw[i] = deb * 0.62f;
        }

        // Shape sub-pressure & material debris strictly via biquad spectral bands (ZERO pure sines!)
        ApplyBiquadLowPassInPlace(subPressure, sr, 115f, 0.707f);
        ApplyBiquadLowPassInPlace(subPressure, sr, 115f, 0.707f);

        if (ev.Material == AudioSurfaceMaterial.Steel)
        {
            ApplyBiquadHighPassInPlace(debrisRaw, sr, 950f, 0.9f);
            ApplyBiquadLowPassInPlace(debrisRaw, sr, 4400f, 0.8f);
        }
        else if (ev.Material == AudioSurfaceMaterial.Concrete)
        {
            ApplyBiquadHighPassInPlace(debrisRaw, sr, 240f, 0.707f);
            ApplyBiquadLowPassInPlace(debrisRaw, sr, 1850f, 0.707f);
        }
        else if (ev.Material == AudioSurfaceMaterial.Water)
        {
            ApplyBiquadHighPassInPlace(debrisRaw, sr, 420f, 0.707f);
            ApplyBiquadLowPassInPlace(debrisRaw, sr, 5200f, 0.707f);
        }
        else // Sand
        {
            ApplyBiquadLowPassInPlace(debrisRaw, sr, 460f, 0.707f);
        }

        float[] mono = new float[frames];
        for (int i = 0; i < frames; i++)
            mono[i] = crackAndRoar[i] + subPressure[i] + debrisRaw[i];

        return FinalizePhysicalBlastStereoPcm(mono, in ev, listenerXMm, listenerZMm);
    }

    static float[] FinalizePhysicalBlastStereoPcm(float[] mono, in AcousticPropagationEvent ev, int listenerXMm, int listenerZMm)
    {
        int sr = SynthSampleRate;
        int frames = mono.Length;

        // Canyon 3-tap early reflection tail (scaled by distance)
        float reflWet = Mathf.Clamp01(ev.DistanceMm / 260000f * 0.42f + 0.14f);
        int d1 = Mathf.RoundToInt(0.065f * sr);
        int d2 = Mathf.RoundToInt(0.138f * sr);
        int d3 = Mathf.RoundToInt(0.245f * sr);
        float[] withTail = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            float s = mono[i];
            if (i >= d1) s += mono[i - d1] * 0.36f * reflWet;
            if (i >= d2) s += mono[i - d2] * 0.24f * reflWet;
            if (i >= d3) s += mono[i - d3] * 0.15f * reflWet;
            withTail[i] = s;
        }

        // 24 dB/oct atmospheric distance absorption low-pass
        float cutoff = Mathf.Clamp(ev.LowPassCutoffHz, 450f, 18000f);
        if (cutoff < 15500f)
        {
            ApplyBiquadLowPassInPlace(withTail, sr, cutoff, 0.707f);
            ApplyBiquadLowPassInPlace(withTail, sr, cutoff, 0.707f);
        }

        float gain = Mathf.Clamp(ev.GainPermille / 1000f, 0.08f, 1.0f);
        float dx = (ev.OriginXMm - listenerXMm) / 1000f;
        float distM = Mathf.Max(5f, ev.DistanceMm / 1000f);
        float pan = Mathf.Clamp(dx / distM, -0.82f, 0.82f);
        float panL = Mathf.Sqrt(0.5f * (1f - pan));
        float panR = Mathf.Sqrt(0.5f * (1f + pan));

        float[] stereo = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float lim = (float)Math.Tanh(withTail[i] * 0.92f) * gain;
            stereo[i * 2] = lim * panL;
            stereo[i * 2 + 1] = lim * panR;
        }
        return stereo;
    }

    /// <summary>
    /// Authentic radio TX signaling:
    /// - Analog VHF: mechanical switch clack + unmistakable FM squelch crash/tail ("哗-咔!") + optional Roger Beep
    /// - Digital PRC-152 (GTA V / P25 style): Motorola MDC-1200 MSK chirp (1200/1800 Hz) + P25 talk-permit tri-beep
    /// - Vehicle Intercom: heavy metallic switch + muffled cabin squelch tail
    /// Filtered strictly through speaker narrowband EQ.
    /// </summary>
    public static float[] GenerateRadioSignalTonePcm(bool startTone, RadioPresetMode preset, bool enableTones, int sr)
    {
        float sec = startTone
            ? (preset == RadioPresetMode.DigitalPrc152 ? (enableTones ? 0.235f : 0.065f)
               : (preset == RadioPresetMode.VehicleIntercom ? 0.080f : 0.095f))
            : (preset == RadioPresetMode.DigitalPrc152 ? 0.115f
               : (preset == RadioPresetMode.VehicleIntercom ? 0.130f : 0.170f));

        int len = Mathf.Max(64, Mathf.RoundToInt(sec * sr));
        float[] pcm = new float[len];
        uint rng = startTone ? 0x1117u : 0x2229u;
        double mskPhase = 0.0;
        uint mskBits = 0xA953D2B1u;

        for (int i = 0; i < len; i++)
        {
            float t = i / (float)sr;
            float n = NextRand(ref rng);

            if (startTone && preset == RadioPresetMode.DigitalPrc152 && enableTones)
            {
                // 0..108ms: Motorola MDC-1200 1200-baud MSK chirp (1200 Hz / 1800 Hz bits)
                if (t < 0.108f)
                {
                    int bitIdx = (int)(t * 1200f) & 31;
                    float freq = ((mskBits >> bitIdx) & 1u) != 0 ? 1800f : 1200f;
                    mskPhase += 2.0 * Math.PI * freq / sr;
                    float env = Mathf.Min(1f, t / 0.005f) * Mathf.Min(1f, (0.108f - t) / 0.005f);
                    pcm[i] = Mathf.Sin((float)mskPhase) * 0.42f * env + n * 0.03f;
                }
                // 122..228ms: P25 Talk-Permit tri-beep (3 x 24ms @ 2050Hz, 14ms gaps)
                else if (t >= 0.122f && t < 0.228f)
                {
                    float local = t - 0.122f;
                    int seg = (int)(local / 0.038f);
                    float inSeg = local - seg * 0.038f;
                    if (seg < 3 && inSeg < 0.024f)
                    {
                        float f = seg == 2 ? 2120f : 2020f;
                        float win = Mathf.Sin(Mathf.PI * (inSeg / 0.024f));
                        pcm[i] = Mathf.Sin(2f * Mathf.PI * f * t) * 0.38f * win;
                    }
                    else pcm[i] = n * 0.04f;
                }
                else
                {
                    pcm[i] = n * 0.10f;
                }
            }
            else if (startTone)
            {
                // Unmistakable TX-open FM carrier burst ("咔-哗!"): thumb clack + 75ms bandpass carrier rush
                float clack = n * Mathf.Exp(-t * 220f) * 0.85f;
                float whoosh = n * Mathf.Sin(Mathf.PI * Mathf.Min(1f, t / sec)) * (preset == RadioPresetMode.VehicleIntercom ? 0.36f : 0.48f);
                pcm[i] = clack + whoosh;
            }
            else if (preset == RadioPresetMode.DigitalPrc152)
            {
                // Digital squelch drop + crisp short TX-end chirp (if enabled)
                float squelch = n * Mathf.Exp(-t * 36f) * 0.42f;
                float relay = (t > 0.070f && t < 0.105f && enableTones)
                    ? Mathf.Sin(2f * Mathf.PI * 1180f * t) * Mathf.Sin(Mathf.PI * ((t - 0.070f) / 0.035f)) * 0.26f
                    : 0f;
                float snap = t > 0.088f ? n * Mathf.Exp(-(t - 0.088f) * 240f) * 0.55f : 0f;
                pcm[i] = squelch + relay + snap;
            }
            else
            {
                // Analog VHF / Intercom FM squelch tail ("哗——咔!"): 125ms carrier hiss rush -> crisp relay snap
                float split = sec - 0.036f;
                float hiss = t < split ? n * (0.48f * Mathf.Sqrt(1f - 0.55f * (t / split))) : n * Mathf.Exp(-(t - split) * 140f) * 0.32f;
                float roger = (enableTones && preset == RadioPresetMode.AnalogVhfFm && t < 0.046f)
                    ? Mathf.Sin(2f * Mathf.PI * 2475f * t) * Mathf.Sin(Mathf.PI * (t / 0.046f)) * 0.20f
                    : 0f;
                float snap = t > split ? n * Mathf.Exp(-(t - split) * 260f) * 0.72f : 0f;
                pcm[i] = hiss + roger + snap;
            }
        }

        // Speaker box coloration on all signaling tones (bandpass + 860Hz box + 2150Hz diaphragm)
        ApplyBiquadHighPassInPlace(pcm, sr, 380f, 0.707f);
        ApplyBiquadLowPassInPlace(pcm, sr, 3050f, 0.707f);
        ApplyBiquadPeakingInPlace(pcm, sr, 860f, 2.8f, 4.0f);
        ApplyBiquadPeakingInPlace(pcm, sr, 2150f, 3.0f, 3.5f);
        for (int i = 0; i < len; i++) pcm[i] = Mathf.Clamp(pcm[i] * 0.88f, -0.90f, 0.90f);
        return pcm;
    }

    public static AudioClip BuildPttClickClip(bool startTone, RadioPresetMode preset = RadioPresetMode.AnalogVhfFm, bool enableTones = true)
    {
        float[] pcm = GenerateRadioSignalTonePcm(startTone, preset, enableTones, SynthSampleRate);
        var clip = AudioClip.Create(startTone ? $"PTT_On_{preset}_{enableTones}" : $"PTT_Squelch_{preset}_{enableTones}", pcm.Length, 1, SynthSampleRate, false);
        clip.SetData(pcm, 0);
        return clip;
    }

    public static void ApplyBiquadLowPassInPlace(float[] samples, int sr, float freq, float q)
    {
        float w0 = 2f * Mathf.PI * Mathf.Clamp(freq, 40f, sr * 0.45f) / sr;
        float cw = Mathf.Cos(w0), sw = Mathf.Sin(w0), alpha = sw / (2f * q);
        float a0 = 1f + alpha;
        float b0 = ((1f - cw) * 0.5f) / a0, b1 = (1f - cw) / a0, b2 = b0;
        float a1 = (-2f * cw) / a0, a2 = (1f - alpha) / a0;
        RunBiquadInPlace(samples, b0, b1, b2, a1, a2);
    }

    public static void ApplyBiquadHighPassInPlace(float[] samples, int sr, float freq, float q)
    {
        float w0 = 2f * Mathf.PI * Mathf.Clamp(freq, 40f, sr * 0.45f) / sr;
        float cw = Mathf.Cos(w0), sw = Mathf.Sin(w0), alpha = sw / (2f * q);
        float a0 = 1f + alpha;
        float b0 = ((1f + cw) * 0.5f) / a0, b1 = (-(1f + cw)) / a0, b2 = b0;
        float a1 = (-2f * cw) / a0, a2 = (1f - alpha) / a0;
        RunBiquadInPlace(samples, b0, b1, b2, a1, a2);
    }

    public static void ApplyBiquadPeakingInPlace(float[] samples, int sr, float freq, float q, float gainDb)
    {
        float w0 = 2f * Mathf.PI * Mathf.Clamp(freq, 80f, sr * 0.45f) / sr;
        float cw = Mathf.Cos(w0), sw = Mathf.Sin(w0);
        float A = Mathf.Pow(10f, gainDb / 40f);
        float alpha = sw / (2f * q);
        float a0 = 1f + alpha / A;
        float b0 = (1f + alpha * A) / a0;
        float b1 = (-2f * cw) / a0;
        float b2 = (1f - alpha * A) / a0;
        float a1 = (-2f * cw) / a0;
        float a2 = (1f - alpha / A) / a0;
        RunBiquadInPlace(samples, b0, b1, b2, a1, a2);
    }

    static void RunBiquadInPlace(float[] samples, float b0, float b1, float b2, float a1, float a2)
    {
        float x1 = 0f, x2 = 0f, y1 = 0f, y2 = 0f;
        for (int i = 0; i < samples.Length; i++)
        {
            float x = samples[i];
            float y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
            x2 = x1; x1 = x; y2 = y1; y1 = y;
            samples[i] = y;
        }
    }

    /// <summary>
    /// Shared offline & live military radio DSP chain:
    /// Mic-side combat ambience + Rayleigh fading + EW Jamming -> 4th-order narrowband + dual speaker-box resonance
    /// -> enclosed 4-tap slapback -> heavy AGC + overdrive cone rattle -> prepended/appended FM squelch & MDC/P25 tones.
    /// </summary>
    public static float[] ProcessVoiceThroughRadioOffline(
        float[] dryMono,
        int sr,
        RadioPresetMode preset,
        float jammingLevel,
        bool enableRadio,
        CombatAmbienceBank ambBank = null,
        int ambMood = 0,
        bool enableAmbience = true,
        bool enableRadioTones = true)
    {
        float[] buf = new float[dryMono.Length];
        Array.Copy(dryMono, buf, dryMono.Length);
        if (!enableRadio) return buf;

        float jam = Mathf.Clamp01(jammingLevel);
        var proc = new RadioSignalProcessorState(sr);
        proc.Configure(preset, jam);

        // Pass 1: combat mic-bleed ambience + fading + EW jamming (pre-filter!)
        for (int i = 0; i < buf.Length; i++)
        {
            float amb = (enableAmbience && ambBank != null) ? ambBank.SampleLinear(ambMood, i * (24000.0 / sr)) : 0f;
            buf[i] = proc.ProcessPreFilter(buf[i], amb, ambMood, enableAmbience, i, sr, preset, jam);
        }

        // Pass 2: 4th-order bandpass + dual speaker box resonance (860Hz hollow box + 2150Hz diaphragm bite)
        float hpHz = preset == RadioPresetMode.VehicleIntercom ? 290f : Mathf.Lerp(350f, 480f, Mathf.Max(0f, jam - 0.35f) / 0.65f);
        float lpHz = preset == RadioPresetMode.VehicleIntercom ? 2550f : Mathf.Lerp(3050f, 2000f, Mathf.Max(0f, jam - 0.35f) / 0.65f);
        ApplyBiquadHighPassInPlace(buf, sr, hpHz, 0.707f);
        ApplyBiquadHighPassInPlace(buf, sr, hpHz, 0.707f);
        ApplyBiquadLowPassInPlace(buf, sr, lpHz, 0.707f);
        ApplyBiquadLowPassInPlace(buf, sr, lpHz, 0.707f);
        ApplyBiquadPeakingInPlace(buf, sr, 860f, 3.2f, preset == RadioPresetMode.VehicleIntercom ? 6.5f : 5.5f);
        ApplyBiquadPeakingInPlace(buf, sr, 2150f, 3.6f, 4.5f);

        // Pass 3: Enclosed short box slapback echo + heavy AGC + overdriven speaker cone rattle
        for (int i = 0; i < buf.Length; i++)
            buf[i] = proc.ProcessPostFilter(buf[i], preset, jam, sr);

        // Prepend TX-open squelch/MDC-P25 tone & append FM squelch tail so exported WAV matches live radio!
        float[] startPcm = GenerateRadioSignalTonePcm(true, preset, enableRadioTones, sr);
        float[] endPcm = GenerateRadioSignalTonePcm(false, preset, enableRadioTones, sr);
        float[] finalBuf = new float[startPcm.Length + buf.Length + endPcm.Length];
        Array.Copy(startPcm, 0, finalBuf, 0, startPcm.Length);
        Array.Copy(buf, 0, finalBuf, startPcm.Length, buf.Length);
        Array.Copy(endPcm, 0, finalBuf, startPcm.Length + buf.Length, endPcm.Length);
        return finalBuf;
    }

    public static bool TryDecodeWav(byte[] wavBytes, out float[] monoOrInterleaved, out int channels, out int sampleRate)
    {
        monoOrInterleaved = null;
        channels = 1;
        sampleRate = 24000;
        if (wavBytes == null || wavBytes.Length < 44) return false;

        try
        {
            using (var ms = new MemoryStream(wavBytes))
            using (var br = new BinaryReader(ms))
            {
                if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "RIFF") return false;
                br.ReadInt32();
                if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "WAVE") return false;

                ushort audioFormat = 1;
                ushort bitsPerSample = 16;
                byte[] dataBytes = null;

                while (ms.Position + 8 <= ms.Length)
                {
                    string chunkId = Encoding.ASCII.GetString(br.ReadBytes(4));
                    int chunkSize = br.ReadInt32();
                    if (chunkSize < 0 || ms.Position + chunkSize > ms.Length) break;

                    if (chunkId == "fmt ")
                    {
                        long end = ms.Position + chunkSize;
                        audioFormat = br.ReadUInt16();
                        channels = Math.Max(1, (int)br.ReadUInt16());
                        sampleRate = Math.Max(8000, br.ReadInt32());
                        br.ReadInt32();
                        br.ReadUInt16();
                        bitsPerSample = br.ReadUInt16();
                        ms.Position = end;
                    }
                    else if (chunkId == "data")
                    {
                        dataBytes = br.ReadBytes(chunkSize);
                        break;
                    }
                    else
                    {
                        ms.Position += chunkSize;
                    }
                    if ((chunkSize & 1) != 0 && ms.Position < ms.Length) ms.Position++;
                }

                if (dataBytes == null || dataBytes.Length == 0) return false;

                if (audioFormat == 3 && bitsPerSample == 32)
                {
                    int n = dataBytes.Length / 4;
                    monoOrInterleaved = new float[n];
                    Buffer.BlockCopy(dataBytes, 0, monoOrInterleaved, 0, n * 4);
                    return true;
                }

                if (bitsPerSample == 16)
                {
                    int n = dataBytes.Length / 2;
                    monoOrInterleaved = new float[n];
                    for (int i = 0; i < n; i++)
                    {
                        short s = BitConverter.ToInt16(dataBytes, i * 2);
                        monoOrInterleaved[i] = s / 32768f;
                    }
                    return true;
                }
                return false;
            }
        }
        catch { return false; }
    }

    public static void ExportWavFile(string path, float[] samples, int sampleRate, int channels)
    {
        if (samples == null || samples.Length == 0) return;
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        int dataBytes = samples.Length * 2;
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + dataBytes);
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16);
            bw.Write((ushort)1);
            bw.Write((ushort)channels);
            bw.Write(sampleRate);
            bw.Write(sampleRate * channels * 2);
            bw.Write((ushort)(channels * 2));
            bw.Write((ushort)16);
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write(dataBytes);
            for (int i = 0; i < samples.Length; i++)
            {
                short v = (short)Mathf.Clamp(Mathf.RoundToInt(samples[i] * 32767f), -32767, 32767);
                bw.Write(v);
            }
        }
    }
}

/// <summary>
/// Shared stateful DSP kernel used by BOTH live MilitaryRadioDspFilter (Audio thread)
/// and offline WAV export, ensuring live radio & exported samples match identically.
/// </summary>
internal struct RadioSignalProcessorState
{
    public uint Rng;
    public float Brown;
    public float CompEnv;
    public float FadingLfo1, FadingLfo2;
    public float EnginePhase;
    public float HoldSample;
    public int HoldCounter;

    // Digital PRC-152 packet loss & 18ms vocoder frame stutter ring buffer
    public float[] VocoderRing;
    public int VocRingWrite;
    public int StutterSamplesLeft;
    public int StutterReadOffset;
    public int DropSamplesLeft;

    // Enclosed cab/handset 4-tap short slapback ring buffer + rattle oscillator phase
    public float[] SlapRing;
    public int SlapWrite;
    public float SlapLp;
    public float RattlePhase;
    public int SlapTap1, SlapTap2, SlapTap3, SlapTap4;

    public RadioSignalProcessorState(int sr)
    {
        Rng = 0x5A17D9u;
        Brown = 0f;
        CompEnv = 0.08f;
        FadingLfo1 = 0f;
        FadingLfo2 = 0f;
        EnginePhase = 0f;
        HoldSample = 0f;
        HoldCounter = 0;
        int ringLen = Mathf.Max(256, Mathf.RoundToInt(0.022f * sr));
        VocoderRing = new float[ringLen];
        VocRingWrite = 0;
        StutterSamplesLeft = 0;
        StutterReadOffset = 0;
        DropSamplesLeft = 0;

        int sLen = Mathf.Max(1024, Mathf.RoundToInt(0.045f * sr));
        SlapRing = new float[sLen];
        SlapWrite = 0;
        SlapLp = 0f;
        RattlePhase = 0f;
        SlapTap1 = Mathf.Clamp(Mathf.RoundToInt(0.0065f * sr), 4, sLen - 1);
        SlapTap2 = Mathf.Clamp(Mathf.RoundToInt(0.0138f * sr), 8, sLen - 1);
        SlapTap3 = Mathf.Clamp(Mathf.RoundToInt(0.0235f * sr), 12, sLen - 1);
        SlapTap4 = Mathf.Clamp(Mathf.RoundToInt(0.0350f * sr), 16, sLen - 1);
    }

    public void Configure(RadioPresetMode preset, float jam)
    {
        if (VocoderRing == null)
            VocoderRing = new float[1024];
        if (SlapRing == null)
            SlapRing = new float[2048];
    }

    public float ProcessPreFilter(float voiceIn, float ambSample, int ambMood, bool enableAmbience, int sampleCounter, int sr, RadioPresetMode preset, float jam)
    {
        Rng ^= Rng << 13; Rng ^= Rng >> 17; Rng ^= Rng << 5;
        float n = ((Rng & 0xFFFF) / 32767.5f) - 1f;
        Brown = Brown * 0.965f + n * 0.14f;

        // 1. Optional armored vehicle hull intercom turbine/alternator bleed + mic-side combat ambience
        float envBed = 0f;
        if (preset == RadioPresetMode.VehicleIntercom)
        {
            EnginePhase += 2f * Mathf.PI * 105f / sr;
            if (EnginePhase > 6.283185f) EnginePhase -= 6.283185f;
            float turbine = Mathf.Sin(EnginePhase) * 0.022f + Mathf.Sin(EnginePhase * 2.0f) * 0.012f;
            envBed = turbine + Brown * 0.025f;
        }
        else if (preset == RadioPresetMode.AnalogVhfFm)
        {
            envBed = Brown * (0.003f + jam * 0.006f);
        }

        if (enableAmbience)
        {
            float ambGain = ambMood == 1 ? 0.22f : (ambMood == 2 ? 0.22f : 0.26f);
            envBed += ambSample * ambGain;
        }

        // 2. Rayleigh multi-frequency signal fading (above 12% jamming)
        float fadeMul = 1f;
        if (jam > 0.12f)
        {
            FadingLfo1 += 2f * Mathf.PI * (2.3f + jam * 5.2f) / sr;
            FadingLfo2 += 2f * Mathf.PI * (5.9f + jam * 9.4f) / sr;
            if (FadingLfo1 > 6.283185f) FadingLfo1 -= 6.283185f;
            if (FadingLfo2 > 6.283185f) FadingLfo2 -= 6.283185f;
            float fadeWave = 0.5f + 0.5f * (Mathf.Sin(FadingLfo1) * 0.6f + Mathf.Sin(FadingLfo2) * 0.4f);
            float fadeDepth = Mathf.Clamp01((jam - 0.12f) * 0.92f);
            fadeMul = Mathf.Lerp(1f, fadeWave, fadeDepth);
        }

        float v = voiceIn * fadeMul;

        // 3. Preset-specific jamming artifacts
        if (preset == RadioPresetMode.DigitalPrc152)
        {
            if (VocoderRing == null) VocoderRing = new float[1024];
            VocoderRing[VocRingWrite] = v;
            VocRingWrite = (VocRingWrite + 1) % VocoderRing.Length;

            // Digital packet-loss dropout OR 18ms robotic vocoder frame freeze
            if (DropSamplesLeft > 0)
            {
                DropSamplesLeft--;
                v = 0f;
            }
            else if (StutterSamplesLeft > 0)
            {
                int rIdx = (VocRingWrite - StutterReadOffset + VocoderRing.Length) % VocoderRing.Length;
                v = VocoderRing[rIdx];
                StutterSamplesLeft--;
            }
            else if (jam > 0.25f && (Rng % 900) < (uint)(jam * jam * 16f))
            {
                if ((Rng & 1u) == 0u)
                    DropSamplesLeft = Mathf.RoundToInt(Mathf.Lerp(0.018f, 0.065f, jam) * sr);
                else
                {
                    StutterSamplesLeft = Mathf.RoundToInt(Mathf.Lerp(0.035f, 0.110f, jam) * sr);
                    StutterReadOffset = Mathf.RoundToInt(0.016f * sr);
                }
            }

            // Downsample hold: ~11 kHz nominal -> ~4.8 kHz aliased robotic crunch at heavy jamming
            int decim = Mathf.RoundToInt(Mathf.Lerp(3f, 8.5f, jam));
            if (HoldCounter <= 0)
            {
                HoldSample = v;
                HoldCounter = Mathf.Max(1, decim);
            }
            else
            {
                HoldCounter--;
                v = HoldSample;
            }

            // Bit quantization crunch when heavily jammed
            if (jam > 0.30f)
            {
                float levels = Mathf.Lerp(48f, 6f, (jam - 0.30f) / 0.70f);
                v = Mathf.Round(v * levels) / levels;
            }

            // Digital vocoder noise floor is minimal until high BER (>0.55)
            float digGlitch = jam > 0.50f ? n * Mathf.Pow((jam - 0.50f) / 0.50f, 1.4f) * 0.14f : 0f;
            return v * Mathf.Lerp(1.0f, 0.55f, jam) + envBed + digGlitch;
        }
        else
        {
            // Analog VHF-FM / Vehicle Intercom: calibrated EW jamming SNR curve (0% clean, 55% noisy ~70% intelligible, 90% drowned out)
            if (DropSamplesLeft > 0)
            {
                DropSamplesLeft--;
                v *= 0.08f;
            }
            else if (jam > 0.45f && (Rng % 1500) < (uint)((jam - 0.43f) * 16f))
            {
                DropSamplesLeft = Mathf.RoundToInt(Mathf.Lerp(0.025f, 0.135f, Mathf.Clamp01((jam - 0.45f) / 0.55f)) * sr);
            }

            float voiceAtten = Mathf.Lerp(1.0f, 0.22f, Mathf.Pow(jam, 2.2f));
            float barrageAmp = 0.002f + Mathf.Pow(jam, 2.65f) * 0.19f;
            float crackle = (jam > 0.15f && (Rng % 560) == 0) ? n * (0.025f + Mathf.Pow(jam, 1.4f) * 0.18f) : 0f;
            float barrage = (Brown * 0.75f + n * 0.45f) * barrageAmp + crackle;
            return v * voiceAtten + envBed + barrage;
        }
    }

    public float ProcessPostFilter(float filteredMono, RadioPresetMode preset, float jam, int sr)
    {
        // Enclosed 4-tap cab/handset slapback echo (6.5 / 13.8 / 23.5 / 35.0 ms, damped @ ~1.6kHz)
        float echoed = filteredMono;
        if (SlapRing != null && SlapRing.Length > 32)
        {
            int slLen = SlapRing.Length;
            float r1 = SlapRing[(SlapWrite - SlapTap1 + slLen) % slLen];
            float r2 = SlapRing[(SlapWrite - SlapTap2 + slLen) % slLen];
            float r3 = SlapRing[(SlapWrite - SlapTap3 + slLen) % slLen];
            float r4 = SlapRing[(SlapWrite - SlapTap4 + slLen) % slLen];
            float rawRefl = r1 * 0.42f + r2 * 0.28f + r3 * 0.18f + r4 * 0.11f;
            SlapLp = SlapLp * 0.78f + rawRefl * 0.22f;
            float wet = preset == RadioPresetMode.VehicleIntercom ? 0.56f : 0.42f;
            echoed = filteredMono + SlapLp * wet;
            SlapRing[SlapWrite] = filteredMono + SlapLp * 0.18f;
            SlapWrite = (SlapWrite + 1) % slLen;
        }

        float absM = echoed >= 0f ? echoed : -echoed;
        CompEnv = CompEnv * 0.9965f + absM * 0.0035f;
        float target = Mathf.Lerp(0.32f, 0.38f, jam);
        float agc = CompEnv > 0.020f ? (target / CompEnv) : 3.2f;
        if (agc > 4.4f) agc = 4.4f;
        if (agc < 0.65f) agc = 0.65f;

        float drive = preset == RadioPresetMode.AnalogVhfFm ? 2.55f : (preset == RadioPresetMode.VehicleIntercom ? 3.05f : 2.10f);
        drive *= Mathf.Lerp(1.0f, 1.55f, jam);
        float driven = echoed * agc * drive;

        // Overdriven vintage speaker cone / chassis rattle when loud peaks saturate
        float absDr = driven >= 0f ? driven : -driven;
        if (absDr > 0.72f)
        {
            RattlePhase += 2f * Mathf.PI * 235f / Mathf.Max(8000, sr);
            if (RattlePhase > 6.283185f) RattlePhase -= 6.283185f;
            float buzz = (RattlePhase < 3.14159f ? 1f : -1f) * 0.5f + Mathf.Sin(RattlePhase * 2f) * 0.5f;
            driven += buzz * Mathf.Min(0.38f, (absDr - 0.72f) * 0.32f);
        }

        float asym = Mathf.Lerp(0.10f, 0.18f, jam);
        float sat = (float)(Math.Tanh(driven + asym) - Math.Tanh(asym)) * 0.85f;
        if (sat > 0.95f) sat = 0.95f;
        else if (sat < -0.95f) sat = -0.95f;
        return sat;
    }
}

/// <summary>
/// Live Unity OnAudioFilterRead military radio DSP filter:
/// Strict Squelch Gate (100% silence when idle!) + Analog VHF / Digital PRC-152 / Vehicle Intercom
/// + 0-100% Electromagnetic Jamming BEFORE narrowband 350-3200Hz handset EQ + heavy AGC.
/// </summary>
public class MilitaryRadioDspFilter : MonoBehaviour
{
    public volatile bool RadioFilterEnabled = true;
    public volatile bool CarrierOpen = false;
    public volatile float JammingLevel = 0.0f;
    public volatile int PresetIndex = 0;
    public volatile bool BlastBleedEnabled = true;
    public volatile bool CombatAmbienceEnabled = true;
    public volatile int AmbienceMood = 0; // 0=wind, 1=firefight+squad chatter, 2=armored cabin
    public CombatAmbienceBank AmbienceBank;
    public volatile bool UseStreamFeed = false;

    public readonly StreamingRadioBuffer StreamBuffer = new StreamingRadioBuffer();
    double ambPhase24k;
    float[] streamScratch = new float[2048];
    public readonly float[] ScopeRing = new float[512];
    public volatile int ScopeWriteIdx;
    public volatile float LiveOutputRms;

    // 4th-order HPF + 4th-order LPF + dual speaker-box peaking EQ (860Hz box + 2150Hz diaphragm)
    float hpB0, hpB1, hpB2, hpA1, hpA2;
    float lpB0, lpB1, lpB2, lpA1, lpA2;
    float bxB0, bxB1, bxB2, bxA1, bxA2;
    float pkB0, pkB1, pkB2, pkA1, pkA2;
    int cachedSr = -1;
    int cachedCutKey = -1;

    readonly float[,] hpState = new float[2, 4]; // [stage, x1/x2/y1/y2]
    readonly float[,] lpState = new float[2, 4];
    readonly float[] bxState = new float[4];
    readonly float[] pkState = new float[4];

    RadioSignalProcessorState procState;
    bool stateInit;
    int sampleCounter;
    volatile float pendingBleedAmp;
    float activeBleedAmp;

    public void TriggerBlastMicBleed(float strength)
    {
        if (!BlastBleedEnabled) return;
        pendingBleedAmp = Mathf.Clamp01(strength);
    }

    void UpdateCoefficients(int sr, int presetInt, float jam)
    {
        cachedSr = sr;
        int jBucket = Mathf.RoundToInt(jam * 20f);
        cachedCutKey = (sr << 10) | (presetInt << 6) | jBucket;

        var preset = (RadioPresetMode)Mathf.Clamp(presetInt, 0, 2);
        float hpHz = preset == RadioPresetMode.VehicleIntercom ? 290f : Mathf.Lerp(350f, 480f, Mathf.Max(0f, jam - 0.35f) / 0.65f);
        float lpHz = preset == RadioPresetMode.VehicleIntercom ? 2550f : Mathf.Lerp(3050f, 2000f, Mathf.Max(0f, jam - 0.35f) / 0.65f);

        float wHp = 2f * Mathf.PI * hpHz / sr;
        float cwHp = Mathf.Cos(wHp), swHp = Mathf.Sin(wHp), alHp = swHp / (2f * 0.707f), a0Hp = 1f + alHp;
        hpB0 = ((1f + cwHp) * 0.5f) / a0Hp; hpB1 = (-(1f + cwHp)) / a0Hp; hpB2 = hpB0;
        hpA1 = (-2f * cwHp) / a0Hp; hpA2 = (1f - alHp) / a0Hp;

        float wLp = 2f * Mathf.PI * lpHz / sr;
        float cwLp = Mathf.Cos(wLp), swLp = Mathf.Sin(wLp), alLp = swLp / (2f * 0.707f), a0Lp = 1f + alLp;
        lpB0 = ((1f - cwLp) * 0.5f) / a0Lp; lpB1 = (1f - cwLp) / a0Lp; lpB2 = lpB0;
        lpA1 = (-2f * cwLp) / a0Lp; lpA2 = (1f - alLp) / a0Lp;

        // Speaker box hollow resonance (+5.5/+6.5 dB @ 860 Hz)
        float boxGain = preset == RadioPresetMode.VehicleIntercom ? 6.5f : 5.5f;
        float wBx = 2f * Mathf.PI * 860f / sr;
        float cwBx = Mathf.Cos(wBx), swBx = Mathf.Sin(wBx), aBx = Mathf.Pow(10f, boxGain / 40f), alBx = swBx / (2f * 3.2f), a0Bx = 1f + alBx / aBx;
        bxB0 = (1f + alBx * aBx) / a0Bx; bxB1 = (-2f * cwBx) / a0Bx; bxB2 = (1f - alBx * aBx) / a0Bx;
        bxA1 = (-2f * cwBx) / a0Bx; bxA2 = (1f - alBx / aBx) / a0Bx;

        // Diaphragm bite peaking (+4.5 dB @ 2150 Hz)
        float wPk = 2f * Mathf.PI * 2150f / sr;
        float cwPk = Mathf.Cos(wPk), swPk = Mathf.Sin(wPk), A = 1.2957f, alPk = swPk / (2f * 3.6f), a0Pk = 1f + alPk / A;
        pkB0 = (1f + alPk * A) / a0Pk; pkB1 = (-2f * cwPk) / a0Pk; pkB2 = (1f - alPk * A) / a0Pk;
        pkA1 = (-2f * cwPk) / a0Pk; pkA2 = (1f - alPk / A) / a0Pk;
    }

    static float StepBiquad(float x, float b0, float b1, float b2, float a1, float a2, float[,] st, int stage)
    {
        float y = b0 * x + b1 * st[stage, 0] + b2 * st[stage, 1] - a1 * st[stage, 2] - a2 * st[stage, 3];
        st[stage, 1] = st[stage, 0]; st[stage, 0] = x;
        st[stage, 3] = st[stage, 2]; st[stage, 2] = y;
        return y;
    }

    void OnAudioFilterRead(float[] data, int channels)
    {
        int sr = AudioSettings.outputSampleRate;
        if (sr <= 0) sr = 48000;
        if (!stateInit)
        {
            procState = new RadioSignalProcessorState(sr);
            stateInit = true;
        }

        bool carrier = CarrierOpen;
        bool applyRadio = RadioFilterEnabled;
        float jam = Mathf.Clamp01(JammingLevel);
        int presetInt = Mathf.Clamp(PresetIndex, 0, 2);
        var preset = (RadioPresetMode)presetInt;

        int jBucket = Mathf.RoundToInt(jam * 20f);
        int key = (sr << 10) | (presetInt << 6) | jBucket;
        if (sr != cachedSr || key != cachedCutKey) UpdateCoefficients(sr, presetInt, jam);

        if (pendingBleedAmp > activeBleedAmp)
        {
            activeBleedAmp = pendingBleedAmp;
            pendingBleedAmp = 0f;
        }

        int n = data.Length;
        int chCount = Math.Max(1, channels);
        int frames = n / chCount;
        bool streamMode = UseStreamFeed;
        if (streamMode)
        {
            if (streamScratch == null || streamScratch.Length < frames)
                streamScratch = new float[Math.Max(frames, 2048)];
            int popped = StreamBuffer.PopBlock(streamScratch, frames, out bool eosEmpty);
            for (int f = 0; f < frames; f++)
            {
                float sv = f < popped ? streamScratch[f] : 0f;
                for (int c = 0; c < chCount; c++)
                    data[f * chCount + c] = sv;
            }
            if (eosEmpty)
            {
                UseStreamFeed = false;
                CarrierOpen = false;
            }
        }

        float inputPeak = 0f;
        for (int i = 0; i < n; i++)
        {
            float a = data[i] >= 0f ? data[i] : -data[i];
            if (a > inputPeak) inputPeak = a;
        }

        // Strict Squelch Gate: if carrier is closed AND no voice PCM is flowing, mute output to exact 0.000!
        int scopeIdx = ScopeWriteIdx;
        if (!carrier && !streamMode && inputPeak < 1e-5f)
        {
            Array.Clear(data, 0, n);
            for (int i = 0; i < n; i += Math.Max(1, channels * 4))
            {
                ScopeRing[scopeIdx] = 0f;
                scopeIdx = (scopeIdx + 1) & 511;
            }
            ScopeWriteIdx = scopeIdx;
            LiveOutputRms = 0f;
            activeBleedAmp = 0f;
            return;
        }

        double ambStep24k = 24000.0 / sr;
        bool useAmb = CombatAmbienceEnabled && AmbienceBank != null;
        int ambMoodNow = AmbienceMood;

        double sumSq = 0.0;
        for (int i = 0; i < n; i += chCount)
        {
            float mono = 0f;
            for (int c = 0; c < chCount; c++) mono += data[i + c];
            mono /= chCount;

            float outMono = mono;
            if (applyRadio)
            {
                float ambSmp = 0f;
                if (useAmb)
                {
                    ambSmp = AmbienceBank.SampleLinear(ambMoodNow, ambPhase24k);
                    ambPhase24k += ambStep24k;
                }
                float pre = procState.ProcessPreFilter(mono, ambSmp, ambMoodNow, useAmb, sampleCounter++, sr, preset, jam);
                if (activeBleedAmp > 0.005f)
                {
                    uint r = procState.Rng;
                    r ^= r << 13; r ^= r >> 17; r ^= r << 5;
                    procState.Rng = r;
                    float bn = ((r & 0xFFFF) / 32767.5f) - 1f;
                    pre += bn * activeBleedAmp * 0.28f;
                    activeBleedAmp *= 0.9993f;
                }

                // 4th-order HPF -> 4th-order LPF -> 860Hz hollow box peak -> 2150Hz diaphragm peak
                float f = StepBiquad(pre, hpB0, hpB1, hpB2, hpA1, hpA2, hpState, 0);
                f = StepBiquad(f, hpB0, hpB1, hpB2, hpA1, hpA2, hpState, 1);
                f = StepBiquad(f, lpB0, lpB1, lpB2, lpA1, lpA2, lpState, 0);
                f = StepBiquad(f, lpB0, lpB1, lpB2, lpA1, lpA2, lpState, 1);

                float bx = bxB0 * f + bxB1 * bxState[0] + bxB2 * bxState[1] - bxA1 * bxState[2] - bxA2 * bxState[3];
                bxState[1] = bxState[0]; bxState[0] = f; bxState[3] = bxState[2]; bxState[2] = bx;

                float p = pkB0 * bx + pkB1 * pkState[0] + pkB2 * pkState[1] - pkA1 * pkState[2] - pkA2 * pkState[3];
                pkState[1] = pkState[0]; pkState[0] = bx; pkState[3] = pkState[2]; pkState[2] = p;

                outMono = procState.ProcessPostFilter(p, preset, jam, sr);
            }

            for (int c = 0; c < chCount; c++)
                data[i + c] = outMono;

            sumSq += outMono * outMono;
            if ((i / chCount) % 4 == 0)
            {
                ScopeRing[scopeIdx] = outMono;
                scopeIdx = (scopeIdx + 1) & 511;
            }
        }

        ScopeWriteIdx = scopeIdx;
        LiveOutputRms = Mathf.Sqrt((float)(sumSq / Math.Max(1, n / chCount)));
    }
}
