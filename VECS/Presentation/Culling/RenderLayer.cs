using System;

namespace VECS
{
    [Flags]
    public enum RenderLayer : byte
    {
        None = 0,
        Default = 1,
        NoShadow = 2,
        OnlyShadow = 4,
        Transparent = 8,
        All = Default | NoShadow | OnlyShadow | Transparent
    }

}
