using BepuUtilities.Collections;
using BepuUtilities.Memory;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using VECS.LowLevel;
using VECS.Threading;
using Vortice.Vulkan;

namespace VECS
{

    public static class RenderGraph
    {
        // assumed render targets

        public static readonly string MainColourAttachment = "MainColourAttachment";
        public static readonly string MainDepthAttachment = "MainDepthAttachment";
        public static readonly string PostProcessingColourAttachment = "PostProcessingColourAttachment";

        private static readonly Dictionary<string, RenderTargetDefinition> ResourceDefinitions = [];
        private static readonly Dictionary<string, RenderTarget> Resources = [];
        private static readonly List<string> MatchScreenSize = [];
        private static readonly List<RenderPass> Passes = [];
        private static List<int> ExecutionOrder = [];

        private static bool Recompile = true;


        private static readonly HashSet<string> RemovePasses = [];
        private static readonly HashSet<string> DisabledPasses = [];
        private static readonly Dictionary<PassCategory, ExecutionVariant> _cachedExecutionVariants = [];


#if DEBUG
        private static string[] ExecutionOrderEnglish;
#endif

        public static RenderTarget GetResource(string name)
        {
            Resources.TryGetValue(name, out RenderTarget rt);
            return rt;
        }

        public static bool TryGetResource(string name, out RenderTarget resource)
        {
            resource = GetResource(name);
            return resource != null;
        }

        public static bool GetResourceDefinition(string name, out RenderTargetDefinition rt)
        {
            return ResourceDefinitions.TryGetValue(name,out  rt);
        }

        public static void RemoveResource(string name)
        {
            Resources.Remove(name);
        }

        public static void AddResource(RenderTargetDefinition renderTargetDef)
        {
            if (renderTargetDef.TargetDisplay != -1)
            {
                MatchScreenSize.Add(renderTargetDef.Name);
            }
            ResourceDefinitions[renderTargetDef.Name] = renderTargetDef;
        }

        public static void AddResource(string name, RenderTarget renderTarget)
        {
            Resources[name] = renderTarget;
        }

        public static RenderTarget GetOrCreateResource(string name, VkExtent2D extent)
        {

            var attachment = GetResource(name);

            if (GetResourceDefinition(name, out var rtDef))
            {
                attachment = IRenderer.CreateOrUpdateRT(attachment, rtDef, extent);
            }

            AddResource(name, attachment);

            return attachment;
        }
        public static bool AlwaysRun(RendererFrameInfo frameInfo)
        {
            return true;
        }

        public static void AddPass(RenderPass pass)
        {
            Passes.Add(pass);
            Recompile = true;
        }

        public static void RecreateAttachments(int display, VkExtent2D extent)
        {
            foreach (var item in Resources)
            {
                if(item.Value.TargetDisplay == display)
                {
                    IRenderer.UpdateRT(Resources[item.Key], extent);
                }
            }

            foreach (var item in ResourceDefinitions)
            {
                if(!Resources.ContainsKey(item.Key))
                {
                    if (item.Value.TargetDisplay == display)
                    {
                        Resources[item.Key] = IRenderer.CreateOrUpdateRT(null, item.Value, extent);
                    }
                }
            }

        }

        private struct InOutOp
        {
            public VkImageLayout ActualInputOp;
            public VkImageLayout InputOp;
            public VkImageLayout PreExecuteOp;
            public VkImageLayout PostExecuteOp;

            public InOutOp()
            {
                ActualInputOp = VkImageLayout.Undefined;
                InputOp = VkImageLayout.Undefined;
                PreExecuteOp = VkImageLayout.Undefined;
                PostExecuteOp = VkImageLayout.Undefined;
            }
        }

        private class ExecutionVariant
        {
            public readonly PassCategory CategoryFlags;
            public int GroupCount;
            public int[] LocalExecutePass = [];
            public bool[] Skip = [];
            private bool _everBuiltBarriers = false;
            public InOutOp[][] LocalExecuteOps;

            private readonly Dictionary<string, int> _attachmentFrequency = [];
            private readonly Dictionary<string, VkImageLayout> _endLayouts = [];

            public ExecutionVariant(PassCategory categoryFlags)
            {
                CategoryFlags = categoryFlags;
                Rebuild();
            }

