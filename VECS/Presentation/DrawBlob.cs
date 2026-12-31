using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
#if DEBUG
using System.Threading;
#endif
using VECS.ECS;
using VECS.ECS.Presentation;
using VECS.LowLevel;
using Vortice.Vulkan;

namespace VECS
{ 
    public static partial class DrawBlob
    {
        private static RenderBuffer[] _renderBuffers;

        public static RenderBuffer[] RenderBuffers => _renderBuffers;

        private static Entity[] _entities = [];
        private static MeshMaterialReference[] _materialInfo = [];
        private static VECSDrawIndexIndirectCommand[] _indirectCmdSrc = [];
        private static MeshTaskCommand[] _indirectCmdMeshTaskSrc = [];

        private static SwapChainBuffer<VECSDrawIndexIndirectCommand> _indirectCmdBuffer;
        internal static SwapChainBuffer<MeshIndirectDraw> _indirectTaskBuffer;
        internal static SwapChainBuffer<MeshTaskCommand> _meshTaskCommands;
        internal static SwapChainBuffer _meshTaskCullLocalData;

        private static DrawQueueBase[] _queues = [];

        private readonly static Dictionary<int, DrawQueueBase> _queueLookup = [];

        private static int _entityCount;
        public static void Reset()
        {
            List<Type> renderBufferTypes = typeof(RenderBuffer).AllSubclassesNonAbstract();
            

            if (_renderBuffers != null)
            {
                for (int i = 0; i < _renderBuffers.Length; i++)
                {
                    _renderBuffers[i].Dispose();
                }
                _entityCount = 0;
            }

            _renderBuffers = new RenderBuffer[renderBufferTypes.Count];

            for (int i = 0; i < renderBufferTypes.Count; i++)
            {
                _renderBuffers[i] = (RenderBuffer)Activator.CreateInstance(renderBufferTypes[i]);
            }

            if (GraphicsDevice.MeshShading && _meshTaskCommands == null)
            {
                ShaderProperties.IgnoreUnFoundShaderProperties.Add("taskCommands".GetShaderPropertyId());
                _meshTaskCommands = new(1,
                        VkBufferUsageFlags.TransferDst |
                        VkBufferUsageFlags.TransferSrc |
                        VkBufferUsageFlags.IndirectBuffer |
                        VkBufferUsageFlags.StorageBuffer,
                        true);
                _meshTaskCommands.SetDebugName("MeshTaskCommands");
                _ = new SwapChainBufferAsset("MeshTaskCommands", _meshTaskCommands);
                EngineBuffers.AddOrUpdateEngineBuffer("taskCommands".GetShaderPropertyId(), _meshTaskCommands);
                ShaderProperties.IgnoreUnFoundShaderProperties.Add("meshTaskCullData".GetShaderPropertyId());
                if (_meshTaskCullLocalData == null)
                {
                    _meshTaskCullLocalData = new(1, 400, VkBufferUsageFlags.StorageBuffer, false, false);
                    _meshTaskCullLocalData.SetDebugName("MeshTaskLocalCullInfo");
                    _ = new SwapChainBufferAsset("MeshTaskLocalCullInfo", _meshTaskCullLocalData);
                    EngineBuffers.AddOrUpdateEngineBuffer("meshTaskCullData".GetShaderPropertyId(), _meshTaskCullLocalData);
                }
            }
            FrustumCull.Init();

            GC.Collect();
        }

        public static void CleanUp()
        {
            if (_renderBuffers != null)
            {
                for (int i = 0; i < _renderBuffers.Length; i++)
                {
                    _renderBuffers[i].Dispose();
                }
            }
        }

        internal static void AddQueue(DrawQueueBase queue)
        {
            if (_queueLookup.ContainsKey(queue.Hash)) return;

            _queueLookup.Add(queue.Hash, queue);

            Array.Resize(ref _queues, _queues.Length + 1);

            _queues[^1] = queue;
        }

        internal static void RemoveQueue(DrawQueueBase queue)
        {
            if (!_queueLookup.ContainsKey(queue.Hash)) return;

            _queueLookup.Remove(queue.Hash);

            _queues = new DrawQueueBase[_queueLookup.Count];

            int i = 0;
            foreach (var item in _queueLookup.Values)
            {
                _queues[i] = item;
                i++;
            }
        }

        public static void RebuildOrUpdate(EntityManager entityManager, List<Entity> entities)
        {
            if(_entityCount != entities.Count)
            {
                RebuildStructure(entityManager, entities);
            }
            
            UpdateDynamicData(entityManager);
        }

