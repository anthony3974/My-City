using System;

/// <summary>
/// The taxi's run-time sound: engine, gearbox whine, road, wind and tyre squeal. CarAudio sets the public
/// targets from the main thread; the audio thread eases towards them a few milliseconds at a time, so nothing
/// steps or clicks. (Reading a float that another thread is writing can't tear on the platforms Unity runs on.)
///
/// The engine is built the way a real one makes its noise, not from a recorded or drawn wave:
///   - Four cylinders fire in turn. Each firing is a short pressure pulse, sharper the harder the engine works.
///     The cylinders are not quite alike and never fire exactly on time, which gives the lumpy idle and the growl.
///   - The pulses ring through a fixed set of resonances (the exhaust and the body). They stay put while the
///     revs move through them, which is what makes it sound like one engine speeding up, not a tone sliding.
///   - Each pulse carries a burst of noise (the rasp), and the intake hisses with the throttle.
///
/// Plain C# with no Unity calls, and nothing here allocates: Fill runs on the audio thread.
/// A phone speaker can't play deep bass, so everything is high-passed at about 110 Hz.
/// </summary>
public class CarSynth
{
    public volatile bool Dead;

    /// <summary>Firings per second (four make one engine cycle): about 27 at idle, 120 flat out.</summary>
    public float engineFreq = 27f;
    public float engineLoad, engineGain, roughness;
    public float whineFreq = 200f, whineGain;
    public float roadGain, roadCut = 300f, windGain, windCut = 600f, skidGain, skidFreq = 1500f;

    /// <summary>Firings per second at idle and flat out.</summary>
    public const float IdleFreq = 27f, TopFreq = 120f;

    // How strongly each of the four cylinders fires. The differences are what you hear as the idle's lope.
    static readonly float[] CylinderGain = { 1f, 0.80f, 0.93f, 0.72f };

    /// <summary>A two-pole band-pass (a resonance) that peaks at 1.</summary>
    struct Resonator
    {
        float b0, a1, a2, z1, z2;

        public Resonator(float freq, float q, float rate)
        {
            float w = 2f * MathF.PI * freq / rate;
            float alpha = MathF.Sin(w) / (2f * q);
            float a0 = 1f + alpha;
            b0 = alpha / a0;
            a1 = -2f * MathF.Cos(w) / a0;
            a2 = (1f - alpha) / a0;
            z1 = z2 = 0f;
        }

        public float Step(float x)
        {
            float y = b0 * x + z1;
            z1 = -a1 * y + z2;
            z2 = -b0 * x - a2 * y;
            return y;
        }
    }

    readonly float rate;
    Resonator boom, body, honk, rasp;
    float phase, nextFire = 1f, carry, pulseSlow, pulseFast;
    int cylinder;
    float freq = IdleFreq, load, gain, rough;
    float whinePhase, whineF = 200f, whineG;
    float road, roadLp1, roadLp2, wind, windHp, windLp1, windLp2;
    float skidG, skidLow, skidBand, skidLow2, skidBand2, skidWobble;
    float hpState, hpState2, intakeLp, edgeLp, edgeSmooth;
    uint rngState = 2463534242;
    float roughSlow, roughTarget;
    int roughCount;

    public CarSynth(int sampleRate)
    {
        rate = sampleRate;
        boom = new Resonator(175f, 2.2f, rate);
        body = new Resonator(410f, 3.5f, rate);
        honk = new Resonator(840f, 3.5f, rate);
        rasp = new Resonator(1900f, 2f, rate);
    }

    float Noise()
    {
        rngState ^= rngState << 13;
        rngState ^= rngState >> 17;
        rngState ^= rngState << 5;
        return (rngState & 0xFFFFFF) / 8388608f - 1f;
    }

