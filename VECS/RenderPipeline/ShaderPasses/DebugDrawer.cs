using BepuUtilities.Collections;
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using VECS.ECS.Presentation;
using VECS.ECS.Transforms;
using VECS.LowLevel;
using VECS.Threading;
using Vortice.Vulkan;

namespace VECS
{
    public class DebugDrawer : IRenderPass
    {
        public const int MAX_LINES = 1000;
        private static readonly int ColourBufferId = "colourBuffer".GetShaderPropertyId();
        private static readonly int MatricesBufferId = "matricesBuffer".GetShaderPropertyId();
        
        private static readonly Vector2 _min = new(-1, -1);
        private static readonly Vector2 _max = new(1, 1);
        private readonly Vector4[] _frustumVerts = new Vector4[16*6];
        private readonly GPUBuffer<Vector3> _circleBuffer;
        private readonly SwapChainBuffer<Vector3> _frustumBuffer;
        private readonly GPUBuffer<Vector3> _cubeBuffer;
        private readonly SwapChainBuffer<Matrix3x2> _lineBuffer;
        private readonly SwapChainBuffer<ModelMatrices> _matrices;
        private readonly SwapChainBuffer<Vector4> _colours;
                
        private readonly SwapChainBuffer<VkDrawIndirectCommand> _drawBuffer;
                
        private readonly Queue<Line> _lineQueue = new();
                
        private readonly Queue<DrawCube> _wireCubes = new();
                
        private readonly Queue<Sphere> _wireSpheres = new();
        private readonly Queue<Frustum> _frustums = new();

        private int _drawIndex;
        private int _drawBufferIndex;

        private readonly IRenderer _activeRenderer;
        public bool Enabled { get; private set;  } = true;
        public static DebugDrawer Instance { get; private set; }
        internal static GraphicsPipeline DebugWireFrame { get; private set; }

        public DebugDrawer(IRenderer activeRenderer)
        {
            _activeRenderer = activeRenderer;
            Instance = this;
            _circleBuffer = new(32, VkBufferUsageFlags.VertexBuffer | VkBufferUsageFlags.TransferDst, true, false, false);
            
            _frustumBuffer = new(16 * 1000, VkBufferUsageFlags.VertexBuffer | VkBufferUsageFlags.TransferDst, true, false);
            _cubeBuffer = new(16, VkBufferUsageFlags.VertexBuffer | VkBufferUsageFlags.TransferDst, true, false, true);
            _lineBuffer = new(MAX_LINES, VkBufferUsageFlags.VertexBuffer | VkBufferUsageFlags.TransferDst, true, false);
            _drawBuffer = new(Pipeline.MAX_VARIANTS, VkBufferUsageFlags.TransferDst | VkBufferUsageFlags.IndirectBuffer, true);
            _matrices = new(32, VkBufferUsageFlags.StorageBuffer, true);
            _colours = new(32, VkBufferUsageFlags.StorageBuffer, true);

            _frustumBuffer.SetDebugName("DebugDrawer_FrustumBuffer");
            _circleBuffer.SetDebugName("DebugDrawer_WireCircle_mesh");
            _cubeBuffer.SetDebugName("DebugDrawer_WireCube_Mesh");
            _lineBuffer.SetDebugName("DebugDrawer_Line_Mesh");
            _drawBuffer.SetDebugName("DebugDrawer_DrawCmds");
            _matrices.SetDebugName("DebugDrawer_Transforms");
            _colours.SetDebugName("DebugDrawer_Colours");

            _lineBuffer.HostBuffer.Fill(new Matrix3x2(0, 0, 0, 0, 0, 0));
            CreateWireCube();
            CreateWireCircle();
            DebugWireFrame = GraphicsPipelineDefinition.MakePipeline(Path.Combine(Asset.AssetsPath, "ShaderPipelines", "WireFrame.sp"));

            DebugWireFrame.SetStorageBuffer(ShaderProperties.MatricesBufferId, _matrices);
            DebugWireFrame.SetStorageBuffer(ShaderProperties.ColourBufferId, _colours);


            _ = new GPUBufferAsset("DebugDrawer_WireCircle_mesh", _circleBuffer);
            _ = new GPUBufferAsset("DebugDrawer_WireCube_Mesh", _cubeBuffer);
            _ = new SwapChainBufferAsset("DebugDrawer_FrustumBuffer", _frustumBuffer);
            _ = new SwapChainBufferAsset("DebugDrawer_Line_Mesh", _lineBuffer);
            _ = new SwapChainBufferAsset("DebugDrawer_DrawCmds", _drawBuffer);
            _ = new SwapChainBufferAsset("DebugDrawer_Transforms", _matrices);
            _ = new SwapChainBufferAsset("DebugDrawer_Colours", _colours);
        }

