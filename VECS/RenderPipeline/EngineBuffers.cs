using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using VECS.ECS;
using VECS.ECS.Presentation;
using Vortice.Vulkan;

namespace VECS
{
    public static class EngineBuffers
    {
        private const VkBufferUsageFlags BufferUsageFlags = VkBufferUsageFlags.StorageBuffer;

        internal static SwapChainBuffer<CameraData> CameraDataBuffer;


        private static SwapChainBuffer LightingInfoBuffer;
        internal static SwapChainBuffer<DirectionalLightShadowUniform> DirectionalLightShadowBuffer;
        internal static SwapChainBuffer<DirectionalLightUniform> DirectionalLightBuffer;
        internal static SwapChainBuffer<PointLightUniform> PointLightBuffer;
        internal static SwapChainBuffer<SpotLightUniform> SpotLightBuffer;


        internal static SwapChainBuffer<CubeReflectionUniform> CubeReflectionBuffer;

        internal static SwapChainBuffer<Matrix4x4> DirectionalLightMatsBuffer;
        internal static SwapChainBuffer<Matrix4x4> PointLightMatsBuffer;
        internal static SwapChainBuffer<Matrix4x4> SpotLightMatsBuffer;
        internal static SwapChainBuffer<Matrix4x4> TetrahedronPointLightMatsBuffer;
        internal static SwapChainBuffer<Vector4> TetrahedronPointLightPlanesBuffer;

        internal readonly static ConcurrentDictionary<int, SwapChainBuffer> _engineBuffers = new();

        public static SwapChainBuffer TryGetBuffer(int propertyId)
        {
            _engineBuffers.TryGetValue(propertyId, out var buffer);
            return buffer;
        }

        public static void AddEngineBuffer(int propertyId, SwapChainBuffer buffer)
        {
            if(!_engineBuffers.TryAdd(propertyId, buffer))
            {
                throw new ArgumentException($"Key {propertyId} already exists in the engine buffers dictionary, use UpdateEngineBuffer to replace it");
            }
        }

        public static void UpdateEngineBuffer(int propertyId, SwapChainBuffer buffer)
        {
            if(!_engineBuffers.TryGetValue(propertyId, out var existing) || !_engineBuffers.TryUpdate(propertyId, buffer, existing))
            {
                throw new KeyNotFoundException($"Key {propertyId} has no buffer associated with it, use AddEngineBuffer to add it");
            }
            Pipeline._descriptorReWrite = true;
        }

        public static void AddOrUpdateEngineBuffer(int propertyId, SwapChainBuffer buffer)
        {
            _engineBuffers.AddOrUpdate(propertyId,buffer, (key, value) =>
            {
                if (!value.IsDisposed)
                {
                    value.Dispose();
                }
                return buffer;
            });
        }

        public static void RemoveEngineBuffer(int propertyId, bool disposeAfterRemove = true)
        {
            if(_engineBuffers.TryRemove(propertyId, out var buffer) && disposeAfterRemove)
            {
                buffer.Dispose();
            }
        }

        public static unsafe void Init()
        {
            CameraDataBuffer = new(Presenter.MAX_CAMERAS * 20, BufferUsageFlags, true);

            LightingInfoBuffer = new(1, GPUBufferExtensions.GetAlignment((uint)sizeof(LightingInfo), VkBufferUsageFlags.UniformBuffer), VkBufferUsageFlags.UniformBuffer, true);
            DirectionalLightShadowBuffer = new(Presenter.MAX_CAMERAS * 20, BufferUsageFlags, true);
            DirectionalLightBuffer = new(10, BufferUsageFlags, true);
            PointLightBuffer = new(PointLightShadows.MAX_POINT_LIGHT_SHADOW_CASTERS, BufferUsageFlags, true);
            SpotLightBuffer = new(SpotLightShadows.MAX_SPOT_LIGHT_SHADOW_CASTERS, BufferUsageFlags, true);

            CubeReflectionBuffer = new(1, BufferUsageFlags, true);

            DirectionalLightMatsBuffer = new(Presenter.MAX_CAMERAS * 20 * DirectionalLightShadows.MAX_CASCADE_COUNT, BufferUsageFlags, true);
            PointLightMatsBuffer = new(PointLightShadows.MAX_POINT_LIGHT_SHADOW_CASTERS * 6, BufferUsageFlags, true);
            SpotLightMatsBuffer = new(SpotLightShadows.MAX_SPOT_LIGHT_SHADOW_CASTERS, BufferUsageFlags, true);
            TetrahedronPointLightMatsBuffer = new(PointLightShadows.MAX_POINT_LIGHT_SHADOW_CASTERS * 4, BufferUsageFlags, true);
            TetrahedronPointLightPlanesBuffer = new(PointLightShadows.MAX_POINT_LIGHT_SHADOW_CASTERS * 12, BufferUsageFlags, true);

            CubeReflectionBuffer.SetDebugName("CubeReflectionBuffer");

            CameraDataBuffer.SetDebugName("CameraDataBuffer");

            LightingInfoBuffer.SetDebugName("LightingInfoBuffer");
            DirectionalLightShadowBuffer.SetDebugName("DirectionalLightShadowBuffer");
            DirectionalLightBuffer.SetDebugName("DirectionalLightBuffer");
            PointLightBuffer.SetDebugName("PointLightBuffer");
            SpotLightBuffer.SetDebugName("SpotLightBuffer");

            DirectionalLightMatsBuffer.SetDebugName("DirectionalLightMatsBuffer");
            PointLightMatsBuffer.SetDebugName("PointLightMatsBuffer");
            SpotLightMatsBuffer.SetDebugName("SpotLightMatsBuffer");
            TetrahedronPointLightMatsBuffer.SetDebugName("TetrahedronPLMatsBuffer");
            TetrahedronPointLightPlanesBuffer.SetDebugName("TetrahedronPLPlanesBuffer");

            AddEngineBuffer(ShaderProperties.CameraDataId, CameraDataBuffer);

            AddEngineBuffer(ShaderProperties.CubeReflectionProbesId, CubeReflectionBuffer);

            AddEngineBuffer(ShaderProperties.LightingInfoId, LightingInfoBuffer);
            AddEngineBuffer(ShaderProperties.DirectionalLightsBufferId, DirectionalLightBuffer);
            AddEngineBuffer(ShaderProperties.DirectionalLightShadowBufferId, DirectionalLightShadowBuffer);
            AddEngineBuffer(ShaderProperties.PointLightsBufferId, PointLightBuffer);
            AddEngineBuffer(ShaderProperties.SpotLightsBufferId, SpotLightBuffer);

            AddEngineBuffer(ShaderProperties.DirShadowMatsId, DirectionalLightMatsBuffer);
            AddEngineBuffer(ShaderProperties.PLShadowMatsId, PointLightMatsBuffer);
            AddEngineBuffer(ShaderProperties.SLShadowMatsId, SpotLightMatsBuffer);
            AddEngineBuffer(TetrahedronPointShadows.TetrahedronPLMatsId, TetrahedronPointLightMatsBuffer);
            AddEngineBuffer(TetrahedronPointShadows.TetrahedronPLPlanesId, TetrahedronPointLightPlanesBuffer);
        }