            public void Rebuild()
            {
                List<int> localExecutePass = [];
                PassCategory lastCategory = PassCategory.None;
                GroupCount = 0;
                for (int i = 0; i < ExecutionOrder.Count; i++)
                {
                    int passIndex = ExecutionOrder[i];
                    var pass = Passes[passIndex];
                    if ((CategoryFlags & pass.PassCategory) == 0) continue;
                    if (pass.PassCategory != lastCategory)
                    {
                        lastCategory = pass.PassCategory;
                        GroupCount++;
                    }
                    localExecutePass.Add(passIndex);
                }
                Array.Resize(ref Skip, localExecutePass.Count);
                Array.Resize(ref LocalExecutePass, localExecutePass.Count);
                Array.Resize(ref LocalExecuteOps, localExecutePass.Count);
                localExecutePass.CopyTo(LocalExecutePass);

                for (int i = 0; i < LocalExecuteOps.Length; i++)
                {
                    LocalExecuteOps[i] = new InOutOp[Passes[LocalExecutePass[i]].Attachments.Count];
                }

                _everBuiltBarriers = false;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public RenderPass GetPass(int index)
            {
                return Passes[LocalExecutePass[index]];
            }

            public int UpdateExecutingPasses(RendererFrameInfo frameInfo)
            {
                int runningPasses = 0;
                bool rebuildBarriers = false || !_everBuiltBarriers;
                for (int i = 0; i < LocalExecutePass.Length; i++)
                {
                    var pass = Passes[LocalExecutePass[i]];
                    var skip = DisabledPasses.Contains(pass.Name) || !pass.HasCommands(new(frameInfo, VkCommandBuffer.Null));
                    if (skip != Skip[i])
                    {
                        Skip[i] = skip;
                        rebuildBarriers = true;
                    }
                    if (!skip)
                    {
                        runningPasses++;
                    }
                }

                if (rebuildBarriers)
                {
                    BuildMemoryBarriers();
                }

                for (int i = 0; i < LocalExecutePass.Length; i++)
                {
                    if (Skip[i]) continue;
                    var imageOps = LocalExecuteOps[i];

                    for (int j = 0; j < imageOps.Length; j++)
                    {
                        if (imageOps[j].InputOp != VkImageLayout.Undefined)
                        {
                            imageOps[j].ActualInputOp = imageOps[j].InputOp;
                        }
                        else if (TryGetResource(Passes[LocalExecutePass[i]].Attachments[j].AttachmentResourceName, out var rt))
                        {
                            imageOps[j].ActualInputOp = rt.Target.First.ImageLayout;
                        }
                        else
                        {
                            throw new InvalidOperationException("Cannot get initial image layout");
                        }
                    }
                }
                return runningPasses;
            }

            private void BuildMemoryBarriers()
            {
                _attachmentFrequency.Clear();
                _endLayouts.Clear();
                for (int i = 0; i < LocalExecutePass.Length; i++)
                {
                    if (Skip[i]) continue;
                    Passes[LocalExecutePass[i]].Attachments.ForEach(attachment =>
                    {
                        if (!_attachmentFrequency.TryAdd(attachment.AttachmentResourceName, 1))
                        {
                            _attachmentFrequency[attachment.AttachmentResourceName]++;
                        }
                        _endLayouts.TryAdd(attachment.AttachmentResourceName, VkImageLayout.Undefined);
                    });
                }

                for (int i = 0; i < LocalExecutePass.Length; i++)
                {
                    if (Skip[i]) continue;
                    List<RenderPassAttachmentUsageInfo> attachments = Passes[LocalExecutePass[i]].Attachments;
                    Passes[LocalExecutePass[i]].ImageMemoryBarrierStackSize = 0;
                    var attachmentOps = LocalExecuteOps[i];
                    Array.Clear(attachmentOps);
                    for (int j = 0; j < attachments.Count; j++)
                    {
                        string RTName = attachments[j].AttachmentResourceName;
                        var inOutOps = attachmentOps[j];
                        if (TryGetResource(RTName, out var resource))
                        {
                            Passes[LocalExecutePass[i]].ImageMemoryBarrierStackSize += resource.Target.ImageCount;
                        }
                        if (_attachmentFrequency[RTName] == 1)
                        {
                            inOutOps.InputOp = _endLayouts[RTName];
                            _endLayouts[RTName] =
                                inOutOps.PreExecuteOp =
                                    _endLayouts[RTName] == VkImageLayout.Undefined
                                        ? attachments[j].InputLayoutExpectations
                                        : VkImageLayout.Undefined;
                            if (attachments[j].OutputLayout != VkImageLayout.Undefined && attachments[j].OutputLayout != inOutOps.PreExecuteOp)
                            {
                                _endLayouts[attachments[j].AttachmentResourceName] = inOutOps.PostExecuteOp = attachments[j].OutputLayout;
                            }
                        }
                        else
                        {
                            var currentLayout = _endLayouts[RTName];
                            inOutOps.InputOp = currentLayout;
                            var inputLayout = attachments[j].InputLayoutExpectations;
                            var outputLayout = attachments[j].OutputLayout;
                            outputLayout = outputLayout == VkImageLayout.Undefined ? inputLayout : outputLayout;
                            if (inputLayout != VkImageLayout.Undefined && currentLayout != inputLayout)
                            {
                                currentLayout = inOutOps.PreExecuteOp = inputLayout;
                            }

                            var nextOccurrence = GetNextPassWithAttachment(i, RTName);
                            if (nextOccurrence.AttachmentResourceName != null)
                            {
                                if (nextOccurrence.InputLayoutExpectations != outputLayout)
                                {
                                    outputLayout = nextOccurrence.InputLayoutExpectations;
                                }
                            }

                            if (outputLayout != VkImageLayout.Undefined && outputLayout != currentLayout)
                            {
                                currentLayout = inOutOps.PostExecuteOp = outputLayout;
                            }
                            _endLayouts[RTName] = currentLayout;
                        }
                        attachmentOps[j] = inOutOps;
                        Debug.Assert(_endLayouts[RTName] != VkImageLayout.Undefined, "Render target used in pass has potentially undefined layout");
                    }
                }
                _everBuiltBarriers = true;
            }

            private RenderPassAttachmentUsageInfo GetNextPassWithAttachment(int index, string attachment)
            {
                for (int i = index + 1; i < LocalExecutePass.Length; i++)
                {
                    if (Skip[i]) continue;
                    var nextAttachment = Passes[LocalExecutePass[i]].Attachments.FirstOrDefault(a => a.AttachmentResourceName == attachment);
                    if (nextAttachment.AttachmentResourceName == null) continue;
                    return nextAttachment;
                }
                return default;
            }

            public void SetAttachmentsToEndLayouts()
            {
                foreach (var item in _endLayouts)
                {
                    TryGetResource(item.Key, out var target);
                    target.Target.SetImageLayoutSilent(item.Value);
                }
            }
        }

