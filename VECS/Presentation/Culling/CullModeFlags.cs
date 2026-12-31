using System;

namespace VECS
{
    [Flags]
    public enum CullModeFlags : byte
    {
        None = 0,
        Frustum = 1,
        Distance = 2,
        Depth = 4,
        All = Frustum | Distance | Depth
    }

}
