//#define PARALLEL_GLOBAL_MAPS
#define PARALLEL_SECONDARY_VIEWS
#define PARALLEL_MAIN_CAMERA
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using VECS.ECS;
using VECS.ECS.Presentation;
using VECS.LowLevel;
using VECS.UI;
using Vortice.Vulkan;

namespace VECS
{
    public class Presenter<T> : Presenter where T : IRenderer
    {
        public T ImplementingRenderer => (T)_renderer;

        public Presenter() : base()
        {
        }

        public override void Dispose()
        {
            GC.SuppressFinalize(this);
            base.Dispose();
            GC.ReRegisterForFinalize(this);
        }

        protected override IRenderer CreateRenderer()
        {
            return Activator.CreateInstance<T>();
            
        }
    }


    public abstract class Presenter : IDisposable 
    {
        public const int MAX_CAMERAS = 10;

        public static Presenter Instance { get; private set; }
        
        private int _frameToWaitOn = 0;
        private static bool _isFrameStarted = false;
        protected IRenderer _renderer;
        private IMGUI _imgui;
        private static ulong _frameCount;

        public static readonly int Display0Src = "Display_0".GetShaderPropertyId();

        private static ulong _framesSinceSwapChainRecreation = 0;

        public static VkFormat MainColourFormat => Instance._renderer.MainColourFormat;
        public static VkFormat PostProcessingColourFormat => Instance._renderer.PostProcessingColourFormat;
        public static VkFormat DepthFormat => Instance._renderer.DepthFormat;
        public static VkFormat StencilFormat => Instance._renderer.StencilFormat;

        private static readonly Dictionary<int, Texture> _outputTextures = [];
        private static readonly Dictionary<int, bool> _outputWrittenThisFrame = [];
        private static readonly HashSet<int> _outputTexturesWithMipMaps = [];

        internal Action PostPresentationUpdate;
        internal Action<int> PreGraphicsPipe;
        internal static Action OnSwapChainRecreation;
        internal static Action<RendererFrameInfo> RenderCallBack;
        public static ulong FrameCount => _frameCount;

        public Entity FrameInfoEntity;

        public IRenderer Renderer =>_renderer;
        public static bool IsRendering => _isFrameStarted;
        public static int FrameIndex => _isFrameStarted ? SwapChain.FrameIndex : 0;
        public static int NextFrameIndex => _isFrameStarted ? SwapChain.NextFrame : 0;

        public static ulong SemaphoreValue => _isFrameStarted ? SwapChain.SemaphoreValue : 0;
        public static ulong NextSemaphoreValue => _isFrameStarted ? SwapChain.NextSemaphoreValue : 0;

