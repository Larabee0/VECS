using BepuUtilities.Collections;
using System;
using System.Numerics;
using VECS.ECS.Transforms;
using VECS.LowLevel;
using VECS.Threading;
using Vortice.Vulkan;

namespace VECS
{
    public class PBR : IRenderPass
    {
        public const VkFormat BRDFLUT_FORMAT = VkFormat.R8G8Unorm;
        public const VkFormat IRRADIANCE_FORMAT = VkFormat.R8G8B8A8Unorm;
        public const VkFormat PREFILTERED_CUBE_FORMAT = VkFormat.R8G8B8A8Unorm;
        public const VkImageUsageFlags BRDFLUT_USAGE_FLAGS = VkImageUsageFlags.Sampled | VkImageUsageFlags.ColorAttachment;
        public const VkImageUsageFlags IRRADIANCE_USAGE_FLAGS = VkImageUsageFlags.Storage |  VkImageUsageFlags.Sampled | VkImageUsageFlags.ColorAttachment | VkImageUsageFlags.TransferDst | VkImageUsageFlags.TransferSrc;
        public const VkImageUsageFlags PREFILTERED_CUBE_USAGE_FLAGS = VkImageUsageFlags.Sampled | VkImageUsageFlags.ColorAttachment | VkImageUsageFlags.TransferDst | VkImageUsageFlags.TransferSrc;
        public const int BRDFLUT_DIMENTIONS = 512;
        public const int IRRADIANCE_DIMENTIONS = 512;
        public const int PREFILTERED_CUBE_DIMENTIONS = 512;
        public bool Enabled { get; private set; } = true;

        private Texture2D BRDFLUT_Texture;
        private CubeMap Irradiance_CubeMap;
        private CubeMap Prefiltered_CubeMap;

        private GraphicsPipeline BRDFLUT_Generator;
        private GraphicsPipeline Irradiance_Generator;
        private GraphicsPipeline Prefiltered_Generator;

        public PBR(IRenderer _)
        {
            CreateAssets();

            Irradiance_Generator.Default().SetTexture("samplerEnv".GetShaderPropertyId(), Skybox.SkyboxTexture);
            Prefiltered_Generator.Default().SetTexture("samplerEnv".GetShaderPropertyId(), Skybox.SkyboxTexture);

            var irradianceProp = "samplerIrradiance".GetShaderPropertyId();
            var prefilteredProp = "prefilteredMap".GetShaderPropertyId();
            var brdflutProp = "samplerBRDFLUT".GetShaderPropertyId();
            ShaderProperties.IgnoreUnFoundShaderProperties.Add(irradianceProp);
            ShaderProperties.IgnoreUnFoundShaderProperties.Add(prefilteredProp);
            ShaderProperties.IgnoreUnFoundShaderProperties.Add(brdflutProp);
            EngineTextures.AddTexture(irradianceProp, Irradiance_CubeMap.AsSingleTexture());
            EngineTextures.AddTexture(prefilteredProp, Prefiltered_CubeMap.AsSingleTexture());
            EngineTextures.AddTexture(brdflutProp, BRDFLUT_Texture.AsSingleTexture());


            AssetDataBase<Material>.AllAssetsListForReading.ForEach(asset =>
            {
                asset.SetCubeMap(irradianceProp, Irradiance_CubeMap);
                asset.SetCubeMap(prefilteredProp, Prefiltered_CubeMap);
                asset.SetTexture(brdflutProp, BRDFLUT_Texture);
            });
            AssetDataBase<ComputeVariant>.AllAssetsListForReading.ForEach(asset =>
            {
                asset.SetTexture(irradianceProp, Irradiance_CubeMap);
                asset.SetTexture(prefilteredProp, Prefiltered_CubeMap);
                asset.SetTexture(brdflutProp, BRDFLUT_Texture);
            });
        }

        public void AddToRenderGraph()
        {
            RenderGraph.AddPass(new RenderPass(
                "PBRResourceGenerator", PassType.Render, PassCategory.GlobalMap, [], PBRResourcePass, DelayStart)
            );
        }

