using System;
using System.Threading;
using Vortice.Vulkan;

namespace VECS
{
    public static class FustrumCull
    {
        public static readonly int DrawBufferId = "drawBuffer".GetShaderPropertyId();
        private static readonly int DepthPyramidId = "depthPyramid".GetShaderPropertyId();
        public static readonly int CullDataId = "cullData".GetShaderPropertyId();


        private static ComputePipeline _computeShader;

        private static uint _invocation = 0;

        public static ComputePipeline Shader => _computeShader;

        public  static void Init()
        {
            if (_computeShader != null) return;
            _computeShader = ComputePipeline.GetOrCreate("fustrum_cull.comp");

            for (uint i = 0; i < 25; i++)
            {
                _computeShader.GetOrCreateVariant(i);
            }

            Presenter.Instance.PostPresentationUpdate += PostPresent;
        }

        public static void PostPresent()
        {
            Interlocked.Exchange(ref _invocation, 0);
        }

        public static void Cull(VkCommandBuffer commandBuffer,int frameIndex, CullData cullData, uint drawCount, SwapChainBuffer<VECSDrawIndexIndirectCommand> drawIndirect, SwapChainBuffer bounds)
        {
            var variantIndex = Interlocked.Increment(ref _invocation) - 1;

            GPUCullInternal(commandBuffer,frameIndex, cullData,0, drawCount, drawIndirect, bounds, variantIndex);

        }

        public static void Cull(VkCommandBuffer commandBuffer, int frameIndex, CullData cullData, uint indirectOffset, uint drawCount, SwapChainBuffer<VECSDrawIndexIndirectCommand> drawIndirect, SwapChainBuffer bounds)
        {
            var variantIndex = Interlocked.Increment(ref _invocation) - 1;

            GPUCullInternal(commandBuffer, frameIndex, cullData, indirectOffset, drawCount, drawIndirect, bounds, variantIndex);

        }

        private static void GPUCullInternal(VkCommandBuffer commandBuffer, int frameIndex, CullData cullData, uint indirectCmdOffset, uint drawCount, SwapChainBuffer drawIndirect, SwapChainBuffer bounds, uint variantIndex)
        {
            VkBufferMemoryBarrier2 barrier = new()
            {
                buffer = drawIndirect.ActiveVkBuffer,
                size = Vulkan.VK_WHOLE_SIZE,
                srcQueueFamilyIndex = Vulkan.VK_QUEUE_FAMILY_IGNORED,
                dstQueueFamilyIndex = Vulkan.VK_QUEUE_FAMILY_IGNORED,
                srcAccessMask = VkAccessFlags2.IndirectCommandRead | VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead,
                dstAccessMask = VkAccessFlags2.IndirectCommandRead | VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead,
                srcStageMask = VkPipelineStageFlags2.DrawIndirect | VkPipelineStageFlags2.ComputeShader,
                dstStageMask = VkPipelineStageFlags2.DrawIndirect | VkPipelineStageFlags2.ComputeShader,
            };
            MemoryBarrierHelper.BufferMemoryBarrier(commandBuffer, barrier);
            cullData.DrawCount = drawCount;

            var invokeVariant = _computeShader.GetOrCreateVariant(variantIndex);

            invokeVariant.SetUniform(CullDataId, cullData);
            invokeVariant.SetStorageBuffer(DrawBufferId, drawIndirect, indirectCmdOffset, drawCount);
            invokeVariant.SetStorageBuffer(ShaderProperties.BoundsBufferId, bounds);
            
            invokeVariant.SetTexture(DepthPyramidId, EngineTextures.TryGetTexture(ShaderProperties.DepthPyramidId).First);
            invokeVariant.Dispatch(commandBuffer,Span<byte>.Empty, frameIndex, drawCount);

            barrier = new()
            {
                buffer = drawIndirect.ActiveVkBuffer,
                size = Vulkan.VK_WHOLE_SIZE,
                srcQueueFamilyIndex = Vulkan.VK_QUEUE_FAMILY_IGNORED,
                dstQueueFamilyIndex = Vulkan.VK_QUEUE_FAMILY_IGNORED,
                srcAccessMask = VkAccessFlags2.IndirectCommandRead | VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead,
                dstAccessMask = VkAccessFlags2.IndirectCommandRead | VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead,
                srcStageMask = VkPipelineStageFlags2.DrawIndirect | VkPipelineStageFlags2.ComputeShader,
                dstStageMask = VkPipelineStageFlags2.DrawIndirect | VkPipelineStageFlags2.ComputeShader
            };

            MemoryBarrierHelper.BufferMemoryBarrier(commandBuffer, barrier);
        }
    }
}