        public static void RebuildStructure(EntityManager entityManager, List<Entity> entities)
        {
            if (_queues.Length == 0) return;
            _entityCount = entities.Count;
            for (int i = 0; i < _renderBuffers.Length; i++)
            {
                _renderBuffers[i].Resize(_entityCount);
            }

            Array.Resize(ref _entities, _entityCount);
            Array.Resize(ref _materialInfo, _entityCount);
            Array.Resize(ref _indirectCmdSrc, _entityCount);
            Array.Resize(ref _indirectCmdMeshTaskSrc, _entityCount);

            for (int j = 0; j < _queues.Length; j++)
            {
                _queues[j].Reset();
            }
#if DEBUG
            for (int i = 0; i < _entityCount; i++)
            {
                CopyEntityData(entityManager, entities, i);
            }
#else
            Application.ParallelForWaitNow(_entityCount, (i) =>
            {
                CopyEntityData(entityManager, entities, i);
            });
#endif
            int totalDraws = 0;

            for (int j = 0; j < _queues.Length; j++)
            {
                totalDraws += _queues[j].ResizeQueue(totalDraws);
            }

            if (totalDraws == 0) return;

            if (_indirectCmdBuffer == null)
            {
                _indirectCmdBuffer = new((uint)totalDraws,
                        VkBufferUsageFlags.TransferDst |
                        VkBufferUsageFlags.TransferSrc |
                        VkBufferUsageFlags.IndirectBuffer |
                        VkBufferUsageFlags.StorageBuffer,
                        true);
                _indirectCmdBuffer.SetDebugName("IndirectCommandBuffer");
                _ = new SwapChainBufferAsset("IndirectCommandBuffer", _indirectCmdBuffer);
            }
            else
            {
                _indirectCmdBuffer.Realloc((uint)totalDraws);
                _indirectCmdBuffer.SetDebugName("IndirectCommandBuffer");
            }
            if (GraphicsDevice.MeshShading)
            {
                if (_meshTaskCommands == null)
                {
                    _meshTaskCommands = new((uint)totalDraws,
                            VkBufferUsageFlags.TransferDst |
                            VkBufferUsageFlags.TransferSrc |
                            VkBufferUsageFlags.StorageBuffer,
                            true);
                    _meshTaskCommands.SetDebugName("MeshTaskCommands");
                    _ = new SwapChainBufferAsset("MeshTaskCommands", _meshTaskCommands);


                    EngineBuffers.AddOrUpdateEngineBuffer("taskCommands".GetShaderPropertyId(), _meshTaskCommands);
                }
                else
                {
                    _meshTaskCommands.Realloc((uint)totalDraws);
                    _meshTaskCommands.SetDebugName("MeshTaskCommands");
                }
            }

#if DEBUG

            for (int i = 0; i < _entityCount; i++)
            {
                var frozenData = _materialInfo[i];

                for (int j = 0; j < _queues.Length; j++)
                {
                    _queues[j].AddToQueue(in frozenData);
                }
            }
#else
            Application.ParallelForWaitNow(_entityCount, (i) =>
            {
                var frozenData = _materialInfo[i];

                for (int j = 0; j < _queues.Length; j++)
                {
                    _queues[j].AddToQueue(in frozenData);
                }
            });
#endif
            int batchCount = 0;
            var hostBufferMeshTask = GraphicsDevice.MeshShading ? _meshTaskCommands.HostBuffer : [];
#if DEBUG
            var hostBuffer = _indirectCmdBuffer.HostBuffer;
            for (int j = 0; j < _queues.Length; j++)
            {
                batchCount += SortAndBuild(hostBuffer, hostBufferMeshTask, j);
                
            }
#else
            Application.ParallelForWaitNow(_queues.Length, (i) =>
            {
                Interlocked.Add(ref batchCount,SortAndBuild( _indirectCmdBuffer.HostBuffer, GraphicsDevice.MeshShading ? _meshTaskCommands.HostBuffer : [], i));
            });
#endif
            if (GraphicsDevice.MeshShading)
            {
                if (_indirectTaskBuffer == null)
                {
                    _indirectTaskBuffer = new((uint)batchCount,
                            VkBufferUsageFlags.TransferDst |
                            VkBufferUsageFlags.TransferSrc |
                            VkBufferUsageFlags.IndirectBuffer |
                            VkBufferUsageFlags.StorageBuffer,
                            true);
                    _ = new SwapChainBufferAsset("IndirectCommandBufferMeshTask", _indirectTaskBuffer);

                    _indirectTaskBuffer.SetDebugName("IndirectCommandBufferMeshTask");

                    EngineBuffers.AddOrUpdateEngineBuffer("indirectTaskCommands".GetShaderPropertyId(), _indirectTaskBuffer);
                }
                else
                {
                    _indirectTaskBuffer.Realloc((uint)batchCount);
                    _indirectTaskBuffer.SetDebugName("IndirectCommandBufferMeshTask");
                }

                for (int i = 0, accumulator = 0; i < _queues.Length; accumulator = _queues[i].DrawCount, i++)
                {
                    _queues[i].PopulateIndirectTaskBuffer(accumulator, _indirectTaskBuffer.HostBuffer.Slice(accumulator, _queues[i].DrawCount), hostBufferMeshTask.Slice(_queues[i].CommandOffset, _queues[i].CommandCount));
                }
            }

            for (int i = 0; i < SwapChain.MAX_CONCURRENT_FRAMES; i++)
            {
                GPUBufferExtensions.WriteFromHostDelayed(_indirectCmdBuffer, i);
                if (GraphicsDevice.MeshShading)
                {
                    GPUBufferExtensions.WriteFromHostDelayed(_meshTaskCommands, i);
                    GPUBufferExtensions.WriteFromHostDelayed(_indirectTaskBuffer, i);
                }
            }
        }