        private bool DelayStart(RendererFrameInfo frameInfo)
        {
            return Presenter.FrameCount > 10;
        }

        public void RecreateRenderTargets() { }
        public void PrePresent() { }

        public void SetEnabled(bool enabled)
        {
            if (enabled == Enabled) return;
            Enabled = enabled;
            if (Enabled)
            {
                RenderGraph.EnablePass("PBRResourceGenerator");
            }
            else
            {
                RenderGraph.DisablePass("PBRResourceGenerator");
            }
        }


        public void CreateAssets()
        {
            BRDFLUT_Texture = new(
                "BRDFLUT",
                BRDFLUT_DIMENTIONS,
                BRDFLUT_DIMENTIONS,
                BRDFLUT_FORMAT,
                BRDFLUT_USAGE_FLAGS,
                VkSamplerAddressMode.ClampToEdge,
                0,
                false,
                VkCompareOp.Never,
                VkBorderColor.FloatOpaqueWhite,
                false);

            //BRDFLUT_Texture.SetImageLayout(VkImageLayout.ShaderReadOnlyOptimal, VkPipelineStageFlags2.None, VkPipelineStageFlags2.FragmentShader);

            Irradiance_CubeMap = new(
                "Irradiance",
                IRRADIANCE_DIMENTIONS,
                IRRADIANCE_FORMAT,
                VkSamplerAddressMode.ClampToEdge,
                IRRADIANCE_USAGE_FLAGS,
                true);

            Prefiltered_CubeMap = new(
                "Prefiltered",
                PREFILTERED_CUBE_DIMENTIONS,
                PREFILTERED_CUBE_FORMAT,
                VkSamplerAddressMode.ClampToEdge,
                PREFILTERED_CUBE_USAGE_FLAGS,
                true);

            GraphicsPipelineConfigInfo brdflut_gen_config = GraphicsPipelineConfigInfo.DefaultPipelineConfigInfo([], []);
            brdflut_gen_config.rasterizationInfo.cullMode = VkCullModeFlags.None;
            brdflut_gen_config.rasterizationInfo.polygonMode = VkPolygonMode.Fill;
            brdflut_gen_config.rasterizationInfo.frontFace = VkFrontFace.CounterClockwise;
            brdflut_gen_config.depthStencilInfo.depthWriteEnable = false;
            brdflut_gen_config.depthStencilInfo.depthTestEnable = false;
            brdflut_gen_config.depthStencilInfo.depthCompareOp = VkCompareOp.LessOrEqual;
            brdflut_gen_config.colourFormats = [BRDFLUT_FORMAT];
            BRDFLUT_Generator = GraphicsPipeline.VertexFragmentPipeline("BRDFLUT_Generator", "fullscreen.vert", "genbrdflut.frag", brdflut_gen_config);


            GraphicsPipelineConfigInfo irradiance_gen_config = GraphicsPipelineConfigInfo.DefaultPipelineConfigInfo([], []);
            irradiance_gen_config.rasterizationInfo.cullMode = VkCullModeFlags.None;
            irradiance_gen_config.rasterizationInfo.polygonMode = VkPolygonMode.Fill;
            irradiance_gen_config.rasterizationInfo.frontFace = VkFrontFace.CounterClockwise;
            irradiance_gen_config.depthStencilInfo.depthWriteEnable = false;
            irradiance_gen_config.depthStencilInfo.depthTestEnable = false;
            irradiance_gen_config.depthStencilInfo.depthCompareOp = VkCompareOp.LessOrEqual;
            irradiance_gen_config.colourFormats = [IRRADIANCE_FORMAT];
            Irradiance_Generator = GraphicsPipeline.VertexFragmentPipeline("Irradiance_Generator", "filtercube.vert", "irradiancecube.frag", irradiance_gen_config);

            GraphicsPipelineConfigInfo prefiltered_cube_gen_config = GraphicsPipelineConfigInfo.DefaultPipelineConfigInfo([], []);
            prefiltered_cube_gen_config.rasterizationInfo.cullMode = VkCullModeFlags.None;
            prefiltered_cube_gen_config.rasterizationInfo.polygonMode = VkPolygonMode.Fill;
            prefiltered_cube_gen_config.rasterizationInfo.frontFace = VkFrontFace.CounterClockwise;
            prefiltered_cube_gen_config.depthStencilInfo.depthWriteEnable = false;
            prefiltered_cube_gen_config.depthStencilInfo.depthTestEnable = false;
            prefiltered_cube_gen_config.depthStencilInfo.depthCompareOp = VkCompareOp.LessOrEqual;
            prefiltered_cube_gen_config.colourFormats = [PREFILTERED_CUBE_FORMAT];
            Prefiltered_Generator = GraphicsPipeline.VertexFragmentPipeline("Prefiltered_Cube_Generator", "filtercube.vert", "prefilterenvmap.frag", prefiltered_cube_gen_config);
        }

