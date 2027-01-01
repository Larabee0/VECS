using System;
using System.Threading;
using VECS.LowLevel;
using Vortice.Vulkan;

namespace VECS
{
    public static class MeshTaskCull
    {
        public static readonly int MeshTaskCommandsId = "meshTaskCommands".GetShaderPropertyId();
        public static readonly int MeshTaskCullDataId = "meshTaskCullData".GetShaderPropertyId();

        private static uint _invocation = 0;

        private static ComputePipeline _computeShader;

        public static void Init()
        {
            if (!GraphicsDevice.MeshShading) return;

            _computeShader = ComputePipeline.GetOrCreate("mesh_task_cull.comp");
            // pre allocate 25 variants
            for (uint i = 0; i < 25; i++)
            {
                _computeShader.GetOrCreateVariant(i);
            }
            Presenter.Instance.PostPresentationUpdate += PostPresent;
        }

        private static void PostPresent()
        {
            Interlocked.Exchange(ref _invocation, 0);
        }

        public static void Cull(VkCommandBuffer commandBuffer, int frameIndex, CullData cullData, uint indirectCmdOffset, uint drawCount, SwapChainBuffer<MeshIndirectDraw> indirectBuffer, SwapChainBuffer bounds)
        {
            if (!GraphicsDevice.MeshShading) return;

            // thread safe claim for a compute variant
            var variantIndex = Interlocked.Increment(ref _invocation) - 1;
            // get/create variant is thread safe
            var invokeVariant = _computeShader.GetOrCreateVariant(variantIndex);

            // set uniform
            cullData.DrawCount = drawCount;invokeVariant.SetUniform(FrustumCull.CullDataId, cullData);
            // set storage buffers (non-op if already matches)
            invokeVariant.SetStorageBuffer(FrustumCull.DrawBufferId, indirectBuffer, indirectCmdOffset, drawCount);
            invokeVariant.SetStorageBuffer(MeshTaskCommandsId, DrawBlob._meshTaskCommands);
            invokeVariant.SetStorageBuffer(MeshTaskCullDataId, DrawBlob._meshTaskCullLocalData);
            invokeVariant.SetStorageBuffer(ShaderProperties.BoundsBufferId, bounds);

            // barrier the buffers involved
            // per material variant commands
            Span<VkBufferMemoryBarrier2> barriers = [
                new()
                {
                    
                    buffer = indirectBuffer.ActiveVkBuffer,
                    srcAccessMask = VkAccessFlags2.IndirectCommandRead,
                    dstAccessMask = VkAccessFlags2.ShaderWrite,
                    srcStageMask = VkPipelineStageFlags2.DrawIndirect | VkPipelineStageFlags2.TaskShaderEXT | VkPipelineStageFlags2.MeshShaderEXT,
                    dstStageMask = VkPipelineStageFlags2.ComputeShader,
                    offset = indirectCmdOffset * indirectBuffer.UInstanceSize32,
                    size = drawCount * indirectBuffer.UInstanceSize32
                },
                default,
                default
            ];

            // per object level commands
            barriers[1] = barriers[0];
            barriers[1].buffer = DrawBlob._meshTaskCommands.ActiveVkBuffer;
            barriers[1].offset = 0;
            barriers[1].size = Vulkan.VK_WHOLE_SIZE;

            // cull data buffer sert by cull shader, used by task shader
            barriers[2] = barriers[1];
            barriers[2].buffer = DrawBlob._meshTaskCullLocalData.ActiveVkBuffer;
            barriers[2].srcAccessMask = VkAccessFlags2.ShaderRead;
            barriers[2].srcStageMask = VkPipelineStageFlags2.ComputeShader | VkPipelineStageFlags2.TaskShaderEXT;
            // insert barriers
            MemoryBarrierHelper.BufferMemoryBarrier(commandBuffer, barriers);
            // dispatch
            invokeVariant.Dispatch(commandBuffer, frameIndex, drawCount * _computeShader.LocalSize.X);

            // same barriers for protection from cull shader dispatch
            barriers[0].buffer = indirectBuffer.ActiveVkBuffer;
            barriers[0].offset = 0;
            barriers[0].size = Vulkan.VK_WHOLE_SIZE;
            barriers[0].srcAccessMask = VkAccessFlags2.ShaderWrite;
            barriers[0].dstAccessMask = VkAccessFlags2.ShaderRead | VkAccessFlags2.IndirectCommandRead;
            barriers[0].srcStageMask = VkPipelineStageFlags2.ComputeShader;
            barriers[0].dstStageMask = VkPipelineStageFlags2.DrawIndirect | VkPipelineStageFlags2.ComputeShader | VkPipelineStageFlags2.TaskShaderEXT | VkPipelineStageFlags2.MeshShaderEXT;
            

            barriers[1] = barriers[0];
            barriers[1].buffer = DrawBlob._meshTaskCommands.ActiveVkBuffer;
            barriers[1].dstAccessMask = VkAccessFlags2.ShaderRead | VkAccessFlags2.IndirectCommandRead;

            barriers[2] = barriers[1];
            barriers[2].buffer = DrawBlob._meshTaskCullLocalData.ActiveVkBuffer;
            barriers[2].dstAccessMask = VkAccessFlags2.ShaderRead;
            barriers[2].dstStageMask = VkPipelineStageFlags2.ComputeShader | VkPipelineStageFlags2.TaskShaderEXT;

            MemoryBarrierHelper.BufferMemoryBarrier(commandBuffer, barriers);
        }
    }
}
