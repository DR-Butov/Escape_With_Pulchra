using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds pulchra_toon.bundle (the Pulchra/Toon shader only) for the game's Windows player.
/// Batch mode: Unity.exe -batchmode -quit -projectPath unity/PulchraToon -executeMethod BuildToonBundle.Build -logFile -
/// Output: unity/PulchraToon/Build/pulchra_toon.bundle. Copy it into the plugin's model folder.
/// </summary>
public static class BuildToonBundle
{
    public static void Build()
    {
        const string shaderPath = "Assets/Shaders/PulchraToon.shader";
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(shaderPath);
        if (shader == null)
        {
            throw new System.Exception("Shader not found: " + shaderPath);
        }
        foreach (ShaderMessage message in ShaderUtil.GetShaderMessages(shader))
        {
            Debug.Log($"Shader {message.severity}: {message.message} (line {message.line})");
        }
        if (ShaderUtil.ShaderHasError(shader))
        {
            throw new System.Exception("The shader has errors; see above");
        }
        Directory.CreateDirectory("Build");
        var build = new AssetBundleBuild { assetBundleName = "pulchra_toon.bundle", assetNames = new[] { shaderPath } };
        AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles("Build", new[] { build },
            BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64);
        if (manifest == null)
        {
            throw new System.Exception("Bundle build failed");
        }
        Debug.Log("Built Build/pulchra_toon.bundle");
    }
}
