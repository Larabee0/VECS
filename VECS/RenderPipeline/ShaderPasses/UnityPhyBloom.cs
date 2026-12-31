using BepuUtilities.Collections;
using System;
using System.Numerics;
using VECS.LowLevel;
using VECS.Threading;
using Vortice.Vulkan;

namespace VECS
{
    public sealed class UnityPhyBloom : IRenderPass
    {
        private readonly static int SrcTextureId = "srcTexture".GetShaderPropertyId();
        private readonly static int DstTextureId = "dstTexture".GetShaderPropertyId();

        private readonly static int SrcLowTextureId = "srcLowTexture".GetShaderPropertyId();
        private readonly static int SrcHighTextureId = "srcHighTexture".GetShaderPropertyId();

        private readonly static int SrcBloomTextureId = "srcBloomTexture".GetShaderPropertyId();
        private readonly static int SrcMainTextureId = "srcMainTexture".GetShaderPropertyId();


        private readonly static int SrcResolutionId = "srcResolution".GetShaderPropertyId();
        private readonly static int OutputImageSizeId = "outputImageSize".GetShaderPropertyId();
        private readonly static int BloomThresholdId = "bloomThreshold".GetShaderPropertyId();
        private readonly static int BloomTintId = "bloomTint".GetShaderPropertyId();
        private readonly static int BloomStrengthId = "bloomStrength".GetShaderPropertyId();

        private readonly static int LowSizeId = "lowSize".GetShaderPropertyId();
        private readonly static int HighSizeId = "highSize".GetShaderPropertyId();
        private readonly static int ScatterId = "scatter".GetShaderPropertyId();

        private static readonly Vector4 BloomThreshold = new(0.0f, -1.0e-5f, 0.00002f, 25000.0f);
        private static readonly Vector4 BloomTint = new(1, 1, 1, 1);
        private static readonly float BloomStrength = 0.17177f;
        private static readonly float BloomScatter = 0.7f;

        private readonly ComputeVariant _bloomPrefilter;
        private readonly ComputeVariant _bloomBlur;
        private readonly ComputePipeline _bloomDownSampleBlur;
        private readonly ComputePipeline _bloomUpSample;
        private readonly ComputeVariant _bloomUberPost;

        private Texture2D[] _bloomMipDown;
        private Texture2D[] _bloomMipUp;
        private readonly Texture2D _bloomFinalMipUp;

        private readonly Texture2D _bloomIntermediate;

        private readonly IRenderer _activeRenderer;
        public bool Enabled { get; private set; } = true;
        private RenderTarget PostProcessingAttachment;

        public UnityPhyBloom(IRenderer renderer)
        {
            _activeRenderer = renderer;

            _bloomUberPost = ComputePipeline.GetOrCreate("UberPost.comp").Default();
            _bloomPrefilter = ComputePipeline.GetOrCreate("BloomPrefilter.comp").Default();
            _bloomBlur = ComputePipeline.GetOrCreate("BloomBlur.comp").Default();

            _bloomDownSampleBlur = ComputePipeline.GetOrCreate("BloomBlurDownSample.comp");
            _bloomUpSample = ComputePipeline.GetOrCreate("BloomUpSample.comp");

            var colourFormat = _activeRenderer.PostProcessingColourFormat;

            _bloomFinalMipUp = new("BloomFinalMipUp", 8, 8, colourFormat, VkImageUsageFlags.Storage | VkImageUsageFlags.Sampled | VkImageUsageFlags.TransferDst, VkSamplerAddressMode.ClampToEdge, 0, false, VkCompareOp.Never, VkSamplerMipmapMode.Nearest, VkBorderColor.FloatOpaqueBlack, VkFilter.Linear, false);
            
            _bloomIntermediate = new("BloomIntermediate", 8, 8, colourFormat, VkImageUsageFlags.Storage | VkImageUsageFlags.Sampled | VkImageUsageFlags.TransferDst, VkSamplerAddressMode.ClampToEdge, 0, false, VkCompareOp.Never, VkSamplerMipmapMode.Nearest, VkBorderColor.FloatOpaqueBlack, VkFilter.Linear, false);
            RenderGraph.AddResource("BloomIntermediate", new(new SingleTexture(_bloomIntermediate), RenderTargetType.Colour,new(0,0,0,1), -1));
        }

