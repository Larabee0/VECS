using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace VECS.ECS.Presentation
{
    public class MainColourRB : RenderBuffer<MainColour, Vector4>
    {
        public readonly static int ColourShaderPropertyId = "colourBuffer".GetShaderPropertyId();

        public MainColourRB() : base(ColourShaderPropertyId,
            new() { Value = Vector4.One },
            Vector4.One)
        {

        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override Vector4 GetData(MainColour component)
        {
            return component.Value;
        }
    }

    public struct MainColour : IComponent
    {
        public static int ComponentId { get; set; }
        public readonly int Id => ComponentId;

        public Vector4 Value;
    }

    public struct RenderMesh : IComponent
    {
        public static int ComponentId { get; set; }
        public readonly int Id => ComponentId;

        public DirectSubMeshIndex Mesh;
        public MaterialIndex Material;
        public CullOverrides CullOverrides;
        public RenderLayer LayerFlags;

        public RenderMesh()
        {
            LayerFlags = RenderLayer.Default;
        }


        public readonly int MeshHash => Mesh.Hash;
        public readonly int SubMesh => Mesh.SubMesh;
        public readonly int MatHash => Material.Hash;
        public readonly int MatVar => Material.Variant;
        public readonly int MatEntity => Material.Entity;
#if DEBUG
        public readonly DirectMesh DEBUG_DirectMesh => AssetDataBase<DirectMesh>.GetHashedSilentFail(Mesh.Hash);
        public readonly DirectSubMesh DEBUG_DirectSubMesh => DirectSubMesh.GetSubMeshAtIndex(Mesh);
        public readonly GraphicsPipeline DEBUG_Mat => AssetDataBase<GraphicsPipeline>.GetHashedSilentFail(MatHash);
#endif
        public static bool ShouldMakeNewDrawCmd(RenderMesh a, RenderMesh b)
        {
            return a.Mesh.Hash != b.Mesh.Hash || a.Material.Hash != b.Material.Hash || a.Material.Variant != b.Material.Variant || a.Material.Entity != b.Material.Entity;
        }
    }
}
