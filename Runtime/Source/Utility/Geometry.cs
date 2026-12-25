using System;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine;
using Unity.Mathematics;
using System.Runtime.CompilerServices;

namespace Landscape.FoliagePipeline
{
    [Serializable]
    public struct FrustumPlane : IEquatable<FrustumPlane>
    {
        private float4 m_NormalDist;

        public float4 normalDist { get { return m_NormalDist; } set { m_NormalDist = value; } }


        public FrustumPlane(float3 inNormal, float d)
        {
            m_NormalDist = new float4(1, 1, 1, 1);
            m_NormalDist.xyz = math.normalize(inNormal);
            m_NormalDist.w = d;
        }

        public override bool Equals(object other)
        {
            if (!(other is FrustumPlane)) return false;

            return Equals((FrustumPlane)other);
        }

        public bool Equals(FrustumPlane other)
        {
            return normalDist.Equals(other.normalDist);
        }

        public override int GetHashCode()
        {
            return m_NormalDist.GetHashCode();
        }

        public static implicit operator FrustumPlane(Plane plane) { return new FrustumPlane(plane.normal, plane.distance); }
    }

    [Serializable]
    public struct Aabb : IEquatable<Aabb>
    {
        [SerializeField]
        private float3 m_Center;
        [SerializeField]
        private float3 m_Extents;

        public float3 center { get { return m_Center; } set { m_Center = value; } }
        public float3 size { get { return m_Extents * 2.0F; } set { m_Extents = value * 0.5F; } }
        public float3 extents { get { return m_Extents; } set { m_Extents = value; } }
        public float3 min { get { return center - extents; } set { SetMinMax(value, max); } }
        public float3 max { get { return center + extents; } set { SetMinMax(min, value); } }

        public Aabb(float3 center, float3 size)
        {
            m_Center = center;
            m_Extents = size * 0.5F;
        }

        public override bool Equals(object other)
        {
            if (!(other is Aabb)) return false;

            return Equals((Aabb)other);
        }

        public bool Equals(Aabb other)
        {
            return center.Equals(other.center) && extents.Equals(other.extents);
        }

        public override int GetHashCode()
        {
            return center.GetHashCode() ^ (extents.GetHashCode() << 2);
        }

        public void SetMinMax(in float3 min, in float3 max)
        {
            extents = (max - min) * 0.5F;
            center = min + extents;
        }

        public void Encapsulate(in Aabb other)
        {
            SetMinMax(math.min(min, other.min), math.max(max, other.max));
        }

        public static implicit operator Bounds(Aabb AABB) { return new Bounds(AABB.center, AABB.size); }

        public static implicit operator Aabb(Bounds Bound) { return new Aabb(Bound.center, Bound.size); }
    }

    [Serializable]
    public struct BoundSphere : IEquatable<BoundSphere>
    {
        private float m_Radius;
        private float3 m_Center;

        public float radius { get { return m_Radius; } set { m_Radius = value; } }
        public float3 center { get { return m_Center; } set { m_Center = value; } }


        public BoundSphere(float radius, float3 center)
        {
            m_Radius = radius;
            m_Center = center;
        }

        public override bool Equals(object other)
        {
            if (!(other is BoundSphere)) return false;

            return Equals((BoundSphere)other);
        }

        public bool Equals(BoundSphere other)
        {
            return radius.Equals(other.radius) && center.Equals(other.center);
        }

        public override int GetHashCode()
        {
            return radius.GetHashCode() ^ (center.GetHashCode() << 2);
        }
    }

#if UNITY_EDITOR
    public class TerrainTexture
    {
        public Texture2D HeightMap;

        public TerrainTexture(int TextureSize)
        {
            HeightMap = new Texture2D(TextureSize, TextureSize, TextureFormat.R16, false, true);
        }

        public void TerrainDataToHeightmap(TerrainData InTerrainData)
        {
            if (HeightMap.width != 0)
                HeightmapLoader.TerrainDataToTexture(HeightMap, InTerrainData);
        }

        public void Release()
        {
            UnityEngine.Object.DestroyImmediate(HeightMap);
        }
    }
#endif

    public static class HeightmapLoader
    {
        public static void TerrainDataToTexture(Texture2D SourceHeightMap, TerrainData DescTerrainData)
        {
#if UNITY_EDITOR
            Undo.RegisterCompleteObjectUndo(SourceHeightMap, "CopyTerrainDataToTexture");
#endif

            int TextureSize = SourceHeightMap.width;
            Color[] HeightData = new Color[TextureSize * TextureSize];
            for (int x = 0; x <= TextureSize - 1; ++x)
            {
                for (int y = 0; y <= TextureSize - 1; ++y)
                {
                    HeightData[x * TextureSize + y].r = DescTerrainData.GetHeight(y, (TextureSize - 1) - x) / DescTerrainData.heightmapScale.y;
                    HeightData[x * TextureSize + y].g = DescTerrainData.GetHeight(y, (TextureSize - 1) - x) / DescTerrainData.heightmapScale.y;
                    HeightData[x * TextureSize + y].b = DescTerrainData.GetHeight(y, (TextureSize - 1) - x) / DescTerrainData.heightmapScale.y;
                    HeightData[x * TextureSize + y].a = 1;
                }
            }

            SourceHeightMap.SetPixels(HeightData, 0);
            SourceHeightMap.Apply();
        }
    }

