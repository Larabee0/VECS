using System;
using Vortice.Vulkan;

namespace VECS.LowLevel
{
    public struct DeviceInfo : IComparable
    {
        public ulong AvailableMemory;
        public VkPhysicalDevice Device;

        public DeviceInfo(VkPhysicalDevice device)
        {
            Device = device;
            GraphicsDevice.InstanceAPI.vkGetPhysicalDeviceMemoryProperties(device, out var properties);
            for (int i = 0; i < properties.memoryHeapCount; i++)
            {
                var heap = properties.memoryHeaps[i];
                AvailableMemory += heap.size;
            }
        }

        public readonly int CompareTo(object obj)
        {
            if (obj is DeviceInfo other)
            {
                return other.AvailableMemory.CompareTo(AvailableMemory);
            }
            throw new ArgumentException($"Object is not a {typeof(DeviceInfo)}");
        }
    }
}