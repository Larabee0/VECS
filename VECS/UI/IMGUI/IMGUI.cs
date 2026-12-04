using Hexa.NET.ImGui;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using VECS.LowLevel;
using Vortice.Vulkan;

namespace VECS.UI
{
    public class IMGUI : IDisposable
    {
        private class TextureVariant
        {
            public Texture2D Texture;
            public Material Variant;
        }

        private const float FONT_SCALE = 1.0f;
        private static readonly int Translate_PushConstantId = "translate".GetShaderPropertyId();
        private static readonly int Scale_PushConstantPropertyId = "scale".GetShaderPropertyId();
        private static readonly int fontSamplerId = "fontSampler".GetShaderPropertyId();
        private static readonly int inputTextureId = "inputTexture".GetShaderPropertyId();
        internal static readonly Queue<Material> _freeVariants = [];

        internal static GraphicsPipeline _imguiPipeline;

        static IMGUI()
        {
            _imguiPipeline = GraphicsPipelineDefinition.MakePipeline(Path.Combine(Asset.AssetsPath, "ShaderPipelines", "IMGUI_Pipe.sp"));

            _freeVariants.Enqueue(_imguiPipeline.Default());

        }

        private readonly SDL3Window _outputWindow;

        private ImGuiContextPtr _context;

        private SwapChainBuffer _vertexBuffer;
        private SwapChainBuffer _indexBuffer;

        private readonly RenderTarget _outputTarget;

        private Material _blitVariant;

        private readonly Dictionary<ImTextureID, TextureVariant> _textureVariants = [];
        private unsafe readonly Dictionary<uint, FontPtr> _fonts = [];

        public Vector4 ClearColour;
        private bool _cleared;

        private struct FontPtr
        {
            public unsafe ImFont* Font;
        }
        
        public unsafe IMGUI(SDL3Window targetWindow)
        {
            _outputWindow = targetWindow;
            _context = ImGui.CreateContext();
            
            ImGui.SetCurrentContext(_context);

            ImGui.GetPlatformIO().RendererTextureMaxHeight = 4096;
            ImGui.GetPlatformIO().RendererTextureMaxWidth = 4096;
            ImGui.GetIO().FontAllowUserScaling = true;
            ImGui.GetIO().ConfigDpiScaleFonts = true;
            ImGui.GetIO().BackendFlags = ImGuiBackendFlags.RendererHasTextures;
            
            //SetStyle(0);
            //ImGui.GetStyle().FontSizeBase = 20.0f;
            ImGui.GetIO().Fonts.AddFontDefault();
            //ImGui.GetIO().Fonts.AddFontDefault();  // Load embedded scalable font.
            Resize(_outputWindow.WindowExtent.width, _outputWindow.WindowExtent.height);

            _context = ImGui.GetCurrentContext();

            _outputTarget = new(_outputWindow.WindowName, (int)_outputWindow.WindowExtent.width, (int)_outputWindow.WindowExtent.height, VkFormat.R8G8B8A8Unorm, VkSamplerAddressMode.ClampToEdge)
            {
                DefaultClearValue = new(ClearColour.X, ClearColour.Y, ClearColour.Z, ClearColour.W)
            };

        }

        public unsafe uint AddFontTTF(string fontPath, int size)
        {
            Debug.Assert(Path.Exists(fontPath));
            ImGui.SetCurrentContext(_context);
                        
            ImFont* imFont = ImGui.GetIO().Fonts.AddFontFromFileTTF(fontPath, size);

            _fonts[imFont->FontId] = new() { Font = imFont };
            _context = ImGui.GetCurrentContext();

            return imFont->FontId;
        }

        public unsafe ImFont* GetFont(uint fontId)
        {
            return _fonts[fontId].Font;
        }

        public void AddTexture(ImTextureID textureID, Texture2D texture)
        {
            ImGui.SetCurrentContext(_context);
            if (!_freeVariants.TryDequeue(out var variant))
            {
                variant = _imguiPipeline.Create($"IMGUI_VAR_{textureID}");
            }
            _textureVariants[textureID] = new()
            {
                Texture = texture,
                Variant = variant
            };
            variant.SetTexture(fontSamplerId, texture);

            _context = ImGui.GetCurrentContext();
        }