        public static ulong Execute(RendererFrameInfo frameInfo, ulong semaphoreOffset, PassCategory category = PassCategory.All)
        {
            if (Recompile) Compile();

            ExecutionVariant passVariant = GetOrCreatePassVariant(category);

            int passesToExecute = passVariant.UpdateExecutingPasses(frameInfo);
            if (passesToExecute == 0) return 0;
            Span<int> passIndices = stackalloc int[passesToExecute];
            Span<Vector2Int> categoryGroups = stackalloc Vector2Int[passVariant.GroupCount];
            GetExecutablePasses(passVariant, passIndices, categoryGroups, passesToExecute, out int groups);

            passVariant.SetAttachmentsToEndLayouts();

            var localExecutePass = passVariant.LocalExecutePass;

            for (int i = 0; i < groups; i++)
            {
                var groupRange = categoryGroups[i];
                for (int j = groupRange.X; j < groupRange.X + groupRange.Y; j++)
                {
                    int index = passIndices[j];
                    ExecutePass(passVariant.GetPass(index), passVariant.LocalExecuteOps[index], frameInfo);
                }
            }
            return 0;
        }

        private static ExecutionVariant GetOrCreatePassVariant(PassCategory category)
        {
            if (!_cachedExecutionVariants.TryGetValue(category, out var passVariant))
            {
                _cachedExecutionVariants.Add(category, passVariant = new(category));
            }

            return passVariant;
        }

        public unsafe static ulong ExecuteParallel(RendererFrameInfo frameInfo, ulong semaphoreOffset, out Task waiter, PassCategory category = PassCategory.All)
        {
            if (Recompile) Compile();
            ExecutionVariant passVariant = GetOrCreatePassVariant(category);
            waiter = null;
            int passesToExecute = passVariant.UpdateExecutingPasses(frameInfo);
            if (passesToExecute == 0) return 0;
            passVariant.SetAttachmentsToEndLayouts();
            waiter = Task.Run(() =>
            {
                int* passIndices = stackalloc int[passesToExecute];
                Vector2Int* categoryGroups = stackalloc Vector2Int[passVariant.GroupCount];

                GetExecutablePasses(passVariant, new(passIndices, passesToExecute), new(categoryGroups, passVariant.GroupCount), passesToExecute, out int groups);

                var localExecutePass = passVariant.LocalExecutePass;

                VkCommandBuffer* submissions = stackalloc VkCommandBuffer[groups];

                Execute(frameInfo, semaphoreOffset, passVariant, passIndices, categoryGroups, groups, submissions);
                Playback(semaphoreOffset, groups, submissions);

            });
            return 1;// (ulong)groups;
        }

