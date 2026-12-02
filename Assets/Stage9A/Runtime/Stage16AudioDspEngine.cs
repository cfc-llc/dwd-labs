using System;
using System.IO;
using System.Text;
using Dwd.SimCore;
using UnityEngine;

/// <summary>
/// Stage 16: Real-time Procedural Physics Explosion Synthesizer,
/// Military Radio DSP Filter (OnAudioFilterRead), WAV Codec & Exporter.
/// </summary>
public static class ProceduralAudioDsp
{
    public const int SynthSampleRate = 44100;

    public static AudioClip SynthesizeBlastClip(in AcousticPropagationEvent ev, int listenerXMm, int listenerZMm)
    {
        float[] stereo = SynthesizeBlastStereoPcm(in ev, listenerXMm, listenerZMm);
        var clip = AudioClip.Create($"Blast_{ev.EventId}_{ev.Ordnance}_{ev.Material}", stereo.Length / 2, 2, SynthSampleRate, false);
        clip.SetData(stereo, 0);
        return clip;
    }

    public static float[] SynthesizeBlastStereoPcm(in AcousticPropagationEvent ev, int listenerXMm, int listenerZMm)
    {
        int sr = SynthSampleRate;
        float duration = Mathf.Clamp(0.85f + ev.ReverbTailMs / 1000f, 0.9f, 2.5f);
        int frames = Mathf.CeilToInt(duration * sr);
        float[] mono = new float[frames];

        float crackW = ev.CrackWeightPermille / 1000f;
        float subW = ev.SubBassWeightPermille / 1000f;
        float roarW = ev.RoarWeightPermille / 1000f;
        float debrisW = ev.DebrisWeightPermille / 1000f;
        float tntNorm = Mathf.Clamp01(Mathf.Log10(Mathf.Max(100f, ev.TntGrams)) / 4.6f);

        uint rng = ev.Seed != 0u ? ev.Seed : 0x16A0D10u;
        float NextNoise()
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            return ((rng & 0xFFFF) / 32767.5f) - 1f;
        }

        // Pink noise filter state for roar
        float b0 = 0f, b1 = 0f, b2 = 0f;
        float subPhase = 0f;

        // Layer decay constants scaled by TNT mass
        float crackDecay = Mathf.Lerp(95f, 42f, tntNorm);
        float subDur = Mathf.Lerp(0.16f, 0.56f, tntNorm);
        float roarDecay = Mathf.Lerp(5.8f, 1.45f, tntNorm);

        // Precompute material debris taps (up to 10 random micro-impacts)
        int tapCount = ev.Material == AudioSurfaceMaterial.Water ? 8 : 10;
        float[] tapTimes = new float[tapCount];
        float[] tapFreqs = new float[tapCount];
        float[] tapAmps = new float[tapCount];
        for (int k = 0; k < tapCount; k++)
        {
            float rn0 = (NextNoise() + 1f) * 0.5f;
            float rn1 = (NextNoise() + 1f) * 0.5f;
            tapTimes[k] = 0.055f + rn0 * (ev.Material == AudioSurfaceMaterial.Water ? 0.95f : 0.72f);
            tapFreqs[k] = ev.Material == AudioSurfaceMaterial.Steel ? Mathf.Lerp(560f, 2350f, rn1)
                        : (ev.Material == AudioSurfaceMaterial.Concrete ? Mathf.Lerp(140f, 640f, rn1)
                        : (ev.Material == AudioSurfaceMaterial.Water ? Mathf.Lerp(90f, 480f, rn1)
                        : Mathf.Lerp(110f, 340f, rn1)));
            tapAmps[k] = (0.35f + 0.65f * ((NextNoise() + 1f) * 0.5f)) * debrisW;
        }