        public void AddToRenderGraph()
        {
            RenderGraph.AddPass(new
                (
                    "PhysicalBloomPass",
                    PassType.Compute,
                    PassCategory.PostProcessing,
                    [
                        new RenderPassAttachmentUsageInfo(RenderGraph.PostProcessingColourAttachment, VkImageLayout.TransferSrcOptimal, VkImageLayout.General),
                        new RenderPassAttachmentUsageInfo("BloomIntermediate", VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal),
                    ],
                    [
                        "ForwardPass",
                        "DeferredCompositePass",
                        "TransparentPass",
                        "SMAA"
                    ],
                    PhysicalBloomPass
                )
            );
        }

        private void PhysicalBloomPass(RendererFrameInfo frameInfo, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker)
        {
            BloomDownSample(frameInfo, ref barrierTracker);

            BloomUpSample(frameInfo);
            BloomMix(frameInfo, ref barrierTracker);
        }

        public void SetEnabled(bool enabled)
        {
            if (Enabled == enabled) return;

            Enabled = enabled;

            Console.WriteLine("Bloom Enabled: {0}", Enabled);
            if (Enabled)
            {
                RenderGraph.EnablePass("PhyBloomDownSample", "PhyBloomUpSample", "PhysicalBloomPass");
            }
            else
            {
                RenderGraph.DisablePass("PhyBloomDownSample", "PhyBloomUpSample", "PhysicalBloomPass");
            }
        }



        private void DisposeBloomMips()
        {
            if (_bloomMipDown != null)
            {
                for (int i = 0; i < _bloomMipDown.Length; i++)
                {
                    AssetDataBase<Texture2D>.Remove(_bloomMipDown[i]);
                    _bloomMipDown[i].Dispose();
                }
                // bloom final up is at index 0 already disposed through reinitialise.
                for (int i = 1; i < _bloomMipUp.Length; i++)
                {
                    AssetDataBase<Texture2D>.Remove(_bloomMipUp[i]);
                    _bloomMipUp[i].Dispose();
                }
            }
        }

        public void RecreateRenderTargets()
        {
            var windowExtents = Application.MainWindow.WindowExtent;

            TextureLoader.CalculateMipLevelSize(windowExtents.width, windowExtents.height, 1, out var mipWidth, out var mipHeight);
            PostProcessingAttachment = RenderGraph.GetResource("PostProcessingColourAttachment");

            DisposeBloomMips();
            _bloomFinalMipUp.Reinitialise(mipWidth, mipHeight);
            _bloomIntermediate.Reinitialise((int)windowExtents.width, (int)windowExtents.height);
            var mipLevelCount = TextureExtensions.CalculateMipMapLevels(mipWidth, mipHeight) - 2;

            _bloomMipDown = new Texture2D[mipLevelCount];

            var colourFormat = _activeRenderer.PostProcessingColourFormat;
            for (int i = 0; i < mipLevelCount; i++)
            {
                TextureLoader.CalculateMipLevelSize(_bloomFinalMipUp.Width, _bloomFinalMipUp.Height, i, out mipWidth, out mipHeight);
                _bloomMipDown[i] = new($"BloomMipDown_{mipWidth}x{mipHeight}", mipWidth, mipHeight, colourFormat, VkImageUsageFlags.Storage | VkImageUsageFlags.Sampled | VkImageUsageFlags.TransferDst, VkSamplerAddressMode.ClampToEdge, 0, false, VkCompareOp.Never, VkSamplerMipmapMode.Nearest, VkBorderColor.FloatOpaqueBlack, VkFilter.Linear, false);
            }
            _bloomMipUp = new Texture2D[mipLevelCount];
            _bloomMipUp[0] = _bloomFinalMipUp;
            for (int i = 1; i < mipLevelCount; i++)
            {
                TextureLoader.CalculateMipLevelSize(_bloomFinalMipUp.Width, _bloomFinalMipUp.Height, i, out mipWidth, out mipHeight);
                _bloomMipUp[i] = new($"BloomMipUp_{mipWidth}x{mipHeight}", mipWidth, mipHeight, colourFormat, VkImageUsageFlags.Storage | VkImageUsageFlags.Sampled | VkImageUsageFlags.TransferDst, VkSamplerAddressMode.ClampToEdge, 0, false, VkCompareOp.Never, VkSamplerMipmapMode.Nearest, VkBorderColor.FloatOpaqueBlack, VkFilter.Linear, false);
            }

            SetBloomPreFilterVariant(windowExtents);
            SetUberPostVariant(windowExtents);

            SetBloomDownSampleVariants();
            SetBloomUpSamplerVariants();
        }

