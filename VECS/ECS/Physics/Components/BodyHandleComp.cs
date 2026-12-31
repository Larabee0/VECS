using BepuPhysics;

namespace VECS.ECS.Physics
{
    public struct BodyHandleComp : IComponent
    {
        public static int ComponentId { get; set; }
        public readonly int Id => ComponentId;

        public BodyHandle Value;
    }
}