        for (int i = 0; i < frames; i++)
        {
            float t = i / (float)sr;
            float n = NextNoise();

            // 1. Supersonic shock transient crack
            float crackEnv = Mathf.Exp(-t * crackDecay);
            float crack = (n * 0.85f + Mathf.Sign(n) * 0.25f) * crackEnv * crackW;

            // 2. Pitch-swept chest-thump sub-bass
            float subFreq = Mathf.Lerp(122f, 24f, Mathf.Clamp01(t / subDur));
            subPhase += 2f * Mathf.PI * subFreq / sr;
            float subEnv = Mathf.Exp(-t * (4.8f - tntNorm * 2.7f));
            float sub = (float)Math.Tanh(Mathf.Sin(subPhase) * 1.4f) * subEnv * subW;

            // 3. Fireball & blast wave pink roar
            b0 = 0.997f * b0 + n * 0.045f;
            b1 = 0.985f * b1 + n * 0.075f;
            b2 = 0.945f * b2 + n * 0.14f;
            float roarAttack = Mathf.Clamp01(t / 0.022f);
            float roarEnv = roarAttack * Mathf.Exp(-t * roarDecay);
            float roar = (b0 + b1 + b2) * 1.6f * roarEnv * roarW;

            // 4. Material-specific debris & splash response
            float debris = 0f;
            for (int k = 0; k < tapCount; k++)
            {
                float dt = t - tapTimes[k];
                if (dt < 0f || dt > 0.35f) continue;
                if (ev.Material == AudioSurfaceMaterial.Steel)
                {
                    float ring = Mathf.Sin(2f * Mathf.PI * tapFreqs[k] * dt) * Mathf.Exp(-dt * 24f);
                    debris += ring * tapAmps[k] * 0.35f;
                }
                else if (ev.Material == AudioSurfaceMaterial.Concrete)
                {
                    float chunk = (n * 0.7f + Mathf.Sin(2f * Mathf.PI * tapFreqs[k] * dt) * 0.4f) * Mathf.Exp(-dt * 38f);
                    debris += chunk * tapAmps[k] * 0.42f;
                }
                else if (ev.Material == AudioSurfaceMaterial.Water)
                {
                    float bubble = Mathf.Sin(2f * Mathf.PI * (tapFreqs[k] + dt * 220f) * dt) * Mathf.Exp(-dt * 12f);
                    float spray = n * Mathf.Exp(-dt * 7.5f) * 0.45f;
                    debris += (bubble * 0.3f + spray) * tapAmps[k] * 0.40f;
                }
                else // Sand muffled grit
                {
                    float grit = (b1 * 0.8f + n * 0.25f) * Mathf.Exp(-dt * 22f);
                    debris += grit * tapAmps[k] * 0.38f;
                }
            }

            mono[i] = crack * 0.72f + sub * 0.82f + roar * 0.78f + debris * 0.58f;
        }

