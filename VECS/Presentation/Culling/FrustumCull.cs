using System;
using System.Threading;
using Vortice.Vulkan;

namespace VECS
{
    public static class FrustumCull
    {
        public static readonly int DrawBufferId = "drawBuffer".GetShaderPropertyId();
        public static readonly int CullDataId = "cullData".GetShaderPropertyId();

        private static uint _invocation = 0;

        private static ComputePipeline _computeShader;

        public static void Init()
        {
            if (_computeShader != null) return;
            _computeShader = ComputePipeline.GetOrCreate("frustum_cull.comp");

            for (uint i = 0; i < 25; i++)
            {
                // pre allocate 25 variants
                _computeShader.GetOrCreateVariant(i);
            }

            Presenter.Instance.PostPresentationUpdate += PostPresent;

            MeshTaskCull.Init();
        }

        public static void PostPresent()
        {
            Interlocked.Exchange(ref _invocation, 0);
        }

        public static void Cull(VkCommandBuffer commandBuffer, int frameIndex, CullData cullData, uint drawCount, SwapChainBuffer<VECSDrawIndexIndirectCommand> drawIndirect, SwapChainBuffer bounds)
        {
            GPUCullInternal(commandBuffer, frameIndex, cullData, 0, drawCount, drawIndirect, bounds);
        }

        public static void Cull(VkCommandBuffer commandBuffer, int frameIndex, CullData cullData, uint indirectOffset, uint drawCount, SwapChainBuffer<VECSDrawIndexIndirectCommand> drawIndirect, SwapChainBuffer bounds)
        {
            GPUCullInternal(commandBuffer, frameIndex, cullData, indirectOffset, drawCount, drawIndirect, bounds);
        }

        private static void GPUCullInternal(VkCommandBuffer commandBuffer, int frameIndex, CullData cullData, uint indirectCmdOffset, uint drawCount, SwapChainBuffer drawIndirect, SwapChainBuffer bounds)
        {
            // thread safe claim for a compute variant
            var variantIndex = Interlocked.Increment(ref _invocation) - 1;

            // get/create variant is thread safe
            var invokeVariant = _computeShader.GetOrCreateVariant(variantIndex);

            // set uniform data
            cullData.DrawCount = drawCount;
            invokeVariant.SetUniform(CullDataId, cullData);
            // set storage buffers & depth pyramid (non-op if already matches)
            invokeVariant.SetStorageBuffer(DrawBufferId, drawIndirect, indirectCmdOffset, drawCount);
            invokeVariant.SetStorageBuffer(ShaderProperties.BoundsBufferId, bounds);
            invokeVariant.SetTexture(ShaderProperties.DepthPyramidId, EngineTextures.TryGetTexture(ShaderProperties.DepthPyramidId).First);

            // barrier to protect indirect draw buffer draw indirect > compute
            VkBufferMemoryBarrier2 barrier = new()
            {
                buffer = drawIndirect.ActiveVkBuffer,
                size = Vulkan.VK_WHOLE_SIZE,
                srcAccessMask = VkAccessFlags2.IndirectCommandRead | VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead,
                dstAccessMask = VkAccessFlags2.IndirectCommandRead | VkAccessFlags2.ShaderWrite | VkAccessFlags2.ShaderRead,
                srcStageMask = VkPipelineStageFlags2.DrawIndirect | VkPipelineStageFlags2.ComputeShader,
                dstStageMask = VkPipelineStageFlags2.DrawIndirect | VkPipelineStageFlags2.ComputeShader,
            };

            MemoryBarrierHelper.BufferMemoryBarrier(commandBuffer, barrier);

            invokeVariant.Dispatch(commandBuffer, Span<byte>.Empty, frameIndex, drawCount);
            // barrier to protect indirect draw buffer compute > draw indirect
            MemoryBarrierHelper.BufferMemoryBarrier(commandBuffer, barrier);
        }
    }
}
