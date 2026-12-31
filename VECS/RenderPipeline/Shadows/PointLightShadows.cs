//#define ParallelPL
using BepuUtilities.Collections;
using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using VECS.LowLevel;
using VECS.Threading;
using Vortice.Vulkan;

namespace VECS
{
    public class PointLightShadows : LightShadowBase
    {
        public const uint MAX_POINT_LIGHT_SHADOW_CASTERS = 10;
        private const int POINT_SHADOWS_PUSH_CONSTANT_INDEX = 2;        

        private static readonly int matsPropertyId = ShaderProperties.PLShadowMatsId;

        public PointLightShadows() : base((int)MAX_POINT_LIGHT_SHADOW_CASTERS)
        {
            for (int i = 0; i < MAX_POINT_LIGHT_SHADOW_CASTERS; i++)
            {
                _shadowDepthTextures.SetTexture(CreateShadowMap(i, 1), i);
            }

            EngineTextures.AddOrUpdateTexture(ShaderProperties.PLShadowImageId, _shadowDepthTextures);
            AssignShadowTextures(ShaderProperties.PLShadowImageId);

            _depthOnly.PushConstants.SetPushConstantInt(Buffer_Select_PushConstantId, POINT_SHADOWS_PUSH_CONSTANT_INDEX, 2);
            _depthOnlyAlphaClipping.PushConstants.SetPushConstantInt(Buffer_Select_PushConstantId, POINT_SHADOWS_PUSH_CONSTANT_INDEX, 2);

            if (GraphicsDevice.MeshShading)
            {
                _meshDepthOnly.PushConstants.SetPushConstantInt(Buffer_Select_PushConstantId, POINT_SHADOWS_PUSH_CONSTANT_INDEX, 1);
                _meshDepthOnlyAlphaClipping.PushConstants.SetPushConstantInt(Buffer_Select_PushConstantId, POINT_SHADOWS_PUSH_CONSTANT_INDEX, 1);
            }

            RenderGraph.AddResource("PointLightShadowAttachments", new(_shadowDepthTextures, RenderTargetType.Depth, new(1, 0), -1));

            RenderGraph.AddPass(new("PointLightShadows", PassType.Render, PassCategory.GlobalMap, [new RenderPassAttachmentUsageInfo("PointLightShadowAttachments", VkImageLayout.DepthAttachmentOptimal, VkImageLayout.ShaderReadOnlyOptimal)], PointLightPass, PLUpdate));

            //new TetrahedronPointShadows();
        }

        private bool PLUpdate(RendererFrameInfo frameInfo)
        {
            if (ReassignTextures)
            {
                AssignShadowTextures(ShaderProperties.PLShadowImageId);
            }

            PreShadowPass(frameInfo);

            return ClearShadow.Count > 0 || UpdateShadow.Count > 0;
        }

        public static void GeTextureMatrices(Vector4 coord, float size, Span<Matrix4x4> textures)
        {
            // size = y size
            // CubeMap face size = 0.5 * size
            // texture region size = x= 1.5 * size y = x
            // coord = centre

            // .--------x
            // |+x +y +z
            // |-x -y -z
            // y

            // m11 = face width
            // m22 = face height
            // m14 = pos x
            // m24 = pos y

            // +x
            textures[0] = Matrix4x4.Transpose(new Matrix4x4()
            {
                M11 = size * 0.5f,
                M22 = size * 0.5f,
                M33 = 1,
                M44 = 1,
                M14 = coord.X - size * 0.5f,
                M24 = coord.Y - size * 0.5f,
            });
            // -x
            textures[1] = Matrix4x4.Transpose(new()
            {
                M11 = size * 0.5f,
                M22 = size * 0.5f,
                M33 = 1,
                M44 = 1,
                M14 = coord.X - size * 0.5f,
                M24 = coord.Y + size * 0.5f,
            });
            // +y
            textures[2] = Matrix4x4.Transpose(new()
            {
                M11 = size * 0.5f,
                M22 = size * 0.5f,
                M33 = 1,
                M44 = 1,
                M14 = coord.X,
                M24 = coord.Y - size * 0.5f,
            });
            // -y
            textures[3] = Matrix4x4.Transpose(new()
            {
                M11 = size * 0.5f,
                M22 = size * 0.5f,
                M33 = 1,
                M44 = 1,
                M14 = coord.X,
                M24 = coord.Y + size * 0.5f,
            });
            // +z
            textures[4] = Matrix4x4.Transpose(new()
            {
                M11 = size * 0.5f,
                M22 = size * 0.5f,
                M33 = 1,
                M44 = 1,
                M14 = coord.X + size * 0.5f,
                M24 = coord.Y - size * 0.5f,
            });
            // -z
            textures[5] = Matrix4x4.Transpose(new()
            {
                M11 = size * 0.5f,
                M22 = size * 0.5f,
                M33 = 1,
                M44 = 1,
                M14 = coord.X + size * 0.5f,
                M24 = coord.Y + size * 0.5f,
            });
        }

