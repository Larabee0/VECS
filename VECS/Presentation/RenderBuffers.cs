using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using VECS.ECS;
using Vortice.Vulkan;

namespace VECS
{
    public abstract class RenderBuffer : IDisposable
    {
        public readonly Type SourceType;
        public readonly Type ElementType;
        public readonly int BufferShaderPropertyId;
        public readonly uint ElementSize = 0;

        protected SwapChainBuffer _buffer;

        public uint AllocationSize => _buffer.HostBufferSize32;
        public uint ElementCount => _buffer.UInstanceCount32;

        public abstract int SourceTypeComponentId { get; }

        public RenderBuffer(Type source, Type element, int ShaderPropertyId, uint elementSize)
        {
            SourceType = source;
            ElementType = element;
            BufferShaderPropertyId = ShaderPropertyId;
            ElementSize = elementSize;
            _buffer = new(ElementSize, 1, VkBufferUsageFlags.StorageBuffer, true);

            _buffer.SetDebugName($"RB_{SourceType.Name}_{BufferShaderPropertyId.GetPropertyIdString()}");
            EngineBuffers.AddOrUpdateEngineBuffer(BufferShaderPropertyId, _buffer);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public abstract void FillBuffer(in Entity entity, in EntityManager entityManager, in int index);

        public virtual void Resize(int newLength)
        {
            _buffer.Realloc((uint)newLength);
            _buffer.SetDebugName($"RB_{SourceType.Name}_{BufferShaderPropertyId.GetPropertyIdString()}");
        }

        public unsafe void CopyTo(in void* dst, in int offset, in int count)
        {
            Debug.Assert((count * ElementSize + offset * ElementSize) <= AllocationSize);
            var ptr = (byte*)_buffer.HostPtr + (offset * ElementSize);
            Buffer.MemoryCopy(ptr, dst, count * ElementSize, count * ElementSize);
        }

        protected SwapChainBuffer<T> ConvertToGenericBuffer<T>() where T :unmanaged
        {

            if (_buffer is not SwapChainBuffer<T> generic)
            {
                generic = _buffer.ConvertToGeneric<T>();
                _buffer = generic;
                EngineBuffers.AddOrUpdateEngineBuffer(BufferShaderPropertyId, _buffer);
            }
            return generic;
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
            _buffer.Dispose();
            GC.ReRegisterForFinalize(this);
        }

        public void WriteFromHost()
        {
            _buffer.SetBuffersDirty(true);
            _buffer.WriteFromHostToActiveBuffer();
        }
    }

    public abstract class RenderBuffer<T, U> : RenderBuffer where T : IComponent where U : unmanaged
    {
        protected readonly T _defaultSource = default;
        protected readonly U _defaultElement = default;
        private SwapChainBuffer<U> _asElementBuffer;

        public override int SourceTypeComponentId => _defaultSource.Id;

        public T DefaultSource => _defaultSource;
        public U DefaultElement =>  _defaultElement;

        public unsafe RenderBuffer(int shaderPropertyId) : base(typeof(T), typeof(U), shaderPropertyId, (uint)sizeof(U))
        {
            ConvertToGenericBuffer();
        }

        public unsafe RenderBuffer(int shaderPropertyId, T defaultSource) : base(typeof(T), typeof(U), shaderPropertyId, (uint)sizeof(U))
        {
            _defaultSource = defaultSource;
            ConvertToGenericBuffer();
        }

        public unsafe RenderBuffer(int shaderPropertyId,U defaultElement) : base(typeof(T), typeof(U), shaderPropertyId, (uint)sizeof(U))
        {
            _defaultElement = defaultElement;
            ConvertToGenericBuffer();
        }

        public unsafe RenderBuffer(int shaderPropertyId, T defaultSource, U defaultElement) : base(typeof(T), typeof(U), shaderPropertyId, (uint)sizeof(U))
        {
            _defaultSource = defaultSource;
            _defaultElement = defaultElement;
            ConvertToGenericBuffer();
        }

        private void ConvertToGenericBuffer()
        {
            _asElementBuffer = ConvertToGenericBuffer<U>();
        }

        public override void Resize(int newLength)
        {
            base.Resize(newLength);
            ConvertToGenericBuffer();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override void FillBuffer(in Entity entity, in EntityManager entityManager, in int index)
        {
            var component = entityManager.GetComponent(entity,SourceTypeComponentId);
            var data = GetData(component);
            _asElementBuffer.HostBuffer[index] = data;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public virtual U GetData(IComponent component)
        {
            return component is T instance ? GetData(instance) : DefaultElement;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public abstract U GetData(T component);
    }

}