        private static unsafe void Execute(RendererFrameInfo frameInfo, ulong semaphoreOffset, ExecutionVariant passVariant, int* passIndices, Vector2Int* categoryGroups, int groups, VkCommandBuffer* submissions)
        {
            Application.ParallelForWaitNow(groups, (workerIndex, i) =>
            {
                submissions[i] = ExecutePassGroup(passVariant, categoryGroups[i], passIndices, semaphoreOffset, (uint)i, new(frameInfo, VkCommandBuffer.Null, workerIndex));
            });
        }

        private static unsafe void Playback(ulong semaphoreOffset, int groups, VkCommandBuffer* submissions)
        {
            var commandBuffer = GraphicsDevice.GetPrimaryCommandBuffer();
            GraphicsDevice.BeginPrimaryCommandBuffer(commandBuffer);
            GraphicsDevice.ExecuteSecondaryCommandBuffers(commandBuffer, new(submissions,groups));
            // for (int i = 0; i < groups; i++)
            // {
            //     GraphicsDevice.ExecuteSecondaryCommandBuffers(commandBuffer, [submissions[i]]);
            // }
            GraphicsDevice.DeviceAPI.vkEndCommandBuffer(commandBuffer);
            AdvancedSubmission.EnqueueGraphicsQueue(commandBuffer, Presenter.SemaphoreValue, semaphoreOffset, semaphoreOffset + 1, "");
        }

        private static unsafe VkCommandBuffer ExecutePassGroup(ExecutionVariant passVariant, Vector2Int groupRange, int* passIndices, ulong semaphoreOffset, uint iteration, RendererFrameInfo frameInfo)
        {
            var commandBuffer = GraphicsDevice.GetSecondaryCommandBuffer();


            GraphicsDevice.BeginSecondaryCommandBuffer(commandBuffer);
            GraphicsDevice.SetObjectName(VkObjectType.CommandBuffer, commandBuffer.Handle, $"{passVariant.CategoryFlags} Group {iteration} Cmd Buffer");
            GraphicsDevice.BeginLabelCmd(commandBuffer, $"{passVariant.CategoryFlags} Group {iteration}");
            
            frameInfo = new(frameInfo, commandBuffer);
            BufferPool bufferPool = Application.ThreadDispatcher.GetThreadMemoryPool(frameInfo.WorkerThreadIndex);

            QuickDictionary<int, VkImageLayout, IntEqualityComparer> localBarrierTracker = new(5, bufferPool);

            for (int i = groupRange.X; i < groupRange.X + groupRange.Y; i++)
            {
                int index = passIndices[i];
                var imageOps = passVariant.LocalExecuteOps[index];
                var pass = passVariant.GetPass(index);
                GetLocalBarrierTracker(pass, imageOps, bufferPool, ref localBarrierTracker);
                ExecutePrimaryPerPass(pass, imageOps, localBarrierTracker, frameInfo);
                localBarrierTracker.Clear();
            }

            GraphicsDevice.EndLabelCmd(commandBuffer);

            GraphicsDevice.DeviceAPI.vkEndCommandBuffer(commandBuffer).CheckResult("Failed to end command buffer!");
            

            localBarrierTracker.Dispose(bufferPool);
            return commandBuffer;
        }

        private static void GetExecutablePasses(ExecutionVariant passVariant, Span<int> passIndices, Span<Vector2Int> categoryGroups, int passesToExecute, out int groupCount)
        {
            int localPassesToExecute = 0;
            groupCount = -1;
            PassCategory lastCategory = PassCategory.None;
            var localExecutePasses = passVariant.LocalExecutePass;
            for (int i = 0; i < localExecutePasses.Length; i++)
            {
                if (passVariant.Skip[i]) continue;
                if (Passes[localExecutePasses[i]].PassCategory != lastCategory)
                {
                    lastCategory = Passes[localExecutePasses[i]].PassCategory;
                    groupCount++;
                    categoryGroups[groupCount].X = localPassesToExecute;
                    categoryGroups[groupCount].Y = 1;
                }
                else
                {
                    categoryGroups[groupCount].Y++;
                }
                passIndices[localPassesToExecute++] = i;
            }
            groupCount++;
            Debug.Assert(passesToExecute == localPassesToExecute);
        }

