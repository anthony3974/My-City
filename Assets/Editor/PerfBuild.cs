using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Builds the Linux player that Tools/perf-test.sh runs. Batch mode only:
/// Unity -batchmode -executeMethod PerfBuild.CommandLine -perfBuildOut Builds/Perf/MyCity.x86_64
/// </summary>
public static class PerfBuild
{
    const string ScenePath = "Assets/Scenes/SampleScene.unity";

    public static void CommandLine()
    {
        var args = Environment.GetCommandLineArgs();
        int outIndex = Array.IndexOf(args, "-perfBuildOut");
        string path = outIndex >= 0 && outIndex + 1 < args.Length ? args[outIndex + 1] : "Builds/Perf/MyCity.x86_64";
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");

        // Frame timing stats give the test its CPU and GPU times. On for this build only.
        bool timing = PlayerSettings.enableFrameTimingStats;
        PlayerSettings.enableFrameTimingStats = true;
        bool ok = false;
        try
        {
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = path,
                target = BuildTarget.StandaloneLinux64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.None,
            });
            var s = report.summary;
            ok = s.result == BuildResult.Succeeded;
            if (ok) Debug.Log($"My City: built {path} ({s.totalTime.TotalSeconds:0} s).");
            else Debug.LogError($"My City: perf build {s.result} with {s.totalErrors} errors.");
        }
        catch (Exception e) { Debug.LogException(e); }
        finally { PlayerSettings.enableFrameTimingStats = timing; }
        EditorApplication.Exit(ok ? 0 : 1);
    }
}