        public void PrePresent()
        {

        }



        private void SetBloomDownSampleVariants()
        {
            _bloomBlur.PushConstantsHandler.SetPushConstantVector2(OutputImageSizeId, 0, new(_bloomMipDown[0].Width, _bloomMipDown[0].Height));
            _bloomBlur.SetTexture(DstTextureId, _bloomMipDown[0]);
            _bloomBlur.SetTexture(SrcTextureId, _bloomFinalMipUp);

            for (uint i = 0; i < _bloomMipDown.Length - 1; i++)
            {
                var downSampleVariant = _bloomDownSampleBlur.GetOrCreateVariant(i);

                downSampleVariant.SetTexture(SrcTextureId, _bloomMipDown[i]);

                downSampleVariant.PushConstantsHandler.SetPushConstantVector4(OutputImageSizeId, (int)i, new(_bloomMipDown[i + 1].Width, _bloomMipDown[i + 1].Height, 1.0f / _bloomMipDown[i + 1].Width, 1.0f / _bloomMipDown[i + 1].Height));
                downSampleVariant.SetTexture(DstTextureId, _bloomMipDown[i + 1]);
            }
        }

        private void SetBloomUpSamplerVariants()
        {
            ComputeVariant[] upSampleVariants = new ComputeVariant[_bloomMipDown.Length-1];

            for (uint i = 0; i < _bloomMipDown.Length-1; i++)
            {
                upSampleVariants[i] = _bloomUpSample.GetOrCreateVariant(i);
            }
            var variant = upSampleVariants[^1];
            SetUpSampleVariant(variant, _bloomMipDown[^1], _bloomMipDown[^2], _bloomMipUp[^2], BloomScatter, upSampleVariants.Length -1);

            for (int i = _bloomMipDown.Length - 3; i >= 0; i--)
            {
                SetUpSampleVariant(upSampleVariants[i], _bloomMipUp[i + 1], _bloomMipDown[i], _bloomMipUp[i], BloomScatter, i);
            }
        }

        private void SetBloomPreFilterVariant(VkExtent2D windowExtents)
        {
            _bloomPrefilter.PushConstantsHandler.SetPushConstantVector4(SrcResolutionId,0, new(windowExtents.width, windowExtents.height, 1.0f / windowExtents.width, 1.0f / windowExtents.height));
            _bloomPrefilter.PushConstantsHandler.SetPushConstantVector4(OutputImageSizeId,0, new Vector4(_bloomFinalMipUp.Width, _bloomFinalMipUp.Height, 1.0f / _bloomFinalMipUp.Width, 1.0f / _bloomFinalMipUp.Height));
            _bloomPrefilter.PushConstantsHandler.SetPushConstantVector4(BloomThresholdId,0, BloomThreshold);

            _bloomPrefilter.SetTexture(SrcTextureId, _bloomIntermediate);
            _bloomPrefilter.SetTexture(DstTextureId, _bloomFinalMipUp);
        }

        private void SetUberPostVariant(VkExtent2D windowExtents)
        {
            _bloomUberPost.PushConstantsHandler.SetPushConstantVector4(OutputImageSizeId, 0, new(windowExtents.width, windowExtents.height, 1.0f / windowExtents.width, 1.0f / windowExtents.height));
            _bloomUberPost.PushConstantsHandler.SetPushConstantVector4(BloomThresholdId, 0, BloomThreshold);
            _bloomUberPost.PushConstantsHandler.SetPushConstantVector4(BloomTintId, 0, BloomTint);
            _bloomUberPost.PushConstantsHandler.SetPushConstantFloat(BloomStrengthId,0, BloomStrength);

            _bloomUberPost.SetTextures(DstTextureId, PostProcessingAttachment.Target);
            _bloomUberPost.SetTexture(SrcMainTextureId, _bloomIntermediate);
            _bloomUberPost.SetTexture(SrcBloomTextureId, _bloomFinalMipUp);
        }

