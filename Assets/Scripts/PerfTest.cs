#if UNITY_STANDALONE || UNITY_EDITOR
using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Profiling;
using UnityEngine;

/// <summary>
/// Desktop only, and only when asked for on the command line (Tools/perf-test.sh does it):
///   -perftest     drives the taxi straight up its road on autopilot for a fixed time with the frame rate
///                 uncapped, then writes frame times and render counts to a text file and quits.
///   -modelshots   lines up one of every model, takes screenshots from fixed viewpoints and quits.
/// Options: -perfOut DIR (where the files go), -perfLabel NAME (file name prefix), -perfSeconds N.
/// Without one of those two switches this does nothing at all.
/// </summary>
public class PerfTest : MonoBehaviour
{
    enum Mode { Off, Drive, Shots }

    static Mode mode;
    static string outDir, label = "run";
    static float seconds = 40f;

    CityStreamer city;
    Transform car;
    bool steering, recording;
    float laneX, maxLaneError;

    // One entry per frame while recording.
    readonly float[] frameMs = new float[400000];
    int frames;
    double trisSum, vertsSum, drawsSum, batchesSum, setPassSum, mainThreadNs, gcBytes;
    double cpuMs, gpuMs, cpuMainMs, cpuRenderMs;
    int timingFrames, gpuFrames, gcStart;
    float recordStartRealtime, recordStartZ, topSpeed;
    string loadBefore;
    ProfilerRecorder trisRec, vertsRec, drawsRec, batchesRec, setPassRec, mainRec, gcRec;
    readonly FrameTiming[] timings = new FrameTiming[1];

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void ReadArgs()
    {
        mode = Mode.Off;
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            string next = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "-perftest": mode = Mode.Drive; break;
                case "-modelshots": mode = Mode.Shots; break;
                case "-perfOut": outDir = next; break;
                case "-perfLabel": if (next != null) label = next; break;
                case "-perfSeconds":
                    if (float.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out float s)) seconds = s;
                    break;
            }
        }
        if (mode == Mode.Off) return;
        outDir ??= Application.persistentDataPath;
        // The same traffic and people every run.
        UnityEngine.Random.InitState(20261229);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create()
    {
        if (mode != Mode.Off) new GameObject("Perf Test").AddComponent<PerfTest>();
    }

    IEnumerator Start()
    {
        Application.runInBackground = true;
        Directory.CreateDirectory(outDir);
        city = FindFirstObjectByType<CityStreamer>();
        if (city == null || city.car == null)
        {
            Debug.LogError("PERF: no city in this scene.");
            Application.Quit(2);
            yield break;
        }
        car = city.car;

        // Let the first 3x3 tiles finish building, then leave the title screen.
        float waitStart = Time.realtimeSinceStartup;
        yield return null;
        while (city.Busy && Time.realtimeSinceStartup - waitStart < 180f) yield return null;
        yield return new WaitForSecondsRealtime(1f);
        var menu = FindFirstObjectByType<GameMenu>();
        if (menu != null) menu.StartPlaying();
        yield return null;

        if (mode == Mode.Shots) yield return Shots();
        else yield return Drive();

        yield return new WaitForSecondsRealtime(0.5f);
        Debug.Log("PERF: done.");
        Application.Quit(0);
    }

    void LateUpdate()
    {
        // The menu's settings cap the frame rate; a measurement wants it open.
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
    }

    void OnDestroy()
    {
        CarController.AutoPilot = false;
        trisRec.Dispose(); vertsRec.Dispose(); drawsRec.Dispose(); batchesRec.Dispose();
        setPassRec.Dispose(); mainRec.Dispose(); gcRec.Dispose();
    }

    // ------------------------------------------------------------------ The measured drive

    IEnumerator Drive()
    {
        // Traffic would stop the run at the first red light, so the taxi drives through it like a ghost.
        var mine = car.GetComponent<Collider>();
        var traffic = FindFirstObjectByType<Traffic>();
        if (mine != null && traffic != null)
            foreach (var c in traffic.GetComponentsInChildren<Collider>(true)) Physics.IgnoreCollision(mine, c);

        laneX = car.position.x;
        city.OriginShifted += delta => laneX += delta.x;
        CarController.AutoPilot = true;
        CarController.AutoThrottle = 1f;
        steering = true;

        yield return new WaitForSeconds(3f);
        yield return Shot("drive-start");
        yield return new WaitForSeconds(1f);

        trisRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
        vertsRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Vertices Count");
        drawsRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
        batchesRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Batches Count");
        setPassRec = ProfilerRecorder.StartNew(ProfilerCategory.Render, "SetPass Calls Count");
        mainRec = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread");
        gcRec = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
        yield return null;
        yield return null;

        loadBefore = LoadAverage();
        gcStart = GC.CollectionCount(0);
        recordStartRealtime = Time.realtimeSinceStartup;
        recordStartZ = car.position.z;
        float end = Time.time + seconds;
        recording = true;
        while (Time.time < end) yield return null;
        recording = false;

        WriteReport();
        yield return Shot("drive-end");
        CarController.AutoPilot = false;
    }

    void Update()
    {
        if (steering)
        {
            // Hold the lane: steer back towards it and against any heading error.
            float yaw = Mathf.DeltaAngle(0f, car.eulerAngles.y);
            float off = laneX - car.position.x;
            CarController.AutoSteer = Mathf.Clamp(off * 0.12f - yaw * 0.05f, -0.4f, 0.4f);
            maxLaneError = Mathf.Max(maxLaneError, Mathf.Abs(off));
        }
        if (!recording) return;

        if (frames < frameMs.Length) frameMs[frames++] = Time.unscaledDeltaTime * 1000f;
        trisSum += trisRec.LastValue;
        vertsSum += vertsRec.LastValue;
        drawsSum += drawsRec.LastValue;
        batchesSum += batchesRec.LastValue;
        setPassSum += setPassRec.LastValue;
        mainThreadNs += mainRec.LastValue;
        gcBytes += gcRec.LastValue;
        var body = car.GetComponent<Rigidbody>();
        if (body != null) topSpeed = Mathf.Max(topSpeed, body.linearVelocity.magnitude);

        FrameTimingManager.CaptureFrameTimings();
        if (FrameTimingManager.GetLatestTimings(1, timings) > 0)
        {
            timingFrames++;
            cpuMs += timings[0].cpuFrameTime;
            cpuMainMs += timings[0].cpuMainThreadFrameTime;
            cpuRenderMs += timings[0].cpuRenderThreadFrameTime;
            if (timings[0].gpuFrameTime > 0.0)
            {
                gpuFrames++;
                gpuMs += timings[0].gpuFrameTime;
            }
        }
    }

    void WriteReport()
    {
        float realSeconds = Time.realtimeSinceStartup - recordStartRealtime;
        int n = Mathf.Max(1, frames);
        var sorted = new float[n];
        Array.Copy(frameMs, sorted, n);
        Array.Sort(sorted);
        double total = 0;
        int over16 = 0, over33 = 0;
        foreach (float ms in sorted)
        {
            total += ms;
            if (ms > 16.67f) over16++;
            if (ms > 33.33f) over33++;
        }
        float Pct(float p) => sorted[Mathf.Clamp(Mathf.RoundToInt(p * (n - 1)), 0, n - 1)];
        int worstCount = Mathf.Max(1, n / 100);
        double worst = 0;
        for (int i = n - worstCount; i < n; i++) worst += sorted[i];

        var sb = new StringBuilder();
        void Line(string key, string value) => sb.Append(key).Append('=').Append(value).Append('\n');
        string F(double v, string fmt = "0.00") => v.ToString(fmt, CultureInfo.InvariantCulture);

        Line("label", label);
        Line("version", Application.version);
        Line("unity", Application.unityVersion);
        Line("graphics", $"{SystemInfo.graphicsDeviceName} | {SystemInfo.graphicsDeviceType}");
        Line("resolution", $"{Screen.width}x{Screen.height}");
        Line("load_average_before", loadBefore);
        Line("load_average_after", LoadAverage());
        Line("game_seconds", F(seconds));
        Line("real_seconds", F(realSeconds));
        Line("distance_m", F(car.position.z - recordStartZ, "0"));
        Line("top_speed_kmh", F(topSpeed * 3.6f, "0"));
        Line("max_lane_error_m", F(maxLaneError));
        Line("frames", n.ToString());
        Line("fps_average", F(n / Math.Max(0.001, realSeconds), "0.0"));
        Line("frame_ms_mean", F(total / n));
        Line("frame_ms_median", F(Pct(0.5f)));
        Line("frame_ms_p95", F(Pct(0.95f)));
        Line("frame_ms_p99", F(Pct(0.99f)));
        Line("frame_ms_max", F(sorted[n - 1]));
        Line("fps_1pct_low", F(1000.0 / (worst / worstCount), "0.0"));
        Line("frames_over_16ms", over16.ToString());
        Line("frames_over_33ms", over33.ToString());
        Line("main_thread_ms_mean", mainRec.Valid ? F(mainThreadNs / n / 1e6) : "n/a");
        Line("cpu_frame_ms_mean", timingFrames > 0 ? F(cpuMs / timingFrames) : "n/a");
        Line("cpu_main_ms_mean", timingFrames > 0 ? F(cpuMainMs / timingFrames) : "n/a");
        Line("cpu_render_ms_mean", timingFrames > 0 ? F(cpuRenderMs / timingFrames) : "n/a");
        Line("gpu_frame_ms_mean", gpuFrames > 0 ? F(gpuMs / gpuFrames, "0.000") : "n/a");
        Line("triangles_per_frame", trisRec.Valid ? F(trisSum / n, "0") : "n/a");
        Line("vertices_per_frame", vertsRec.Valid ? F(vertsSum / n, "0") : "n/a");
        Line("draw_calls_per_frame", drawsRec.Valid ? F(drawsSum / n, "0.0") : "n/a");
        Line("batches_per_frame", batchesRec.Valid ? F(batchesSum / n, "0.0") : "n/a");
        Line("setpass_per_frame", setPassRec.Valid ? F(setPassSum / n, "0.0") : "n/a");
        Line("gc_alloc_bytes_per_frame", gcRec.Valid ? F(gcBytes / n, "0") : "n/a");
        Line("gc_collections", (GC.CollectionCount(0) - gcStart).ToString());

        // What the models themselves cost, whatever the camera happens to see.
        MeshTotals(sb, "taxi", car);
        var traffic = FindFirstObjectByType<Traffic>();
        if (traffic != null) MeshTotals(sb, "traffic", traffic.transform);
        var people = FindFirstObjectByType<Pedestrians>();
        if (people != null) MeshTotals(sb, "people", people.transform);
        MeshTotals(sb, "city", city.transform);

        string path = Path.Combine(outDir, label + ".txt");
        File.WriteAllText(path, sb.ToString());
        Debug.Log("PERF report " + path + "\n" + sb);
    }

    static void MeshTotals(StringBuilder sb, string name, Transform root)
    {
        long verts = 0, tris = 0;
        int renderers = 0;
        foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
        {
            var m = mf.sharedMesh;
            if (m == null) continue;
            renderers++;
            verts += m.vertexCount;
            for (int s = 0; s < m.subMeshCount; s++) tris += m.GetIndexCount(s) / 3;
        }
        sb.Append($"{name}_renderers={renderers}\n{name}_vertices={verts}\n{name}_triangles={tris}\n");
    }

    static string LoadAverage()
    {
        try { return File.ReadAllText("/proc/loadavg").Trim(); }
        catch { return "n/a"; }
    }

    // ------------------------------------------------------------------ Model screenshots

    IEnumerator Shots()
    {
        var cam = Camera.main;
        if (cam == null) yield break;
        var follow = cam.GetComponent<ThirdPersonCamera>();
        if (follow != null) follow.enabled = false;
        CarController.AutoPilot = true;
        CarController.AutoThrottle = CarController.AutoSteer = 0f;

        // Let the taxi settle on its springs, then stop the world so nothing drives through the pictures.
        yield return new WaitForSeconds(1.5f);
        Time.timeScale = 0f;

        var s = city.settings;
        Vector3 p = car.position;
        p.y = 0f;
        float roadX = Mathf.Floor(p.x / s.Pitch) * s.Pitch;   // west edge of the road the taxi is on

        cam.fieldOfView = 40f;
        Vector3 taxiAim = p + Vector3.up * 0.8f;
        yield return Look(cam, p + new Vector3(-4.4f, 2.0f, 5.4f), taxiAim, "taxi-front");
        yield return Look(cam, p + new Vector3(4.2f, 2.0f, -5.4f), taxiAim, "taxi-rear");
        yield return Look(cam, p + new Vector3(-7.5f, 1.3f, 0f), taxiAim, "taxi-side");

        // One of each other model in a row in the far lanes, turned three-quarters to the camera.
        float rowX = roadX + 3f;
        var row = new[]
        {
            Clone("Traffic Car", new Vector3(rowX, 0f, p.z + 8f), 55f),
            Clone("Traffic SUV", new Vector3(rowX, 0f, p.z + 13f), 55f),
            Clone("Traffic Van", new Vector3(rowX, 0f, p.z + 18.5f), 55f),
            Clone("Walker", new Vector3(rowX + 1.5f, 0f, p.z + 22.5f), 70f),
            Clone("Fare", new Vector3(rowX + 1.5f, 0f, p.z + 24f), 70f),
        };
        cam.fieldOfView = 50f;
        var rowFrom = new Vector3(roadX + 13.5f, 2.6f, p.z + 15f);
        var rowAim = new Vector3(rowX, 0.9f, p.z + 15f);
        yield return Look(cam, rowFrom, rowAim, "lineup-front");
        foreach (var go in row)
            if (go != null) go.transform.Rotate(0f, 180f, 0f);
        yield return Look(cam, rowFrom, rowAim, "lineup-rear");
        foreach (var go in row)
            if (go != null) go.transform.Rotate(0f, 180f, 0f);

        cam.fieldOfView = 35f;
        yield return Look(cam, new Vector3(rowX + 6.5f, 1.5f, p.z + 24.2f), new Vector3(rowX + 1.5f, 0.95f, p.z + 23.25f), "people");
        yield return Look(cam, new Vector3(rowX + 8f, 1.9f, p.z + 4f), new Vector3(rowX, 0.8f, p.z + 8f), "sedan");
        yield return Look(cam, new Vector3(rowX + 8.5f, 2.2f, p.z + 23.5f), new Vector3(rowX, 1.1f, p.z + 18.5f), "van");

        // The traffic light facing the taxi's lane at the next intersection.
        float crossZ = (Mathf.Floor(p.z / s.Pitch) + 1f) * s.Pitch + s.roadWidth * 0.5f;
        cam.fieldOfView = 32f;
        yield return Look(cam, new Vector3(roadX + 7.5f, 2.2f, crossZ - 5f),
            new Vector3(roadX + 9.5f, 4.4f, crossZ + 7f), "traffic-light");

        // The nearest park, for the trees.
        if (NearestPark(p, out Vector3 corner))
        {
            cam.fieldOfView = 55f;
            yield return Look(cam, corner + new Vector3(3f, 3.2f, 3f),
                corner + new Vector3(s.blockSize * 0.5f, 2.6f, s.blockSize * 0.5f), "park");
        }

        Time.timeScale = 1f;
        CarController.AutoPilot = false;
    }

    GameObject Clone(string objectName, Vector3 pos, float yaw)
    {
        Transform source = null;
        foreach (var t in FindObjectsByType<Transform>(FindObjectsSortMode.InstanceID))
            if (t.name == objectName) { source = t; break; }
        if (source == null) return null;
        var go = Instantiate(source.gameObject);
        foreach (var rb in go.GetComponentsInChildren<Rigidbody>(true)) DestroyImmediate(rb);
        foreach (var c in go.GetComponentsInChildren<Collider>(true)) DestroyImmediate(c);
        go.transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));
        return go;
    }

    bool NearestPark(Vector3 from, out Vector3 corner)
    {
        var s = city.settings;
        var origin = city.OriginCell * s.blocksPerTile;
        int cx = Mathf.FloorToInt(from.x / s.Pitch), cz = Mathf.FloorToInt(from.z / s.Pitch);
        float best = float.MaxValue;
        corner = default;
        for (int dz = -7; dz <= 7; dz++)
            for (int dx = -7; dx <= 7; dx++)
            {
                if (!CityGenerator.IsPark(s, cx + dx + origin.x, cz + dz + origin.y)) continue;
                var c = new Vector3((cx + dx) * s.Pitch + s.roadWidth, 0f, (cz + dz) * s.Pitch + s.roadWidth);
                float d = (c - from).sqrMagnitude;
                if (d < best) { best = d; corner = c; }
            }
        return best < float.MaxValue;
    }

    IEnumerator Look(Camera cam, Vector3 from, Vector3 at, string shot)
    {
        cam.transform.SetPositionAndRotation(from, Quaternion.LookRotation(at - from));
        yield return null;
        yield return null;
        yield return Shot(shot);
    }

    IEnumerator Shot(string shot)
    {
        yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot(Path.Combine(outDir, $"{label}-{shot}.png"));
        yield return null;
        yield return null;
    }
}
#endif