        public Texture2D GetTexture(ImTextureID imTextureID)
        {
            if(_textureVariants.TryGetValue(imTextureID, out TextureVariant value))
            {
                return value.Texture;
            }
            return null;
        }

        public bool HasTexture(ImTextureID imTextureID)
        {
            return _textureVariants.ContainsKey(imTextureID);
        }

        private static void Resize(uint width, uint height)
        {
            ImGui.GetIO().DisplaySize = new(width, height);
            ImGui.GetIO().DisplayFramebufferScale = new(1.0f);
        }

        private static void SetStyle(int index)
        {
            switch (index)
            {
                case 0:
                    ImGui.StyleColorsClassic();
                    break;
                case 1:
                    ImGui.StyleColorsDark();
                    break;
                case 2:
                    ImGui.StyleColorsLight();
                    break;
            }
        }

        private unsafe void ProcessTextureUpdates(ImDrawDataPtr drawData)
        {
            if (drawData.Textures.Data == null) return;

            for (int i = 0; i < drawData.Textures.Size; i++)
            {
                ImTextureDataPtr textureData = drawData.Textures.Data[i];
                UpdateTexture(textureData);
            }
        }

        protected virtual void UpdateTexture(ImTextureDataPtr textureData)
        {
            switch (textureData.Status)
            {
                case ImTextureStatus.WantCreate:
                    CreateTexture(textureData);
                    break;

                case ImTextureStatus.WantUpdates:
                    UpdateTextureData(textureData);
                    break;

                case ImTextureStatus.WantDestroy:
                    DestroyTexture(textureData);
                    break;

                case ImTextureStatus.Ok:
                    // Nothing to do
                    break;
            }
        }

        private void CreateTexture(ImTextureDataPtr textureData)
        {
            VkFormat format = textureData.Format == ImTextureFormat.Rgba32 ? VkFormat.R8G8B8A8Unorm : VkFormat.A8Unorm;                      
            var texture = new Texture2D(
                $"IMGUI_{_outputWindow.WindowName}_{textureData.UniqueID}",
                textureData.Width,
                textureData.Height,
                format,
                VkImageUsageFlags.TransferDst | VkImageUsageFlags.Sampled,
                VkSamplerAddressMode.ClampToEdge,
                0,
                false,
                VkCompareOp.Never,
                false);

            if(!_freeVariants.TryDequeue(out var variant))
            {
                variant = _imguiPipeline.Create($"IMGUI_VAR_{_outputWindow.WindowName}_{textureData.TexID.Handle}");
            }

            

            _textureVariants[textureData.TexID] = new()
            {
                Texture = texture,
                Variant = variant
            };

            
            variant.SetTexture(fontSamplerId, texture);
            UpdateTextureData(textureData);
        }

        private unsafe void UpdateTextureData(ImTextureDataPtr textureData)
        {
            IntPtr texId = textureData.GetTexID();
            if (!_textureVariants.TryGetValue(texId, out var textureVariant))
            {
                return;
            }

            var texture = textureVariant.Texture;

            VkFormat newFormat = textureData.Format == ImTextureFormat.Rgba32 ? VkFormat.R8G8B8A8Unorm : VkFormat.A8Unorm;
            if (texture.Width != textureData.Width || texture.Height != textureData.Height || texture.Format != newFormat)
            {
                _textureVariants.Remove(texId);
                _freeVariants.Enqueue(textureVariant.Variant);
                texture.Dispose();
                CreateTexture(textureData);
                return;
            }

            if (textureData.Pixels != null)
            {
                uint pixelCount = (uint)(textureData.Width * textureData.Height);
                uint bytesPerPixel = textureData.Format == ImTextureFormat.Rgba32 ? 4u : 1;
                uint dataSize = pixelCount * bytesPerPixel;
                GPUBuffer stagingBuffer = new(bytesPerPixel, pixelCount, VkBufferUsageFlags.TransferSrc, true, false, false);
                Buffer.MemoryCopy(textureData.Pixels, stagingBuffer.HostPtr, dataSize, dataSize);
                //GPUBufferExtensions.WriteFromHostDelayed(stagingBuffer, 0, Vulkan.VK_WHOLE_SIZE);
                stagingBuffer.WriteFromHostBuffer();
                texture.CopyFromBuffer(stagingBuffer,true);
            }
            textureData.SetStatus(ImTextureStatus.Ok);
        }