    public void Fill(float[] data, int channels)
    {
        if (Dead)
        {
            Array.Clear(data, 0, data.Length);
            return;
        }
        int frames = data.Length / channels;
        float inv = 1f / rate;
        float ease = 1f - MathF.Exp(-1f / (rate * 0.025f));
        float hpK = 1f - MathF.Exp(-2f * MathF.PI * 110f * inv);
        float intakeK = 1f - MathF.Exp(-2f * MathF.PI * 900f * inv);
        float edgeK = 1f - MathF.Exp(-2f * MathF.PI * 650f * inv);
        float edgeTopK = 1f - MathF.Exp(-2f * MathF.PI * 5000f * inv);
        // Filter coefficients once per buffer (about 20 ms): the cutoffs only drift slowly.
        float kr = 1f - MathF.Exp(-2f * MathF.PI * roadCut * inv);
        float kw = 1f - MathF.Exp(-2f * MathF.PI * windCut * inv);
        float fcSkid = MathF.Min(skidFreq, rate * 0.2f);
        float k1 = 2f * MathF.Sin(MathF.PI * fcSkid * inv);
        float k2 = 2f * MathF.Sin(MathF.PI * MathF.Min(fcSkid * 1.62f, rate * 0.2f) * inv);

        // The firing pulse: a quick rise, then a fall that lasts a share of the gap to the next firing. Working
        // hard, the fall is shorter, so the pulse is sharper and the sound brighter.
        float revs = Clamp01((freq - IdleFreq) / (TopFreq - IdleFreq));
        float fall = Lerp(0.30f, 0.13f, load) * (1f - 0.25f * revs);
        float slowK = MathF.Exp(-freq * inv / fall);
        float fastK = MathF.Exp(-inv / 0.00016f);
        // The cylinders even out as the revs rise; a damaged engine is lumpy everywhere.
        float uneven = Lerp(1f, 0.45f, revs) + 0.8f * rough;
        float jitter = 0.012f + 0.07f * rough;
        // Off the throttle the engine is quieter and duller; pulling hard it barks.
        // (Firings are further apart at low revs, so each one is turned up to keep the idle from vanishing.)
        float effort = Lerp(0.5f, 0.9f, load) * (1.45f - 0.6f * revs);
        float edgeMix = Lerp(0.55f, 1.7f, load);
        float raspMix = Lerp(0.45f, 1.5f, load) * (0.6f + 0.4f * revs);
        float grit = Lerp(0.20f, 0.65f, load);
        float intakeMix = (0.05f + 0.30f * load) * (0.5f + 0.5f * revs);

        for (int n = 0; n < frames; n++)
        {
            freq += (engineFreq - freq) * ease;
            load += (engineLoad - load) * ease;
            gain += (engineGain - gain) * ease;
            rough += (roughness - rough) * ease;
            whineF += (whineFreq - whineF) * ease;
            whineG += (whineGain - whineG) * ease;
            road += (roadGain - road) * ease;
            wind += (windGain - wind) * ease;
            skidG += (skidGain - skidG) * ease;

            // ---- Engine. Damage makes the revs hunt and drops firings out.
            if (--roughCount <= 0)
            {
                roughCount = (int)(rate * 0.045f);
                roughTarget = Noise();
            }
            roughSlow += (roughTarget - roughSlow) * 0.0015f * 48000f * inv;
            float step = freq * (1f + 0.04f * rough * roughSlow + 0.004f * roughSlow) * inv;
            phase += step;

            float hit = carry;
            carry = 0f;
            if (phase >= nextFire)
            {
                phase -= nextFire;
                nextFire = 1f + jitter * Noise();
                cylinder = (cylinder + 1) & 3;
                float strength = 1f - (1f - CylinderGain[cylinder]) * MathF.Min(1.4f, uneven);
                strength *= 1f + 0.05f * Noise();
                if (rough > 0.05f && Noise() > 1f - 0.7f * rough) strength *= 0.15f;   // a misfire
                // The firing fell between two samples: share it between them so the pitch stays clean.
                float late = MathF.Min(1f, phase / step);
                hit += strength * late;
                carry = strength * (1f - late);
            }
            pulseSlow = pulseSlow * slowK + hit;
            pulseFast = pulseFast * fastK + hit;
            float pulse = pulseSlow - pulseFast;

            // The pulse, roughened by noise, rings the resonances.
            float nz = Noise();
            float drive = pulse * (1f + grit * nz);
            edgeLp += (pulse - edgeLp) * edgeK;
            edgeSmooth += (pulse - edgeLp - edgeSmooth) * edgeTopK;
            float eng = (boom.Step(drive) * 1.0f
                + body.Step(drive) * 1.2f
                + honk.Step(drive) * 1.3f
                + rasp.Step(drive) * raspMix
                + edgeSmooth * edgeMix) * effort;   // the sharp front of each pulse: the bark

            // Intake hiss that breathes with the firing and grows with the throttle.
            intakeLp += (Noise() - intakeLp) * intakeK;
            eng += intakeLp * intakeMix * (0.5f + pulse);

            // Gearbox whine: a thin tone that follows the road speed.
            whinePhase += whineF * inv;
            if (whinePhase >= 1f) whinePhase -= 1f;
            float whine = (MathF.Sin(2f * MathF.PI * whinePhase) + 0.35f * MathF.Sin(4f * MathF.PI * whinePhase)) * whineG;

            float mix = eng * gain + whine;
            // High-pass at 110 Hz: nothing a phone can't play.
            hpState += (mix - hpState) * hpK;
            float hp1 = mix - hpState;
            hpState2 += (hp1 - hpState2) * hpK;
            float outSample = hp1 - hpState2;

            // ---- Road: noise through two low-passes whose cutoff rises with speed.
            roadLp1 += (Noise() - roadLp1) * kr;
            roadLp2 += (roadLp1 - roadLp2) * kr;
            float roadS = roadLp2 * road * 4f;

            // ---- Wind: noise, high-passed, then low-passed higher the faster you go.
            float w = Noise();
            windHp += (w - windHp) * 0.03f;
            windLp1 += ((w - windHp) - windLp1) * kw;
            windLp2 += (windLp1 - windLp2) * kw;
            float windS = windLp2 * wind * 2.2f;

            // ---- Tyre squeal: noise through two resonant band-passes, wavering.
            float skidS = 0f;
            if (skidG > 0.002f)
            {
                skidWobble += (Noise() - skidWobble) * 0.0008f * 48000f * inv;
                float q = 0.035f;
                float s = Noise() * 0.6f;
                skidLow += k1 * skidBand;
                float high = s - skidLow - q * skidBand;
                skidBand += k1 * high;
                skidLow2 += k2 * skidBand2;
                float high2 = s - skidLow2 - q * 1.4f * skidBand2;
                skidBand2 += k2 * high2;
                skidS = (skidBand * 0.5f + skidBand2 * 0.35f) * skidG * (0.8f + 0.4f * skidWobble) * 0.55f;
            }

            float o = outSample + roadS + windS + skidS;
            o = MathF.Max(-1.5f, MathF.Min(1.5f, o));
            o -= o * o * o * (1f / 6.75f);   // soft limit
            for (int c = 0; c < channels; c++) data[n * channels + c] = o;
        }
    }

