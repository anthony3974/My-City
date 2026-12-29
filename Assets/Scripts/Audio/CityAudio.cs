using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The sound of the city around you. Creates itself at startup in any scene with a CityStreamer.
///
/// - Three looping beds (street, downtown, park) cross-fade as you drive: the downtown and park amount comes from
///   the same maps the generator and minimap use, averaged over the blocks around you.
/// - Distant one-shots come at random, picked by where you are: sirens, horns and a jackhammer downtown,
///   birds in parks.
/// - Up to six nearby traffic cars each get a looping engine hum that follows them (with Doppler), pitched by speed.
/// - When a menu stops the game the world goes quiet; on the title screen it plays at full.
/// </summary>
public class CityAudio : MonoBehaviour
{
    /// <summary>1 while the game runs, fading to 0 while a menu has stopped it. CarAudio scales by this too.</summary>
    public static float WorldGain { get; private set; } = 1f;

    const int TrafficVoices = 6;
    const float TrafficRadius = 75f;

    // How loud the city is next to the taxi's own sounds: a backdrop. (The bed files are as loud as the engine
    // at full throttle; at 0.4 downtown sits at about the level of the engine idling.)
    const float BedLevel = 0.4f, OneShotLevel = 0.7f, TrafficLevel = 0.45f;

    CityStreamer city;
    Traffic traffic;
    AudioSource street, downtownBed, park;
    float streetVol, downtownVol, parkVol;
    float downtown, parkness;
    Vector2Int lastBlock = new(int.MinValue, 0);
    float nextOneShot = 6f, nextSiren, nextJackhammer;

    class Voice { public AudioSource source; public int id = -1; public float level; }
    readonly Voice[] voices = new Voice[TrafficVoices];
    readonly List<Traffic.NearbyCar> near = new();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create()
    {
        var streamer = FindFirstObjectByType<CityStreamer>();
        if (streamer == null) return;
        new GameObject("City Audio").AddComponent<CityAudio>().city = streamer;
    }

    void Start()
    {
        Sfx.Apply();
        street = Bed("amb_street");
        downtownBed = Bed("amb_downtown");
        park = Bed("amb_park");
        for (int i = 0; i < voices.Length; i++)
        {
            var go = new GameObject("Traffic voice " + i);
            go.transform.SetParent(transform, false);
            var s = go.AddComponent<AudioSource>();
            s.clip = Sfx.Clip("traffic_loop");
            s.loop = true;
            s.playOnAwake = false;
            s.spatialBlend = 1f;
            s.rolloffMode = AudioRolloffMode.Linear;
            s.minDistance = 7f;
            s.maxDistance = TrafficRadius;
            s.dopplerLevel = 0.7f;
            s.volume = 0f;
            voices[i] = new Voice { source = s };
        }
    }

    AudioSource Bed(string name)
    {
        var s = gameObject.AddComponent<AudioSource>();
        s.clip = Sfx.Clip(name);
        s.loop = true;
        s.playOnAwake = false;
        s.spatialBlend = 0f;
        s.volume = 0f;
        // Beds don't start together, so their 16 s loops never line up in the same way twice.
        if (s.clip != null)
        {
            s.Play();
            s.time = Random.value * s.clip.length * 0.9f;
        }
        return s;
    }

    void Update()
    {
        float dt = Time.unscaledDeltaTime;
        WorldGain = Mathf.MoveTowards(WorldGain, GameMenu.Frozen ? 0f : 1f, 4f * dt);

        var player = city != null ? city.car : null;
        if (player == null) return;

        UpdateZone(player.position);

        // A menu that stops the game keeps a little of the city, so it doesn't feel like a crash.
        float calm = Mathf.Lerp(0.3f, 1f, WorldGain);
        float parkT = parkness * 0.95f;
        float downT = downtown * (1f - 0.5f * parkness);
        float streetT = (1f - downtown * 0.85f) * (1f - 0.6f * parkness);
        streetVol = Mathf.MoveTowards(streetVol, streetT, 0.3f * dt);
        downtownVol = Mathf.MoveTowards(downtownVol, downT, 0.3f * dt);
        parkVol = Mathf.MoveTowards(parkVol, parkT, 0.3f * dt);
        street.volume = streetVol * 0.9f * BedLevel * calm;
        downtownBed.volume = downtownVol * 0.95f * BedLevel * calm;
        park.volume = parkVol * 0.95f * BedLevel * calm;

        UpdateOneShots(player.position);
        UpdateTraffic(player.position, dt);
    }

    // ------------------------------------------------------------------ Where am I