        public void AddToRenderGraph()
        {
            RenderGraph.AddPass(new
                (
                    "DebugPass",
                    PassType.Render,
                    PassCategory.PostRendering,
                    [
                        new RenderPassAttachmentUsageInfo(RenderGraph.MainColourAttachment, VkImageLayout.ColorAttachmentOptimal, VkImageLayout.Undefined),
                    ],
                    [
                        "ForwardPass",
                        "DeferredCompositePass",
                        "TransparentPass"
                    ],
                    DebugPass,
                    AnyDebugItems
                )
            );
        }

        private bool AnyDebugItems(RendererFrameInfo info)
        {
            return _lineQueue.Count != 0 || _wireCubes.Count != 0 || _wireSpheres.Count != 0 || _frustums.Count != 0;
        }

        private void DebugPass(RendererFrameInfo frameInfo, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker)
        {
            LinePass(frameInfo);
            WireCubesPass(frameInfo);
            WireSpheresPass(frameInfo);
            FrustumPass(frameInfo);
        }

        public void SetEnabled(bool enabled)
        {
            if (enabled == Enabled) return;
            Enabled = enabled;
            if (Enabled)
            {
                RenderGraph.EnablePass("DebugLines", "DebugWireCubes", "DebugWireSpheres", "DebugFrustums");
            }
            else
            {
                RenderGraph.DisablePass("DebugLines", "DebugWireCubes", "DebugWireSpheres", "DebugFrustums");
            }
        }

        public void RecreateRenderTargets()
        {

        }

        public void PrePresent()
        {
            if ((_lineQueue.Count > 0)
                || (_wireCubes.Count > 0)
                || (_wireSpheres.Count > 0)
                || (_frustums.Count > 0))
            {
                var drawCount = _wireCubes.Count +( _wireSpheres.Count*4) + _lineQueue.Count;

                if (_matrices.InstanceCount32 < drawCount)
                {
                    _matrices.Realloc((uint)drawCount);
                    _colours.Realloc((uint)drawCount);
                    _matrices.SetDebugName("DebugDrawer_Transforms");
                    _colours.SetDebugName("DebugDrawer_Colours");
                }
            }
            _drawIndex = 0;
            _drawBufferIndex = 0;
            SetAndWriteBuffers();
        }

        private void LinePass(RendererFrameInfo frameInfo)
        {
            if (_lineQueue.Count == 0) return;


            var matrices = _matrices.HostBuffer;
            var colours = _colours.HostBuffer;
            var draws = _drawBuffer.HostBuffer;
            var lineBuffer = _lineBuffer.HostBuffer;
            while (_lineQueue.TryDequeue(out var line))
            {
                lineBuffer[_drawIndex] = line.Vertices;
                matrices[_drawIndex] = Matrix4x4.Identity;
                colours[_drawIndex] = line.Colour.ToColour();

                draws[_drawBufferIndex] = new()
                {
                    firstVertex = (uint)_drawBufferIndex * 2,
                    firstInstance = (uint)_drawBufferIndex,
                    vertexCount = 2,
                    instanceCount = 1
                };
                _drawIndex++;
                _drawBufferIndex++;
            }
            GPUBufferExtensions.WriteFromHostDelayed(_lineBuffer, Presenter.FrameIndex);
            GPUBufferExtensions.WriteFromHostDelayed(_drawBuffer, Presenter.FrameIndex);
            GPUBufferExtensions.WriteFromHostDelayed(_matrices, Presenter.FrameIndex);
            GPUBufferExtensions.WriteFromHostDelayed(_colours, Presenter.FrameIndex);
            Presenter.Instance.Renderer.StartForwardRendering(frameInfo, VkAttachmentLoadOp.Load);
            GraphicsDevice.DeviceAPI.vkCmdBindVertexBuffer(frameInfo.CommandBuffer, 0, _lineBuffer.ActiveVkBuffer);
            DrawIndirect(frameInfo.CommandBuffer, 0, _drawBufferIndex);
            Presenter.Instance.Renderer.EndForwardRendering(frameInfo);
        }