        public static void UpdateCameras(EntityManager entityManager, int frameIndex)
        {
            var cameras = entityManager.GetAllEntitiesWithComponent<Camera>();
            if (cameras == null) return;
            var cameraCount = Math.Min(cameras.Count, Presenter.MAX_CAMERAS);
            Camera camera;
            CameraOrthographic orthCam;
            for (int i = 0; i < cameraCount; i++)
            {
                var entity = cameras[i];
                camera = entityManager.GetComponent<Camera>(entity);
                
                if (entityManager.HasComponent<CameraOrthographic>(entity, out var signature))
                {
                    orthCam = entityManager.GetComponent<CameraOrthographic>(signature);
                    CameraDataBuffer.HostBuffer[camera.CameraIndex] = new(camera, orthCam);
                }
                else
                {
                    CameraDataBuffer.HostBuffer[camera.CameraIndex] = new(camera);
                }
            }

            CameraDataBuffer.SetBuffersDirty(true);
            GPUBufferExtensions.WriteFromHostDelayed(CameraDataBuffer, frameIndex);
        }

        public static unsafe LightingInfo UpdateLights(EntityManager entityManager, int frameIndex)
        {
            LightingInfo lightingInfo = default;
            
            if(entityManager.GetComponent(Presenter.Instance.FrameInfoEntity, out DirectionalLightFrameInfo dirFrameInfo))
            {
                lightingInfo.NumDirectionalLights = dirFrameInfo.DirectionalLightCount;
                lightingInfo.NumDirectionalLightShadows = dirFrameInfo.DirectionalLightShadowCount;
            }

            if (entityManager.GetComponent(Presenter.Instance.FrameInfoEntity, out PointLightFrameInfo plFrameInfo))
            {
                lightingInfo.NumPointLights = plFrameInfo.PointLightCount;
                lightingInfo.NumPointLightShadows = plFrameInfo.PointLightShadowCount;
            }

            if(entityManager.GetComponent(Presenter.Instance.FrameInfoEntity, out SpotLightFrameInfo slFrameInfo))
            {
                lightingInfo.NumSpotLightShadows = slFrameInfo.SpotLightShadowCount;
                lightingInfo.NumSpotLights = slFrameInfo.SpotLightCount;
            }

            Buffer.MemoryCopy(&lightingInfo, LightingInfoBuffer.HostPtr, LightingInfoBuffer.InstanceSize32, sizeof(LightingInfo));
            LightingInfoBuffer.SetBuffersDirty(true);
            GPUBufferExtensions.WriteFromHostDelayed(LightingInfoBuffer, frameIndex);
            GPUBufferExtensions.WriteFromHostDelayed(DirectionalLightBuffer, frameIndex);
            return lightingInfo;
        }

        public static void CleanUp()
        {
            CameraDataBuffer.Dispose();
            CubeReflectionBuffer.Dispose();
            DirectionalLightShadowBuffer.Dispose();
            LightingInfoBuffer.Dispose();
            DirectionalLightBuffer.Dispose();
            PointLightBuffer.Dispose();
            SpotLightBuffer.Dispose();

            DirectionalLightMatsBuffer.Dispose();
            PointLightMatsBuffer.Dispose();
            SpotLightMatsBuffer.Dispose();
            TetrahedronPointLightMatsBuffer.Dispose();
            TetrahedronPointLightPlanesBuffer.Dispose();

            _engineBuffers.Clear();
        }
    }
}
