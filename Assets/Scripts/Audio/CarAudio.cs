using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// The taxi's own sounds. CarController adds this to the car if it's missing.
///
/// Made at run time because they follow the car's state every frame:
///   engine (a wavetable played at the firing rate, five gears, rough and missing when damaged),
///   road noise, wind and tyre squeal (filtered noise).
/// Played from files: the horn (hold H, or X on a gamepad), the engine starting and dying, landings,
/// the fire of a wreck.
///
/// A phone speaker can't play deep bass: asked to, it over-swings and crackles. So the engine's note is carried by
/// its harmonics and everything is high-passed at about 110 Hz.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class CarAudio : MonoBehaviour
{
    // ------------------------------------------------------------------ Main thread

    static readonly float[] gearTop = { 0.17f, 0.34f, 0.54f, 0.77f, 1.01f };   // share of top speed where each gear ends

    CarController car;
    CarDamage damage;
    Rigidbody rb;
    AudioSource synthSource, horn, fire;
    Synth synth;
    float rpm, throttle, engineLevel, hornLevel, fireLevel, skid;
    float engineOnAt;
    bool wasTitle = true, wasWrecked;
    int lastGrounded = 4;
    float airMaxFall;

    void Awake()
    {
        car = GetComponent<CarController>();
        damage = GetComponent<CarDamage>();
        rb = GetComponent<Rigidbody>();

        synth = new Synth(AudioSettings.outputSampleRate);
        var go = new GameObject("Car Synth");
        go.transform.SetParent(transform, false);
        synthSource = go.AddComponent<AudioSource>();
        // A looping silent clip keeps the source running; the synth fills the buffer in OnAudioFilterRead.
        var silence = AudioClip.Create("Silence", 1024, 1, 22050, false);
        silence.SetData(new float[1024], 0);
        synthSource.clip = silence;
        synthSource.loop = true;
        synthSource.spatialBlend = 0f;
        synthSource.playOnAwake = false;
        go.AddComponent<SynthFilter>().synth = synth;
        synthSource.Play();

        horn = Loop("Horn", "horn_loop");
        fire = Loop("Fire", "fire_loop");
        wasWrecked = damage != null && damage.Wrecked;
        // If the game starts straight in a game (no title screen), the engine is already running.
        wasTitle = GameMenu.OnTitle;
    }

    AudioSource Loop(string name, string clip)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        var s = go.AddComponent<AudioSource>();
        s.clip = Sfx.Clip(clip);
        s.loop = true;
        s.playOnAwake = false;
        s.spatialBlend = 0f;
        s.volume = 0f;
        return s;
    }

    void OnDestroy()
    {
        if (synth != null) synth.Dead = true;
    }

    void Update()
    {
        if (car == null || rb == null) return;
        float dt = Time.unscaledDeltaTime;
        bool title = GameMenu.OnTitle;
        bool wrecked = damage != null && damage.Wrecked;
        bool frozen = GameMenu.Frozen;

        // Pressing PLAY: the starter turns, and the engine takes over as it catches.
        if (wasTitle && !title)
        {
            Sfx.Play("engine_start", 0.9f);
            engineOnAt = Time.unscaledTime + 1.15f;
        }
        wasTitle = title;

        // Dying and coming back.
        if (wrecked && !wasWrecked) Sfx.Play("engine_die", 1f);
        if (!wrecked && wasWrecked)
        {
            Sfx.Play("engine_start", 0.9f);
            engineOnAt = Time.unscaledTime + 1.15f;
        }
        wasWrecked = wrecked;

        float speed = Mathf.Abs(car.ForwardSpeed);
        float top = Mathf.Max(10f, car.maxSpeed);
        bool running = !title && !wrecked && Time.unscaledTime >= engineOnAt;

        // ---- Engine: five gears, the revs climbing in each and dropping as the next takes over.
        float s01 = speed / top;
        int gear = 0;
        while (gear < 4 && s01 > gearTop[gear]) gear++;
        float lo = gear == 0 ? 0f : gearTop[gear - 1];
        float inGear = Mathf.Clamp01((s01 - lo) / (gearTop[gear] - lo));
        float input = Mathf.Clamp(car.ThrottleInput, -1f, 1f);
        float push = Mathf.Abs(input);
        float target = Mathf.Lerp(0.2f, 0.92f, Mathf.Pow(inGear, 0.85f));
        if (speed < 3f) target = Mathf.Max(0.2f + 0.45f * push, target);   // revving on the spot
        else target += 0.05f * push;
        rpm = Mathf.Lerp(rpm, target, 1f - Mathf.Exp(-6f * dt));
        throttle = Mathf.MoveTowards(throttle, push, 4f * dt);
        float roughness = damage != null ? Mathf.Clamp01((0.6f - damage.HealthRatio) / 0.6f) : 0f;

        float engTarget = running && !frozen ? 1f : 0f;
        engineLevel = Mathf.MoveTowards(engineLevel, engTarget, (engTarget > engineLevel ? 1.2f : 3f) * dt);
        synth.engineFreq = Mathf.Lerp(26f, 108f, rpm);
        synth.engineLoad = Mathf.Lerp(0.15f, 1f, throttle);
        synth.engineGain = engineLevel * CityAudio.WorldGain * (0.45f + 0.4f * rpm + 0.27f * throttle);
        synth.roughness = roughness;

        // ---- Road, wind, tyres.
        bool onGround = car.GroundedWheels >= 2;
        float roadTarget = onGround ? Mathf.Clamp01(speed / 24f) : 0f;
        synth.roadGain = roadTarget * 0.32f * CityAudio.WorldGain * (frozen ? 0f : 1f);
        synth.roadCut = 260f + speed * 28f;
        synth.windGain = Mathf.Pow(Mathf.Clamp01(speed / top), 2.2f) * 0.15f * CityAudio.WorldGain;
        synth.windCut = 500f + speed * 70f;

        float lateral = Mathf.Abs(car.LateralSpeed);
        float skidTarget = 0f;
        if (onGround && !wrecked)
        {
            skidTarget = Mathf.Clamp01((lateral - 2.2f) / 5f) * Mathf.Clamp01(speed / 6f);
            if (car.HandbrakeHeld && speed > 6f) skidTarget = Mathf.Max(skidTarget, 0.55f);
            if (input < -0.5f && car.ForwardSpeed > 11f) skidTarget = Mathf.Max(skidTarget, 0.3f);   // standing on the brakes
        }
        skid = Mathf.MoveTowards(skid, frozen ? 0f : skidTarget, (skidTarget > skid ? 6f : 4f) * dt);
        synth.skidGain = skid * 0.5f * CityAudio.WorldGain;
        synth.skidFreq = 1250f + speed * 38f;

        // ---- Landing after a jump or a drop.
        if (car.GroundedWheels <= 1) airMaxFall = Mathf.Min(airMaxFall, rb.linearVelocity.y);
        if (lastGrounded <= 1 && car.GroundedWheels >= 3 && airMaxFall < -3f)
            Sfx.Play("land_thud", Mathf.Clamp01(-airMaxFall / 9f), 0.08f);
        if (car.GroundedWheels >= 3) airMaxFall = 0f;
        lastGrounded = car.GroundedWheels;

        // ---- Horn.
        bool honking = false;
        if (!GameMenu.BlocksInput && !wrecked)
        {
            var kb = Keyboard.current;
            var pad = Gamepad.current;
            honking = (kb != null && kb.hKey.isPressed) || (pad != null && pad.buttonWest.isPressed);
        }
        hornLevel = Mathf.MoveTowards(hornLevel, honking ? 1f : 0f, (honking ? 20f : 12f) * dt);
        SetLoop(horn, hornLevel * 0.75f);

        // ---- A wreck burns.
        fireLevel = Mathf.MoveTowards(fireLevel, wrecked && !frozen ? 1f : 0f, 1.5f * dt);
        SetLoop(fire, fireLevel * 0.6f * CityAudio.WorldGain);
    }

    static void SetLoop(AudioSource s, float volume)
    {
        s.volume = volume;
        if (volume > 0.001f && !s.isPlaying && s.clip != null) s.Play();
        else if (volume <= 0.001f && s.isPlaying) s.Stop();
    }

    // ------------------------------------------------------------------ Audio thread

    /// <summary>Passes the audio thread's buffer to the synth.</summary>
    class SynthFilter : MonoBehaviour
    {
        public Synth synth;
        void OnAudioFilterRead(float[] data, int channels) => synth?.Fill(data, channels);
    }

    /// <summary>
    /// The synth. The main thread sets the public targets; the audio thread eases towards them a few
    /// milliseconds at a time, so nothing steps or clicks. (Reading a float that another thread is
    /// writing can't tear on the platforms Unity runs on.)
    /// </summary>
    class Synth
    {
        public volatile bool Dead;
        public float engineFreq = 26f, engineLoad, engineGain, roughness;
        public float roadGain, roadCut = 300f, windGain, windCut = 600f, skidGain, skidFreq = 1500f;

        const int TableSize = 1024;
        readonly float[] dull = new float[TableSize], bright = new float[TableSize];
        readonly float rate;
        float phase, freq = 26f, load, gain, rough;
        float road, roadLp1, roadLp2, wind, windHp, windLp1, windLp2;
        float skidG, skidLow, skidBand, skidLow2, skidBand2, skidWobble;
        float hpState, hpState2, intakeLp;
        uint rngState = 2463534242;
        float roughSlow, roughTarget;
        int roughCount;

        public Synth(int sampleRate)
        {
            rate = sampleRate;
            // One cycle of the engine's note. 'dull' is a soft idle, 'bright' a throaty full-throttle.
            float dullPeak = 0f, brightPeak = 0f;
            for (int i = 0; i < TableSize; i++)
            {
                float x = 2f * Mathf.PI * i / TableSize;
                float d = 0f, b = 0f;
                for (int h = 1; h <= 30; h++)
                {
                    // Low harmonics are kept weak: at idle they'd sit under 110 Hz, where a phone can't play them.
                    // The ear still hears the low note from the spacing of the ones above (the missing fundamental).
                    float lowCut = Mathf.Clamp01((h - 1f) / 5f);
                    float shape = Mathf.Exp(-Mathf.Pow((h - 10f) / 7f, 2f));   // a hump of harmonics around the tenth
                    d += Mathf.Sin(h * x + 0.7f * h) * shape * lowCut / Mathf.Sqrt(h);
                    float edge = h % 2 == 0 ? 0.85f : 1f;                      // even harmonics a little weaker: a rasp
                    b += Mathf.Sin(h * x + 0.0175f * h * h) * edge * (0.25f + 0.75f * lowCut) / Mathf.Pow(h, 0.7f);
                }
                dull[i] = d;
                bright[i] = b;
                dullPeak = Mathf.Max(dullPeak, Mathf.Abs(d));
                brightPeak = Mathf.Max(brightPeak, Mathf.Abs(b));
            }
            for (int i = 0; i < TableSize; i++)
            {
                dull[i] /= dullPeak;
                bright[i] /= brightPeak;
            }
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
                System.Array.Clear(data, 0, data.Length);
                return;
            }
            int frames = data.Length / channels;
            float ease = 1f - Mathf.Exp(-1f / (rate * 0.025f));
            float hpK = 1f - Mathf.Exp(-2f * Mathf.PI * 110f / rate);
            float intakeK = 1f - Mathf.Exp(-2f * Mathf.PI * 700f / rate);
            float inv = 1f / rate;
            // Filter coefficients once per buffer (about 20 ms): the cutoffs only drift slowly.
            float kr = 1f - Mathf.Exp(-2f * Mathf.PI * roadCut * inv);
            float kw = 1f - Mathf.Exp(-2f * Mathf.PI * windCut * inv);
            float fcSkid = Mathf.Min(skidFreq, rate * 0.2f);
            float k1 = 2f * Mathf.Sin(Mathf.PI * fcSkid * inv);
            float k2 = 2f * Mathf.Sin(Mathf.PI * Mathf.Min(fcSkid * 1.62f, rate * 0.2f) * inv);

            for (int n = 0; n < frames; n++)
            {
                freq += (engineFreq - freq) * ease;
                load += (engineLoad - load) * ease;
                gain += (engineGain - gain) * ease;
                rough += (roughness - rough) * ease;
                road += (roadGain - road) * ease;
                wind += (windGain - wind) * ease;
                skidG += (skidGain - skidG) * ease;

                // ---- Engine. Damage makes the firing uneven and drops some of it out.
                if (--roughCount <= 0)
                {
                    roughCount = (int)(rate * 0.045f);
                    roughTarget = Noise();
                }
                roughSlow += (roughTarget - roughSlow) * 0.0015f * 48000f * inv;
                float f = freq * (1f + 0.04f * rough * roughSlow + 0.004f * roughSlow);
                phase += f * inv;
                if (phase >= 1f) phase -= 1f;
                float pos = phase * TableSize;
                int i0 = (int)pos;
                float fr = pos - i0;
                int i1 = (i0 + 1) & (TableSize - 1);
                i0 &= TableSize - 1;
                float vd = dull[i0] + (dull[i1] - dull[i0]) * fr;
                float vb = bright[i0] + (bright[i1] - bright[i0]) * fr;
                float eng = vd + (vb - vd) * load;
                float misfire = rough > 0.05f ? 1f - Mathf.Clamp01((roughSlow - 0.3f) * 3f) * rough * 0.9f : 1f;
                eng *= misfire * (1f + 0.25f * rough * roughSlow);

                // Intake and exhaust hiss that grows with the throttle.
                float nz = Noise();
                intakeLp += (nz - intakeLp) * intakeK;
                float intake = intakeLp * (0.12f + 0.5f * load) * 1.4f;

                float mix = (eng * 0.5f + intake) * gain;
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
                o = Mathf.Clamp(o, -1.5f, 1.5f);
                o -= o * o * o * (1f / 6.75f);   // soft limit
                for (int c = 0; c < channels; c++) data[n * channels + c] = o;
            }
        }
    }
}