        private void WireCubesPass(RendererFrameInfo frameInfo)
        {
            if (_wireCubes.Count == 0) return;

            var matrices = _matrices.HostBuffer;
            var colours = _colours.HostBuffer;
            var draws = _drawBuffer.HostBuffer;
            int drawOffset = _drawIndex;
            draws[_drawBufferIndex] = new()
            {
                firstVertex = 0,
                firstInstance = (uint)_drawBufferIndex,
                vertexCount = 16,
                instanceCount = (uint)_wireCubes.Count
            };

            while (_wireCubes.TryDequeue(out var aabb))
            {
                matrices[_drawIndex] = TransformExtensions.TRS(aabb.Centre, aabb.Orientation, aabb.Size);
                colours[_drawIndex] = aabb.Colour.ToColour();
                _drawIndex++;
            }
            _drawBufferIndex++;
            Presenter.Instance.Renderer.StartForwardRendering(frameInfo, VkAttachmentLoadOp.Load);
            GraphicsDevice.DeviceAPI.vkCmdBindVertexBuffer(frameInfo.CommandBuffer, 0, _cubeBuffer.VkBuffer);
            DrawIndirect(frameInfo.CommandBuffer, drawOffset, 1);
            Presenter.Instance.Renderer.EndForwardRendering(frameInfo);
        }

        private void WireSpheresPass(RendererFrameInfo frameInfo)
        {
            if (_wireSpheres.Count == 0) return;

            var matrices = _matrices.HostBuffer;
            var colours = _colours.HostBuffer;
            var draws = _drawBuffer.HostBuffer;
            int offset = _drawBufferIndex;
            draws[_drawBufferIndex] = new()
            {
                vertexCount = 32,
                firstVertex = 0,
                firstInstance = (uint)_drawIndex,
                instanceCount = (uint)_wireSpheres.Count * 4
            };

            while (_wireSpheres.TryDequeue(out var sphere))
            {
                var centre = sphere.Bounds.AsVector3();
                var radius = new Vector3(sphere.Bounds.W <= 0 ? 1 : sphere.Bounds.W);
                var a = TransformExtensions.TRS(centre, new Vector3(), radius);
                var b = TransformExtensions.TRS(centre, new Vector3(TransformExtensions.Deg2Rad * 90f, 0, 0), radius);
                var c = TransformExtensions.TRS(centre, new Vector3(0, TransformExtensions.Deg2Rad * 90f, 0), radius);
                var d = TransformExtensions.TRS(centre, new Vector3(0, 0, TransformExtensions.Deg2Rad * 90f), radius);

                matrices[_drawIndex] = a;
                matrices[_drawIndex + 1] = b;
                matrices[_drawIndex + 2] = c;
                matrices[_drawIndex + 3] = d;
                colours[_drawIndex] = sphere.Colour.ToColour();
                colours[_drawIndex + 1] = sphere.Colour.ToColour();
                colours[_drawIndex + 2] = sphere.Colour.ToColour();
                colours[_drawIndex + 3] = sphere.Colour.ToColour();

                _drawIndex += 4;
            }
            _drawBufferIndex++;
            Presenter.Instance.Renderer.StartForwardRendering(frameInfo, VkAttachmentLoadOp.Load);

            GraphicsDevice.DeviceAPI.vkCmdBindVertexBuffer(frameInfo.CommandBuffer, 0, _circleBuffer.VkBuffer);
            DrawIndirect(frameInfo.CommandBuffer, offset, 1);
            Presenter.Instance.Renderer.EndForwardRendering(frameInfo);
        }

