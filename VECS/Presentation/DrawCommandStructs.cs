using System.Runtime.InteropServices;

namespace VECS
{
    [StructLayout(LayoutKind.Sequential, Size = 32)]
    public struct VECSDrawIndexIndirectCommand
    {
        public uint indexCount;
        public uint instanceCount;
        public uint firstIndex;
        public int vertexOffset;
        public uint firstInstance;
        public uint absMatrixIndex;
        public RenderLayer layerFlags;
        public byte drawnFlag;

        public VECSDrawIndexIndirectCommand()
        {
            layerFlags = RenderLayer.Default;
        }
    }

    [StructLayout(LayoutKind.Sequential, Size = 32)]
    public struct MeshTaskCommand
    {
        public uint MeshletStartIndex;
        public uint MeshletCount;
        public uint TaskStartIndex;
        public uint TriangleStartIndex;

        public uint VertexStartIndex;
        public uint AbsMatrixIndex;
        public uint LocalMatrixIndex;
        private readonly ushort _viewMask;
        public RenderLayer LayerFlags;

        public MeshTaskCommand(uint meshletStartIndex, uint meshletCount, uint absMatrixIndex, RenderLayer layerFlags)
        {
            MeshletStartIndex = meshletStartIndex;
            MeshletCount = meshletCount;
            AbsMatrixIndex = absMatrixIndex;
            LocalMatrixIndex = absMatrixIndex;
            LayerFlags = layerFlags;
        }
    }


    [StructLayout(LayoutKind.Sequential, Size = 20)]
    public struct MeshIndirectDraw
    {
        public uint GroupCountX;
        public uint GroupCountY;
        public uint GroupCountZ;
        public uint CommandStart;
        public uint CommandEnd;
    }

}
