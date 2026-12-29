using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// The taxi's own sounds. CarController adds this to the car if it's missing.
///
/// Made at run time (by CarSynth) because they follow the car's state every frame:
///   engine (four cylinders firing through fixed resonances, five gears and reverse, rough and missing when
///   damaged), gearbox whine, road noise, wind and tyre squeal (filtered noise).
/// Played from files: the horn (hold H, or X on a gamepad), the engine starting and dying, landings,
/// the fire of a wreck.
///
/// A phone speaker can't play deep bass: asked to, it over-swings and crackles. So everything is high-passed at
/// about 110 Hz, and the engine's low note is heard from the spacing of its harmonics above that.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class CarAudio : MonoBehaviour
{
    // ------------------------------------------------------------------ Main thread

    CarController car;
    CarDamage damage;
    Rigidbody rb;
    AudioSource synthSource, horn, fire;
    CarSynth synth;
    readonly EngineRevs revs = new();
    float engineLevel, hornLevel, fireLevel, skid;
    float engineOnAt;
    bool wasTitle = true, wasWrecked;
    int lastGrounded = 4;
    float airMaxFall;

    void Awake()
    {
        car = GetComponent<CarController>();
        damage = GetComponent<CarDamage>();
        rb = GetComponent<Rigidbody>();

        synth = new CarSynth(AudioSettings.outputSampleRate);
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

        // ---- Engine: the revs climb through each gear and drop by the step to the next one (EngineRevs).
        float input = Mathf.Clamp(car.ThrottleInput, -1f, 1f);
        revs.Update(car.ForwardSpeed, top, Mathf.Max(4f, car.maxReverseSpeed), running ? input : 0f, dt);
        float roughness = damage != null ? Mathf.Clamp01((0.6f - damage.HealthRatio) / 0.6f) : 0f;

        float engTarget = running && !frozen ? 1f : 0f;
        engineLevel = Mathf.MoveTowards(engineLevel, engTarget, (engTarget > engineLevel ? 1.2f : 3f) * dt);
        float engineOut = engineLevel * CityAudio.WorldGain;
        synth.engineFreq = revs.Revs * CarSynth.TopFreq;
        synth.engineLoad = revs.Load;
        synth.engineGain = engineOut;
        synth.roughness = roughness;

        // The gearbox whines with road speed: faintly going forwards, plainly in reverse.
        bool reversing = revs.Gear < 0;
        synth.whineFreq = reversing ? 250f + speed * 110f : 180f + speed * 34f;
        synth.whineGain = engineOut * (reversing
            ? 0.05f * Mathf.Clamp01(speed / 3f)
            : 0.03f * Mathf.Clamp01(speed / 8f) * (0.5f + 0.5f * revs.Load));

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

    /// <summary>Passes the audio thread's buffer to the synth (CarSynth).</summary>
    class SynthFilter : MonoBehaviour
    {
        public CarSynth synth;
        void OnAudioFilterRead(float[] data, int channels) => synth?.Fill(data, channels);
    }
}
