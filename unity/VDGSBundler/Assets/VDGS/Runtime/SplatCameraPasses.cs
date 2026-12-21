using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VDGS
{
    // VelociDrone warps five views of a single render texture on the parent camera.
    // Keep commands per camera: a later pre-cull must not overwrite a face's list.
    internal sealed class SplatCameraPasses
    {
        private const CameraEvent Stage = CameraEvent.BeforeForwardAlpha;
        private readonly Dictionary<Camera, Pass> m_Passes = new Dictionary<Camera, Pass>();
        private readonly List<Camera> m_Expired = new List<Camera>();
        private int m_LastFrame = -1;
        private RenderTexture m_Atlas;

        internal sealed class Pass
        {
            internal readonly CommandBuffer Draw = new CommandBuffer { name = "VDGS RenderGaussianSplats" };
            internal readonly CommandBuffer Composite;
            internal int Frame;

            internal Pass(Camera camera, bool tile)
            {
                camera.AddCommandBuffer(Stage, Draw);
                if (!tile)
                    return;
                Composite = new CommandBuffer { name = "VDGS True Lens composite" };
                camera.AddCommandBuffer(Stage, Composite);
            }

            internal void Dispose(Camera camera)
            {
                if (camera)
                {
                    camera.RemoveCommandBuffer(Stage, Draw);
                    if (Composite != null)
                        camera.RemoveCommandBuffer(Stage, Composite);
                }
                Draw.Dispose();
                Composite?.Dispose();
            }
        }

        private static readonly string[] Faces = { "Front", "Left", "Right", "Bottom", "Top" };
        private static readonly string[] CameraNames = { "FrontCamera", "LeftCamera", "RightCamera", "BottomCamera", "TopCamera" };

        // Also handle explicit Camera.Render() calls on disabled cameras. In that
        // case only skip the parent once the faces actually rendered this frame.
        private bool IsCombiner(Camera camera, out bool face)
        {
            face = false;
            var tr = camera.transform;
            var rig = tr.childCount >= 5 && tr.name == "Camera" ? tr : tr.parent;
            if (!rig || rig.childCount < 5 || rig.name != "Camera" || !rig.parent)
                return false;
            var mount = rig.parent.name;
            if (mount != "CameraLocation" && mount != "cameraPosition" && !rig.CompareTag("MainCamera"))
                return false;

            bool member = false, rendering = true;
            for (int i = 0; i < Faces.Length; i++)
            {
                var child = rig.Find(CameraNames[i]) ?? rig.Find(Faces[i]);
                if (!child || !child.gameObject.activeInHierarchy || !child.TryGetComponent<Camera>(out var eye))
                    return false;
                member |= eye == camera;
                if (tr == rig && !eye.enabled && (!m_Passes.TryGetValue(eye, out var pass) || pass.Frame != Time.frameCount))
                    rendering = false;
            }
            face = member;
            return tr == rig && rendering;
        }

        internal bool IsTile(Camera camera) =>
            m_Passes.TryGetValue(camera, out var pass) && pass.Composite != null;

        internal Pass Begin(Camera camera, out bool face)
        {
            int frame = Time.frameCount;
            if (m_LastFrame != frame)
            {
                m_LastFrame = frame;
                foreach (var pair in m_Passes)
                    if (!pair.Key || frame - pair.Value.Frame > 1)
                        m_Expired.Add(pair.Key);
                foreach (var old in m_Expired)
                    Detach(old);
                m_Expired.Clear();
            }

            if (IsCombiner(camera, out face) || camera.pixelWidth <= 0 || camera.pixelHeight <= 0)
            {
                Detach(camera);
                return null;
            }
            bool tile = face && camera.rect != new Rect(0, 0, 1, 1);
            if (m_Passes.TryGetValue(camera, out var pass) && (pass.Composite != null) != tile)
            {
                Detach(camera);
                pass = null;
            }
            if (pass == null)
                m_Passes[camera] = pass = new Pass(camera, tile);
            pass.Frame = frame;
            pass.Draw.Clear();
            pass.Composite?.Clear();
            return pass;
        }

        // Camera.rect may run past the atlas edge. The right face asks for
        // x=.75, width=1, but its pixelWidth covers only the last quarter.
        private static int Extent(float start, float end, int origin, int pixels)
        {
            float span = Mathf.Clamp01(end) - Mathf.Clamp01(start);
            return Mathf.Max(origin + pixels, Mathf.RoundToInt(pixels / span));
        }

        internal void CompositeTile(Camera camera, Pass pass, Material material, GraphicsFormat format)
        {
            var requested = camera.rect;
            var tile = camera.pixelRect;
            int x = Mathf.RoundToInt(tile.x), y = Mathf.RoundToInt(tile.y);
            int width = Extent(requested.xMin, requested.xMax, x, camera.pixelWidth);
            int height = Extent(requested.yMin, requested.yMax, y, camera.pixelHeight);
            if (!m_Atlas || !m_Atlas.IsCreated() || m_Atlas.width != width ||
                m_Atlas.height != height || m_Atlas.graphicsFormat != format)
            {
                ReleaseAtlas();
                m_Atlas = new RenderTexture(width, height, 0, format)
                {
                    name = "VDGS True Lens atlas", filterMode = FilterMode.Point,
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (!m_Atlas.Create())
                    throw new InvalidOperationException("Could not allocate the True Lens composite texture");
            }

            // GaussianComposite reads absolute SV_Position. Stage this face at
            // its pixel offset, so the existing bundle works without UV changes.
            pass.Draw.CopyTexture(Props.GaussianSplatRT, 0, 0, 0, 0, camera.pixelWidth, camera.pixelHeight,
                m_Atlas, 0, 0, x, y);

            // With SetTargetBuffers, rebinding CameraTarget misses the shared
            // image on D3D12. A second buffer at the same event inherits the
            // correct target, but has to restore the viewport. Temporary RTs
            // cannot be carried between the two buffers.
            pass.Composite.SetGlobalTexture(Props.GaussianSplatRT, m_Atlas);
            pass.Composite.SetViewport(tile);
            pass.Composite.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 1);
        }

        private void ReleaseAtlas()
        {
            if (!m_Atlas)
                return;
            m_Atlas.Release();
            if (Application.isPlaying)
                UnityEngine.Object.Destroy(m_Atlas);
            else
                UnityEngine.Object.DestroyImmediate(m_Atlas);
            m_Atlas = null;
        }

        internal void Detach(Camera camera)
        {
            if (!m_Passes.TryGetValue(camera, out var pass))
                return;
            m_Passes.Remove(camera);
            pass.Dispose(camera);
            if (pass.Composite == null)
                return;
            foreach (var other in m_Passes.Values)
                if (other.Composite != null)
                    return;
            ReleaseAtlas();
        }

        internal void Clear()
        {
            foreach (var pair in m_Passes)
                pair.Value.Dispose(pair.Key);
            m_Passes.Clear();
            ReleaseAtlas();
        }
    }
}