        private void DestroyTexture(ImTextureDataPtr textureData)
        {
            IntPtr texId = textureData.GetTexID();
            if (_textureVariants.TryGetValue(texId, out var textureVariant))
            {
                _freeVariants.Enqueue(textureVariant.Variant);
                textureVariant.Texture.Dispose();
                _textureVariants.Remove(texId);
            }
        }

        private static void NewFrame()
        {
            //ImGui.ShowDemoWindow();
        }

        public void Update()
        {
            ImGui.SetCurrentContext(_context);
            var io = ImGui.GetIO();

            if(_outputWindow.WindowExtent.width != _outputTarget.Target.First.Width || _outputWindow.WindowExtent.height != _outputTarget.Target.First.Height)
            {
                io.DisplaySize = new(_outputWindow.WindowExtent.width, _outputWindow.WindowExtent.height);
                _outputTarget.Resize((int)_outputWindow.WindowExtent.width, (int)_outputWindow.WindowExtent.height);

                _blitVariant?.SetTexture(inputTextureId, _outputTarget.Target);
                _cleared = false;
            }

            io.DeltaTime = Time.DeltaTime;
            io.MousePos = _outputWindow.InputManager.MousePos;
            
            io.MouseDown[0] = _outputWindow.InputManager.GetMouseButton(0);
            io.MouseDown[1] = _outputWindow.InputManager.GetMouseButton(1);
            io.MouseDown[2] = _outputWindow.InputManager.GetMouseButton(2);
            if(_context.FrameCount  != 0 && _context.FrameCount != _context.FrameCountEnded)
            {
                ImGui.EndFrame();
            }
            ImGui.NewFrame();
            _context = ImGui.GetCurrentContext();
        }

        private unsafe void UpdateBuffers()
        {
            var drawData = ImGui.GetDrawData();

            uint vertexCount = (uint)drawData.TotalVtxCount;
            uint indexCount = (uint)drawData.TotalIdxCount;

            if ((vertexCount == 0) || (indexCount == 0))
            {
                return;
            }

            if (_vertexBuffer == null)
            {
                _vertexBuffer = new SwapChainBuffer((uint)sizeof(ImDrawVert), vertexCount, VkBufferUsageFlags.VertexBuffer, true);
                _vertexBuffer.SetDebugName("IMGUI_Vertex_Buffer");
            }

            if (_vertexBuffer == null)
            {
                _indexBuffer = new SwapChainBuffer(sizeof(ushort), indexCount, VkBufferUsageFlags.IndexBuffer, true);
                _indexBuffer.SetDebugName("IMGUI_Index_Buffer");
            }

            if(_vertexBuffer.InstanceCount < vertexCount)
            {
                _vertexBuffer.Realloc(vertexCount);
                _vertexBuffer.SetDebugName("IMGUI_Vertex_Buffer");
            }

            if (_vertexBuffer.InstanceCount < indexCount)
            {
                _indexBuffer.Realloc(indexCount);
                _indexBuffer.SetDebugName("IMGUI_Index_Buffer");
            }

            ImDrawVert* ptr_vertex = (ImDrawVert*)_vertexBuffer.HostPtr;
            ushort* ptr_index = (ushort*)_indexBuffer.HostPtr;
            for (int i = 0; i < drawData.CmdListsCount; i++)
            {
                var cmdList = drawData.CmdLists[i];

                Buffer.MemoryCopy(cmdList.VtxBuffer.Data, ptr_vertex,  cmdList.VtxBuffer.Size * sizeof(ImDrawVert), cmdList.VtxBuffer.Size * sizeof(ImDrawVert));
                Buffer.MemoryCopy(cmdList.IdxBuffer.Data, ptr_index,  cmdList.IdxBuffer.Size * sizeof(ushort), cmdList.IdxBuffer.Size * sizeof(ushort));
                ptr_vertex += cmdList.VtxBuffer.Size;
                ptr_index += cmdList.IdxBuffer.Size;
            }
            _vertexBuffer.SetUsedInstanceCount(vertexCount);
            _indexBuffer.SetUsedInstanceCount(indexCount);
        }

