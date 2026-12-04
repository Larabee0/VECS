using SDL3;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using VECS.LowLevel;
using Vortice.Vulkan;

namespace VECS
{
    public static class PipelineRecreation
    {
        private class NewPipeline
        {
            public readonly VkPipeline VkPipeline;
            public readonly Pipeline Target;

            public NewPipeline(VkPipeline newVkPipeline, Pipeline target)
            {
                VkPipeline = newVkPipeline;
                Target = target;
            }
        }

        private class DisposePipeline
        {
            public readonly Pipeline Pipeline;
            public readonly VkPipeline VkPipeline;
            public readonly VkDescriptorSetLayout[] DescriptorSetLayouts;
            public ulong FrameIndex;

            public DisposePipeline(Pipeline pipeline, ulong i)
            {
                Pipeline = pipeline;
                VkPipeline = VkPipeline.Null;
                FrameIndex = i;
            }

            public DisposePipeline(VkPipeline pipeline, VkDescriptorSetLayout[] descriptorSetLayouts, ulong i)
            {
                Pipeline = null;
                VkPipeline = pipeline;
                DescriptorSetLayouts = descriptorSetLayouts;
                FrameIndex = i;
            }

            public void DisposeInternal()
            {
                Pipeline?.Dispose();

                if (VkPipeline.IsNotNull)
                {
                    GraphicsDevice.DeviceAPI.vkDestroyPipeline(VkPipeline);
                }
                if(DescriptorSetLayouts != null)
                {
                    for (int i = 0; i < DescriptorSetLayouts.Length; i++)
                    {
                        if(DescriptorSetLayouts[i] != VkDescriptorSetLayout.Null)
                        {
                            GraphicsDevice.DeviceAPI.vkDestroyDescriptorSetLayout(DescriptorSetLayouts[i]);
                        }
                    }
                }
            }
        }


        private readonly static ConcurrentQueue<Pipeline> _shaderChanged = new();

        private readonly static ConcurrentQueue<Pipeline> _recreationQueue = new();
        private readonly static List<Pipeline> _recreationList = [];

        private readonly static ConcurrentQueue<NewPipeline> _newPipelines = new();

        private readonly static ConcurrentQueue<DisposePipeline> _srcDisposalQueue = new();

        private readonly static List<DisposePipeline> _disposalList = [];

        private readonly static ConcurrentQueue<DisposePipeline> _dstDisposalQueue = new();

        private static Thread PipelineThread;
        private static CancellationTokenSource PipelineThreadCancel;
        private static AutoResetEvent _trigger;

        public static void Reset(bool stop = false)
        {
            if(PipelineThread != null)
            {
                PipelineThreadCancel.Cancel();
                _trigger.Set();
                PipelineThread.Join();
                PipelineThread = null;

                _trigger.Close();
            }

            if (!stop)
            {
                _trigger = new(false);
                PipelineThreadCancel = new();
                PipelineThread = new Thread(DoPipelineWork)
                {
                    Name = "VECS Pipeline Re-creation Thread",
                    IsBackground = true
                };
            }

            while (_recreationQueue.TryDequeue(out var recreate))
            {
                RecreatePipeline(recreate);
            }

            while(_newPipelines.TryDequeue(out var newPipes))
            {
                ReplacePipeline(newPipes);
            }

            while (_srcDisposalQueue.TryDequeue(out var cmd))
            {
                cmd?.DisposeInternal();
            }

            for (int i = _disposalList.Count - 1; i >= 0; i--)
            {
                _disposalList[i]?.DisposeInternal();
                _disposalList.RemoveAt(i);
            }

            while (_dstDisposalQueue.TryDequeue(out var cmd))
            {
                cmd?.DisposeInternal();
            }

            if (!stop)
            {
                PipelineThread.Start(PipelineThreadCancel);
            }
        }

        private static void ReplacePipeline(NewPipeline newPipes)
        {
            var oldPipeline = newPipes.Target.ReplacePipeline(newPipes.VkPipeline);
            _srcDisposalQueue.Enqueue(new(oldPipeline, null, 0));
        }

        private static void RecreatePipeline(Pipeline recreate)
        {

            ReplacePipeline(new(recreate.Recreate(), recreate));
        }
        
        private static unsafe void DoPipelineWork(object cancellationToken)
        {
            CancellationTokenSource token = (CancellationTokenSource)cancellationToken;
            while (!token.IsCancellationRequested)
            {
                _trigger.WaitOne();
                while (_dstDisposalQueue.TryDequeue(out var cmd))
                {
                    cmd?.DisposeInternal();
                }


                for (int i = _recreationList.Count - 1; i >= 0; i--)
                {
                    RecreatePipeline(_recreationList[i]);
                    _recreationList.RemoveAt(i);
                }
            }
        }

        public static void EnqueueForDisposal(Pipeline graphicsPipeline)
        {
            _srcDisposalQueue.Enqueue(new(graphicsPipeline, 0));
        }

        public static void EnqueueForDisposal(VkPipeline pipeline, VkDescriptorSetLayout[] descriptorSetLayouts)
        {
            _srcDisposalQueue.Enqueue(new(pipeline, descriptorSetLayouts, 0));
        }

        public static void EnqueueForRecreation(Pipeline graphicsPipeline)
        {
            _recreationQueue.Enqueue(graphicsPipeline);
        }

        public static void EnqueueShaderChanged(Pipeline graphicsPipeline)
        {
            _shaderChanged.Enqueue(graphicsPipeline);
        }

        public static bool PlaybackShaderChangeCommands()
        {
            if (_shaderChanged.IsEmpty) return false;
            HashSet<Pipeline> pipelines = [];
            while (_shaderChanged.TryDequeue(out var pipeline))
            {
                pipelines.Add(pipeline);
            }

            foreach (var pipeline in pipelines)
            {
                pipeline.Reinitialise();
            }
            return true;
        }

        public static void PlaybackRecreation()
        {
            if (_recreationQueue.IsEmpty)
            {
                return;
                
            }
            _recreationList.EnsureCapacity(_recreationQueue.Count);

            while (_recreationQueue.TryDequeue(out var pipe))
            {
                _recreationList.Add(pipe);
            }
            _trigger.Set();
        }

        public static void PlaybackDisposalCommands()
        {
            for (int i = _disposalList.Count - 1; i >= 0; i--)
            {
                if (Presenter.FrameCount > _disposalList[i].FrameIndex)
                {
                    _dstDisposalQueue.Enqueue(_disposalList[i]);
                    _disposalList.RemoveAt(i);
                }
            }

            if (!_srcDisposalQueue.IsEmpty)
            {
                _disposalList.EnsureCapacity(_srcDisposalQueue.Count);
            }

            while (_srcDisposalQueue.TryDequeue(out var cmd))
            {
                cmd.FrameIndex = Presenter.FrameCount + SwapChain.MAX_CONCURRENT_FRAMES_UINT + 1;
                _disposalList.Add(cmd);
            }
        }

        public static void PlaybackNewPipelines()
        {
            while(_newPipelines.TryDequeue(out var result))
            {
                ReplacePipeline(result);
            }
        }
    }
}
