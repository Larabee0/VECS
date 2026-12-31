using System.Collections.Generic;
#if DEBUG
#endif
using VECS.ECS.Presentation;

namespace VECS
{
    internal readonly struct RenderMeshMaterialDrawComparerer : IComparer<RenderMesh>, IComparer<MaterialDrawCommand>
    {
        public readonly static RenderMeshMaterialDrawComparerer Comparer = new();

        public readonly int Compare(RenderMesh x, RenderMesh y)
        {
            var matX = x.Material;
            var matY = y.Material;
            var comp = matX.Transparent.CompareTo(matY.Transparent);
            if (comp != 0) return comp;
            comp = matX.Hash.CompareTo(matY.Hash);
            if (comp != 0) return comp;
            comp = matX.Variant.CompareTo(matY.Variant);
            if (comp != 0) return comp;
            comp = matX.Entity.CompareTo(matY.Entity);
            if (comp != 0) return comp;

            var meshX = x.Mesh;
            var meshY = y.Mesh;
            comp = meshX.Hash.CompareTo(meshY.Hash);
            if (comp != 0) return comp;
            return meshX.SubMesh.CompareTo(meshY.SubMesh);

        }

        public int Compare(MaterialDrawCommand x, MaterialDrawCommand y)
        {
            var comp = x.Material.CompareTo(y.Material);
            if(comp != 0) return comp;
            comp =  x.Variant.CompareTo(y.Variant);
            if (comp != 0) return comp;
            comp = x.Entity.CompareTo(y.Entity);
            if (comp != 0) return comp;
            return x.DirectMesh.CompareTo(y.DirectMesh);
        }
    }
}
