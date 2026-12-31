using System;

namespace VECS
{
    [Flags]
    public enum TexOutputLayer : ushort
    {
        None = 0,
        One = 1,
        two = 2,
        Three = 4,
        Four = 8,
        Five = 16,
        Six = 32,
        All = One | two | Three | Four | Five | Six

    }

}
