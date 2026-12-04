//#define ParallelSL
using BepuUtilities.Collections;
using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using VECS.LowLevel;
using VECS.Threading;
using Vortice.Vulkan;

namespace VECS
{
    public class SpotLightShadows : LightShadowBase
    {
        public const uint MAX_SPOT_LIGHT_SHADOW_CASTERS = 10;
        private const int SPOT_SHADOWS_PUSH_CONSTANT_INDEX = 3;

        private static readonly int matsPropertyId = ShaderProperties.SLShadowMatsId;

        public SpotLightShadows() : base((int)MAX_SPOT_LIGHT_SHADOW_CASTERS)
        {

            for (int i = 0; i < MAX_SPOT_LIGHT_SHADOW_CASTERS; i++)
            {
                _shadowDepthTextures.SetTexture(CreateShadowMap(i, 1), i);
            }

            EngineTextures.AddOrUpdateTexture(ShaderProperties.SLShadowImageId, _shadowDepthTextures);
            AssignShadowTextures(ShaderProperties.SLShadowImageId);

            _depthOnly.PushConstants.SetPushConstantInt(Buffer_Select_PushConstantId, SPOT_SHADOWS_PUSH_CONSTANT_INDEX, 3);
            _depthOnlyAlphaClipping.PushConstants.SetPushConstantInt(Buffer_Select_PushConstantId, SPOT_SHADOWS_PUSH_CONSTANT_INDEX, 3);

            if (GraphicsDevice.MeshShading)
            {
                _meshDepthOnly.PushConstants.SetPushConstantInt(Buffer_Select_PushConstantId, SPOT_SHADOWS_PUSH_CONSTANT_INDEX, 1);
                _meshDepthOnlyAlphaClipping.PushConstants.SetPushConstantInt(Buffer_Select_PushConstantId, SPOT_SHADOWS_PUSH_CONSTANT_INDEX, 1);
            }

            RenderGraph.AddResource("SpotLightShadowAttachments", new(_shadowDepthTextures, RenderTargetType.Depth, new(1, 0), -1));
            RenderGraph.AddPass(new("SpotLightShadows", PassType.Render, PassCategory.GlobalMap, [new RenderPassAttachmentUsageInfo("SpotLightShadowAttachments", VkImageLayout.DepthAttachmentOptimal, VkImageLayout.ShaderReadOnlyOptimal)], SpotLightPass, SLUpdate));
        }

        private bool SLUpdate(RendererFrameInfo frameInfo)
        {
            if (ReassignTextures)
            {
                AssignShadowTextures(ShaderProperties.SLShadowImageId);
            }
            PreShadowPass(frameInfo);
            return ClearShadow.Count > 0 || UpdateShadow.Count > 0;
        }

        private unsafe void SpotLightPass(RendererFrameInfo frameInfo, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker)
        {
            var hostBuffer = (SwapChainBuffer<SpotLightUniform>)EngineBuffers.TryGetBuffer(ShaderProperties.SpotLightsBufferId);
            GPUBufferExtensions.WriteFromHostDelayed(hostBuffer, Presenter.FrameIndex);

            while (ClearShadow.TryDequeue(out var shadowIndex))
            {
                ClearImage(frameInfo, shadowIndex, barrierTracker);
            }
            int shadowPassCount = UpdateShadow.Count;
            SpotLightPassInfo* shadowPasses = stackalloc SpotLightPassInfo[UpdateShadow.Count];
            int i = 0;
            while (UpdateShadow.TryDequeue(out var shadowIndex))
            {
                shadowPasses[i++] = new(shadowIndex, hostBuffer.HostBuffer[shadowIndex]);
            }

            if (shadowPassCount > 0)
            {
                GraphicsDevice.BeginLabelCmd(frameInfo.CommandBuffer, $"Render Spotlight Shadows");
#if ParallelSL
                VkCommandBuffer* secondaries = stackalloc VkCommandBuffer[shadowPassCount];
                Application.ParallelForWaitNow(shadowPassCount, (i) =>
                {
                    VkCommandBuffer secondary = GraphicsDevice.GetSecondaryCommandBuffer();

                    GraphicsDevice.BeginSecondaryCommandBuffer(secondary);
                    SpotLightShadowPass(secondary, shadowPasses[i]);
                    GraphicsDevice.DeviceAPI.vkEndCommandBuffer(secondary);
                    secondaries[i] = secondary;
                });
                GraphicsDevice.DeviceAPI.vkCmdExecuteCommands(frameInfo.CommandBuffer, (uint)shadowPassCount, secondaries);
#else
                for (int j = 0; j < shadowPassCount; j++)
                {
                    SpotLightShadowPass(frameInfo.CommandBuffer, shadowPasses[i]);
                }
#endif
                GraphicsDevice.EndLabelCmd(frameInfo.CommandBuffer);
            }
        }