    public static class Geometry
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Aabb CalculateWorldBound(in Aabb bound, in TreeElement element)
        {
            float4 center = new float4(bound.center, 1f);
            Aabb box = default;
            box.center = new float3(math.dot(element.rowX, center), math.dot(element.rowY, center), math.dot(element.rowZ, center));
            box.extents = new float3(math.dot(math.abs(element.rowX.xyz), bound.extents), math.dot(math.abs(element.rowY.xyz), bound.extents), math.dot(math.abs(element.rowZ.xyz), bound.extents));
            return box;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static unsafe bool InsidePlanes(in Aabb box, FrustumPlane* planes, in int planeCount)
        {
            for (int i = 0; i < planeCount; ++i)
            {
                float4 plane = planes[i].normalDist;
                if (math.dot(plane.xyz, box.center) + plane.w + math.dot(math.abs(plane.xyz), box.extents) < 0f) { return false; }
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Squared(in float a)
        {
            return a * a;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float4x4 GetProjectionMatrix(in float fieldOfView, in float width, in float height, in float minZ, in float maxZ)
        {
            float vertical = 1.0f / math.tan(math.radians(fieldOfView) * 0.5f);
            float4 column0 = new float4(vertical * height / width, 0.0f, 0.0f, 0.0f);
            float4 column1 = new float4(0.0f, vertical, 0.0f, 0.0f);
            float4 column2 = new float4(0.0f, 0.0f, minZ == maxZ ? 1.0f : maxZ / (maxZ - minZ), 1.0f);
            float4 column3 = new float4(0.0f, 0.0f, -minZ * (minZ == maxZ ? 1.0f : maxZ / (maxZ - minZ)), 0.0f);

            return new float4x4(column0, column1, column2, column3);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float4x4 GetLodProjectionMatrix(Camera camera)
        {
            if (!camera.orthographic)
            {
                return GetProjectionMatrix(camera.fieldOfView, camera.pixelWidth, camera.pixelHeight, camera.nearClipPlane, camera.farClipPlane);
            }
            float vertical = 1f / math.max(camera.orthographicSize, 0.0001f);
            float horizontal = vertical * camera.pixelHeight / math.max(camera.pixelWidth, 1);
            return new float4x4(new float4(horizontal, 0f, 0f, 0f), new float4(0f, vertical, 0f, 0f),
                new float4(0f, 0f, 1f, 0f), new float4(0f, 0f, 0f, 1f));
        }

        // view.w is the vertical projection scale; it is negative for orthographic views, which do not shrink with distance.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float4 GetLodView(in float3 viewOrigin, in float4x4 lodProjection)
        {
            return new float4(viewOrigin, lodProjection.c3.w > 0.5f ? -lodProjection.c1.y : lodProjection.c1.y);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ComputeBoundsScreenRadiusSquared(in Aabb box, in float4 lodView)
        {
            float scale = 0.5f * lodView.w * math.cmax(box.extents);
            return scale * scale / (lodView.w < 0f ? 1f : math.max(1f, math.distancesq(box.center, lodView.xyz)));
        }

        //Debug
        public static Color[] LODColors = new Color[7] { new Color(1, 1, 1, 1), new Color(1, 0, 0, 1), new Color(0, 1, 0, 1), new Color(0, 0, 1, 1), new Color(1, 1, 0, 1), new Color(1, 0, 1, 1), new Color(0, 1, 1, 1) };
#if UNITY_EDITOR
        public static void DrawBound(Bounds b, Color DebugColor)
        {
            // bottom
            var p1 = new Vector3(b.min.x, b.min.y, b.min.z);
            var p2 = new Vector3(b.max.x, b.min.y, b.min.z);
            var p3 = new Vector3(b.max.x, b.min.y, b.max.z);
            var p4 = new Vector3(b.min.x, b.min.y, b.max.z);

            Debug.DrawLine(p1, p2, DebugColor);
            Debug.DrawLine(p2, p3, DebugColor);
            Debug.DrawLine(p3, p4, DebugColor);
            Debug.DrawLine(p4, p1, DebugColor);

            // top
            var p5 = new Vector3(b.min.x, b.max.y, b.min.z);
            var p6 = new Vector3(b.max.x, b.max.y, b.min.z);
            var p7 = new Vector3(b.max.x, b.max.y, b.max.z);
            var p8 = new Vector3(b.min.x, b.max.y, b.max.z);

            Debug.DrawLine(p5, p6, DebugColor);
            Debug.DrawLine(p6, p7, DebugColor);
            Debug.DrawLine(p7, p8, DebugColor);
            Debug.DrawLine(p8, p5, DebugColor);

            // sides
            Debug.DrawLine(p1, p5, DebugColor);
            Debug.DrawLine(p2, p6, DebugColor);
            Debug.DrawLine(p3, p7, DebugColor);
            Debug.DrawLine(p4, p8, DebugColor);
        }
#endif
    }
}