        private static void SetUpSampleVariant(ComputeVariant upSampleVariant, Texture2D lowTexture, Texture2D highTexture, Texture2D outputTexture, float scatter, int pushConstants)
        {
            upSampleVariant.PushConstantsHandler.SetPushConstantVector4(HighSizeId, pushConstants, new(highTexture.Width, highTexture.Height, 1.0f / highTexture.Width, 1.0f / highTexture.Height));
            upSampleVariant.PushConstantsHandler.SetPushConstantVector4(LowSizeId, pushConstants, new(lowTexture.Width, lowTexture.Height, 1.0f / lowTexture.Width, 1.0f / lowTexture.Height));
            upSampleVariant.PushConstantsHandler.SetPushConstantFloat(ScatterId, pushConstants, scatter);

            upSampleVariant.SetTexture(SrcHighTextureId, highTexture);
            upSampleVariant.SetTexture(SrcLowTextureId, lowTexture);
            upSampleVariant.SetTexture(DstTextureId, outputTexture);
        }
         
        private static VkImageMemoryBarrier2 GetImageBarrier(VkAccessFlags2 srcAccess, VkAccessFlags2 dstAccess, Texture2D texture, int mipMap)
        {
            VkImageMemoryBarrier2 imageMemoryBarrier = new()
            {
                dstStageMask = VkPipelineStageFlags2.ComputeShader,
                srcStageMask = VkPipelineStageFlags2.ComputeShader,
                oldLayout = texture.ImageLayout,
                newLayout = VkImageLayout.General,
                dstQueueFamilyIndex = Vulkan.VK_QUEUE_FAMILY_IGNORED,
                srcQueueFamilyIndex = Vulkan.VK_QUEUE_FAMILY_IGNORED,
                image = texture._vkImage,
                subresourceRange = texture.GetSubresourceRange(),
                srcAccessMask = srcAccess,
                dstAccessMask = dstAccess,
            };
            imageMemoryBarrier.subresourceRange.levelCount = 1;
            imageMemoryBarrier.subresourceRange.baseMipLevel = (uint)mipMap;
            texture.SetImageLayoutSilent(VkImageLayout.General);
            return imageMemoryBarrier;
        }

        private void BloomDownSample(RendererFrameInfo frameInfo, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker)
        {
            GraphicsDevice.BeginLabelCmd(frameInfo.CommandBuffer, "Bloom Down Sample");
            TextureExtensions.BlitGeneric(frameInfo.CommandBuffer, VkFilter.Linear, PostProcessingAttachment.GetBlitCmd(_bloomIntermediate.Width, _bloomIntermediate.Height, VkImageAspectFlags.Color), PostProcessingAttachment.VkImage, VkImageLayout.TransferSrcOptimal, _bloomIntermediate._vkImage, VkImageLayout.TransferDstOptimal);
            barrierTracker.TryGetValue(_bloomIntermediate.Hash, out var intermediateOldLayout);
            Span<VkImageMemoryBarrier2> barriers =
            [
                _bloomIntermediate.GetImageLayoutBarrierAuto(intermediateOldLayout,VkImageLayout.ShaderReadOnlyOptimal),
                _bloomFinalMipUp.GetImageLayoutBarrierAuto(VkImageLayout.General),
            ];
            MemoryBarrierHelper.ImageMemoryBarrier(frameInfo.CommandBuffer, barriers);
            barrierTracker.AddAndReplaceUnsafely(_bloomIntermediate.Hash, VkImageLayout.ShaderReadOnlyOptimal);
            _bloomFinalMipUp.SetImageLayoutSilent(VkImageLayout.General);
            _bloomPrefilter.Dispatch(frameInfo.CommandBuffer, Presenter.FrameIndex, (uint)Screen.Width, (uint)Screen.Height);
            barriers[0] = GetImageBarrier(VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, _bloomFinalMipUp, 0);
            barriers[0].newLayout = VkImageLayout.ShaderReadOnlyOptimal;
            _bloomFinalMipUp.SetImageLayoutSilent(VkImageLayout.ShaderReadOnlyOptimal);

            MemoryBarrierHelper.ImageMemoryBarrier(frameInfo.CommandBuffer, barriers[0]);

            _bloomBlur.Dispatch(frameInfo.CommandBuffer, Presenter.FrameIndex, (uint)_bloomMipDown[0].Width, (uint)_bloomMipDown[0].Height);
            barriers[0] = GetImageBarrier(VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, _bloomFinalMipUp, 0);
            barriers[1] = GetImageBarrier(VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, _bloomMipDown[0], 0);
            barriers[1].newLayout = VkImageLayout.ShaderReadOnlyOptimal;
            _bloomMipDown[0].SetImageLayoutSilent(VkImageLayout.ShaderReadOnlyOptimal);
            MemoryBarrierHelper.ImageMemoryBarrier(frameInfo.CommandBuffer, barriers);

            for (uint i = 0; i < _bloomMipDown.Length-1; i++)
            {
                var variant = _bloomDownSampleBlur.GetOrCreateVariant(i);
                variant.Dispatch(frameInfo.CommandBuffer, Presenter.FrameIndex, (uint)_bloomMipDown[i].Width, (uint)_bloomMipDown[i].Height);
                barriers[0] = GetImageBarrier(VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, _bloomMipDown[i], 0);
                barriers[1] = GetImageBarrier(VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, _bloomMipDown[i+1],0);
                barriers[1].newLayout = VkImageLayout.ShaderReadOnlyOptimal;
                _bloomMipDown[i + 1].SetImageLayoutSilent(VkImageLayout.ShaderReadOnlyOptimal);
                MemoryBarrierHelper.ImageMemoryBarrier(frameInfo.CommandBuffer, barriers);
            }
            GraphicsDevice.EndLabelCmd(frameInfo.CommandBuffer);
        }