        private struct SpotLightPassInfo
        {
            public int Index;
            public SpotLightUniform SpotLightInfo;

            public SpotLightPassInfo(int index, SpotLightUniform spotLight)
            {
                Index = index;
                SpotLightInfo = spotLight;
            }
        }
        private static Texture2D CreateShadowMap(int index, int size)
        {
            Texture2D depthImage = new(
                $"SpotShadowDepthImage_{index}",
                size,
                size,
                SHADOW_FORMAT,
                VkImageUsageFlags.DepthStencilAttachment | VkImageUsageFlags.TransferSrc | VkImageUsageFlags.TransferDst | VkImageUsageFlags.Sampled,
                VkSamplerAddressMode.ClampToBorder,
                false
            );

            depthImage.SetImageLayout(VkImageLayout.DepthAttachmentOptimal, VkPipelineStageFlags2.None, VkPipelineStageFlags2.EarlyFragmentTests);

            return depthImage;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override bool SetShadowTexture(int i, int resolution)
        {
            var texture = (Texture2D)_shadowDepthTextures.GetTexture(i);
            if (texture.Width != resolution)
            {
                texture.Reinitialise(resolution,resolution);
                return true;
            }
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Matrix4x4 GetSpaceMatrix(SpotLightUniform spotLight, out float nearPlane, out Matrix4x4 lightView, out Matrix4x4 lightProj)
        {
            const float near_plane = 0.01f;
            float far_plane = spotLight.FarPlane;

            var lightDir = spotLight.Direction.AsVector3();
            var lightPos = spotLight.Position.AsVector3();
            var shadowFocus = lightPos + (lightDir * far_plane);

            lightProj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.Acos(spotLight.Direction.W)*2, 1, near_plane, far_plane);

            if (lightDir == new Vector3(0, 0, 1))   
            {
                lightView = Matrix4x4.CreateLookAt(lightPos, shadowFocus, new(0, 1, 0));
            }
            else
            {
                lightView = Matrix4x4.CreateLookAt(lightPos, shadowFocus, new(0, 0, 1));
            }

            nearPlane = near_plane;
            return lightView * lightProj;
        }

        public override void PreShadowPass(in RendererFrameInfo frameInfo)
        {
            if (frameInfo.LightingInfo.NumSpotLightShadows > 0)
            {
                var mats = EngineBuffers.TryGetBuffer(matsPropertyId);
                mats.SetBuffersDirty(true);
                GPUBufferExtensions.WriteFromHostDelayed(mats, Presenter.FrameIndex);
            }
        }

        private void SpotLightShadowPass(in VkCommandBuffer commandBuffer, SpotLightPassInfo passInfo)
        {
            GraphicsDevice.BeginLabelCmd(commandBuffer, $"Spot light: {passInfo.Index}");
            Texture2D texture = (Texture2D)_shadowDepthTextures.GetTexture(passInfo.Index);

            var mats = EngineBuffers.TryGetBuffer(matsPropertyId);

            mats.UnsafeSet(passInfo.Index, GetSpaceMatrix(passInfo.SpotLightInfo, out var _, out var _, out var _));

            GetSpaceMatrix(passInfo.SpotLightInfo, out var near, out var view, out var proj);
            CullData depthBufferCullInfo = new(SHADOW_INCLUDE_MASK, SHADOW_EXCLUDE_MASK, SHADOW_CULL_MODE, Vector4.One, near, proj, view)
            {
                ProjectionSelect = SPOT_SHADOWS_PUSH_CONSTANT_INDEX,
                ProjectionOffset = (ushort)passInfo.Index,
                LayerCount = 1
            };

            CullShadow(commandBuffer, depthBufferCullInfo);
            GraphicsDevice.BeginLabelCmd(commandBuffer, "Depth Pass");
            BeginShadowPass(commandBuffer, texture._imageView, (uint)texture.Width);

            DrawDepthOnly(commandBuffer, SPOT_SHADOWS_PUSH_CONSTANT_INDEX, VkCullModeFlags.Front);

            GraphicsDevice.DeviceAPI.vkCmdEndRendering(commandBuffer);
            GraphicsDevice.EndLabelCmd(commandBuffer);
            GraphicsDevice.EndLabelCmd(commandBuffer);
        }
    }
}