        private void PBRResourcePass(RendererFrameInfo frameInfo, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker)
        {
            var commandBuffer = AuxiliaryCommandBufferManager.Record();
            frameInfo = new(frameInfo,commandBuffer);
            Generate_BRDFLUT(frameInfo);
            Generate_Irradiance(frameInfo);
            Generate_Prefiltered_CubeMap(frameInfo);
            AuxiliaryCommandBufferManager.Submit();
            RenderGraph.DisablePass("PBRResourceGenerator");
        }

        public unsafe void Generate_BRDFLUT(RendererFrameInfo frameInfo)
        {
            var commandBuffer = frameInfo.CommandBuffer;
            GraphicsDevice.BeginLabelCmd(commandBuffer,"Generate BRDFLUT");
            BRDFLUT_Texture.SetImageLayoutAuto(commandBuffer, VkImageLayout.ColorAttachmentOptimal);

            VkRenderingAttachmentInfo colourAttachments = new()
            {
                imageView = BRDFLUT_Texture._imageView,
                imageLayout = BRDFLUT_Texture._imageLayout,
                loadOp = VkAttachmentLoadOp.Clear,
                storeOp = VkAttachmentStoreOp.Store,
                clearValue = new(0, 0, 0, 1)
            };

            VkRenderingInfo renderingInfo = new()
            {
                renderArea = new(0, 0, (uint)BRDFLUT_Texture.Width, (uint)BRDFLUT_Texture.Height),
                layerCount = 1,
                colorAttachmentCount = 1,
                pColorAttachments = &colourAttachments,
                flags = VkRenderingFlags.ContentsInlineKHR | VkRenderingFlags.ContentsSecondaryCommandBuffers
            };
            VkViewport viewport = new(0, 0, BRDFLUT_DIMENTIONS, BRDFLUT_DIMENTIONS, 0.0f, 1.0f);
            VkRect2D scissor = new(0, 0, BRDFLUT_DIMENTIONS, BRDFLUT_DIMENTIONS);

            GraphicsDevice.DeviceAPI.vkCmdBeginRendering(commandBuffer, &renderingInfo);


            GraphicsDevice.DeviceAPI.vkCmdSetViewport(commandBuffer, 0, viewport);
            GraphicsDevice.DeviceAPI.vkCmdSetScissor(commandBuffer, 0, scissor);

            BRDFLUT_Generator.Default().Bind(commandBuffer);
            GraphicsDevice.DeviceAPI.vkCmdDraw(commandBuffer, 3, 1, 0, 0);

            GraphicsDevice.DeviceAPI.vkCmdEndRendering(commandBuffer);
            BRDFLUT_Texture.SetImageLayoutAuto(commandBuffer, VkImageLayout.ShaderReadOnlyOptimal);

            GraphicsDevice.EndLabelCmd(commandBuffer);
        }