        public static Vector3 GetClippingPlane(Vector3 right, Vector3 left)
        {
            return Vector3.Normalize(Vector3.Cross(left, right));
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]

        private void PointLightPass(RendererFrameInfo frameInfo, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker)
        {
            var hostBuffer = (SwapChainBuffer<PointLightUniform>)EngineBuffers.TryGetBuffer(ShaderProperties.PointLightsBufferId);
            GPUBufferExtensions.WriteFromHostDelayed(hostBuffer, Presenter.FrameIndex);

            while (ClearShadow.TryDequeue(out var shadowIndex))
            {
                ClearImage(frameInfo, shadowIndex, barrierTracker);
            }

            Span<PointLightPassInfo> shadowPasses = stackalloc PointLightPassInfo[UpdateShadow.Count];
            int i = 0;
            while (UpdateShadow.TryDequeue(out var shadowIndex))
            {
                var uniform = hostBuffer.HostBuffer[shadowIndex];
                shadowPasses[i++] = new(shadowIndex, uniform);
                FillViewMatrix(EngineBuffers.TryGetBuffer(matsPropertyId), shadowIndex, uniform);
            }

            if(shadowPasses.Length > 0)
            {
                GraphicsDevice.BeginLabelCmd(frameInfo.CommandBuffer, "Render Point Light Shadows");
                unsafe
                {
                    fixed (PointLightPassInfo* pShadowPasses = shadowPasses)
                    {
                        PointLightShadowPass(frameInfo, shadowPasses.Length, pShadowPasses);
                    }
                }
                GraphicsDevice.EndLabelCmd(frameInfo.CommandBuffer);
            }
        }

