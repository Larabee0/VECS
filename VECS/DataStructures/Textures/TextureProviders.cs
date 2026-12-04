using BepuUtilities.Collections;
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using VECS.Threading;
using Vortice.Vulkan;

namespace VECS
{
    public interface ITextureProvider
    {
        public int ImageCount { get; }
        public Texture First { get; set; }
        public bool AnyEmpty { get; }
        public bool AnyDisposed { get; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Texture GetTexture(int index);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool SetTexture(Texture texture, int index);

        public void Dispose();
        VkImageMemoryBarrier2 GetImageLayoutBarrierAuto(VkImageLayout newLayout);
        void SetImageLayoutSilent(VkImageLayout newLayout);
        void SetImageLayoutSilent(ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout);
        void SetImageLayoutAuto(VkCommandBuffer commandBuffer, VkImageLayout newLayout);
        void SetImageLayoutAuto(VkCommandBuffer commandBuffer, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout);
        void SetImageLayout(VkCommandBuffer commandBuffer, VkImageLayout newLayout, VkPipelineStageFlags2 srcStage, VkPipelineStageFlags2 dstStage);
        public void SetImageLayout(VkImageLayout newLayout, VkPipelineStageFlags2 srcStage, VkPipelineStageFlags2 dstStage);
        int GetImageLayoutBarrierAuto(Span<VkImageMemoryBarrier2> barrierDst, VkImageLayout newLayout);
        int GetImageLayoutBarrierAuto(Span<VkImageMemoryBarrier2> barrierDst, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout);
        int GetImageLayoutBarrierAutoForce(Span<VkImageMemoryBarrier2> barrierDst, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout);
    }

    public class SingleTexture : ITextureProvider
    {
        public int ImageCount => 1;
        public Texture First { get; set; }

        public bool AnyEmpty => First == null;
        public bool AnyDisposed => First == null || First.IsDisposed;

