using System;
using VECS.LowLevel;

namespace VECS
{
    [Flags]
    public enum DrawMode : byte
    {
        None,
        Vertex = 1,
        Mesh = 2,
        All = Mesh | Vertex
    }

    public static class DrawModeExtensions
    {
        public static DrawMode NormalizeForMeshShading(this DrawMode drawType)
        {
            return !GraphicsDevice.MeshShading && (DrawMode.Mesh | drawType) == drawType ? DrawMode.Vertex : drawType;
        }
    }
}