        // Canyon 3-tap early reflection tail (scaled by distance)
        float reflWet = Mathf.Clamp01(ev.DistanceMm / 260000f * 0.42f + 0.14f);
        int d1 = Mathf.RoundToInt(0.065f * sr);
        int d2 = Mathf.RoundToInt(0.138f * sr);
        int d3 = Mathf.RoundToInt(0.245f * sr);
        float[] withTail = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            float s = mono[i];
            if (i >= d1) s += mono[i - d1] * 0.38f * reflWet;
            if (i >= d2) s += mono[i - d2] * 0.25f * reflWet;
            if (i >= d3) s += mono[i - d3] * 0.16f * reflWet;
            withTail[i] = s;
        }

        // Apply atmospheric distance low-pass biquad (at ev.LowPassCutoffHz)
        float cutoff = Mathf.Clamp(ev.LowPassCutoffHz, 450f, 18000f);
        if (cutoff < 15500f)
        {
            ApplyBiquadLowPassInPlace(withTail, sr, cutoff, 0.707f);
            ApplyBiquadLowPassInPlace(withTail, sr, cutoff, 0.707f); // 24dB/oct atmospheric roll-off
        }

        // Final soft-clip headroom + gain scaling + stereo azimuth panning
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

    public static AudioClip BuildPttClickClip(bool startTone)
    {
        int sr = SynthSampleRate;
        int len = Mathf.RoundToInt((startTone ? 0.055f : 0.130f) * sr);
        float[] pcm = new float[len];
        uint rng = startTone ? 0x1111u : 0x2222u;
        for (int i = 0; i < len; i++)
        {
            float t = i / (float)sr;
            rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
            float n = ((rng & 0xFFFF) / 32767.5f) - 1f;
            if (startTone)
            {
                float click = Mathf.Sin(2f * Mathf.PI * 1920f * t) * Mathf.Exp(-t * 140f);
                float burst = n * Mathf.Exp(-t * 95f) * 0.4f;
                pcm[i] = Mathf.Clamp((click + burst) * 0.55f, -0.9f, 0.9f);
            }
            else
            {
                float squelch = n * (t < 0.085f ? 0.42f : Mathf.Exp(-(t - 0.085f) * 80f) * 0.42f);
                float roger = Mathf.Sin(2f * Mathf.PI * 1340f * t) * (t < 0.035f ? 0.25f : 0f);
                pcm[i] = Mathf.Clamp(squelch + roger, -0.9f, 0.9f);
            }
        }
        var clip = AudioClip.Create(startTone ? "PTT_On" : "PTT_Squelch", len, 1, sr, false);
        clip.SetData(pcm, 0);
        return clip;
    }

    public static void ApplyBiquadLowPassInPlace(float[] samples, int sr, float freq, float q)
    {
        float w0 = 2f * Mathf.PI * Mathf.Clamp(freq, 40f, sr * 0.45f) / sr;
        float cw = Mathf.Cos(w0);
        float sw = Mathf.Sin(w0);
        float alpha = sw / (2f * q);
        float b0 = (1f - cw) * 0.5f;
        float b1 = 1f - cw;
        float b2 = b0;
        float a0 = 1f + alpha;
        float a1 = -2f * cw;
        float a2 = 1f - alpha;

        b0 /= a0; b1 /= a0; b2 /= a0; a1 /= a0; a2 /= a0;
        float x1 = 0f, x2 = 0f, y1 = 0f, y2 = 0f;
        for (int i = 0; i < samples.Length; i++)
        {
            float x = samples[i];
            float y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
            x2 = x1; x1 = x; y2 = y1; y1 = y;
            samples[i] = y;
        }
    }

    public static float[] ProcessVoiceThroughRadioOffline(float[] dryMono, int sr, float interference, float drive, bool enableRadio)
    {
        float[] buf = new float[dryMono.Length];
        Array.Copy(dryMono, buf, dryMono.Length);
        if (!enableRadio) return buf;

        // 2nd-order HighPass 300 Hz + LowPass 3400 Hz
        ApplyBiquadHighPassInPlace(buf, sr, 300f, 0.707f);
        ApplyBiquadLowPassInPlace(buf, sr, 3400f, 0.707f);

        uint rng = 0x5A17D9u;
        float rmsEnv = 0.05f;
        for (int i = 0; i < buf.Length; i++)
        {
            float s = buf[i];
            rmsEnv = rmsEnv * 0.996f + Mathf.Abs(s) * 0.004f;
            float gainComp = Mathf.Clamp(0.24f / Mathf.Max(0.03f, rmsEnv), 0.7f, 3.2f);
            float driven = s * gainComp * Mathf.Max(1.0f, drive);
            float clipped = (float)(Math.Tanh(driven + 0.11f) - Math.Tanh(0.11f));

            rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
            float n = ((rng & 0xFFFF) / 32767.5f) - 1f;
            float crackle = (rng % 410 == 0) ? n * 0.22f * interference : 0f;
            float hiss = n * 0.038f * interference;

            buf[i] = Mathf.Clamp(clipped * 0.78f + hiss + crackle, -0.95f, 0.95f);
        }
        return buf;
    }

    static void ApplyBiquadHighPassInPlace(float[] samples, int sr, float freq, float q)
    {
        float w0 = 2f * Mathf.PI * Mathf.Clamp(freq, 40f, sr * 0.45f) / sr;
        float cw = Mathf.Cos(w0);
        float sw = Mathf.Sin(w0);
        float alpha = sw / (2f * q);
        float b0 = (1f + cw) * 0.5f;
        float b1 = -(1f + cw);
        float b2 = b0;
        float a0 = 1f + alpha;
        float a1 = -2f * cw;
        float a2 = 1f - alpha;

        b0 /= a0; b1 /= a0; b2 /= a0; a1 /= a0; a2 /= a0;
        float x1 = 0f, x2 = 0f, y1 = 0f, y2 = 0f;
        for (int i = 0; i < samples.Length; i++)
        {
            float x = samples[i];
            float y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
            x2 = x1; x1 = x; y2 = y1; y1 = y;
            samples[i] = y;
        }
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
                br.ReadInt32(); // file size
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
                        br.ReadInt32(); // byteRate
                        br.ReadUInt16(); // blockAlign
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
        catch
        {
            return false;
        }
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
            bw.Write((ushort)1); // PCM16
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
/// Live Unity AudioFilterRead military radio DSP chain:
/// 300-3400 Hz bandpass + asymmetric soft clipping + AGC compressor + VHF crackle + blast bleed.
/// </summary>
public class MilitaryRadioDspFilter : MonoBehaviour
{
    public volatile bool RadioFilterEnabled = true;
    public volatile float InterferenceLevel = 0.28f;
    public volatile float SaturationDrive = 2.6f;
    public volatile bool BlastBleedEnabled = true;

    public readonly float[] ScopeRing = new float[512];
    public volatile int ScopeWriteIdx;
    public volatile float LiveOutputRms;

    // Audio-thread only filter state (max 2 channels)
    float hpB0, hpB1, hpB2, hpA1, hpA2;
    float lpB0, lpB1, lpB2, lpA1, lpA2;
    int cachedSr = -1;
    readonly float[] hpX1 = new float[4], hpX2 = new float[4], hpY1 = new float[4], hpY2 = new float[4];
    readonly float[] lpX1 = new float[4], lpX2 = new float[4], lpY1 = new float[4], lpY2 = new float[4];
    float compEnv = 0.08f;
    uint rngState = 0x16BADDADu;
    volatile float pendingBleedAmp;
    float activeBleedAmp;

    public void TriggerBlastMicBleed(float strength)
    {
        if (!BlastBleedEnabled) return;
        pendingBleedAmp = Mathf.Clamp01(strength);
    }

    void UpdateCoefficients(int sr)
    {
        cachedSr = sr;
        // HPF 300 Hz, Q=0.707
        float wHp = 2f * Mathf.PI * 300f / sr;
        float cwHp = Mathf.Cos(wHp), swHp = Mathf.Sin(wHp), alHp = swHp / (2f * 0.707f);
        float a0Hp = 1f + alHp;
        hpB0 = ((1f + cwHp) * 0.5f) / a0Hp;
        hpB1 = (-(1f + cwHp)) / a0Hp;
        hpB2 = hpB0;
        hpA1 = (-2f * cwHp) / a0Hp;
        hpA2 = (1f - alHp) / a0Hp;

        // LPF 3400 Hz, Q=0.707
        float wLp = 2f * Mathf.PI * 3400f / sr;
        float cwLp = Mathf.Cos(wLp), swLp = Mathf.Sin(wLp), alLp = swLp / (2f * 0.707f);
        float a0Lp = 1f + alLp;
        lpB0 = ((1f - cwLp) * 0.5f) / a0Lp;
        lpB1 = (1f - cwLp) / a0Lp;
        lpB2 = lpB0;
        lpA1 = (-2f * cwLp) / a0Lp;
        lpA2 = (1f - alLp) / a0Lp;
    }

    void OnAudioFilterRead(float[] data, int channels)
    {
        int sr = AudioSettings.outputSampleRate;
        if (sr <= 0) sr = 48000;
        if (sr != cachedSr) UpdateCoefficients(sr);

        if (pendingBleedAmp > activeBleedAmp)
        {
            activeBleedAmp = pendingBleedAmp;
            pendingBleedAmp = 0f;
        }

        bool applyRadio = RadioFilterEnabled;
        float interf = InterferenceLevel;
        float drive = SaturationDrive;
        int scopeIdx = ScopeWriteIdx;
        double sumSq = 0.0;
        int n = data.Length;

        for (int i = 0; i < n; i += channels)
        {
            float mono = 0f;
            for (int c = 0; c < channels; c++)
            {
                float x = data[i + c];
                if (applyRadio && c < 4)
                {
                    // HP 300 Hz
                    float yHp = hpB0 * x + hpB1 * hpX1[c] + hpB2 * hpX2[c] - hpA1 * hpY1[c] - hpA2 * hpY2[c];
                    hpX2[c] = hpX1[c]; hpX1[c] = x; hpY2[c] = hpY1[c]; hpY1[c] = yHp;

                    // LP 3400 Hz
                    float yLp = lpB0 * yHp + lpB1 * lpX1[c] + lpB2 * lpX2[c] - lpA1 * lpY1[c] - lpA2 * lpY2[c];
                    lpX2[c] = lpX1[c]; lpX1[c] = yHp; lpY2[c] = lpY1[c]; lpY1[c] = yLp;

                    x = yLp;
                }
                mono += x;
            }
            mono /= Math.Max(1, channels);

            float outMono = mono;
            if (applyRadio)
            {
                float absM = mono >= 0f ? mono : -mono;
                compEnv = compEnv * 0.9965f + absM * 0.0035f;
                float agc = compEnv > 0.025f ? (0.24f / compEnv) : 2.8f;
                if (agc > 3.2f) agc = 3.2f;
                if (agc < 0.7f) agc = 0.7f;

                float driven = mono * agc * (drive < 1f ? 1f : drive);
                float sat = (float)(Math.Tanh(driven + 0.11f) - Math.Tanh(0.11f));

                rngState ^= rngState << 13; rngState ^= rngState >> 17; rngState ^= rngState << 5;
                float nVal = ((rngState & 0xFFFF) / 32767.5f) - 1f;
                float hiss = nVal * (0.018f + 0.045f * interf);
                float crackle = (rngState % 380 == 0) ? nVal * 0.24f * interf : 0f;
                float bleed = activeBleedAmp > 0.005f ? nVal * activeBleedAmp * 0.35f : 0f;
                activeBleedAmp *= 0.9994f;

                outMono = sat * 0.80f + hiss + crackle + bleed;
                if (outMono > 0.95f) outMono = 0.95f;
                else if (outMono < -0.95f) outMono = -0.95f;
            }

            for (int c = 0; c < channels; c++)
                data[i + c] = outMono;

            sumSq += outMono * outMono;
            if ((i / channels) % 4 == 0)
            {
                ScopeRing[scopeIdx] = outMono;
                scopeIdx = (scopeIdx + 1) & 511;
            }
        }

        ScopeWriteIdx = scopeIdx;
        int frames = Math.Max(1, n / Math.Max(1, channels));
        LiveOutputRms = Mathf.Sqrt((float)(sumSq / frames));
    }
}