        private static int SortAndBuild(Span<VECSDrawIndexIndirectCommand> hostBuffer, Span<MeshTaskCommand> hostBufferMeshTask, int i)
        {
            var queue = _queues[i];
            queue.SortQueuePhaseOne();
            queue.BuildCommandBuffers(_indirectCmdSrc, hostBuffer.Slice(queue.CommandOffset, queue.CommandCount));
            if (GraphicsDevice.MeshShading)
            {
                queue.BuildCommandBuffers(_indirectCmdMeshTaskSrc, hostBufferMeshTask.Slice(queue.CommandOffset, queue.CommandCount));
            }
            queue.SetMaterialBufferRegions();
            return queue.DrawCount;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void CopyEntityData(EntityManager entityManager, List<Entity> entities, int i)
        {
            var entity = entities[i];
            var meshData = entityManager.GetComponent<DirectSubMeshIndex>(entity);
            var matProvider = entityManager.GetComponent<MaterialProviderComponent>(entity);
            var frozenData = AssetDataBase<MaterialProvider>.GetHashed(matProvider.Value).GetFrozen(i, meshData.Combined);
            var directMesh = AssetDataBase<DirectMesh>.GetHashed(meshData.Hash);
            _indirectCmdSrc[i] = directMesh.SubMeshInfos[meshData.SubMesh].IndirectDrawCmd;
            _indirectCmdSrc[i].firstInstance = (uint)i;
            _indirectCmdSrc[i].absMatrixIndex = (uint)i;
            _indirectCmdSrc[i].layerFlags = matProvider.LayerFlags;

            if (GraphicsDevice.MeshShading)
            {
                _indirectCmdMeshTaskSrc[i].AbsMatrixIndex = (uint)i;
                _indirectCmdMeshTaskSrc[i].MeshletStartIndex = (uint)directMesh.SubMeshMeshletInfos[meshData.SubMesh].MeshletOffset;
                _indirectCmdMeshTaskSrc[i].MeshletCount = (uint)directMesh.SubMeshMeshletInfos[meshData.SubMesh].MeshletCount;
                _indirectCmdMeshTaskSrc[i].VertexStartIndex = (uint)directMesh.SubMeshMeshletInfos[meshData.SubMesh].VertexOffset;
                _indirectCmdMeshTaskSrc[i].TriangleStartIndex = (uint)directMesh.SubMeshMeshletInfos[meshData.SubMesh].TriangleOffset;
                _indirectCmdMeshTaskSrc[i].LayerFlags = matProvider.LayerFlags;
            }
            _entities[i] = entity;
            _materialInfo[i] = frozenData;

            for (int j = 0; j < _queues.Length; j++)
            {
                _queues[j].IncrementQueueCount(in frozenData);
            }
        }


        internal static void SetAlphaClipping(Material variant, Material alphaClipping)
        {
            var tex = variant.AlphaTexture ?? EngineTextures.White;
            alphaClipping.SetTexture("alphaSampler".GetShaderPropertyId(), tex);
            alphaClipping.SetFloat("alphaProps.alphaThreshold".GetShaderPropertyId(), variant.AlphaCutOff);
            alphaClipping.SetFloat("alphaProps.alphaTiling".GetShaderPropertyId(), 1);

            alphaClipping.CullMode = VkCullModeFlags.None;
            alphaClipping.OverrideCullMode = true;
        }


        public static void UpdateDynamicData(EntityManager entityManager)
        {
            Application.ParallelForWaitNow(_entityCount, i =>
            {
                Entity entityMat = _entities[i];

                for (int j = 0; j < _renderBuffers.Length; j++)
                {
                    _renderBuffers[j].FillBuffer(entityMat, entityManager, i);
                }
            });
            for (int j = 0; j < _renderBuffers.Length; j++)
            {
                _renderBuffers[j].WriteFromHost();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Execute(DrawQueueBase queue, VkCommandBuffer commandBuffer, int pushConstantIndex, VkCullModeFlags cullMode, DrawMode drawMode = DrawMode.All)
        {
            queue.ExecuteDraws(_indirectCmdBuffer,commandBuffer, pushConstantIndex, cullMode, drawMode);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Execute<T>(DrawQueueBase queue, VkCommandBuffer commandBuffer, Span<T> pushConstantBuffer, VkCullModeFlags cullMode, DrawMode drawMode = DrawMode.All) where T : unmanaged
        {
            queue.ExecuteDraws(_indirectCmdBuffer, commandBuffer, pushConstantBuffer, cullMode, drawMode);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Execute(int queueId, VkCommandBuffer commandBuffer, int pushConstantIndex, VkCullModeFlags cullMode, DrawMode drawMode = DrawMode.All)
        {
            if (!_queueLookup.TryGetValue(queueId, out var queue)) return;
            Execute(queue, commandBuffer, pushConstantIndex, cullMode, drawMode);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void Execute<T>(int queueId, VkCommandBuffer commandBuffer, Span<T> pushConstantBuffer, VkCullModeFlags cullMode, DrawMode drawMode = DrawMode.All) where T : unmanaged
        {
            if (!_queueLookup.TryGetValue(queueId, out var queue)) return;
            Execute(queue, commandBuffer, pushConstantBuffer, cullMode, drawMode);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool Cull(DrawQueueBase queue, VkCommandBuffer commandBuffer, CullData cullData, DrawMode drawMode = DrawMode.All)
        {
            drawMode = drawMode.NormalizeForMeshShading();
            if (drawMode == DrawMode.None) return false;
            if (GraphicsDevice.MeshShading && (DrawMode.Mesh | drawMode) == drawMode)
            {
                GraphicsDevice.BeginLabelCmd(commandBuffer, $"Culling {queue.Label}");
                bool cullRun = false;
                if((DrawMode.Vertex | drawMode) == drawMode)
                {
                    cullRun |= queue.Cull(commandBuffer, cullData, _indirectCmdBuffer);
                }
                cullRun |= queue.Cull(commandBuffer, cullData, _indirectTaskBuffer);
                GraphicsDevice.EndLabelCmd(commandBuffer);
                return cullRun;
            }
            else
            {
                return queue.Cull(commandBuffer, cullData, _indirectCmdBuffer);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool Cull(int queueId, VkCommandBuffer commandBuffer, CullData cullData, DrawMode drawMode = DrawMode.All)
        {
            if (!_queueLookup.TryGetValue(queueId, out var queue)) return false;
            return Cull(queue, commandBuffer, cullData, drawMode);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool HasDrawItems(int queueId)
        {
            if (_queueLookup.TryGetValue(queueId, out var queue) && queue.CommandCount > 0) return true;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool HasDrawItems(int queueId, DrawMode drawMode)
        {
            if (_queueLookup.TryGetValue(queueId, out var queue) && queue.CommandCount > 0)
            {
                return (queue.HasVertexShaders && (DrawMode.Vertex | drawMode) == drawMode) || (queue.HasMeshShaders && (DrawMode.Mesh | drawMode) == drawMode);
            }
            return false;
        }

        internal static void SetTargetCamera(int queueId, int cameraIndex)
        {
            if (!_queueLookup.TryGetValue(queueId, out var queue)) return;
            SetTargetCamera(queue, cameraIndex);
        }

        internal static void SetTargetCamera(DrawQueueBase queue, int cameraIndex)
        {
            queue.SetTargetCamera(cameraIndex);
        }
    }
}