        public static bool NewSwapChain { get; private set; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SetCameraViewportScissor(RendererFrameInfo frameInfo)
        {
            SetCameraViewportScissor(frameInfo.CommandBuffer, frameInfo.CameraInfo);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SetCameraViewportScissor(VkCommandBuffer commandBuffer, RendererFrameInfo frameInfo)
        {
            SetCameraViewportScissor(commandBuffer, frameInfo.CameraInfo);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SetCameraViewportScissor(VkCommandBuffer commandBuffer, CameraOutput cameraOutput)
        {
            GraphicsDevice.DeviceAPI.vkCmdSetViewport(commandBuffer, 0, cameraOutput.Viewport);
            GraphicsDevice.DeviceAPI.vkCmdSetScissor(commandBuffer, 0, cameraOutput.Scissor);
        }

        public Presenter()
        {
            Instance = this;
            PipelineRecreation.Reset();
            RenderGraph.AddResource(new
                (
                    "Display_0_Output_Tex",
                    VkFormat.R8G8B8A8Unorm,
                    0,
                    VkImageUsageFlags.Storage | VkImageUsageFlags.TransferSrc | VkImageUsageFlags.TransferDst,
                    new(0, 0, 0, 1)
                )
            );
            RecreateSwapChain();

        }

        protected abstract IRenderer CreateRenderer();
        private bool minimisedState = false;
        private void RecreateSwapChain()
        {
            if (!minimisedState)
            {
                SDL3WindowManager.WaitForResizeEvents();
                DrawBlob.Reset();
                ComputePipeline.UpdateComputeShaders();
                GraphicsPipeline.UpdateMaterials();
            }
            if (!SwapChain.SwapChainInitialised)
            {
                SwapChainInit.Init();
                GraphicsDevice.DeviceWaitIdle();
                _renderer = CreateRenderer();
                _renderer.PostCreate();
                _imgui = new(SDL3WindowManager.MainWindow);
                EnginePipes.Load();
                SwapChain.GraphicsCallBack += GraphicsPipe;
            }
            else
            {
                if (!minimisedState)
                {
                    SwapChain.FinishTimelineWorkers(true);
                    GraphicsDevice.DeviceWaitIdle();
                }
                var oldSwapChain = SwapChain.MainSwapChainData;
                if (!SwapChainInit.Replace(minimisedState))
                {
                    minimisedState = true;
                    return;
                }
                else
                {
                    minimisedState = false;
                    SwapChain.RecreateSwapChain = false;
                }
                if (!SwapChain.CompareSwapFormats(oldSwapChain))
                {
                    throw new Exception("Swap chain image(or depth) format has changed!");
                }
                _renderer.ScreenSizeChanged();
                GraphicsDevice.FreeCommandBuffers();
                GraphicsDevice.DeviceWaitIdle();

            }
            _framesSinceSwapChainRecreation = 0;
            SDL3WindowManager.ResetWindowResized();
            SwapChain.StartTimelineWorkers();
            OnSwapChainRecreation?.Invoke();
            Console.WriteLine(SwapChain.ExtentAspectRatio);
            InternalSwapChainRecreate();
        }

        private static void InternalSwapChainRecreate()
        {
            var display0Target = RenderGraph.GetResource("Display_0_Output_Tex");
            AddOrUpdateOutputTexture(Display0Src, display0Target.Target.First);
        }

        public static void AddOrUpdateOutputTexture(int textureId, Texture texture)
        {
            if (_outputTextures.TryGetValue(textureId, out var current) && current == texture) return;
            
            _outputTexturesWithMipMaps.Remove(textureId);
            _outputTextures[textureId] = texture;
            
            if (texture.MipMapCount > 1)
            {
                _outputTexturesWithMipMaps.Add(textureId);
            }
        }

        /// <summary>
        /// Called before the first frame by <see cref="Application.Start"/>
        /// 
        /// Configures the global descriptors.
        /// 
        /// Sets the FrameInfo entity, which contains the screen aspect ratio
        /// This is required by <see cref="CameraSystem"/> for a perspective camera.
        /// That data is only accessible from the SwapChain class, so that entity is owned and updated by this class.
        /// </summary>
        public void Start()
        {
            FrameInfoEntity = World.DefaultWorld.EntityManager.CreateEntity("FrameInfo");

            var frameInfo = new FrameInfo()
            {
                screenAspect = SwapChain.ExtentAspectRatio
            };

            World.DefaultWorld.EntityManager.AddComponent(FrameInfoEntity, frameInfo);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Rect CreateViewportRectForCamera(float width, float height, Rect cameraRect)
        {
            return new(width * cameraRect.X, height * cameraRect.Y, width * cameraRect.Width, height * cameraRect.Height);
        }


        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static VkViewport CreateViewport(Rect rect, float minDepth = 0, float maxDepth = 1)
        {
            return CreateViewport(rect.X, rect.Y, rect.Width, rect.Height, minDepth, maxDepth);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static VkViewport CreateViewport(float x, float y, float width, float height, float minDepth = 0, float maxDepth = 1)
        {
            return new()
            {
                x = x,
                y = height - y,
                width = width,
                height = -height,
                minDepth = minDepth,
                maxDepth = maxDepth,
            };
        }

        private static RendererFrameInfo CreateRendererFrameInfo(float deltaTime, int targetCamera, VkCommandBuffer mainCommandBuffer, LightingInfo lightingInfo, float nearPlane, Matrix4x4 projectionMatrix, Matrix4x4 viewMatrix, CullModeFlags cullMode = CullModeFlags.Frustum | CullModeFlags.Distance)
        {
            CullData cullData = new(RenderLayer.All, RenderLayer.OnlyShadow, cullMode, Vector4.Zero,nearPlane, projectionMatrix, viewMatrix)
            {
                ProjectionOffset = (ushort)targetCamera,
                ProjectionSelect = 0,
                LayerCount = 1
            };
            return new RendererFrameInfo(
                targetCamera,
                deltaTime,
                mainCommandBuffer,
                cullData,
                lightingInfo);
        }

        private static RendererFrameInfo CreateRendererFrameInfoForCamera(float deltaTime, int cameraIndex, VkCommandBuffer commandBuffer, Camera camera, LightingInfo lightingInfo)
        {

            return CreateRendererFrameInfo(deltaTime, cameraIndex, commandBuffer, lightingInfo, camera.ClipNear, camera.ProjectionMatrix, camera.ViewMatrix, camera.CullMode);
        }

        private static void UpdateCamerasDefaultWorld(int frameIndex)
        {
            if (World.DefaultWorld != null)
            {
                EngineBuffers.UpdateCameras(World.DefaultWorld.EntityManager, frameIndex);
            }
        }

        private static Entity GetMainCamera(out int cameraCount, out Camera mainCamera)
        {
            cameraCount = 0;
            var mainCameraIndex = -1;
            mainCamera = default;
            if (World.DefaultWorld != null)
            {
                var entityManager = World.DefaultWorld.EntityManager;

                var cameras = entityManager.GetAllEntitiesWithComponent<Camera>();
                if (cameras != null)
                {
                    cameraCount = Math.Min(cameras.Count, MAX_CAMERAS);

                    for (int i = 0; i < cameraCount; i++)
                    {
                        var entity = cameras[i];
                        if (mainCameraIndex == -1 && entityManager.HasComponent<MainCamera>(entity))
                        {
                            mainCameraIndex = i;
                        }
                    }
                    mainCameraIndex = Math.Max(mainCameraIndex,0);
                    mainCamera = entityManager.GetComponent<Camera>(cameras[mainCameraIndex]);
                    
                    return cameras[mainCameraIndex];
                }

            }
            return Entity.Null;
        }

        private static Entity GetCamera(int cameraIndex, out Camera camera)
        {
            camera = default;
            if (World.DefaultWorld != null)
            {
                var entityManager = World.DefaultWorld.EntityManager;

                var cameras = entityManager.GetAllEntitiesWithComponent<Camera>();
                if (cameras != null)
                {
                    cameraIndex = Math.Min(cameraIndex, MAX_CAMERAS);

                    cameraIndex = Math.Max(cameraIndex, 0);
                    camera = entityManager.GetComponent<Camera>(cameras[cameraIndex]);

                    return cameras[cameraIndex];
                }

            }
            return Entity.Null;
        }

        private static CameraOutput GetCameraInfo(EntityManager entityManager, Entity entity)
        {
            CameraOutput output = default;
            if (entityManager.HasComponent<CameraOutputOverride>(entity, out var signature))
            {
                var cameraOutputOverride = entityManager.GetComponent<CameraOutputOverride>(signature);
                if(cameraOutputOverride.TargetTexture == Display0Src)
                {
                    cameraOutputOverride.TargetTexture = 0;
                }
                if (cameraOutputOverride.TargetTexture != 0)
                {
                    Texture outputRT = null;
                    switch (cameraOutputOverride.OutputType)
                    {
                        case OutputType.Tex2D:
                            outputRT = AssetDataBase<Texture2D>.GetHashed(cameraOutputOverride.TargetTexture);
                            break;
                        case OutputType.TexCube:
                            outputRT = AssetDataBase<CubeMap>.GetHashed(cameraOutputOverride.TargetTexture);
                            break;
                    }

                    output.Scissor = new(0, 0, (uint)outputRT.Width, (uint)outputRT.Height);

                    var rect = CreateViewportRectForCamera(outputRT.Width, outputRT.Height, cameraOutputOverride.ViewportRect);

                    output.Viewport = CreateViewport(rect, 0, 1);

                    AddOrUpdateOutputTexture(cameraOutputOverride.TargetTexture, outputRT);
                }
                else
                {
                    cameraOutputOverride.DisplayIndex = Math.Max(0, cameraOutputOverride.DisplayIndex);
                    Debug.Assert(cameraOutputOverride.DisplayIndex < SwapChain.SwapChainsForPresent.Length);
                    var targetDisplay = SwapChain.SwapChainsForPresent[cameraOutputOverride.DisplayIndex];

                    output.Scissor = targetDisplay.Scissor;

                    var rect = CreateViewportRectForCamera(targetDisplay.SwapChainExtent.width, targetDisplay.SwapChainExtent.height, cameraOutputOverride.ViewportRect);

                    output.Viewport = CreateViewport(rect, targetDisplay.Viewport.minDepth, targetDisplay.Viewport.maxDepth);

                }

                output.CameraInfo = cameraOutputOverride;

            }
            else
            {
                output.Scissor = SwapChain.MainSwapChainData.Scissor;
                output.Viewport = SwapChain.MainSwapChainData.Viewport;
                output.CameraInfo = new()
                {
                    ViewportRect =new(0, 0, 1, 1),
                    TargetTexture = 0,
                    DisplayIndex = 0,
                    OutputType = OutputType.Tex2D
                };
            }

            return output;
        }

        private static LightingInfo GetDefaultWorldLighting(int frameIndex)
        {
            LightingInfo lightingInfo = default;
            if (World.DefaultWorld != null)
            {
                var entityManager = World.DefaultWorld.EntityManager;
                lightingInfo = EngineBuffers.UpdateLights(entityManager, frameIndex);
            }

            return lightingInfo;
        }

        /// <summary>
        /// Update the screen aspect ratio entity with the current aspect ratio.
        /// </summary>
        /// <param name="entityManager"></param>
        public void UpdateEntityFrameInfo(EntityManager entityManager)
        {
            var info = entityManager.GetComponent<FrameInfo>(FrameInfoEntity);
            info.screenAspect = SwapChain.ExtentAspectRatio;
            entityManager.SetComponent(FrameInfoEntity, info);
        }
        
        public void Present()
        {
            _imgui.Update();
            if (InputManager.Instance.GetKeyUp(SDL3.SDL_Keycode.F10))
            {
                SDL3WindowManager.UpdatePresentMode( SwapChain.PresentMode == VkPresentModeKHR.Immediate ? VkPresentModeKHR.Mailbox : VkPresentModeKHR.Immediate);
                SwapChain.RecreateSwapChain = true;
            }
            ShaderCompiler.PlaybackRecompileCmds();
            // acquire swap chain image
            _isFrameStarted = BeginFrame();
            if (_isFrameStarted)
            {
                World.DefaultWorld.OnPrePresent();
                _renderer.PrePresent();

                UpdateEntityFrameInfo(World.DefaultWorld.EntityManager);
                // kill off buffers
                ShaderPipelineLayout.PlayBackDisposalCmds();
                ShaderModule.PlayBackDisposalCmds();

                GPUBufferExtensions.PlaybackDisposeCmds();
                TextureExtensions.PlayBackDisposeCmds();
                // wait for workers to submit

                _frameToWaitOn = SwapChain.NextFrame;
                AdvancedSubmission.TriggerFrameFinished();
                PipelineRecreation.PlaybackRecreation();


                PostPresentationUpdate?.Invoke();

                _isFrameStarted = false;
                _renderer.PostRender();
                //Console.WriteLine("Frame {0}", FrameCount);
                _frameCount++;
                _framesSinceSwapChainRecreation++;
            }
        }

        private readonly Queue<Task> GraphicsPipeWaiters = new();

        private void GraphicsPipe(int imageIndex)
        {
            Debug.Assert(GraphicsPipeWaiters.Count == 0);
            ulong nextSemaphoreWait = (ulong)TimelineGuide.StartQueue;
            VkCommandBuffer commandBuffer = VkCommandBuffer.Null;
            if (TextureExtensions.AnyPendingTextureCommand() || GPUBufferExtensions.AnyPendingTextureCommand())
            {
                commandBuffer = GraphicsDevice.GetPrimaryCommandBuffer();
                GraphicsDevice.SetObjectName(VkObjectType.CommandBuffer, commandBuffer.Handle, "Pre-Render_Cmd_Buffer");
                GraphicsDevice.BeginPrimaryCommandBuffer(commandBuffer);

                GPUBufferExtensions.PlaybackAllBufferCmds(commandBuffer);
                TextureExtensions.PlaybackAllTextureCommand(commandBuffer);
                GraphicsDevice.DeviceAPI.vkEndCommandBuffer(commandBuffer);
                AdvancedSubmission.EnqueueGraphicsQueue(commandBuffer, SemaphoreValue, nextSemaphoreWait, nextSemaphoreWait + 1, "Pre-Render Asset Cmds");
                nextSemaphoreWait++;
            }


            PreGraphicsPipe?.Invoke(FrameIndex);

            ComputePipeline.UpdateComputeShaders();
            GraphicsPipeline.UpdateMaterials();

            if (PipelineRecreation.PlaybackShaderChangeCommands())
            {
                GraphicsPipeline.UpdateMaterials();
            }

            AuxiliaryCommandBufferManager.Update();
            float deltaTime = Time.DeltaTime;
            NewSwapChain = _framesSinceSwapChainRecreation < SwapChain.MAX_CONCURRENT_FRAMES_UINT;
            LightingInfo lightingInfo = GetDefaultWorldLighting(FrameIndex);
            UpdateCamerasDefaultWorld(FrameIndex);
            var mainCameraEntity = GetMainCamera(out int cameraCount, out Camera mainCamera);
#if PARALLEL_GLOBAL_MAPS
            if (RenderCallback != null)
            {
                commandBuffer = GraphicsDevice.GetPrimaryCommandBuffer();
                GraphicsDevice.SetObjectName(VkObjectType.CommandBuffer, commandBuffer.Handle, "Render_Callback_Cmd_Buffer");
                GraphicsDevice.BeginPrimaryCommandBuffer(commandBuffer);
            }
#else

            commandBuffer = GraphicsDevice.GetPrimaryCommandBuffer();
            GraphicsDevice.SetObjectName(VkObjectType.CommandBuffer, commandBuffer.Handle, "Render_CallBack_FixedMap_Cmd_Buffer");
            GraphicsDevice.BeginPrimaryCommandBuffer(commandBuffer);
#endif
            RendererFrameInfo mainCameraFrameInfo = CreateRendererFrameInfoForCamera(deltaTime, mainCamera.CameraIndex, commandBuffer, mainCamera, lightingInfo);
            var mainCameraInfo = GetCameraInfo(World.DefaultWorld.EntityManager, mainCameraEntity);
            mainCameraFrameInfo = new(mainCameraFrameInfo, mainCameraInfo);
            RenderCallBack?.Invoke(mainCameraFrameInfo);
#if PARALLEL_GLOBAL_MAPS
            nextSemaphoreWait += RenderGraph.ExecuteParallel(mainCameraFrameInfo, nextSemaphoreWait, out Task fixedMapWaiter, PassCategory.GlobalMap);
            GraphicsPipeWaiters.Enqueue(fixedMapWaiter);
#else
            nextSemaphoreWait += RenderGraph.Execute(mainCameraFrameInfo, nextSemaphoreWait, PassCategory.GlobalMap);
#endif
#if PARALLEL_GLOBAL_MAPS
            if (RenderCallback != null)
            {
                GraphicsDevice.DeviceAPI.vkEndCommandBuffer(commandBuffer);
                AdvancedSubmission.EnqueueGraphicsQueue(commandBuffer, SemaphoreValue, nextSemaphoreWait, nextSemaphoreWait+1, "Render Callback Cmds");
                nextSemaphoreWait++;
            }
#else
            GraphicsDevice.DeviceAPI.vkEndCommandBuffer(commandBuffer);
            AdvancedSubmission.EnqueueGraphicsQueue(commandBuffer, SemaphoreValue, nextSemaphoreWait, nextSemaphoreWait+1, "Render CallBack Cmds");
            nextSemaphoreWait++;
#endif

            if (cameraCount > 1)
            {
                commandBuffer = GraphicsDevice.GetPrimaryCommandBuffer();
                GraphicsDevice.SetObjectName(VkObjectType.CommandBuffer, commandBuffer.Handle, "Pre-Main_Camera_Cmd_Buffer");
                GraphicsDevice.BeginPrimaryCommandBuffer(commandBuffer);

                for (int i = 0; i < cameraCount; i++)
                {
                    if (i == mainCamera.CameraIndex)
                    {
                        continue;
                    }
                    else
                    {
                        var secondaryCameraEntity = GetCamera(i, out var secondaryCamera);
                        var secondaryCameraInfo = GetCameraInfo(World.DefaultWorld.EntityManager, secondaryCameraEntity);

                        EngineBuffers.CameraDataBuffer.HostBuffer[secondaryCamera.CameraIndex].Width = secondaryCameraInfo.Viewport.width;
                        EngineBuffers.CameraDataBuffer.HostBuffer[secondaryCamera.CameraIndex].Height = secondaryCameraInfo.Viewport.height;
                        RendererFrameInfo secondaryCameraFrameInfo = CreateRendererFrameInfoForCamera(deltaTime, secondaryCamera.CameraIndex, commandBuffer, secondaryCamera, lightingInfo);
                        secondaryCameraFrameInfo = new(secondaryCameraFrameInfo, secondaryCameraInfo);
#if PARALLEL_SECONDARY_VIEWS
                        nextSemaphoreWait += RenderGraph.ExecuteParallel(secondaryCameraFrameInfo, nextSemaphoreWait, out Task secondaryWaiter, PassCategory.SecondaryView);
                        GraphicsPipeWaiters.Enqueue(secondaryWaiter);
#else
                        nextSemaphoreWait += RenderGraph.Execute(secondaryCameraFrameInfo, nextSemaphoreWait, PassCategory.SecondaryView);
#endif
                        CopyFromRendererMainColourToOutputImage(commandBuffer, secondaryCameraInfo);
                    }
                }
                if (HasMipmapsToUpdate())
                {
                    GraphicsDevice.BeginLabelCmd(commandBuffer, "Pre-Main Camera Output MipMap Gen");
                    OutputMipmapGen(commandBuffer);
                    GraphicsDevice.EndLabelCmd(commandBuffer);
                }
                GraphicsDevice.DeviceAPI.vkEndCommandBuffer(commandBuffer);
                AdvancedSubmission.EnqueueGraphicsQueue(commandBuffer, SemaphoreValue, nextSemaphoreWait, nextSemaphoreWait+1, "Pre-Main Camera Cmds");
                nextSemaphoreWait++;
            }

            EngineBuffers.CameraDataBuffer.HostBuffer[mainCamera.CameraIndex].Width = mainCameraInfo.Viewport.width;
            EngineBuffers.CameraDataBuffer.HostBuffer[mainCamera.CameraIndex].Height = mainCameraInfo.Viewport.height;
            commandBuffer = GraphicsDevice.GetPrimaryCommandBuffer();
#if PARALLEL_MAIN_CAMERA
            GraphicsDevice.SetObjectName(VkObjectType.CommandBuffer, commandBuffer.Handle, "End_Frame_Cmd_Buffer");
#else
            GraphicsDevice.SetObjectName(VkObjectType.CommandBuffer, commandBuffer.Handle, "Main-Camera_Cmd_Buffer");
#endif
            GraphicsDevice.BeginPrimaryCommandBuffer(commandBuffer);
#if PARALLEL_MAIN_CAMERA
            nextSemaphoreWait += RenderGraph.ExecuteParallel(new(mainCameraFrameInfo,commandBuffer), nextSemaphoreWait, out Task mainWaiter, PassCategory.MainView);
            GraphicsPipeWaiters.Enqueue(mainWaiter);
#else
            nextSemaphoreWait += RenderGraph.Execute(new(mainCameraFrameInfo,commandBuffer), nextSemaphoreWait, PassCategory.MainView);
#endif
            CopyFromRendererPostProcessingToOutputImage(commandBuffer, Display0Src);
            
            // imgui Overlay
            var imguiFrameInfo = new RendererFrameInfo(mainCameraFrameInfo, commandBuffer);
            bool drewIMGUI = _imgui.Draw(imguiFrameInfo);
            if (drewIMGUI)
            {
                _imgui.OverlayToActiveTarget(imguiFrameInfo, RenderGraph.GetResource("Display_0_Output_Tex"));
            }
            if (HasMipmapsToUpdate())
            {
                GraphicsDevice.BeginLabelCmd(commandBuffer, "Post Main Camera Output MipMap Gen");
                OutputMipmapGen(commandBuffer);
                GraphicsDevice.EndLabelCmd(commandBuffer);
            }
            // output textures must be in transfer src for swap chain present.
            GraphicsDevice.BeginLabelCmd(commandBuffer, "Set Outputs TransferSrc");
            _outputTextures[Display0Src].SetImageLayoutAuto(commandBuffer, VkImageLayout.TransferSrcOptimal);
            GraphicsDevice.EndLabelCmd(commandBuffer);
            GraphicsDevice.DeviceAPI.vkEndCommandBuffer(commandBuffer);
            AdvancedSubmission.EnqueueGraphicsQueue(commandBuffer, SemaphoreValue, nextSemaphoreWait, (ulong)TimelineGuide.SwapChainPrepare, "End of Frame Command Buffer");
            while (GraphicsPipeWaiters.TryDequeue(out var waiter))
            {
                waiter?.Wait();
            }

            // Play back Write Cmds generated during frame from CPU to GPU Buffers
            // this is an optimisation to avoid double writes
            GPUBufferExtensions.PlaybackWriteBufferCmds();
        }

        private static bool HasMipmapsToUpdate()
        {
            return _outputTexturesWithMipMaps.Count != 0 && _outputTexturesWithMipMaps.Overlaps(_outputWrittenThisFrame.Keys);
        }

        private static void OutputMipmapGen(VkCommandBuffer commandBuffer)
        {
            foreach (var pair in _outputWrittenThisFrame)
            {
                if (pair.Value && _outputTextures[pair.Key].MipMapCount > 0)
                {
                    GraphicsDevice.BeginLabelCmd(commandBuffer, $"{_outputTextures[pair.Key]} MipMap Gen");
                    _outputTextures[pair.Key].RegenerateMipMaps(commandBuffer);
                    GraphicsDevice.EndLabelCmd(commandBuffer);
                }
                _outputWrittenThisFrame[pair.Key] = false;
            }
        }

        private void CopyFromRendererMainColourToOutputImage(VkCommandBuffer commandBuffer, CameraOutput cameraOutput)
        {
            if (!_outputTextures.TryGetValue(cameraOutput.CameraInfo.TargetTexture, out var image))
            {
                Debug.Assert(false, $"Missing output Texture: {cameraOutput.CameraInfo.TargetTexture.GetPropertyIdString()}");
                return;
            }

            image.SetImageLayoutAuto(commandBuffer, VkImageLayout.TransferDstOptimal);

            switch (cameraOutput.CameraInfo.OutputType)
            {
                case OutputType.Tex2D:
                    _renderer.BlitFromMainColour(commandBuffer, new(0, 0, (uint)image.Width, (uint)image.Height), image._vkImage, new(0, 0, (uint)image.Width, (uint)image.Height), VkImageAspectFlags.Color);
                    break;
                case OutputType.TexCube:
                    _renderer.BlitFromMainColour(commandBuffer, new(0, 0, (uint)image.Width, (uint)image.Height), image._vkImage, new(0, 0, (uint)image.Width, (uint)image.Height), cameraOutput.CameraInfo.CubeMapFace, VkImageAspectFlags.Color);
                    break;
            }

            _outputWrittenThisFrame[cameraOutput.CameraInfo.TargetTexture] = true;
        }

        private void CopyFromRendererPostProcessingToOutputImage(VkCommandBuffer commandBuffer, int outputId)
        {
            if (!_outputTextures.TryGetValue(outputId, out var image))
            {
                Debug.Assert(false, $"Missing output Texture: {outputId.GetPropertyIdString()}");
                return;
            }

            image.SetImageLayoutAuto(commandBuffer, VkImageLayout.TransferDstOptimal);
            _renderer.PostProcessingAttachment.Target.SetImageLayoutAuto(commandBuffer, VkImageLayout.TransferSrcOptimal);
            _renderer.BlitFromPostProcessingColour(commandBuffer, image._vkImage, image.Width, image.Height, VkImageAspectFlags.Color);

        }

        public unsafe void CopyFromOutputToSwapChainFull(VkCommandBuffer commandBuffer,int outputId, int swapChainIndex, int imageIndex)
        {
            if (swapChainIndex >= SwapChain.SwapChainsForPresent.Length)
            {
                Debug.Assert(false, $"Swap chain '{imageIndex}' out of range '{SwapChain.SwapChainsForPresent.Length}'");
                return;
            }

            if (!_outputTextures.TryGetValue(outputId, out var image))
            {
                Debug.Assert(false, $"Missing output Texture: {outputId.GetPropertyIdString()}");
                return;
            }
            // we assume any display src texture will be TransferSrcOptimal
            //image.SetImageLayoutAuto(commandBuffer, VkImageLayout.TransferSrcOptimal);
            var blitCmd = image.GetBlitCmd((int)SwapChain.SwapChainExtent.width, (int)SwapChain.SwapChainExtent.height, VkImageAspectFlags.Color);
            TextureExtensions.BlitGeneric(commandBuffer, VkFilter.Linear, blitCmd, image._vkImage, VkImageLayout.TransferSrcOptimal, SwapChain.SwapChainsForPresent[swapChainIndex].SwapChainImages[imageIndex], VkImageLayout.TransferDstOptimal);

        }

        public bool BeginFrame()
        {
            if (SwapChain.RecreateSwapChain|| SDL3WindowManager.WindowResized)
            {
                RecreateSwapChain();
                return false;
            }
            else
            {
                return true;
            }
        }

        /// <summary>
        /// The presenter will automatically clean up all materials, textures and meshes
        /// 
        /// The presenter is also responsible for cleaning up the global descriptor set,
        /// the swapChainFrameDescriptorPools & the renderer
        /// </summary>
        public virtual void Dispose()
        {
            GC.SuppressFinalize(this);

            SwapChain.GraphicsCallBack -= GraphicsPipe;
            PipelineRecreation.Reset(true);
            DrawBlob.CleanUp();
            EngineBuffers.CleanUp();

            foreach (var assetType in typeof(DisposableAsset).AllSubclassesNonAbstract())
            {
                IEnumerable<DisposableAsset> disposableAssets = ((IEnumerable)GenericExtensions.GetStaticPropertyOnGenericType(typeof(AssetDataBase<>), assetType, "AllAssets")).Cast<DisposableAsset>();
                foreach (DisposableAsset asset in disposableAssets)
                {
                    asset.Dispose();
                }
            }
            ShaderPipelineLayout.CleanUp();
            GraphicsDevice.FreeCommandBuffers();
            _imgui?.Dispose();
            SwapChain.CleanUp();
            Instance = null;
            GC.ReRegisterForFinalize(this);
        }
    }
}
