using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace VDGS
{
    /// <summary>
    /// Puts the splat commands into a URP camera, after the skybox and before the game's
    /// transparent objects.
    ///
    /// Nothing is added to the game's renderer asset: the pass is enqueued per camera, per
    /// frame. True Lens needs no special case, because each of its faces is an ordinary
    /// camera with a render texture of its own.
    /// </summary>
    internal sealed class SplatPass : ScriptableRenderPass
    {
        private readonly Action<CommandBuffer, Camera, RenderTargetIdentifier, int, int> m_Record;

        private class PassData
        {
            internal Action<CommandBuffer, Camera, RenderTargetIdentifier, int, int> Record;
            internal Camera Camera;
            internal TextureHandle Color;
            internal TextureHandle Depth;
            internal int Width, Height;
        }

        internal SplatPass(Action<CommandBuffer, Camera, RenderTargetIdentifier, int, int> record)
        {
            m_Record = record;
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            // The splat shader tests against the scene's depth, and the composite must not
            // land in a flipped back buffer.
            ConfigureInput(ScriptableRenderPassInput.Depth);
            requiresIntermediateTexture = true;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var camera = frame.Get<UniversalCameraData>();
            var resources = frame.Get<UniversalResourceData>();
            using (var builder = graph.AddUnsafePass<PassData>("VDGS Splats", out var data))
            {
                data.Record = m_Record;
                data.Camera = camera.camera;
                data.Color = resources.activeColorTexture;
                data.Depth = resources.cameraDepthTexture;
                data.Width = camera.cameraTargetDescriptor.width;
                data.Height = camera.cameraTargetDescriptor.height;
                builder.UseTexture(data.Color, AccessFlags.ReadWrite);
                if (data.Depth.IsValid())
                    builder.UseTexture(data.Depth);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    if (d.Depth.IsValid())
                        cmd.SetGlobalTexture(Props.CameraDepthTexture, d.Depth);
                    d.Record(cmd, d.Camera, (RTHandle)d.Color, d.Width, d.Height);
                });
            }
        }
    }
}
