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

    static readonly string[] RoleNormalCalls = { "一号汇报", "二号报告", "三号就位", "四号确认" };
    static readonly string[] RoleUrgentCalls = { "一号紧急呼叫", "二号紧急呼叫", "三号呼叫支援", "四号车况告警" };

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

        int gapN = Mathf.RoundToInt((urgent ? 0.048f : 0.078f) * BankSampleRate);
        int cfN = Mathf.RoundToInt(0.020f * BankSampleRate);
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
            ? (sec == "close" ? "正前方不到两百米" : (sec == "mid" ? "两点钟两百米" : "左边沙坡全是车"))
            : (sec == "close" ? "两点钟一百米" : (sec == "mid" ? "北侧洼地两百米" : "左翼沙坡后面"));
        string tTxt = urgent
            ? (tgt == "armor" ? "重坦直接压上来了" : (tgt == "arty" ? "对面重炮砸过来了" : (tgt == "clear" ? "左翼实在顶不住了" : "打掉一辆还在冒烟")))
            : (tgt == "armor" ? "有敌方装甲车队" : (tgt == "arty" ? "发现对面炮兵阵地" : (tgt == "clear" ? "目前视野清楚没动静" : "目标已经起火停了")));
        string aTxt = urgent
            ? (act == "hold" ? "所有人找掩体！" : (act == "smoke" ? "快打烟给支援！" : (act == "fire" ? "直接朝这边压炮火！" : "弹药见底了快点！")))
            : (act == "hold" ? "继续警戒观察。" : (act == "smoke" ? "先拉烟掩护。" : (act == "fire" ? "坐标发过去了等命令。" : "随时可以往前压。")));
        return $"{call}，{sTxt}，{tTxt}，{aTxt}";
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
/// Stage 16 R2: Pure-sine-free Procedural + Hybrid CC0 Physics Explosion Synthesizer,
/// Strict-Squelch Military Radio DSP (Analog VHF / Digital PRC-152 / Vehicle Intercom + 0-100% EW Jamming),
/// WAV Codec & Exporter.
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
    /// Authentic mechanical PTT microswitch clack + band-limited VHF squelch tail (ZERO sci-fi sine beeps).
    /// </summary>
    public static AudioClip BuildPttClickClip(bool startTone, RadioPresetMode preset = RadioPresetMode.AnalogVhfFm)
    {
        int sr = SynthSampleRate;
        float sec = startTone
            ? (preset == RadioPresetMode.DigitalPrc152 ? 0.024f : 0.022f)
            : (preset == RadioPresetMode.DigitalPrc152 ? 0.048f : 0.105f);
        int len = Mathf.RoundToInt(sec * sr);
        float[] pcm = new float[len];
        uint rng = startTone ? 0x1117u : 0x2229u;

        for (int i = 0; i < len; i++)
        {
            float t = i / (float)sr;
            float n = NextRand(ref rng);
            if (startTone)
            {
                // Mechanical thumb-switch clack + sub-millisecond relay transient
                float clack = n * Mathf.Exp(-t * 280f) * 0.85f;
                float carrierBreak = n * (t > 0.006f ? Mathf.Exp(-(t - 0.006f) * 140f) * 0.25f : 0f);
                pcm[i] = clack + carrierBreak;
            }
            else if (preset == RadioPresetMode.DigitalPrc152)
            {
                // PRC-152 digital carrier drop: short clipped transient + relay reset click
                float drop = (Mathf.Floor(n * 4f) / 4f) * Mathf.Exp(-t * 95f) * 0.42f;
                float relay = t > 0.026f ? n * Mathf.Exp(-(t - 0.026f) * 260f) * 0.55f : 0f;
                pcm[i] = drop + relay;
            }
            else
            {
                // Analog VHF squelch tail ("shhh-tk!"): 75ms broadband carrier noise -> sharp snap + relay click
                float hissBurst = t < 0.078f ? n * 0.36f * (1f - t / 0.14f) : n * Mathf.Exp(-(t - 0.078f) * 180f) * 0.30f;
                float snapClick = t > 0.076f ? n * Mathf.Exp(-(t - 0.076f) * 310f) * 0.65f : 0f;
                pcm[i] = hissBurst + snapClick;
            }
        }

        // Strict radio narrowband filtering so zero raw fullband white noise escapes
        ApplyBiquadHighPassInPlace(pcm, sr, 450f, 0.707f);
        ApplyBiquadLowPassInPlace(pcm, sr, 3000f, 0.707f);
        for (int i = 0; i < len; i++) pcm[i] = Mathf.Clamp(pcm[i] * 0.85f, -0.88f, 0.88f);

        var clip = AudioClip.Create(startTone ? $"PTT_On_{preset}" : $"PTT_Squelch_{preset}", len, 1, sr, false);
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
    /// Ambient cabin/field bed + Rayleigh fading + EW Jamming (barrage noise OR digital packet loss & vocoder freeze)
    /// -> 4th-order narrowband handset EQ (350-3200Hz + 2kHz +4.5dB peak) -> heavy AGC -> asymmetric tanh soft clip.
    /// Zero noise outside the transmission window; ALL jamming goes inside the radio bandpass filter.
    /// </summary>
    public static float[] ProcessVoiceThroughRadioOffline(
        float[] dryMono,
        int sr,
        RadioPresetMode preset,
        float jammingLevel,
        bool enableRadio)
    {
        float[] buf = new float[dryMono.Length];
        Array.Copy(dryMono, buf, dryMono.Length);
        if (!enableRadio) return buf;

        float jam = Mathf.Clamp01(jammingLevel);
        var proc = new RadioSignalProcessorState(sr);
        proc.Configure(preset, jam);

        // Pass 1: fading + EW jamming + environmental mic bed (pre-filter!)
        for (int i = 0; i < buf.Length; i++)
            buf[i] = proc.ProcessPreFilter(buf[i], i, sr, preset, jam);

        // Pass 2: 4th-order HPF + 4th-order LPF + 2kHz handset peak (+3.2dB, identical to live filter)
        float hpHz = preset == RadioPresetMode.VehicleIntercom ? 300f : Mathf.Lerp(320f, 460f, Mathf.Max(0f, jam - 0.35f) / 0.65f);
        float lpHz = preset == RadioPresetMode.VehicleIntercom ? 2850f : Mathf.Lerp(3350f, 2100f, Mathf.Max(0f, jam - 0.35f) / 0.65f);
        ApplyBiquadHighPassInPlace(buf, sr, hpHz, 0.707f);
        ApplyBiquadHighPassInPlace(buf, sr, hpHz, 0.707f);
        ApplyBiquadLowPassInPlace(buf, sr, lpHz, 0.707f);
        ApplyBiquadLowPassInPlace(buf, sr, lpHz, 0.707f);
        ApplyBiquadPeakingInPlace(buf, sr, 2000f, 1.5f, 3.2f);

        // Pass 3: Heavy military AGC compressor + asymmetric soft clip
        for (int i = 0; i < buf.Length; i++)
            buf[i] = proc.ProcessPostFilter(buf[i], preset, jam);

        return buf;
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
    }

    public void Configure(RadioPresetMode preset, float jam)
    {
        if (VocoderRing == null)
            VocoderRing = new float[1024];
    }

    public float ProcessPreFilter(float voiceIn, int sampleCounter, int sr, RadioPresetMode preset, float jam)
    {
        Rng ^= Rng << 13; Rng ^= Rng >> 17; Rng ^= Rng << 5;
        float n = ((Rng & 0xFFFF) / 32767.5f) - 1f;
        Brown = Brown * 0.965f + n * 0.14f;

        // 1. Optional armored vehicle hull intercom turbine/alternator bleed (before narrowband filter)
        float envBed = 0f;
        if (preset == RadioPresetMode.VehicleIntercom)
        {
            EnginePhase += 2f * Mathf.PI * 105f / sr;
            if (EnginePhase > 6.283185f) EnginePhase -= 6.283185f;
            float turbine = Mathf.Sin(EnginePhase) * 0.018f + Mathf.Sin(EnginePhase * 2.0f) * 0.010f;
            envBed = turbine + Brown * 0.022f;
        }
        else if (preset == RadioPresetMode.AnalogVhfFm)
        {
            envBed = Brown * (0.002f + jam * 0.006f);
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

    public float ProcessPostFilter(float filteredMono, RadioPresetMode preset, float jam)
    {
        float absM = filteredMono >= 0f ? filteredMono : -filteredMono;
        CompEnv = CompEnv * 0.9965f + absM * 0.0035f;
        float target = Mathf.Lerp(0.28f, 0.36f, jam);
        float agc = CompEnv > 0.020f ? (target / CompEnv) : 3.2f;
        if (agc > 4.2f) agc = 4.2f;
        if (agc < 0.65f) agc = 0.65f;

        float drive = preset == RadioPresetMode.AnalogVhfFm ? 1.75f : (preset == RadioPresetMode.VehicleIntercom ? 2.15f : 1.65f);
        drive *= Mathf.Lerp(1.0f, 1.55f, jam);
        float driven = filteredMono * agc * drive;
        float asym = Mathf.Lerp(0.06f, 0.14f, jam);
        float sat = (float)(Math.Tanh(driven + asym) - Math.Tanh(asym)) * 0.84f;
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
    public volatile bool UseStreamFeed = false;

    public readonly StreamingRadioBuffer StreamBuffer = new StreamingRadioBuffer();
    float[] streamScratch = new float[2048];
    public readonly float[] ScopeRing = new float[512];
    public volatile int ScopeWriteIdx;
    public volatile float LiveOutputRms;

    // 4th-order HPF (2 cascaded biquads) + 4th-order LPF + 2kHz peaking EQ
    float hpB0, hpB1, hpB2, hpA1, hpA2;
    float lpB0, lpB1, lpB2, lpA1, lpA2;
    float pkB0, pkB1, pkB2, pkA1, pkA2;
    int cachedSr = -1;
    int cachedCutKey = -1;

    readonly float[,] hpState = new float[2, 4]; // [stage, x1/x2/y1/y2]
    readonly float[,] lpState = new float[2, 4];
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
        float hpHz = preset == RadioPresetMode.VehicleIntercom ? 300f : Mathf.Lerp(320f, 460f, Mathf.Max(0f, jam - 0.35f) / 0.65f);
        float lpHz = preset == RadioPresetMode.VehicleIntercom ? 2850f : Mathf.Lerp(3350f, 2100f, Mathf.Max(0f, jam - 0.35f) / 0.65f);

        float wHp = 2f * Mathf.PI * hpHz / sr;
        float cwHp = Mathf.Cos(wHp), swHp = Mathf.Sin(wHp), alHp = swHp / (2f * 0.707f), a0Hp = 1f + alHp;
        hpB0 = ((1f + cwHp) * 0.5f) / a0Hp; hpB1 = (-(1f + cwHp)) / a0Hp; hpB2 = hpB0;
        hpA1 = (-2f * cwHp) / a0Hp; hpA2 = (1f - alHp) / a0Hp;

        float wLp = 2f * Mathf.PI * lpHz / sr;
        float cwLp = Mathf.Cos(wLp), swLp = Mathf.Sin(wLp), alLp = swLp / (2f * 0.707f), a0Lp = 1f + alLp;
        lpB0 = ((1f - cwLp) * 0.5f) / a0Lp; lpB1 = (1f - cwLp) / a0Lp; lpB2 = lpB0;
        lpA1 = (-2f * cwLp) / a0Lp; lpA2 = (1f - alLp) / a0Lp;

        // +3.2 dB peaking around 2000 Hz (H-250/U military handset clarity mid-boost)
        float wPk = 2f * Mathf.PI * 2000f / sr;
        float cwPk = Mathf.Cos(wPk), swPk = Mathf.Sin(wPk), A = 1.20226f, alPk = swPk / (2f * 1.5f), a0Pk = 1f + alPk / A;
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

        double sumSq = 0.0;
        for (int i = 0; i < n; i += chCount)
        {
            float mono = 0f;
            for (int c = 0; c < chCount; c++) mono += data[i + c];
            mono /= chCount;

            float outMono = mono;
            if (applyRadio)
            {
                float pre = procState.ProcessPreFilter(mono, sampleCounter++, sr, preset, jam);
                if (activeBleedAmp > 0.005f)
                {
                    uint r = procState.Rng;
                    r ^= r << 13; r ^= r >> 17; r ^= r << 5;
                    procState.Rng = r;
                    float bn = ((r & 0xFFFF) / 32767.5f) - 1f;
                    pre += bn * activeBleedAmp * 0.28f;
                    activeBleedAmp *= 0.9993f;
                }

                // 4th-order HPF -> 4th-order LPF -> +4.5 dB @ 2kHz peaking EQ
                float f = StepBiquad(pre, hpB0, hpB1, hpB2, hpA1, hpA2, hpState, 0);
                f = StepBiquad(f, hpB0, hpB1, hpB2, hpA1, hpA2, hpState, 1);
                f = StepBiquad(f, lpB0, lpB1, lpB2, lpA1, lpA2, lpState, 0);
                f = StepBiquad(f, lpB0, lpB1, lpB2, lpA1, lpA2, lpState, 1);

                float p = pkB0 * f + pkB1 * pkState[0] + pkB2 * pkState[1] - pkA1 * pkState[2] - pkA2 * pkState[3];
                pkState[1] = pkState[0]; pkState[0] = f; pkState[3] = pkState[2]; pkState[2] = p;

                outMono = procState.ProcessPostFilter(p, preset, jam);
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