        private void FrustumPass(RendererFrameInfo frameInfo)
        {
            if (_frustums.Count == 0) return;
            Matrix4x4 view = CameraSystem.GetViewMatrix(Matrix4x4.Identity);
            Matrix4x4 projection;
            int vertexOffset = 0;
            var matrices = _matrices.HostBuffer;
            var colours = _colours.HostBuffer;
            var draws = _drawBuffer.HostBuffer;
            var drawCount = _frustums.Count;
            var indirectStartIndex = _drawBufferIndex;
            while (_frustums.TryDequeue(out var frustum))
            {
                Matrix4x4.Invert(view * frustum.Projection, out projection);

                // scale = 1
                _frustumVerts[vertexOffset + 0] = Vector4.Transform(new Vector4(_min, 1, 1), projection);
                _frustumVerts[vertexOffset + 1] = Vector4.Transform(new Vector4(_min.X, _max.Y, 1, 1), projection);
                _frustumVerts[vertexOffset + 2] = Vector4.Transform(new Vector4(_max, 1, 1), projection);
                _frustumVerts[vertexOffset + 3] = Vector4.Transform(new Vector4(_max.X, _min.Y, 1, 1), projection);
                _frustumVerts[vertexOffset + 4] = Vector4.Transform(new Vector4(_min, 1, 1), projection);

                _frustumVerts[vertexOffset + 11] = Vector4.Transform(new Vector4(_min.X, _max.Y, 1, 1), projection);
                _frustumVerts[vertexOffset + 12] = Vector4.Transform(new Vector4(_max, 1, 1), projection);

                _frustumVerts[vertexOffset + 15] = Vector4.Transform(new Vector4(_max.X, _min.Y, 1, 1), projection);
                // scale = -1
                _frustumVerts[vertexOffset + 5] = Vector4.Transform(new Vector4(_min, -1, 1), projection);
                _frustumVerts[vertexOffset + 6] = Vector4.Transform(new Vector4(_min.X, _max.Y, -1, 1), projection);
                _frustumVerts[vertexOffset + 7] = Vector4.Transform(new Vector4(_max, -1, 1), projection);
                _frustumVerts[vertexOffset + 8] = Vector4.Transform(new Vector4(_max.X, _min.Y, -1, 1), projection);
                _frustumVerts[vertexOffset + 9] = Vector4.Transform(new Vector4(_min.X, _min.Y, -1, 1), projection);
                _frustumVerts[vertexOffset + 10] = Vector4.Transform(new Vector4(_min.X, _max.Y, -1, 1), projection);
                _frustumVerts[vertexOffset + 13] = Vector4.Transform(new Vector4(_max, -1, 1), projection);
                _frustumVerts[vertexOffset + 14] = Vector4.Transform(new Vector4(_max.X, _min.Y, -1, 1), projection);
                var buffer = _frustumBuffer.HostBuffer;
                for (int j = 0; j < 16; j++)
                {
                    Vector4 vertex = _frustumVerts[vertexOffset + j];
                    vertex.X /= vertex.W;
                    vertex.Y /= vertex.W;
                    vertex.Z /= vertex.W;
                    vertex.W = 1.0f;
                    buffer[vertexOffset + j] = vertex.AsVector3();
                    _frustumVerts[vertexOffset + j] = vertex;
                }

                matrices[_drawIndex] = frustum.LTW;
                colours[_drawIndex] = frustum.Colour.ToColour();

                draws[_drawBufferIndex] = new()
                {
                    firstInstance = (uint)_drawIndex,
                    firstVertex = (uint)vertexOffset,
                    instanceCount = 1,
                    vertexCount = 16
                };
                _drawIndex++;
                _drawBufferIndex++;
                vertexOffset += 16;
            }
            GPUBufferExtensions.WriteFromHostDelayed(_frustumBuffer, Presenter.FrameIndex);
            GPUBufferExtensions.WriteFromHostDelayed(_drawBuffer, Presenter.FrameIndex);
            GPUBufferExtensions.WriteFromHostDelayed(_matrices, Presenter.FrameIndex);
            GPUBufferExtensions.WriteFromHostDelayed(_colours, Presenter.FrameIndex);

            Presenter.Instance.Renderer.StartForwardRendering(frameInfo, VkAttachmentLoadOp.Load);

            GraphicsDevice.DeviceAPI.vkCmdBindVertexBuffer(frameInfo.CommandBuffer, 0, _frustumBuffer.ActiveVkBuffer);
            DrawIndirect(frameInfo.CommandBuffer, indirectStartIndex, drawCount);
            Presenter.Instance.Renderer.EndForwardRendering(frameInfo);
        }


        private void SetAndWriteBuffers()
        {
            if (_lineQueue.Count == 0 && _wireCubes.Count == 0 && _wireSpheres.Count == 0 && _frustums.Count == 0) return;
            
            var drawCount = _wireCubes.Count + _wireSpheres.Count + _lineQueue.Count + _frustums.Count;

            DebugWireFrame.SetDescriptorStorageBufferLengthFromProperty(ShaderProperties.MatricesBufferId, (uint)drawCount);
            DebugWireFrame.SetDescriptorStorageBufferLengthFromProperty(ShaderProperties.ColourBufferId, (uint)drawCount);

            DebugWireFrame.GetStorageSwapChainBuffer(MatricesBufferId).SetBuffersDirty(true);
            DebugWireFrame.GetStorageSwapChainBuffer(ColourBufferId).SetBuffersDirty(true);

            GPUBufferExtensions.WriteFromHostDelayed(_drawBuffer, Presenter.FrameIndex);
            GPUBufferExtensions.WriteFromHostDelayed(_matrices, Presenter.FrameIndex);
            GPUBufferExtensions.WriteFromHostDelayed(_colours, Presenter.FrameIndex);
        }

        private unsafe void DrawIndirect(VkCommandBuffer commandBuffer, int offset, int count)
        {
            DebugWireFrame.BindAll(commandBuffer, 0);
            GraphicsDevice.DeviceAPI.vkCmdDrawIndirect(commandBuffer, _drawBuffer.ActiveVkBuffer, (uint)offset * (uint)sizeof(VkDrawIndirectCommand), (uint)count, (uint)sizeof(VkDrawIndirectCommand));
        }

