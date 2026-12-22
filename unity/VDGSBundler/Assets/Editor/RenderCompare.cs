using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEngine;
using VDGS;

/// <summary>
/// Renders one frame from an explicitly given camera, so the same view can be produced
/// by a second, independent renderer and the two images subtracted.
///
/// The point is to stop grading our renderer against itself. Every orientation and
/// format bug so far survived because the only check was "does this look like a room",
/// and it always did. A reference renderer fed the same .ply from the same camera turns
/// that into a number.
///
/// The camera is specified the way a WebGL splat viewer specifies it - a focal length in
/// pixels rather than a field of view - because that is the harder one to fake:
///
///     fovY = 2 * atan(height / (2 * focal))
///
///   Unity -batchmode -quit -projectPath unity/VDGSBundler \
///         -executeMethod RenderCompare.Run \
///         -vdgsScene &lt;dir&gt; -vdgsOutFile &lt;png&gt; \
///         -vdgsCamPos x,y,z -vdgsCamFwd x,y,z -vdgsCamUp x,y,z \
///         -vdgsFocal 1160 -vdgsSize 1024
///
/// Note: NOT -nographics, and never an orthographic camera - the splat shader projects
/// each gaussian's covariance with a perspective Jacobian and quietly produces softer,
/// wrong-sized splats under an orthographic projection.
/// </summary>
public static class RenderCompare
{
    public static void Run()
    {
        try
        {
            var scene = Required("-vdgsScene");
            var outFile = Required("-vdgsOutFile");
            int size = ParseInt("-vdgsSize", 1024);
            float focal = ParseFloat("-vdgsFocal", 0f);
            int cull = ParseInt("-vdgsCull", 1);

            var pos = ParseVec("-vdgsCamPos", Vector3.zero);
            var fwd = ParseVec("-vdgsCamFwd", Vector3.forward).normalized;
            var up = ParseVec("-vdgsCamUp", Vector3.up).normalized;

            // A focal length in pixels is what a WebGL viewer takes; convert it to the
            // vertical field of view Unity wants. Falling back to a field of view given
            // directly keeps the script usable on its own.
            float fov = focal > 0f
                ? 2f * Mathf.Atan(size / (2f * focal)) * Mathf.Rad2Deg
                : ParseFloat("-vdgsFov", 40f);

            Render(scene, outFile, size, pos, fwd, up, fov, cull);
            if (Application.isBatchMode) EditorApplication.Exit(0);
        }
        catch (System.Exception e)
        {
            Debug.LogError("[VDGS] " + e);
            if (Application.isBatchMode) EditorApplication.Exit(1);
        }
    }

