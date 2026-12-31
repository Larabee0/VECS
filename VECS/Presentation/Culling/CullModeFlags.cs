using System;

namespace VECS
{
    [Flags]
    public enum CullModeFlags : byte
    {
        None = 0,
        Fustrum = 1,
        Distance = 2,
        Depth = 4,
        All = Fustrum | Distance | Depth
    }

}