        private static QuickDictionary<int, VkImageLayout, IntEqualityComparer> GetLocalBarrierTracker(RenderPass pass, InOutOp[] imageOps, BufferPool memoryPool)
        {
            QuickDictionary<int, VkImageLayout, IntEqualityComparer> localBarrierTracker = new(imageOps.Length, memoryPool);
            GetLocalBarrierTracker(pass,imageOps,memoryPool,ref localBarrierTracker);
            return localBarrierTracker;
        }

        private static void GetLocalBarrierTracker(RenderPass pass, InOutOp[] imageOps, BufferPool memoryPool, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> localBarrierTracker)
        {
            for (int i = 0; i < imageOps.Length; i++)
            {
                if (TryGetResource(pass.Attachments[i].AttachmentResourceName, out var rt))
                {
                    for (int j = 0; j < rt.Target.ImageCount; j++)
                    {
                        localBarrierTracker.Add(rt.Target.GetTexture(j).Hash, imageOps[i].ActualInputOp, memoryPool);
                    }
                }
                else
                {
                    throw new KeyNotFoundException("Unable to find required render attachment resource!");
                }
            }
        }

        private static void ExecutePass(RenderPass pass, InOutOp[] imageOps, RendererFrameInfo frameInfo)
        {
            var commandBuffer = frameInfo.CommandBuffer;

            GraphicsDevice.BeginLabelCmd(commandBuffer, pass.Name);

            Span<VkImageMemoryBarrier2> imageBarriers = stackalloc VkImageMemoryBarrier2[pass.ImageMemoryBarrierStackSize];
            BufferPool bufferPool = Application.ThreadDispatcher.GetThreadMemoryPool(frameInfo.WorkerThreadIndex);

            var localBarrierTracker = GetLocalBarrierTracker(pass, imageOps, bufferPool);


            int imageBarrierCount = GetMemoryBarriers(pass, imageOps, imageBarriers, localBarrierTracker, false);

            MemoryBarrierHelper.ImageMemoryBarrier(commandBuffer, imageBarriers[..imageBarrierCount]);

            pass.ExecuteFunc(new(frameInfo, commandBuffer), ref localBarrierTracker);

            imageBarriers.Clear();

            imageBarrierCount = GetMemoryBarriers(pass, imageOps, imageBarriers, localBarrierTracker, true);

            MemoryBarrierHelper.ImageMemoryBarrier(commandBuffer, imageBarriers[..imageBarrierCount]);
            localBarrierTracker.Dispose(bufferPool);
            GraphicsDevice.EndLabelCmd(commandBuffer);
        }

        private static void ExecutePrimaryPerPass(RenderPass pass, InOutOp[] imageOps, QuickDictionary<int, VkImageLayout, IntEqualityComparer> localBarrierTracker, RendererFrameInfo frameInfo)
        {
            var commandBuffer = frameInfo.CommandBuffer;
            GraphicsDevice.BeginLabelCmd(commandBuffer, pass.Name);

            Span<VkImageMemoryBarrier2> imageBarriers = stackalloc VkImageMemoryBarrier2[pass.ImageMemoryBarrierStackSize];

            int imageBarrierCount = GetMemoryBarriers(pass, imageOps, imageBarriers, localBarrierTracker, false);

            MemoryBarrierHelper.ImageMemoryBarrier(commandBuffer, imageBarriers[..imageBarrierCount]);

            pass.ExecuteFunc(new(frameInfo, commandBuffer), ref localBarrierTracker);

            imageBarriers.Clear();

            imageBarrierCount = GetMemoryBarriers(pass, imageOps, imageBarriers, localBarrierTracker, true);

            MemoryBarrierHelper.ImageMemoryBarrier(commandBuffer, imageBarriers[..imageBarrierCount]);

            GraphicsDevice.EndLabelCmd(commandBuffer);
        }

        private static int GetMemoryBarriers(RenderPass pass, InOutOp[] imageOps, Span<VkImageMemoryBarrier2> imageBarriers, QuickDictionary<int, VkImageLayout, IntEqualityComparer> localBarrierTracker, bool output)
        {
            int imageBarrierCount = 0;
            for (int i = 0; i < pass.Attachments.Count; i++)
            {
                var a = pass.Attachments[i];
                var layout = output ? imageOps[i].PostExecuteOp : imageOps[i].PreExecuteOp;
                if (layout != VkImageLayout.Undefined && TryGetResource(a.AttachmentResourceName, out var resource))
                {
                    imageBarrierCount += resource.Target.GetImageLayoutBarrierAuto(imageBarriers.Slice(imageBarrierCount, resource.Target.ImageCount), ref localBarrierTracker, layout);
                    resource.Target.SetImageLayoutSilent(ref localBarrierTracker, layout);
                }
            }

            return imageBarrierCount;
        }