        public unsafe bool Draw(RendererFrameInfo frameInfo)
        {
            if (_blitVariant == null)
            {
                _blitVariant = EnginePipes.Blit.Create($"{_outputWindow.WindowName}_Blit");
                _blitVariant.SetTexture(inputTextureId, _outputTarget.Target);
            }

            ImGui.SetCurrentContext(_context);

            ImGui.Render();
            var imDrawData = ImGui.GetDrawData();
            ProcessTextureUpdates(imDrawData);
            UpdateBuffers();
            if (imDrawData.CmdListsCount <= 0)
            {
                if (!_cleared)
                {
                    _cleared = true;
                    _outputTarget.ClearAttachment(frameInfo.CommandBuffer);
                }
                return false;
            }
            GraphicsDevice.BeginLabelCmd(frameInfo.CommandBuffer, "IMGUI Render");
            _cleared = false;

            var io = ImGui.GetIO();
            Vector2 scale = new(2.0f / io.DisplaySize.X, 2.0f / io.DisplaySize.Y);
            Vector2 translate = new(-1);
            int vertexOffset = 0;
            uint indexOffset = 0;
            var vertexBuffer = _vertexBuffer[Presenter.FrameIndex].VkBuffer;
            ulong offset = 0;
            Material mat;

            GPUBufferExtensions.WriteFromHostDelayed(_vertexBuffer, Presenter.FrameIndex);
            GPUBufferExtensions.WriteFromHostDelayed(_indexBuffer, Presenter.FrameIndex);

            _outputTarget.BeginRenderingOnlyAttachment(frameInfo.CommandBuffer);

            GraphicsDevice.DeviceAPI.vkCmdSetScissor(frameInfo.CommandBuffer, 0, new VkRect2D(new VkOffset2D(0, 0), new VkExtent2D(_outputTarget.Target.First.Width, _outputTarget.Target.First.Height)));
            GraphicsDevice.DeviceAPI.vkCmdSetViewport(frameInfo.CommandBuffer, 0, 0, io.DisplaySize.X, io.DisplaySize.Y);
            GraphicsDevice.DeviceAPI.vkCmdBindVertexBuffers(frameInfo.CommandBuffer, 0, 1, &vertexBuffer, &offset);
            GraphicsDevice.DeviceAPI.vkCmdBindIndexBuffer(frameInfo.CommandBuffer, _indexBuffer[Presenter.FrameIndex].VkBuffer, 0, VkIndexType.Uint16);
            
            for (int i = 0; i < imDrawData.CmdListsCount; i++)
            {
                var cmd_list = imDrawData.CmdLists[i];

                for (int j = 0; j < cmd_list.CmdBuffer.Size; j++)
                {
                    var pcmd = cmd_list.CmdBuffer[j];
                    if (pcmd.ElemCount == 0)
                    {
                        continue;
                    }
                    ImTextureRef textureRef = pcmd.TexRef;
                    var texId = textureRef.GetTexID();
                    if (!_textureVariants.TryGetValue(texId, out var textureVariant))
                    {
                        throw new InvalidOperationException($"Could not find a texture with id '{texId}', please check your bindings");
                    }
                    mat = textureVariant.Variant;
                    var variantIndex = (int)mat.VariantIndex;

                    mat.PushConstants.SetPushConstantVector2(Scale_PushConstantPropertyId, variantIndex, scale);
                    mat.PushConstants.SetPushConstantVector2(Translate_PushConstantId, variantIndex, translate);
                    mat.Bind(frameInfo);


                    VkRect2D scissorRect = new();
                    scissorRect.offset.x = Math.Max((int)pcmd.ClipRect.X, 0);
                    scissorRect.offset.y = Math.Max((int)pcmd.ClipRect.Y, 0);
                    scissorRect.extent.width = (uint)(pcmd.ClipRect.Z - pcmd.ClipRect.X);
                    scissorRect.extent.height = (uint)(pcmd.ClipRect.W - pcmd.ClipRect.Y);
                    GraphicsDevice.DeviceAPI.vkCmdSetScissor(frameInfo.CommandBuffer, 0, 1, &scissorRect);
                    GraphicsDevice.DeviceAPI.vkCmdDrawIndexed(frameInfo.CommandBuffer, pcmd.ElemCount, 1, indexOffset, vertexOffset, 0);
                    indexOffset += pcmd.ElemCount;
                }
                vertexOffset += cmd_list.VtxBuffer.Size;
            }
            GraphicsDevice.DeviceAPI.vkCmdEndRendering(frameInfo.CommandBuffer);
            GraphicsDevice.EndLabelCmd(frameInfo.CommandBuffer);
            _context = ImGui.GetCurrentContext();
            return true;
        }