        public unsafe void Generate_Irradiance(RendererFrameInfo frameInfo)
        {
            var commandBuffer = frameInfo.CommandBuffer;
            GraphicsDevice.BeginLabelCmd(commandBuffer, "Generate Irradiance");

            Irradiance_CubeMap.SetImageLayoutAuto(commandBuffer, VkImageLayout.ColorAttachmentOptimal);

            VkRenderingAttachmentInfo colourAttachments = new()
            {
                imageView = Irradiance_CubeMap._imageView,
                imageLayout = Irradiance_CubeMap._imageLayout,
                loadOp = VkAttachmentLoadOp.Clear,
                storeOp = VkAttachmentStoreOp.Store,
                clearValue = new(0.0f, 0.0f, 0.0f, 0.0f)
            };

            VkRenderingInfo renderingInfo = new()
            {
                renderArea = new(0, 0, (uint)Irradiance_CubeMap.Width, (uint)Irradiance_CubeMap.Height),
                layerCount = 1,
                colorAttachmentCount = 1,
                pColorAttachments = &colourAttachments,
                flags = VkRenderingFlags.ContentsInlineKHR | VkRenderingFlags.ContentsSecondaryCommandBuffers
            };


            Span<Matrix4x4> matrices = [
			    // POSITIVE_X
                Matrix4x4.CreateRotationY( TransformExtensions.Deg2Rad * 90.0f) * Matrix4x4.CreateRotationX(TransformExtensions.Deg2Rad * 180.0f),
			    // NEGATIVE_X
                Matrix4x4.CreateRotationY( TransformExtensions.Deg2Rad * -90.0f) * Matrix4x4.CreateRotationX(TransformExtensions.Deg2Rad * 180.0f),
			    // POSITIVE_Y
			    Matrix4x4.CreateRotationY(TransformExtensions.Deg2Rad * -90.0f),
			    // NEGATIVE_Y
                Matrix4x4.CreateRotationY(TransformExtensions.Deg2Rad * 90.0f),
			    // POSITIVE_Z
			    Matrix4x4.CreateRotationZ(TransformExtensions.Deg2Rad * 180.0f),
			    // NEGATIVE_Z
			    Matrix4x4.CreateRotationZ(TransformExtensions.Deg2Rad * 180.0f),
            ];

            VkViewport viewport = new(0, 0, IRRADIANCE_DIMENTIONS, IRRADIANCE_DIMENTIONS, 0.0f, 1.0f);
            VkRect2D scissor = new(0, 0, IRRADIANCE_DIMENTIONS, IRRADIANCE_DIMENTIONS);
            var perspective = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI * 0.5f, 1.0f, 0.1f, IRRADIANCE_DIMENTIONS);

            Irradiance_Generator.PushConstants.SetPushConstantFloat("floatA", 0, (2.0f * MathF.PI) / 180.0f);
            Irradiance_Generator.PushConstants.SetPushConstantFloat("floatB", 0, (0.5f * MathF.PI) / 64.0f);


            for (int i = 0; i < 6; i++)
            {
                colourAttachments.imageView = Irradiance_CubeMap.FaceImageViews[i];
                GraphicsDevice.DeviceAPI.vkCmdBeginRendering(commandBuffer, &renderingInfo);
                GraphicsDevice.DeviceAPI.vkCmdSetViewport(commandBuffer, 0, viewport);
                GraphicsDevice.DeviceAPI.vkCmdSetScissor(commandBuffer, 0, scissor);

                Irradiance_Generator.PushConstants.SetPushConstantMatrix4x4("mvp", 0, matrices[i] * perspective);
                Irradiance_Generator.BindAll(commandBuffer, 0);
                Skybox.Cube.SimpleBindAndDraw(commandBuffer);

                GraphicsDevice.DeviceAPI.vkCmdEndRendering(commandBuffer);
            }
            Irradiance_CubeMap.SetImageLayoutAuto(commandBuffer, VkImageLayout.ShaderReadOnlyOptimal);

            Irradiance_CubeMap.RegenerateMipMaps(commandBuffer);
            GraphicsDevice.EndLabelCmd(commandBuffer);
        }

