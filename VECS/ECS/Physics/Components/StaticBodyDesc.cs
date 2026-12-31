using BepuPhysics;

namespace VECS.ECS.Physics
{
    public struct StaticBodyDescComp : IComponent
    {
        public static int ComponentId { get; set; }
        public readonly int Id => ComponentId;

        public StaticDescription Value;
    }
}