    void UpdateZone(Vector3 p)
    {
        var s = city.settings;
        float pitch = s.Pitch;
        var origin = city.OriginCell * s.blocksPerTile;
        var block = new Vector2Int(Mathf.FloorToInt(p.x / pitch) + origin.x, Mathf.FloorToInt(p.z / pitch) + origin.y);
        if (block == lastBlock) return;
        lastBlock = block;

        // Downtown: how built-up the blocks within two of this one are, nearer ones counting more.
        float sum = 0f, weight = 0f;
        for (int dz = -2; dz <= 2; dz++)
            for (int dx = -2; dx <= 2; dx++)
            {
                float w = 1f / (1f + dx * dx + dz * dz);
                sum += w * CityGenerator.Downtown(s, block.x + dx, block.y + dz);
                weight += w;
            }
        downtown = Mathf.Clamp01(sum / weight * 1.25f);

        // Park: this block counts most, its neighbours less.
        float parks = 0f, pw = 0f;
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                float w = dx == 0 && dz == 0 ? 3f : 1f;
                if (CityGenerator.IsPark(s, block.x + dx, block.y + dz)) parks += w;
                pw += w;
            }
        parkness = Mathf.Clamp01(parks / pw * 2.2f);
    }

    // ------------------------------------------------------------------ Distant one-shots

    void UpdateOneShots(Vector3 p)
    {
        if (GameMenu.Frozen) return;
        nextOneShot -= Time.deltaTime;
        if (nextOneShot > 0f) return;
        nextOneShot = parkness > 0.4f ? Random.Range(1.5f, 5f) : Random.Range(5f, 14f);

        // Weights for what could happen here.
        float birds = parkness * 2.5f;
        float horn = 0.25f + downtown;
        float siren = Time.time > nextSiren ? 0.1f + 0.5f * downtown : 0f;
        float jack = Time.time > nextJackhammer ? 0.5f * downtown : 0f;
        float total = birds + horn + siren + jack;
        float pick = Random.value * total;

        if ((pick -= birds) < 0f)
        {
            // Close by and up in the trees.
            Sfx.PlayAt("bird", Around(p, 8f, 32f, 5f), Random.Range(0.35f, 0.8f) * OneShotLevel, 0.06f, 60f);
        }
        else if ((pick -= horn) < 0f)
        {
            Sfx.PlayAt("far_horn", Around(p, 45f, 130f, 1.5f), Random.Range(0.5f, 0.9f) * OneShotLevel, 0.04f, 150f);
        }
        else if ((pick -= siren) < 0f)
        {
            Sfx.PlayAt("far_siren", Around(p, 90f, 150f, 3f), 0.8f * OneShotLevel, 0.03f, 200f);
            nextSiren = Time.time + Random.Range(60f, 140f);
        }
        else
        {
            Sfx.PlayAt("far_jackhammer", Around(p, 70f, 120f, 2f), 0.8f * OneShotLevel, 0f, 170f);
            nextJackhammer = Time.time + Random.Range(70f, 160f);
        }
    }

    static Vector3 Around(Vector3 p, float min, float max, float height)
    {
        float a = Random.value * Mathf.PI * 2f, d = Random.Range(min, max);
        return p + new Vector3(Mathf.Cos(a) * d, height, Mathf.Sin(a) * d);
    }

    // ------------------------------------------------------------------ Passing traffic

    void UpdateTraffic(Vector3 p, float dt)
    {
        if (traffic == null) traffic = FindFirstObjectByType<Traffic>();
        near.Clear();
        if (traffic != null) traffic.GetNearby(p, TrafficRadius, near);

        // The nearest cars get the voices. A car that already has one keeps it.
        // (An insertion sort by hand: List.Sort with a lambda would allocate every frame.)
        for (int i = 1; i < near.Count; i++)
        {
            var key = near[i];
            float d = (key.position - p).sqrMagnitude;
            int j = i - 1;
            while (j >= 0 && (near[j].position - p).sqrMagnitude > d) { near[j + 1] = near[j]; j--; }
            near[j + 1] = key;
        }
        int keep = Mathf.Min(near.Count, TrafficVoices);

        foreach (var v in voices)
        {
            bool wanted = false;
            for (int i = 0; i < keep; i++) if (near[i].id == v.id) { wanted = true; break; }
            if (!wanted) v.id = -1;
        }
        for (int i = 0; i < keep; i++)
        {
            bool has = false;
            foreach (var v in voices) if (v.id == near[i].id) { has = true; break; }
            if (has) continue;
            foreach (var v in voices)
            {
                if (v.id != -1 || v.level > 0.001f) continue;
                v.id = near[i].id;
                v.source.transform.position = near[i].position;
                v.source.pitch = 0.7f;
                if (!v.source.isPlaying) v.source.Play();
                break;
            }
        }

        foreach (var v in voices)
        {
            if (v.id == -1)
            {
                v.level = Mathf.MoveTowards(v.level, 0f, 3f * dt);   // fades out, then the voice is free again
                if (v.level <= 0.001f && v.source.isPlaying) v.source.Stop();
            }
            else
            {
                Traffic.NearbyCar c = default;
                for (int i = 0; i < keep; i++) if (near[i].id == v.id) { c = near[i]; break; }
                v.source.transform.position = c.position;
                float speed01 = Mathf.Clamp01(c.speed / 14f);
                v.source.pitch = Mathf.Lerp(0.62f, 1.25f, speed01);
                v.level = Mathf.MoveTowards(v.level, Mathf.Lerp(0.3f, 0.75f, speed01), 2f * dt);
            }
            v.source.volume = v.level * WorldGain * TrafficLevel;
        }
    }
}
