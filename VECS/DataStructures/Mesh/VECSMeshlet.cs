using MeshOptimizer;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace VECS
{
    [StructLayout(LayoutKind.Sequential, Size = 32)]
    public struct VECSMeshlet
    {
        public Meshlet Meshlet;
        public uint Visibility;

        public readonly uint Vertex_offset => Meshlet.vertex_offset;
        public readonly uint Triangle_offset => Meshlet.triangle_offset;
        public readonly uint Vertex_count => Meshlet.vertex_count;
        public readonly uint Triangle_count => Meshlet.triangle_count;


        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static implicit operator VECSMeshlet(Meshlet meshlet) => new() { Meshlet = meshlet };

    }
}
