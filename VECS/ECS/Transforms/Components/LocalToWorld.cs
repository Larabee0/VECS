using System.Numerics;
using System.Runtime.CompilerServices;

namespace VECS.ECS.Transforms
{
    public class LocalToWorldRB : RenderBuffer<LocalToWorld, ModelMatrices>
    {
        public LocalToWorldRB() : base(ShaderProperties.MatricesBufferId, // shader property
            new() { Value = Matrix4x4.Identity },                         // default component
            new(Matrix4x4.Identity))                                      // default buffer element
        {

        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override ModelMatrices GetData(LocalToWorld component)
        {
            return new(component.Value);
        }
    }

    /// <summary>
    /// stores the local to world matrix for an entity.
    /// </summary>
    public struct LocalToWorld : IComponent
    {
        public static int ComponentId { get; set; }
        public readonly int Id => ComponentId;

        public Matrix4x4 Value;
    }
}