    static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
}

/// <summary>
/// Turns road speed and throttle into engine revs through five gears, for the sound only (the car itself has
/// no gearbox). Each gear runs out of revs at a share of top speed; changing up drops the revs by the step
/// between the two gears, as a real box does, with the throttle lifted for a moment.
/// </summary>
public class EngineRevs
{
    /// <summary>Share of top speed where each gear runs out of revs.</summary>
    static readonly float[] GearTop = { 0.17f, 0.34f, 0.54f, 0.77f, 1.01f };
    public const float Idle = 0.225f;

    /// <summary>0 to 4, or -1 in reverse.</summary>
    public int Gear { get; private set; }
    /// <summary>Share of full revs: Idle when ticking over, 1 at the top of a gear.</summary>
    public float Revs { get; private set; } = Idle;
    /// <summary>How hard the engine is pulling, 0 to 1. Braking and coasting are 0.</summary>
    public float Load { get; private set; }

    float shiftTime;

    public void Update(float forwardSpeed, float topSpeed, float reverseTopSpeed, float throttle, float dt)
    {
        float speed = MathF.Abs(forwardSpeed);
        float target, pull;
        if (forwardSpeed < -0.5f)
        {
            // Reverse is one short gear.
            Gear = -1;
            target = speed / MathF.Max(1f, reverseTopSpeed);
            pull = MathF.Max(0f, -throttle);
        }
        else
        {
            float s01 = speed / MathF.Max(1f, topSpeed);
            int g = Gear < 0 ? 0 : Gear;
            while (g < 4 && s01 > GearTop[g]) g++;
            // Change down when the revs sag, sooner with the throttle down.
            float sag = throttle > 0.5f ? 0.42f : 0.34f;
            while (g > 0 && s01 / GearTop[g] < sag) g--;
            if (g > Gear && Gear >= 0 && throttle > 0.3f) shiftTime = 0.16f;
            Gear = g;
            target = s01 / GearTop[g] * 0.97f;
            // The brake pedal is not the throttle, unless the car has stopped and is about to back away.
            pull = throttle >= 0f ? throttle : speed < 1.5f ? -throttle : 0f;
        }
        // Pulling away, or revving on the spot: the revs lead the road speed, less and less up to 6 m/s.
        float slip = 1f - (speed - 2f) / 4f;
        if (slip > 0f) target = MathF.Max(target, (Idle + 0.4f * pull) * MathF.Min(1f, slip));
        target = MathF.Max(Idle, MathF.Min(1f, target));

        shiftTime -= dt;
        bool shifting = shiftTime > 0f;
        float loadTarget = shifting ? 0.05f : pull;
        float rate = (loadTarget > Load ? 5f : 9f) * dt;
        Load = Load < loadTarget ? MathF.Min(loadTarget, Load + rate) : MathF.Max(loadTarget, Load - rate);
        Revs += (target - Revs) * (1f - MathF.Exp(-(shifting ? 14f : 7f) * dt));
    }
}
