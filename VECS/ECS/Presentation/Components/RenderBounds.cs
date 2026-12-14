using System;
using System.Numerics;
using System.Runtime.CompilerServices;
namespace VECS.ECS.Presentation
{
    public struct RenderBounds : IComponent
    {
        public static int ComponentId { get; set; }
        public readonly int Id => ComponentId;

        public AABB Value;
        public bool Valid;

        public RenderBounds(AABB bounds, bool valid)
        {
            Value = bounds;
            Valid = valid;
        }

        public RenderBounds(ShaderAABB bounds, bool valid)
        {
            Value = bounds;
            Valid = valid;
        }
    }

    public class WorldRenderBoundsRB : RenderBuffer<WorldRenderBounds, ShaderAABB>
    {
        public readonly static int WorldRenderBoundsShaderPropertyId = "boundsBuffer".GetShaderPropertyId();

        public WorldRenderBoundsRB() : base(WorldRenderBoundsShaderPropertyId,
            new(AABB.FromCenterSize(Vector3.Zero, Vector3.One), CullOverrides.None),
            new(AABB.FromCenterSize(Vector3.Zero, Vector3.One), CullOverrides.None))
        {

        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override ShaderAABB GetData(WorldRenderBounds component)
        {
            return component.Value;
        }

    }

    public struct WorldRenderBounds : IComponent
    {
        public static int ComponentId { get; set; }
        public readonly int Id => ComponentId;

        public ShaderAABB Value;

        public WorldRenderBounds(AABB bounds, CullOverrides cullOverrides)
        {
            Value = new(bounds, cullOverrides);
        }
    }
}