        public SingleTexture(Texture texture)
        {
            First = texture;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Texture GetTexture(int index) => index switch
        {
            0 => First,
            _ => throw new IndexOutOfRangeException(),
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool SetTexture(Texture texture, int index)
        {
            bool updated = First != texture;
            First = index switch
            {
                0 => texture,
                _ => throw new IndexOutOfRangeException(),
            };
            return updated;
        }


        public void Dispose()
        {
            First.Dispose();
        }

        public VkImageMemoryBarrier2 GetImageLayoutBarrierAuto(VkImageLayout newLayout)
        {
            return First.GetImageLayoutBarrierAuto(newLayout);
        }

        public void SetImageLayoutSilent(VkImageLayout newLayout)
        {
            First.SetImageLayoutSilent(newLayout);
        }

        public void SetImageLayoutAuto(VkCommandBuffer commandBuffer, VkImageLayout newLayout)
        {
            First.SetImageLayoutAuto(commandBuffer, newLayout);
        }

        public void SetImageLayoutAuto(VkCommandBuffer commandBuffer, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout)
        {
            int hash = First.Hash;
            if(barrierTracker.TryGetValue(hash, out VkImageLayout currentLayout))
            {
                if (newLayout != currentLayout)
                {
                    MemoryBarrierHelper.ImageMemoryBarrier(commandBuffer, First.GetImageLayoutBarrierAuto(currentLayout, newLayout));
                    barrierTracker.AddAndReplaceUnsafely(ref hash, newLayout);
                }
                return;
            }
            throw new InvalidOperationException($"Texture {First.AssetName} is being used inside RenderPass without being registered to it!");
        }

        public void SetImageLayout(VkCommandBuffer commandBuffer, VkImageLayout newLayout, VkPipelineStageFlags2 srcStage, VkPipelineStageFlags2 dstStage)
        {
            First.SetImageLayout(commandBuffer, newLayout, srcStage, dstStage);
        }

        public void SetImageLayout(VkImageLayout newLayout, VkPipelineStageFlags2 srcStage, VkPipelineStageFlags2 dstStage)
        {
            First.SetImageLayout(newLayout, srcStage, dstStage);
        }

        public int GetImageLayoutBarrierAuto(Span<VkImageMemoryBarrier2> barrierDst, VkImageLayout newLayout)
        {
            if(newLayout != First.ImageLayout)
            {
                barrierDst[0] = GetImageLayoutBarrierAuto(newLayout);
                return 1;
            }
            return 0;
        }

        public int GetImageLayoutBarrierAuto(Span<VkImageMemoryBarrier2> barrierDst, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout)
        {
            if (barrierTracker.TryGetValue(First.Hash, out VkImageLayout currentLayout))
            {
                if(newLayout != currentLayout)
                {
                    barrierDst[0] = First.GetImageLayoutBarrierAuto(currentLayout, newLayout);
                    return 1;
                }
                return 0;
            }
            throw new InvalidOperationException($"Texture {First.AssetName} is being used inside RenderPass without being registered to it!");
        }

        public int GetImageLayoutBarrierAutoForce(Span<VkImageMemoryBarrier2> barrierDst, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout)
        {
            if (barrierTracker.TryGetValue(First.Hash, out VkImageLayout currentLayout))
            {
                barrierDst[0] = First.GetImageLayoutBarrierAuto(currentLayout, newLayout);
                return 1;
            }
            throw new InvalidOperationException($"Texture {First.AssetName} is being used inside RenderPass without being registered to it!");
        }

        public void SetImageLayoutSilent(ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout)
        {
            if (barrierTracker.ContainsKey(First.Hash))
            {
                barrierTracker.AddAndReplaceUnsafely(First.Hash, newLayout);
                return;
            }
            throw new InvalidOperationException($"Texture {First.AssetName} is being used inside RenderPass without being registered to it!");
        }

        public static explicit operator SingleTexture(Texture texture)
        {
            return new(texture);
        }

        public static implicit operator Texture(SingleTexture texture)
        {
            return texture.First;
        }
    }

    public class BindingArrayTexture : ITextureProvider
    {
        public int ImageCount => ArrayTextures.Length;
        public bool AnyEmpty
        {
            get
            {
                if (ArrayTextures.Length == 0)
                {
                    return true;
                }

                for (int i = 0; i < ArrayTextures.Length; i++)
                {
                    if (ArrayTextures[i] == null)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        public bool AnyDisposed
        {
            get
            {

                if (ArrayTextures.Length == 0)
                {
                    return true;
                }

                for (int i = 0; i < ArrayTextures.Length; i++)
                {
                    if (ArrayTextures[i] == null || ArrayTextures[i].IsDisposed)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        public Texture First { get { return ArrayTextures[0]; } set { ArrayTextures[0] = value; } }

        public Texture[] ArrayTextures;

        public BindingArrayTexture(int capacity)
        {
            Debug.Assert(capacity > 1);
            ArrayTextures = new Texture[capacity];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Texture GetTexture(int index)
        {
            return ArrayTextures[index];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool SetTexture(Texture texture, int index)
        {
            bool updated = ArrayTextures[index] != texture;
            ArrayTextures[index] = texture;
            return updated;
        }

        public void Dispose()
        {
            for (int i = 0; i < ArrayTextures.Length; i++)
            {
                ArrayTextures[i]?.Dispose();
            }
        }

        public VkImageMemoryBarrier2 GetImageLayoutBarrierAuto(VkImageLayout newLayout)
        {
            return First.GetImageLayoutBarrierAuto(newLayout);
        }

        public void SetImageLayoutSilent(VkImageLayout newLayout)
        {
            for (int i = 0; i < ArrayTextures.Length; i++)
            {
                ArrayTextures[i].SetImageLayoutSilent(newLayout);
            }
        }

        public void SetImageLayoutAuto(VkCommandBuffer commandBuffer, VkImageLayout newLayout)
        {
            Span<VkImageMemoryBarrier2> barriers = stackalloc VkImageMemoryBarrier2[ArrayTextures.Length];
            for (int i = 0; i < ArrayTextures.Length; i++)
            {
                barriers[i] = ArrayTextures[i].GetImageLayoutBarrierAuto(newLayout);
                ArrayTextures[i].SetImageLayoutSilent(newLayout);
            }
            MemoryBarrierHelper.ImageMemoryBarrier(commandBuffer, barriers);
        }

        public void SetImageLayout(VkCommandBuffer commandBuffer, VkImageLayout newLayout, VkPipelineStageFlags2 srcStage, VkPipelineStageFlags2 dstStage)
        {
            Span<VkImageMemoryBarrier2> barriers = stackalloc VkImageMemoryBarrier2[ArrayTextures.Length];
            for (int i = 0; i < ArrayTextures.Length; i++)
            {
                barriers[i] = ArrayTextures[i].GetImageLayoutBarrier(newLayout,ArrayTextures[i].GetSubresourceRange(), srcStage, dstStage);
                ArrayTextures[i].SetImageLayoutSilent(newLayout);
            }
            MemoryBarrierHelper.ImageMemoryBarrier(commandBuffer, barriers);
        }

        public void SetImageLayout(VkImageLayout newLayout, VkPipelineStageFlags2 srcStage, VkPipelineStageFlags2 dstStage)
        {
            for (int i = 0; i < ArrayTextures.Length; i++)
            {
                ArrayTextures[i].SetImageLayout(newLayout, srcStage, dstStage);
            }
        }

        public int GetImageLayoutBarrierAuto(Span<VkImageMemoryBarrier2> barrierDst, VkImageLayout newLayout)
        {
            Debug.Assert(barrierDst.Length == ArrayTextures.Length);
            int j = 0;

            for (int i = 0; i < ArrayTextures.Length; i++)
            {
                var img = ArrayTextures[i];
                if(img.ImageLayout != newLayout)
                {
                    barrierDst[j] = img.GetImageLayoutBarrierAuto(newLayout);
                    j++;
                }
            }
            return j;
        }

        public void SetImageLayoutAuto(VkCommandBuffer commandBuffer, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout)
        {
            Span<VkImageMemoryBarrier2> barriers = stackalloc VkImageMemoryBarrier2[ArrayTextures.Length];
            int count = 0;

            for (int i = 0; i < ArrayTextures.Length; i++)
            {
                var img = ArrayTextures[i];
                int hash = img.Hash;
                if (barrierTracker.TryGetValue(hash, out VkImageLayout currentLayout))
                {
                    if (newLayout != currentLayout)
                    {
                        barriers[count++] = img.GetImageLayoutBarrierAuto(currentLayout, newLayout);
                        barrierTracker.AddAndReplaceUnsafely(ref hash, newLayout);
                        continue;
                    }
                    throw new InvalidOperationException($"Texture {img.AssetName} is being used inside RenderPass without being registered to it!");
                }
            }
            MemoryBarrierHelper.ImageMemoryBarrier(commandBuffer, barriers[..count]);
        }

        public int GetImageLayoutBarrierAuto(Span<VkImageMemoryBarrier2> barrierDst, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout)
        {
            Debug.Assert(barrierDst.Length == ArrayTextures.Length);
            int j = 0;

            for (int i = 0; i < ArrayTextures.Length; i++)
            {
                var img = ArrayTextures[i];
                if (barrierTracker.TryGetValue(img.Hash, out VkImageLayout currentLayout))
                {
                    if (newLayout != currentLayout)
                    {
                        barrierDst[j++] = img.GetImageLayoutBarrierAuto(currentLayout, newLayout);
                    }
                    continue;
                }
                throw new InvalidOperationException($"Texture {img.AssetName} is being used inside RenderPass without being registered to it!");
            }
            return j;
        }

        public int GetImageLayoutBarrierAutoForce(Span<VkImageMemoryBarrier2> barrierDst, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout)
        {
            Debug.Assert(barrierDst.Length == ArrayTextures.Length);
            
            for (int i = 0; i < ArrayTextures.Length; i++)
            {
                var img = ArrayTextures[i];
                if (barrierTracker.TryGetValue(img.Hash, out VkImageLayout currentLayout))
                {
                    barrierDst[i] = img.GetImageLayoutBarrierAuto(currentLayout, newLayout);
                    continue;
                }
                throw new InvalidOperationException($"Texture {img.AssetName} is being used inside RenderPass without being registered to it!");
            }
            return ArrayTextures.Length;
        }

        public void SetImageLayoutSilent(ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker, VkImageLayout newLayout)
        {
            for (int i = 0; i < ArrayTextures.Length; i++)
            {
                var img = ArrayTextures[i];
                if (barrierTracker.ContainsKey(img.Hash))
                {
                    barrierTracker.AddAndReplaceUnsafely(img.Hash, newLayout);
                    continue;
                }
                throw new InvalidOperationException($"Texture {img.AssetName} is being used inside RenderPass without being registered to it!");
            }
        }

    }
}

