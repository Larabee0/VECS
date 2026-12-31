using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
#if DEBUG
#endif

namespace VECS
{
    [StructLayout(LayoutKind.Sequential, Size = 496)]
    public struct CullData
    {
        public Matrix4x4 ViewProj;
        public Matrix4x4 ViewProj1;
        public Matrix4x4 ViewProj2;
        public Matrix4x4 ViewProj3;
        public Matrix4x4 ViewProj4;
        public Matrix4x4 ViewProj5;
        public Matrix4x4 View;
        public Vector4 Pyramid;
        public float ZNear;
        public float P00;
        public float P11;
        public uint SphereCount;
        public uint DrawCount;
        public uint ProjectionSelect;
        public ushort ProjectionOffset;
        public ushort LayerCount;
        public RenderLayer IncludeMask;
        public RenderLayer ExcludeMask;
        public CullModeFlags CullMode;
        public CullShape CullShape;

        public readonly Vector4 this[int i] => i switch
        {
            0 => ViewProj.GetMatrixColumn(3) + ViewProj.GetMatrixColumn(0),
            1 => ViewProj.GetMatrixColumn(3) - ViewProj.GetMatrixColumn(0),
            2 => ViewProj.GetMatrixColumn(3) - ViewProj.GetMatrixColumn(1),
            3 => ViewProj.GetMatrixColumn(3) + ViewProj.GetMatrixColumn(1),
            4 => ViewProj.GetMatrixColumn(3) - ViewProj.GetMatrixColumn(2),
            5 => ViewProj.GetMatrixColumn(3) + ViewProj.GetMatrixColumn(2),
            _ => throw new IndexOutOfRangeException(),
        };

        public void SetSphere(Vector4 sphere, int i, int m)
        {
            switch (m)
            {
                case 0:
                    ViewProj.SetMatrixRow(i % 4, sphere);
                    break;
                case 1:
                    ViewProj1.SetMatrixRow(i % 4, sphere);
                    break;
                case 2:
                    ViewProj2.SetMatrixRow(i % 4, sphere);
                    break;
                case 3:
                    ViewProj3.SetMatrixRow(i % 4, sphere);
                    break;
                case 4:
                    ViewProj4.SetMatrixRow(i % 4, sphere);
                    break;
                case 5:
                    ViewProj5.SetMatrixRow(i % 4, sphere);
                    break;
                default:
                    break;
            }
        }

        public CullData(RenderLayer includeMask, RenderLayer excludeMask, CullModeFlags cullMode, Vector4 depthPyramidSize, float zNear, Matrix4x4 projection, Matrix4x4 view)
        {
            ViewProj = view * projection;
            ZNear = zNear;
            P00 = ViewProj[0, 0];
            P11 = ViewProj[1, 1];

            Pyramid = depthPyramidSize;

            CullMode = cullMode;
            DrawCount = 0;
            IncludeMask = includeMask;
            ExcludeMask = excludeMask;
            CullShape = CullShape.Fustrum;
            View = view;
        }

        public CullData(RenderLayer includeMask, RenderLayer excludeMask, CullModeFlags cullMode, Vector4 depthPyramidSize, float zNear, Matrix4x4 viewProjection)
        {
            ViewProj = viewProjection;
            ZNear = zNear;
            P00 = ViewProj[0, 0];
            P11 = ViewProj[1, 1];

            Pyramid = depthPyramidSize;

            CullMode = cullMode;
            DrawCount = 0;
            IncludeMask = includeMask;
            ExcludeMask = excludeMask;
            CullShape = CullShape.Fustrum;
            View = Matrix4x4.Identity;
        }

        public CullData(RenderLayer includeMask, RenderLayer excludeMask, CullModeFlags cullMode, Vector4 depthPyramidSize, ushort projectionOffset, Span<Vector4> spheres)
        {
            Debug.Assert(spheres.Length <= 15);

            ViewProj = Matrix4x4.Identity;
            ViewProj1 = Matrix4x4.Identity;
            ViewProj2 = Matrix4x4.Identity;
            ViewProj3 = Matrix4x4.Identity;
            ViewProj4 = Matrix4x4.Identity;
            ViewProj5 = Matrix4x4.Identity;
            for (int i = 0, m = 0; i < spheres.Length; i++, m += (i + 1 % 4) == 0 ? 1 : 0)
            {
                SetSphere(spheres[i], i, m);
            }

            SphereCount = (uint)spheres.Length;
            ZNear = 0;
            P00 = ViewProj[0, 0];
            P11 = ViewProj[1, 1];

            Pyramid = depthPyramidSize;

            CullMode = cullMode;
            DrawCount = 0;
            IncludeMask = includeMask;
            ExcludeMask = excludeMask;
            CullShape = CullShape.Sphere;
            ProjectionOffset = projectionOffset;
            ProjectionSelect = 4;
            LayerCount = 1;

            View = Matrix4x4.Identity;
        }

        public CullData(RenderLayer includeMask, RenderLayer excludeMask, CullModeFlags cullMode, Vector4 depthPyramidSize, uint projectionSelect, ushort projectionOffset, Matrix4x4 cubeProjectionMatrix, Span<Matrix4x4> viewMatrices)
        {
            Debug.Assert(viewMatrices.Length >= 6);
            View = viewMatrices[0];
            ViewProj = viewMatrices[0] *  cubeProjectionMatrix;
            ViewProj1 = viewMatrices[1] * cubeProjectionMatrix;
            ViewProj2 = viewMatrices[2] * cubeProjectionMatrix;
            ViewProj3 = viewMatrices[3] * cubeProjectionMatrix;
            ViewProj4 = viewMatrices[4] * cubeProjectionMatrix;
            ViewProj5 = viewMatrices[5] * cubeProjectionMatrix;

            ZNear = 0;
            P00 = ViewProj[0, 0];
            P11 = ViewProj[1, 1];

            Pyramid = depthPyramidSize;

            CullMode = cullMode;
            DrawCount = 0;
            IncludeMask = includeMask;
            ExcludeMask = excludeMask;
            CullShape = CullShape.Fustrum;
            ProjectionSelect = projectionSelect;
            ProjectionOffset = projectionOffset;
            LayerCount = 6;
        }

        public CullData(RenderLayer includeMask, RenderLayer excludeMask, CullModeFlags cullMode, Vector4 depthPyramidSize, uint projectionSelect, ushort projectionOffset, ushort layerCount, float zNear, Span<Matrix4x4> projectionMatrices, Span<Matrix4x4> viewMatrices)
        {
            Debug.Assert(viewMatrices.Length >= 4);
            Debug.Assert(projectionMatrices.Length >= 4);
            View = viewMatrices[0];
            ViewProj = viewMatrices[0] * projectionMatrices[0];
            ViewProj1 = viewMatrices[1] * projectionMatrices[1];
            ViewProj2 = viewMatrices[2] * projectionMatrices[2];
            ViewProj3 = viewMatrices[3] * projectionMatrices[3];

            ZNear = zNear;
            P00 = ViewProj[0, 0];
            P11 = ViewProj[1, 1];


            Pyramid = depthPyramidSize;
            CullMode = cullMode;
            DrawCount = 0;
            IncludeMask = includeMask;
            ExcludeMask = excludeMask;
            ProjectionSelect = projectionSelect;
            ProjectionOffset = projectionOffset;
            LayerCount = layerCount;
            CullShape = CullShape.Fustrum;

        }
    }

}