        private void BloomUpSample(RendererFrameInfo frameInfo)
        {
            GraphicsDevice.BeginLabelCmd(frameInfo.CommandBuffer, "Bloom Up Sample");
            Span<VkImageMemoryBarrier2> barriers = stackalloc VkImageMemoryBarrier2[3];
            var variant = _bloomUpSample.GetOrCreateVariant((uint)_bloomMipDown.Length - 2);
            variant.Dispatch(frameInfo.CommandBuffer, Presenter.FrameIndex, (uint)_bloomMipDown[^2].Width, (uint)_bloomMipDown[^2].Height);
            barriers[0] = GetImageBarrier(VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, _bloomMipDown[^1], 0);
            barriers[1] = GetImageBarrier(VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, _bloomMipDown[^2], 0);
            barriers[2] = GetImageBarrier(VkAccessFlags2.ShaderWrite, VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, _bloomMipUp[^2], 0);
            barriers[2].newLayout = VkImageLayout.ShaderReadOnlyOptimal;
            _bloomMipUp[^2].SetImageLayoutSilent(VkImageLayout.ShaderReadOnlyOptimal);
            MemoryBarrierHelper.ImageMemoryBarrier(frameInfo.CommandBuffer, barriers);

            for (int i = _bloomMipUp.Length-3; i >= 0; i--)
            {
                variant = _bloomUpSample.GetOrCreateVariant((uint)i);
                variant.Dispatch(frameInfo.CommandBuffer, Presenter.FrameIndex, (uint)_bloomMipDown[i].Width, (uint)_bloomMipDown[i].Height);
                barriers[0] = GetImageBarrier(VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, _bloomMipUp[i + 1], 0);
                barriers[1] = GetImageBarrier(VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, _bloomMipDown[i], 0);
                barriers[2] = GetImageBarrier(VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead, _bloomMipUp[i], 0);
                barriers[2].newLayout = VkImageLayout.ShaderReadOnlyOptimal;
                _bloomMipUp[i].SetImageLayoutSilent(VkImageLayout.ShaderReadOnlyOptimal);
                MemoryBarrierHelper.ImageMemoryBarrier(frameInfo.CommandBuffer, barriers);
            }
            GraphicsDevice.EndLabelCmd(frameInfo.CommandBuffer);
        }

        private void BloomMix(RendererFrameInfo frameInfo, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker)
        {
            GraphicsDevice.BeginLabelCmd(frameInfo.CommandBuffer, "Bloom Mix in");
            PostProcessingAttachment.Target.SetImageLayoutAuto(frameInfo.CommandBuffer, ref barrierTracker, VkImageLayout.General);
            _bloomUberPost.Dispatch(frameInfo.CommandBuffer,Presenter.FrameIndex, (uint)Screen.Width, (uint)Screen.Height);

            GraphicsDevice.EndLabelCmd(frameInfo.CommandBuffer);
        }

    }
}