        public static List<int> Compile(List<RenderPass> passes)
        {
            List<int> localExecutionOrder = new(passes.Count);
            List<int>[] dependencies = new List<int>[passes.Count];
            List<int>[] dependents = new List<int>[passes.Count];

            for (int i = 0; i < dependencies.Length; i++)
            {
                dependents[i] = [];
                dependencies[i] = [];
            }

            Dictionary<string, int> resourceWriters = [];
            DependencyDiscovery(dependencies, dependents, resourceWriters, passes);

            bool[] visited = new bool[passes.Count];
            bool[] inStack = new bool[passes.Count];

            SortExecution(dependents, visited, inStack, passes, localExecutionOrder);
            localExecutionOrder.Reverse();

#if DEBUG
            ExecutionOrderEnglish = new string[localExecutionOrder.Count];

            for (int i = 0; i < localExecutionOrder.Count; i++)
            {
                ExecutionOrderEnglish[i] = passes[localExecutionOrder[i]].Name;
            }

            Console.WriteLine("Logging RenderGraph execution order..");

            for (int i = 0; i < ExecutionOrderEnglish.Length; i++)
            {
                Console.WriteLine(ExecutionOrderEnglish[i]);
            }
#endif

            return localExecutionOrder;
        }

        public static void Compile()
        {
            if (RemovePasses.Count > 0)
            {
                for (int i = Passes.Count - 1; i >= 0; i--)
                {
                    if (RemovePasses.Contains(Passes[i].Name))
                    {
                        Passes.RemoveAt(i);
                    }
                }
                RemovePasses.Clear();
            }
            Passes.Sort((x, y)
                =>
            {
                var compare = y.PassCategory.CompareTo(x.PassCategory);
                //if (compare == 0) return x.DependantPasses.Count.CompareTo(y.DependantPasses.Count);
                return compare;
            });


            ExecutionOrder = Compile(Passes);
            Recompile = false;

            foreach (var item in _cachedExecutionVariants)
            {
                item.Value.Rebuild();
            }
        }

        private static void SortExecution(List<int>[] dependents, bool[] visited, bool[] inStack, List<RenderPass> passes, List<int> executionOrder)
        {
            void Visit(int node, List<int> executionOrder)
            {
                if (inStack[node])
                {
                    throw new Exception("Cycle detected in RenderGraph");
                }

                if (visited[node])
                {
                    return;
                }

                inStack[node] = true;
                dependents[node].ForEach(dependent => Visit(dependent, executionOrder));
                inStack[node] = false;
                visited[node] = true;
                executionOrder.Add(node);
            }

            for (int i = 0; i < passes.Count; i++)
            {
                if (!visited[i])
                {
                    Visit(i, executionOrder);
                }
            }
        }

        private static void DependencyDiscovery(List<int>[] dependencies, List<int>[] dependents, Dictionary<string, int> resourceWriters, List<RenderPass> passes)
        {
            for (int i = 0; i < passes.Count; i++)
            {
                var pass = passes[i];

                resourceWriters[pass.Name] = i;
            }

            for (int i = 0; i < passes.Count; i++)
            {
                var pass = passes[i];

                pass.DependantPasses.ForEach(input =>
                {
                    if (resourceWriters.TryGetValue(input, out var it))
                    {
                        dependencies[i].Add(it);
                        dependents[it].Add(i);
                    }
                });
            }
            for (int i = 0; i < Passes.Count; i++)
            {
                dependencies[i].Reverse();
                dependents[i].Reverse();
            }
        }

        internal static void RemovePass(string passName)
        {
            RemovePasses.Add(passName);
            Recompile = true;
        }

        internal static void DisablePass(string passName)
        {
            DisabledPasses.Add(passName);
        }

        internal static void EnablePass(string passName)
        {
            DisabledPasses.Remove(passName);
        }

        internal static void DisablePass(params string[] passes)
        {
            DisabledPasses.UnionWith(passes);
        }


        internal static void EnablePass(params string[] passes)
        {
            DisabledPasses.ExceptWith(passes);
        }

    }
}
