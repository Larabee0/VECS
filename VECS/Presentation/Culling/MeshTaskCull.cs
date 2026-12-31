using System.Threading;
using VECS.LowLevel;
using Vortice.Vulkan;

namespace VECS
{
    public static class MeshTaskCull
    {
        private static readonly ComputePipeline _computeShader;

        private static uint _invocation = 0;

        static MeshTaskCull()
        {
            _computeShader = ComputePipeline.GetOrCreate("mesh_task_cull.comp");
            Presenter.Instance.PostPresentationUpdate += PostPresent;
        }

        private static void PostPresent()
        {
            Interlocked.Exchange(ref _invocation, 0);
        }

        public static void Cull(VkCommandBuffer commandBuffer, int frameIndex, CullData cullData,uint indirectCmdOffset, uint drawCount, SwapChainBuffer<MeshIndirectDraw> indirectBuffer, SwapChainBuffer bounds)
        {
            var variantIndex = Interlocked.Increment(ref _invocation) - 1;

            cullData.DrawCount = drawCount;
            
            var invokeVariant = _computeShader.GetOrCreateVariant(variantIndex);

            invokeVariant.SetUniform(FrustumCull.CullDataId, cullData);
            invokeVariant.SetStorageBuffer(FrustumCull.DrawBufferId, indirectBuffer, indirectCmdOffset, drawCount);
            invokeVariant.SetStorageBuffer("meshTaskCommands".GetShaderPropertyId(), DrawBlob._meshTaskCommands);
            invokeVariant.SetStorageBuffer("meshTaskCullData".GetShaderPropertyId(), DrawBlob._meshTaskCullLocalData);
            invokeVariant.SetStorageBuffer(ShaderProperties.BoundsBufferId, bounds);
            invokeVariant.Dispatch(commandBuffer, frameIndex, drawCount * _computeShader.LocalSize.X);
            VkBufferMemoryBarrier2 barrier = new()
            {
                buffer = indirectBuffer.ActiveVkBuffer,
                size = Vulkan.VK_WHOLE_SIZE,
                srcQueueFamilyIndex = GraphicsDevice.PhysicalQueueFamilies.graphicsFamily,
                dstQueueFamilyIndex = GraphicsDevice.PhysicalQueueFamilies.graphicsFamily,
                srcAccessMask = VkAccessFlags2.ShaderWrite,
                dstAccessMask = VkAccessFlags2.ShaderRead | VkAccessFlags2.IndirectCommandRead,
                srcStageMask = VkPipelineStageFlags2.ComputeShader,
                dstStageMask = VkPipelineStageFlags2.DrawIndirect | VkPipelineStageFlags2.ComputeShader | VkPipelineStageFlags2.TaskShaderEXT | VkPipelineStageFlags2.MeshShaderEXT
            };

            MemoryBarrierHelper.BufferMemoryBarrier(commandBuffer, barrier);

            barrier = new()
            {
                buffer = DrawBlob._meshTaskCommands.ActiveVkBuffer,
                size = Vulkan.VK_WHOLE_SIZE,
                srcQueueFamilyIndex = GraphicsDevice.PhysicalQueueFamilies.graphicsFamily,
                dstQueueFamilyIndex = GraphicsDevice.PhysicalQueueFamilies.graphicsFamily,
                srcAccessMask = VkAccessFlags2.ShaderWrite,
                dstAccessMask = VkAccessFlags2.ShaderRead | VkAccessFlags2.IndirectCommandRead,
                srcStageMask = VkPipelineStageFlags2.ComputeShader,
                dstStageMask = VkPipelineStageFlags2.DrawIndirect | VkPipelineStageFlags2.ComputeShader | VkPipelineStageFlags2.TaskShaderEXT | VkPipelineStageFlags2.MeshShaderEXT
            };
            MemoryBarrierHelper.BufferMemoryBarrier(commandBuffer, barrier);

            barrier = new()
            {
                buffer = DrawBlob._meshTaskCullLocalData.ActiveVkBuffer,
                size = Vulkan.VK_WHOLE_SIZE,
                srcQueueFamilyIndex = Vulkan.VK_QUEUE_FAMILY_IGNORED,
                dstQueueFamilyIndex = Vulkan.VK_QUEUE_FAMILY_IGNORED,
                srcAccessMask = VkAccessFlags2.ShaderWrite,
                dstAccessMask = VkAccessFlags2.ShaderRead,
                srcStageMask = VkPipelineStageFlags2.ComputeShader,
                dstStageMask = VkPipelineStageFlags2.ComputeShader | VkPipelineStageFlags2.TaskShaderEXT
            };
            MemoryBarrierHelper.BufferMemoryBarrier(commandBuffer, barrier);

        }
    }

}