        private static Texture2DArray CreateShadowMap(int index, int size)
        {
            Texture2DArray depthImage = new($"PointShadowDepthImage_{index}",
                size,
                size,
                6,
                SHADOW_FORMAT,
                VkSamplerAddressMode.ClampToEdge,
                VkImageUsageFlags.DepthStencilAttachment | VkImageUsageFlags.TransferSrc | VkImageUsageFlags.TransferDst | VkImageUsageFlags.Sampled,
                false
            );
            depthImage.SetImageLayout(VkImageLayout.ShaderReadOnlyOptimal, VkPipelineStageFlags2.None);
            return depthImage;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override bool SetShadowTexture(int i, int resolution)
        {
            var textureArray = (Texture2DArray)_shadowDepthTextures.GetTexture(i);
            if (textureArray.Width != resolution)
            {
                textureArray.Reinitialise(resolution);
                textureArray.SetImageLayout(VkImageLayout.ShaderReadOnlyOptimal, VkPipelineStageFlags2.None);
                return true;
            }
            return false;
        }


        private static void FillViewMatrix(SwapChainBuffer mats, int index, PointLightUniform pl)
        {
            var offset = index * 6;

            mats.UnsafeSet(offset + 0, pl.PositiveX);
            mats.UnsafeSet(offset + 1, pl.NegativeX);
            mats.UnsafeSet(offset + 2, pl.PositiveY);
            mats.UnsafeSet(offset + 3, pl.NegativeY);
            mats.UnsafeSet(offset + 4, pl.PositiveZ);
            mats.UnsafeSet(offset + 5, pl.NegativeZ);
        }

        public override void PreShadowPass(in RendererFrameInfo frameInfo)
        {
            if (frameInfo.LightingInfo.NumPointLightShadows > 0)
            {
                var mats = EngineBuffers.TryGetBuffer(matsPropertyId);
                mats.SetBuffersDirty(true);
                GPUBufferExtensions.WriteFromHostDelayed(mats, Presenter.FrameIndex);
            }
        }

        public static Matrix4x4 GetViewMatrix(int faceId, Vector3 position)
        {
            return faceId switch
            {
                0 => Matrix4x4.CreateLookAt(position, position + new Vector3(1.0f, 0.0f, 0.0f), new Vector3(0.0f, -1.0f, 0.0f)),  // +x
                1 => Matrix4x4.CreateLookAt(position, position + new Vector3(-1.0f, 0.0f, 0.0f), new Vector3(0.0f, -1.0f, 0.0f)), // -x

                2 => Matrix4x4.CreateLookAt(position, position + new Vector3(0.0f, 1.0f, 0.0f), new Vector3(0.0f, 0.0f, 1.0f)),   // +y
                3 => Matrix4x4.CreateLookAt(position, position + new Vector3(0.0f, -1.0f, 0.0f), new Vector3(0.0f, 0.0f, -1.0f)), // -y

                4 => Matrix4x4.CreateLookAt(position, position + new Vector3(0.0f, 0.0f, 1.0f), new Vector3(0.0f, -1.0f, 0.0f)),  // +z
                5 => Matrix4x4.CreateLookAt(position, position + new Vector3(0.0f, 0.0f, -1.0f), new Vector3(0.0f, -1.0f, 0.0f)), // -z
                _ => Matrix4x4.Identity,
            };
        }

        private unsafe void PointLightShadowPass(in RendererFrameInfo frameInfo, int passCount, PointLightPassInfo* pointLightPasses)
        {

            if (GraphicsDevice.MeshShading)
            {
#if ParallelPL
                VkCommandBuffer* secondaries = stackalloc VkCommandBuffer[passCount];

                Application.ParallelForWaitNow(passCount, (i) =>
                {
                    VkCommandBuffer secondary = GraphicsDevice.GetSecondaryCommandBuffer();

                    GraphicsDevice.BeginSecondaryCommandBuffer(secondary);
                    MeshShadingPass(secondary, pointLightPasses[i]);
                    GraphicsDevice.DeviceAPI.vkEndCommandBuffer(secondary);
                    secondaries[i] = secondary;
                });

                GraphicsDevice.DeviceAPI.vkCmdExecuteCommands(frameInfo.CommandBuffer, (uint)passCount, secondaries);
#else
                
                for (int i = 0; i < passCount; i++)
                {
                    MeshShadingPass(frameInfo.CommandBuffer, pointLightPasses[i]);
                }
#endif

                if (DrawBlob.HasDrawItems(Depth_Only_Queue_Name, DrawMode.Vertex))
                {
                    GraphicsDevice.BeginLabelCmd(frameInfo.CommandBuffer, "Vertex Passes");
                    VertexPass(frameInfo, passCount, pointLightPasses, VkAttachmentLoadOp.Load);
                    GraphicsDevice.EndLabelCmd(frameInfo.CommandBuffer);
                }
            }
            else
            {
                VertexPass(frameInfo, passCount, pointLightPasses, VkAttachmentLoadOp.Clear);
            }

        }

        private unsafe void VertexPass(in RendererFrameInfo frameInfo, int passCount, PointLightPassInfo* pointLightPasses, VkAttachmentLoadOp loadOp)
        {
#if ParallelPL
            VkCommandBuffer* secondaries = stackalloc VkCommandBuffer[passCount * 6];

            Application.ParallelForWaitNow(passCount * 6, (i) =>
            {
                VkCommandBuffer secondary = GraphicsDevice.GetSecondaryCommandBuffer();

                GraphicsDevice.BeginSecondaryCommandBuffer(secondary);
                RenderShadows(secondary, pointLightPasses[i / 6], i % 6, loadOp);
                GraphicsDevice.DeviceAPI.vkEndCommandBuffer(secondary);
                secondaries[i] = secondary;
            });

            GraphicsDevice.DeviceAPI.vkCmdExecuteCommands(frameInfo.CommandBuffer, (uint)passCount * 6, secondaries);
#else
            for (int i = 0; i < passCount * 6; i++)
            {
                RenderShadows(frameInfo.CommandBuffer, pointLightPasses[i / 6], i % 6);
            }
#endif
        }

        private unsafe void MeshShadingPass(VkCommandBuffer commandBuffer, PointLightPassInfo pointLightPass)
        {
            GraphicsDevice.BeginLabelCmd(commandBuffer, $"Point light: {pointLightPass.Index}");
            Texture2DArray arrayTex = (Texture2DArray)_shadowDepthTextures.GetTexture(pointLightPass.Index);

            Span<Matrix4x4> viewMatrices = stackalloc Matrix4x4[6];

            for (int i = 0; i < 6; i++)
            {
                viewMatrices[i] = GetViewMatrix(i, pointLightPass.PointLightInfo.Position.AsVector3());
            }

            CullData depthBufferCullInfo = new(SHADOW_INCLUDE_MASK, SHADOW_EXCLUDE_MASK, SHADOW_CULL_MODE, Vector4.One, POINT_SHADOWS_PUSH_CONSTANT_INDEX,  (ushort)(pointLightPass.Index * 6), pointLightPass.CubeProjection, viewMatrices);

            bool draw = CullShadow(commandBuffer, depthBufferCullInfo, DrawMode.Mesh);

            GraphicsDevice.BeginLabelCmd(commandBuffer, "Depth Pass Mesh Shader");
            VkRenderingAttachmentInfo depth = GetAttachmentInfo(arrayTex._imageView, VkAttachmentLoadOp.Clear);
            VkRenderingInfo renderingInfo = GetRenderingInfo(depth, 1, 6, (uint)arrayTex.Width);
            GraphicsDevice.DeviceAPI.vkCmdBeginRendering(commandBuffer, &renderingInfo);
            SetViewPort(commandBuffer, (uint)arrayTex.Width);

            Span<DepthOnlyPushConstants> pushBuffer = stackalloc DepthOnlyPushConstants[1];
            DrawDepthOnly(commandBuffer, pushBuffer, VkCullModeFlags.Front, draw ? DrawMode.Mesh : DrawMode.None);

            GraphicsDevice.DeviceAPI.vkCmdEndRendering(commandBuffer);
            GraphicsDevice.EndLabelCmd(commandBuffer);
            GraphicsDevice.EndLabelCmd(commandBuffer);
        }

        private void RenderShadows(VkCommandBuffer commandBuffer, PointLightPassInfo pointLightPass, int i, VkAttachmentLoadOp loadOp = VkAttachmentLoadOp.Clear)
        {
            GraphicsDevice.BeginLabelCmd(commandBuffer, $"Point light: {pointLightPass.Index} Face: {i}");
            Texture2DArray arrayTex = (Texture2DArray)_shadowDepthTextures.GetTexture(pointLightPass.Index);
            Span<DepthOnlyPushConstants> pushBuffer = [new() { BufferSelect = POINT_SHADOWS_PUSH_CONSTANT_INDEX, MatrixStartIndex = (pointLightPass.Index * 6) + i }] ;
            CullData depthBufferCullInfo = new(SHADOW_INCLUDE_MASK, SHADOW_EXCLUDE_MASK, SHADOW_CULL_MODE, Vector4.One, 0.1f, pointLightPass.CubeProjection, GetViewMatrix(i, pointLightPass.PointLightInfo.Position.AsVector3()))
            {
                ProjectionSelect = POINT_SHADOWS_PUSH_CONSTANT_INDEX,
                ProjectionOffset = (ushort)((pointLightPass.Index * 6) + i),
                LayerCount = 1
            };

            bool draw = CullShadow(commandBuffer, depthBufferCullInfo,DrawMode.Vertex);

            GraphicsDevice.BeginLabelCmd(commandBuffer, "Depth Pass");
            BeginShadowPass(commandBuffer, arrayTex.AdditionalImageViews[i], (uint)arrayTex.Width, loadOp);

            DrawDepthOnly(commandBuffer, pushBuffer, VkCullModeFlags.Front, draw ? DrawMode.Vertex : DrawMode.None);

            GraphicsDevice.DeviceAPI.vkCmdEndRendering(commandBuffer);
            GraphicsDevice.EndLabelCmd(commandBuffer);
            GraphicsDevice.EndLabelCmd(commandBuffer);
        }

        private struct PointLightPassInfo
        {
            public int Index;
            public PointLightUniform PointLightInfo;
            public Matrix4x4 CubeProjection;

            public PointLightPassInfo(int index, PointLightUniform pointLight)
            {
                Index = index;
                PointLightInfo = pointLight;
                CubeProjection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI * 0.5f, 1.0f, 0.1f, pointLight.FarPlane);
            }
        }
    }
}