        public unsafe void Generate_Prefiltered_CubeMap(RendererFrameInfo frameInfo)
        {
            var commandBuffer = frameInfo.CommandBuffer;
            GraphicsDevice.BeginLabelCmd(commandBuffer, "Generate PrefilteredSkybox");

            Prefiltered_CubeMap.SetImageLayoutAuto(commandBuffer, VkImageLayout.ColorAttachmentOptimal);

            VkRenderingAttachmentInfo colourAttachments = new()
            {
                imageView = Prefiltered_CubeMap._imageView,
                imageLayout = Prefiltered_CubeMap._imageLayout,
                loadOp = VkAttachmentLoadOp.Clear,
                storeOp = VkAttachmentStoreOp.Store,
                clearValue = new(0.0f, 0.0f, 0.0f, 0.0f)
            };

            VkRenderingInfo renderingInfo = new()
            {
                renderArea = new(0, 0, (uint)Prefiltered_CubeMap.Width, (uint)Prefiltered_CubeMap.Height),
                layerCount = 1,
                colorAttachmentCount = 1,
                pColorAttachments = &colourAttachments,
                flags = VkRenderingFlags.ContentsInlineKHR | VkRenderingFlags.ContentsSecondaryCommandBuffers
            };


            Span<Matrix4x4> matrices = [
			    // POSITIVE_X
                Matrix4x4.CreateRotationY( TransformExtensions.Deg2Rad * 90.0f)* Matrix4x4.CreateRotationX(TransformExtensions.Deg2Rad * 180.0f),
			    // NEGATIVE_X
                Matrix4x4.CreateRotationY( TransformExtensions.Deg2Rad * -90.0f)* Matrix4x4.CreateRotationX(TransformExtensions.Deg2Rad * 180.0f),
			    // POSITIVE_Y
			    Matrix4x4.CreateRotationY(TransformExtensions.Deg2Rad * -90.0f),
			    // NEGATIVE_Y
                Matrix4x4.CreateRotationY(TransformExtensions.Deg2Rad * 90.0f),
			    // POSITIVE_Z
			    Matrix4x4.CreateRotationZ(TransformExtensions.Deg2Rad * 180.0f),
			    // NEGATIVE_Z
			    Matrix4x4.CreateRotationZ(TransformExtensions.Deg2Rad * 180.0f),
            ];

            VkViewport viewport = new(0, 0, PREFILTERED_CUBE_DIMENTIONS, PREFILTERED_CUBE_DIMENTIONS, 0.0f, 1.0f);
            VkRect2D scissor = new(0, 0, PREFILTERED_CUBE_DIMENTIONS, PREFILTERED_CUBE_DIMENTIONS);
            var perspective = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI * 0.5f, 1.0f, 0.1f, PREFILTERED_CUBE_DIMENTIONS);

            Prefiltered_Generator.PushConstants.SetPushConstantFloat("floatA", 0, (2.0f * MathF.PI) / 180.0f);
            Prefiltered_Generator.PushConstants.SetPushConstantUInt("numSamples", 0, 32);


            for (int i = 0; i < 6; i++)
            {
                colourAttachments.imageView = Prefiltered_CubeMap.FaceImageViews[i];
                GraphicsDevice.DeviceAPI.vkCmdBeginRendering(commandBuffer, &renderingInfo);
                GraphicsDevice.DeviceAPI.vkCmdSetViewport(commandBuffer, 0, viewport);
                GraphicsDevice.DeviceAPI.vkCmdSetScissor(commandBuffer, 0, scissor);
                
                Prefiltered_Generator.PushConstants.SetPushConstantMatrix4x4("mvp", 0, matrices[i] * perspective);
                Prefiltered_Generator.BindAll(commandBuffer, 0);
                Skybox.Cube.SimpleBindAndDraw(commandBuffer);

                GraphicsDevice.DeviceAPI.vkCmdEndRendering(commandBuffer);
            }
            Prefiltered_CubeMap.SetImageLayoutAuto(commandBuffer, VkImageLayout.ShaderReadOnlyOptimal);

            Prefiltered_CubeMap.RegenerateMipMaps(commandBuffer);
            GraphicsDevice.EndLabelCmd(commandBuffer);
        }
    }
}
