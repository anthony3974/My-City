using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Sound effects by name: Sfx.Play("ui_click") plays Assets/Resources/Audio/ui_click.wav. A name with numbered
/// variants (crash_light_1, _2 ...) plays one of them at random. A missing sound is silent, so code can ask for a
/// sound before it exists.
///
/// The files are made by Audio/make_sounds.py. Sounds that follow the car's state live (engine, wind, tyre squeal)
/// are made at run time in CarAudio instead.
/// </summary>
public static class Sfx
{
    public static readonly string[] LevelNames = { "OFF", "LOW", "MEDIUM", "HIGH" };
    static readonly float[] LevelVolume = { 0f, 0.35f, 0.7f, 1f };
    const string LevelKey = "Settings.Sound";
    const int Voices2D = 10, Voices3D = 12;

    static readonly Dictionary<string, AudioClip[]> cache = new();
    static readonly Dictionary<string, float> lastPlayed = new();
    static AudioSource[] flat, spatial;
    static int nextFlat, nextSpatial;
    static int level = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reset()
    {
        cache.Clear();
        lastPlayed.Clear();
        flat = spatial = null;
        level = -1;
    }

    /// <summary>The Sound volume setting: 0 OFF, 1 LOW, 2 MEDIUM, 3 HIGH (the default). Saved in PlayerPrefs.</summary>
    public static int Level
    {
        get
        {
            if (level < 0) level = Mathf.Clamp(PlayerPrefs.GetInt(LevelKey, LevelVolume.Length - 1), 0, LevelVolume.Length - 1);
            return level;
        }
        set
        {
            level = Mathf.Clamp(value, 0, LevelVolume.Length - 1);
            PlayerPrefs.SetInt(LevelKey, level);
            PlayerPrefs.Save();
            Apply();
        }
    }

    /// <summary>Sets the master volume from the setting. Called when the game starts and when the setting changes.</summary>
    public static void Apply() => AudioListener.volume = LevelVolume[Level];

    /// <summary>Plays a sound with no position: menus, the taxi's own doors, the money.</summary>
    public static void Play(string name, float volume = 1f, float pitchJitter = 0f)
    {
        if (!Ready(name, out var clip)) return;
        var s = Next(ref flat, ref nextFlat, Voices2D, false);
        s.pitch = Pitch(pitchJitter);
        s.PlayOneShot(clip, volume);
    }

    /// <summary>
    /// Plays a sound somewhere in the world: full volume within 10 m, then fading out to nothing at maxDistance.
    /// </summary>
    public static void PlayAt(string name, Vector3 where, float volume = 1f, float pitchJitter = 0f, float maxDistance = 140f)
    {
        if (!Ready(name, out var clip)) return;
        var s = Next(ref spatial, ref nextSpatial, Voices3D, true);
        s.transform.position = where;
        s.maxDistance = maxDistance;
        s.pitch = Pitch(pitchJitter);
        s.PlayOneShot(clip, volume);
    }

    /// <summary>The clip itself, for sources that loop it. Null if there is no such file.</summary>
    public static AudioClip Clip(string name)
    {
        var clips = Load(name);
        return clips.Length == 0 ? null : clips[Random.Range(0, clips.Length)];
    }

    static float Pitch(float jitter) => jitter > 0f ? 1f + Random.Range(-jitter, jitter) : 1f;

    // The same sound twice within a few hundredths of a second is one sound (a car scraping fires many contacts).
    static bool Ready(string name, out AudioClip clip)
    {
        clip = Clip(name);
        if (clip == null) return false;
        float now = Time.unscaledTime;
        if (lastPlayed.TryGetValue(name, out float last) && now - last < 0.04f) return false;
        lastPlayed[name] = now;
        return true;
    }

    static AudioSource Next(ref AudioSource[] pool, ref int next, int count, bool is3D)
    {
        if (pool == null || pool[0] == null)
        {
            var go = new GameObject(is3D ? "Sfx (world)" : "Sfx");
            Object.DontDestroyOnLoad(go);
            pool = new AudioSource[count];
            for (int i = 0; i < count; i++)
            {
                var child = new GameObject("voice " + i);
                child.transform.SetParent(go.transform, false);
                var s = child.AddComponent<AudioSource>();
                s.playOnAwake = false;
                s.spatialBlend = is3D ? 1f : 0f;
                s.rolloffMode = AudioRolloffMode.Linear;
                s.minDistance = 10f;
                s.dopplerLevel = 0f;
                s.ignoreListenerPause = true;
                pool[i] = s;
            }
            if (level < 0) Apply();
        }
        // Round robin, so a pitch change never bends a sound that's still ringing on the same voice.
        next = (next + 1) % count;
        return pool[next];
    }

    static AudioClip[] Load(string name)
    {
        if (cache.TryGetValue(name, out var c)) return c;
        var one = Resources.Load<AudioClip>("Audio/" + name);
        if (one != null) c = new[] { one };
        else
        {
            var list = new List<AudioClip>();
            for (int i = 1; ; i++)
            {
                var v = Resources.Load<AudioClip>($"Audio/{name}_{i}");
                if (v == null) break;
                list.Add(v);
            }
            c = list.ToArray();
        }
        cache[name] = c;
        return c;
    }
}