    private static void Render(string sceneDir, string outFile, int size,
                               Vector3 pos, Vector3 fwd, Vector3 up, float fov, int cull)
    {
        BenchPipeline.Use();
        // A .ply goes through the runtime loader, a directory through the on-disk one.
        // -vdgsPlyNoMirror keeps the loader's transform identical to the offline
        // converter's, which is how the two are compared. Both arms honour it: comparing a
        // mirrored SOG against an unmirrored .ply measures the mirror, not the format.
        // A streamed SOG (lod-meta.json), a SOG directory or a bundled .sog go through
        // SogLoader and may carry levels of detail.
        bool isSog = sceneDir.EndsWith(".sog", System.StringComparison.OrdinalIgnoreCase)
            || File.Exists(Path.Combine(sceneDir, "lod-meta.json"))
            || (File.Exists(Path.Combine(sceneDir, "meta.json"))
                && File.ReadAllText(Path.Combine(sceneDir, "meta.json")).Contains("\"means\""));
        string error;
        var data = sceneDir.EndsWith(".ply", System.StringComparison.OrdinalIgnoreCase)
            ? PlyLoader.Load(sceneDir, out error, Arg("-vdgsPlyNoMirror") == null)
            : isSog ? SogLoader.Load(sceneDir, out error, Arg("-vdgsPlyNoMirror") == null)
                    : SplatData.Load(sceneDir, out error);
        if (data == null) throw new System.Exception("load failed: " + error);

        Debug.Log($"[VDGS] {Path.GetFileName(sceneDir)}: {data.SplatCount:N0} splats, " +
                  $"fov {fov:0.0000} deg, {size}x{size}");

        var go = new GameObject("VDGS_Compare");
        var r = go.AddComponent<SplatRenderer>();
        r.m_ShaderSplats = Shader.Find("Gaussian Splatting/Render Splats");
        r.m_ShaderComposite = Shader.Find("Hidden/Gaussian Splatting/Composite");
        r.m_CSSplatUtilities = AssetDatabase.LoadAssetAtPath<ComputeShader>(
            "Assets/VDGS/Shaders/SplatUtilities.compute");
        if (r.m_ShaderSplats == null || r.m_CSSplatUtilities == null)
            throw new System.Exception("shaders not found in Assets/VDGS/Shaders");
        // Culling must not change a single pixel; -vdgsCull 0 is how that gets proven.
        r.m_FrustumCulling = cull != 0;
        r.m_CullMargin = ParseFloat("-vdgsCullMargin", r.m_CullMargin);
        // The three knobs that differ from upstream, plus SH order, so each can be
        // varied and the image difference against a reference measured.
        r.m_SHOrder = ParseInt("-vdgsSHOrder", r.m_SHOrder);
        r.m_GaussCut = ParseFloat("-vdgsGaussCut", r.m_GaussCut);
        r.m_CullCenterSlack = ParseFloat("-vdgsCullCenterSlack", r.m_CullCenterSlack);
        r.m_DropDegenerate = ParseInt("-vdgsDropDegenerate", r.m_DropDegenerate ? 1 : 0) != 0;
        Debug.Log($"[VDGS] shOrder {r.m_SHOrder} gaussCut {r.m_GaussCut} cullCenterSlack {r.m_CullCenterSlack} dropDegenerate {r.m_DropDegenerate}");
        r.LodDetail = ParseFloat("-vdgsLodDetail", r.LodDetail);
        r.SetData(data);

        var camGo = new GameObject("VDGS_CompareCam");
        var cam = camGo.AddComponent<Camera>();
        cam.orthographic = false;
        cam.fieldOfView = fov;
        cam.clearFlags = CameraClearFlags.SolidColor;
        // Black, so the reference renderer's background can be matched exactly and the
        // difference image is not dominated by whatever each tool clears to.
        cam.backgroundColor = Color.black;
        // 0.2 / 200 matches the WebGL reference viewer, which is what the comparison
        // needs - but an outdoor capture is hundreds of units across and vanishes behind
        // a 200-unit far plane without a word. Grow the far plane to hold the scene when
        // it does not fit, keeping the reference values for everything that does.
        float reach = Vector3.Distance(pos, (data.BoundsMin + data.BoundsMax) * 0.5f)
                    + (data.BoundsMax - data.BoundsMin).magnitude;
        cam.nearClipPlane = 0.2f;
        cam.farClipPlane = Mathf.Max(200f, reach * 1.2f);
        camGo.transform.position = pos;
        camGo.transform.rotation = Quaternion.LookRotation(fwd, up);

        var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32)
        { antiAliasing = 1 };
        cam.targetTexture = rt;

        // One warm-up pass: the sort is queued alongside the draw, and a stale order
        // renders plausibly rather than obviously wrong.
        cam.Render();
        cam.Render();

        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(size, size, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
        tex.Apply();
        RenderTexture.active = prev;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile)));
        File.WriteAllBytes(outFile, tex.EncodeToPNG());
        Debug.Log("[VDGS] wrote " + outFile);

        Object.DestroyImmediate(tex);
        cam.targetTexture = null;
        Object.DestroyImmediate(rt);
        Object.DestroyImmediate(camGo);
        Object.DestroyImmediate(go);
    }

    private static string Arg(string flag)
    {
        var args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], flag, System.StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    private static string Required(string flag)
    {
        var v = Arg(flag);
        if (string.IsNullOrEmpty(v)) throw new System.Exception("missing " + flag);
        return v;
    }

    private static int ParseInt(string flag, int fallback)
    {
        return int.TryParse(Arg(flag), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    private static float ParseFloat(string flag, float fallback)
    {
        return float.TryParse(Arg(flag), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var v) ? v : fallback;
    }

    private static Vector3 ParseVec(string flag, Vector3 fallback)
    {
        var s = Arg(flag);
        if (string.IsNullOrEmpty(s)) return fallback;
        var p = s.Split(',');
        if (p.Length != 3) throw new System.Exception(flag + " needs x,y,z");
        return new Vector3(
            float.Parse(p[0], CultureInfo.InvariantCulture),
            float.Parse(p[1], CultureInfo.InvariantCulture),
            float.Parse(p[2], CultureInfo.InvariantCulture));
    }
}