        public unsafe void OverlayToActiveTarget(RendererFrameInfo frameInfo, RenderTarget renderTarget)
        {
            GraphicsDevice.BeginLabelCmd(frameInfo.CommandBuffer, "IMGUI Overlay");
            _outputTarget.Target.First.SetImageLayoutAuto(frameInfo.CommandBuffer, VkImageLayout.ShaderReadOnlyOptimal);

            var targetLayout = renderTarget.CurrentLayout;

            renderTarget.Target.First.SetImageLayoutAuto(frameInfo.CommandBuffer, VkImageLayout.ColorAttachmentOptimal);

            VkRenderingAttachmentInfo colourAttachments = new()
            {
                imageView = renderTarget.VkImageView,
                imageLayout = renderTarget.CurrentLayout,
                loadOp = VkAttachmentLoadOp.Load,
                storeOp = VkAttachmentStoreOp.Store,
                clearValue = new(0, 0, 0, 0)
            };

            VkRenderingInfo renderingInfo = new()
            {
                renderArea = new(0, 0, (uint)renderTarget.Target.First.Width, (uint)renderTarget.Target.First.Height),
                layerCount = 1,
                colorAttachmentCount = 1,
                pColorAttachments = &colourAttachments,
                flags = VkRenderingFlags.ContentsInlineKHR | VkRenderingFlags.ContentsSecondaryCommandBuffers
            };
            GraphicsDevice.DeviceAPI.vkCmdBeginRendering(frameInfo.CommandBuffer, &renderingInfo);
            
            GraphicsDevice.DeviceAPI.vkCmdSetViewport(frameInfo.CommandBuffer, 0, renderTarget.Target.First.Height, renderTarget.Target.First.Width, -renderTarget.Target.First.Height);
            GraphicsDevice.DeviceAPI.vkCmdSetScissor(frameInfo.CommandBuffer, 0, new VkRect2D(new VkOffset2D(0, 0), new VkExtent2D(renderTarget.Target.First.Width, renderTarget.Target.First.Height)));

            _blitVariant.BindCareful(frameInfo);
            GraphicsDevice.DeviceAPI.vkCmdDraw(frameInfo.CommandBuffer, 3, 1, 0, 0);
            GraphicsDevice.DeviceAPI.vkCmdEndRendering(frameInfo.CommandBuffer);


            renderTarget.Target.First.SetImageLayoutAuto(frameInfo.CommandBuffer, targetLayout);
            GraphicsDevice.EndLabelCmd(frameInfo.CommandBuffer);
        }

        public void BlitToImage(VkCommandBuffer commandBuffer, VkImage dst, int dstWidth, int dstHeight, VkImageAspectFlags dstAspectMask)
        {
            if (_outputTarget.CurrentLayout == VkImageLayout.ColorAttachmentOptimal)
            {
                _outputTarget.Target.SetImageLayout(commandBuffer, VkImageLayout.TransferSrcOptimal, VkPipelineStageFlags2.ColorAttachmentOutput, VkPipelineStageFlags2.Blit);
            }
            else if (_outputTarget.CurrentLayout == VkImageLayout.ShaderReadOnlyOptimal)
            {
                _outputTarget.Target.SetImageLayout(commandBuffer, VkImageLayout.TransferSrcOptimal, VkPipelineStageFlags2.FragmentShader, VkPipelineStageFlags2.Blit);
            }

            TextureExtensions.BlitGeneric(commandBuffer, VkFilter.Linear, _outputTarget.GetBlitCmd(dstWidth, dstHeight, dstAspectMask), _outputTarget.VkImage, _outputTarget.CurrentLayout, dst, VkImageLayout.TransferDstOptimal);
        }

        public void Dispose()
        {
            GC.SuppressFinalize(this);
            ImGui.DestroyContext(_context);
            _vertexBuffer?.Dispose();
            _indexBuffer?.Dispose();
            GC.ReRegisterForFinalize(this);
        }
    }
}