        private void CreateWireCube()
        {
            Vector3 min = new(-0.5f, -0.5f, -0.5f);
            Vector3 max = new(0.5f, 0.5f, 0.5f);
            var verts = _cubeBuffer.HostBuffer;
            verts[0] = min;
            verts[1] = new Vector3(min.X, max.Y, min.Z);
            verts[2] = new Vector3(max.X, max.Y, min.Z);
            verts[3] = new Vector3(max.X, min.Y, min.Z);
            verts[4] = min;

            verts[5] = new Vector3(min.X, min.Y, max.Z);
            verts[6] = new Vector3(min.X, max.Y, max.Z);
            verts[7] = max;
            verts[8] = new Vector3(max.X, min.Y, max.Z);
            verts[9] = new Vector3(min.X, min.Y, max.Z);
            verts[10] = new Vector3(min.X, max.Y, max.Z);

            verts[11] = new Vector3(min.X, max.Y, min.Z);
            verts[12] = new Vector3(max.X, max.Y, min.Z);

            verts[13] = max;
            verts[14] = new Vector3(max.X, min.Y, max.Z);

            verts[15] = new Vector3(max.X, min.Y, min.Z);

            _cubeBuffer.WriteFromHostBuffer();
        }
        private void CreateWireCircle()
        {
            var vertices = _circleBuffer.HostBuffer;
            float radians = 0;
            float radPerStep = (TransformExtensions.Deg2Rad * 360f) / 31f;

            for (int i = 0; i < vertices.Length - 1; i++)
            {
                Vector3 dir = new(MathF.Sin(radians), -MathF.Cos(radians), 0);

                vertices[i] = Vector3.Zero + dir * 1f;

                radians += radPerStep;
            }
            vertices[^1] = (Vector3.Zero + new Vector3(MathF.Sin(0), -MathF.Cos(0), 0)) * 1f;

            _circleBuffer.WriteFromHostBuffer();
        }
        public static void DrawLine(Vector3 start, Vector3 end)
        {
            DrawLine(start, end, Colour.White);
        }

        public static void DrawLine(Vector3 start, Vector3 end, Colour colour)
        {
            Instance._lineQueue.Enqueue(new Line(start, end, colour));
        }

        public static void DrawSphere(Vector3 centre, float radius)
        {
            DrawSphere(centre, radius, Colour.White);
        }

        public static void DrawSphere(Vector3 centre, float radius, Colour colour)
        {
            Instance._wireSpheres.Enqueue(new(new(centre, radius), colour));
        }

        public static void DrawWireCube(Vector3 centre, Vector3 size, Quaternion orientation)
        {
            DrawWireCube(centre, size, orientation, Colour.White);
        }

        public static void DrawWireCube(Vector3 centre, Vector3 size, Quaternion orientation, Colour colour)
        {
            Instance._wireCubes.Enqueue(new DrawCube(centre, size, orientation, colour));
        }

        public static void DrawFrustum(Matrix4x4 projection, Matrix4x4 ltw, Colour colour)
        {
            Instance._frustums.Enqueue(new(projection,ltw, colour));
        }

        private readonly struct DrawCube
        {
            public readonly Vector3 Centre;
            public readonly Vector3 Size;
            public readonly Quaternion Orientation;
            public readonly Colour Colour;

            public DrawCube(Vector3 centre, Vector3 size, Quaternion orientation, Colour colour)
            {
                Centre = centre;
                Size = size;
                Orientation = orientation;
                Colour = colour;
            }
        }

        private readonly struct Line
        {
            public readonly Vector3 Start;
            public readonly Vector3 End;
            public readonly Colour Colour;
            public readonly Matrix3x2 Vertices => new(Start.X, Start.Y, Start.Z, End.X, End.Y, End.Z);

            public Line(Vector3 start, Vector3 end, Colour colour)
            {
                Start = start;
                End = end;
                Colour = colour;
            }
        }

        private readonly struct Sphere
        {
            public readonly Vector4 Bounds;
            public readonly Colour Colour;

            public Sphere(Vector4 bounds, Colour colour)
            {
                Bounds = bounds;
                Colour = colour;
            }
        }

        private readonly struct Frustum
        {
            public readonly Matrix4x4 Projection;
            public readonly Matrix4x4 LTW;
            public readonly Colour Colour;

            public Frustum(Matrix4x4 projection, Matrix4x4 ltw, Colour colour)
            {
                Projection = projection;
                LTW = ltw;
                Colour = colour;
            }
        }

    }
}
