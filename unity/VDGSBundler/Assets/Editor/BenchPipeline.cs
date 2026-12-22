using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Gives the offline render tools the pipeline the game uses. The splat pass is a URP pass,
/// so without a pipeline asset the cameras render and no splat is ever drawn.
/// </summary>
public static class BenchPipeline
{
    public static void Use()
    {
        if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset) return;
        const string dir = "Assets/BenchPipeline";
        if (!AssetDatabase.IsValidFolder(dir)) AssetDatabase.CreateFolder("Assets", "BenchPipeline");
        var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
        AssetDatabase.CreateAsset(renderer, dir + "/Renderer.asset");
        ResourceReloader.ReloadAllNullIn(renderer, UniversalRenderPipelineAsset.packagePath);
        var asset = UniversalRenderPipelineAsset.Create(renderer);
        asset.msaaSampleCount = 1;
        AssetDatabase.CreateAsset(asset, dir + "/Pipeline.asset");
        GraphicsSettings.defaultRenderPipeline = asset;
        QualitySettings.renderPipeline = asset;
        Debug.Log("[VDGS] bench pipeline: URP");
    }
}
