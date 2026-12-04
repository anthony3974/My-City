using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Import settings for the sounds in Assets/Resources/Audio (made by Audio/make_sounds.py as plain WAV).
/// Unity compresses them to Vorbis here, so the repo keeps the lossless source and the build stays small.
/// The long ambience beds (amb_*) stay stereo and compressed in memory; everything else is mono and
/// decompressed on load, so short effects start with no delay.
/// </summary>
public class AudioImportSettings : AssetPostprocessor
{
    const string Folder = "Assets/Resources/Audio/";

    void OnPreprocessAudio()
    {
        if (!assetPath.StartsWith(Folder)) return;
        var importer = (AudioImporter)assetImporter;
        string name = Path.GetFileNameWithoutExtension(assetPath);
        bool bed = name.StartsWith("amb_");
        bool longClip = bed || name.StartsWith("far_siren");

        importer.forceToMono = !bed;
        importer.loadInBackground = false;
        var s = importer.defaultSampleSettings;
        s.loadType = longClip ? AudioClipLoadType.CompressedInMemory : AudioClipLoadType.DecompressOnLoad;
        s.compressionFormat = AudioCompressionFormat.Vorbis;
        s.quality = bed ? 0.55f : 0.7f;
        s.sampleRateSetting = AudioSampleRateSetting.PreserveSampleRate;
        s.preloadAudioData = true;
        importer.defaultSampleSettings = s;
    }
}
