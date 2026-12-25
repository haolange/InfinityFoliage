using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Landscape.FoliagePipeline
{
    public class GrassDensityPage
    {
        public int grassIndex;
        public int resolution;
        public int numSection;
        public int pageX;
        public int pageY;
        public int xStart;
        public int yStart;
        public int width;
        public int height;
        public int instanceCount;
        public byte[] density;
    }

    internal unsafe struct TreeAssetView
    {
        public int cellCount;
        public int instanceCount;
        public int* cellCounts;
        public InstanceTransform* transforms;
    }

    public static class FoliageAssetCodec
    {
        public const int PageAxis = 4;
        public const int BaseDivisor = 8;
        private const int GrassKind = 0x53524746; // FGRS
        private const int GrassLayout = (PageAxis << 16) | BaseDivisor;
        private const int TreeKind = 0x45525446; // FTRE
        private const int TreeRecordSize = 36;
        private const int TreeHeaderSize = 5 * sizeof(int);
        private const int TreeLayout = (sizeof(int) << 16) | TreeRecordSize;
        private const int MaxPayload = 64 * 1024 * 1024;

        public static string TerrainPath(string assetKey)
        {
            if (string.IsNullOrEmpty(assetKey)) { throw new InvalidDataException("Foliage asset key is missing; rebake this Terrain."); }
            return assetKey;
        }

        public static string GrassBasePath(string assetKey, in int grassIndex)
        {
            return TerrainPath(assetKey) + "/grass_" + grassIndex + "_base";
        }

        public static string GrassPagePath(string assetKey, in int grassIndex, in int pageX, in int pageY)
        {
            return TerrainPath(assetKey) + "/grass_" + grassIndex + "_page_" + pageX + "_" + pageY;
        }

        public static string TreePath(string assetKey, in int treeIndex)
        {
            return TerrainPath(assetKey) + "/tree_" + treeIndex;
        }

        public static byte BaseDensity(in byte density, in int x, in int y, in int grassIndex)
        {
            uint h = (uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)grassIndex * 83492791u;
            h ^= h >> 13;
            h *= 1274126177u;
            return (byte)((density + (h & 7u)) / BaseDivisor);
        }

        public static GrassDensityPage CreateGrassPage(in int grassIndex, in int resolution, in int numSection, in int pageX, in int pageY, byte[] density)
        {
            if (resolution <= 0 || numSection <= 0 || resolution % numSection != 0 || density == null)
            {
                throw new InvalidDataException("Invalid grass density grid.");
            }
            if ((pageX != -1 || pageY != -1) && (pageX < 0 || pageX >= PageAxis || pageY < 0 || pageY >= PageAxis))
            {
                throw new InvalidDataException("Invalid grass detail page.");
            }

            int xStart = pageX < 0 ? 0 : (pageX * resolution) / PageAxis;
            int yStart = pageY < 0 ? 0 : (pageY * resolution) / PageAxis;
            int xEnd = pageX < 0 ? resolution : ((pageX + 1) * resolution) / PageAxis;
            int yEnd = pageY < 0 ? resolution : ((pageY + 1) * resolution) / PageAxis;
            int width = xEnd - xStart;
            int height = yEnd - yStart;
            if (density.Length != width * height) { throw new InvalidDataException("Grass density page size does not match its Terrain."); }

            int instanceCount = 0;
            for (int i = 0; i < density.Length; ++i) { instanceCount += density[i]; }
            GrassDensityPage page = new GrassDensityPage();
            page.grassIndex = grassIndex;
            page.resolution = resolution;
            page.numSection = numSection;
            page.pageX = pageX;
            page.pageY = pageY;
            page.xStart = xStart;
            page.yStart = yStart;
            page.width = width;
            page.height = height;
            page.instanceCount = instanceCount;
            page.density = density;
            return page;
        }

        public static byte[] EncodeGrass(GrassDensityPage page)
        {
            if (page == null) { throw new ArgumentNullException(nameof(page)); }
            using (MemoryStream payload = new MemoryStream())
            {
                using (BinaryWriter writer = new BinaryWriter(payload, System.Text.Encoding.UTF8, true))
                {
                    writer.Write(page.grassIndex);
                    writer.Write(page.resolution);
                    writer.Write(page.numSection);
                    writer.Write(page.pageX);
                    writer.Write(page.pageY);
                    writer.Write(page.density.Length);
                    writer.Write(page.density);
                }
                return Pack(GrassKind, GrassLayout, payload.ToArray());
            }
        }

        public static GrassDensityPage DecodeGrass(byte[] bytes, in int expectedGrassIndex, in int expectedResolution, in int expectedSections, in int expectedPageX, in int expectedPageY)
        {
            using (BinaryReader reader = OpenPayload(bytes, GrassKind, GrassLayout))
            {
                int grassIndex = reader.ReadInt32();
                int resolution = reader.ReadInt32();
                int numSection = reader.ReadInt32();
                int pageX = reader.ReadInt32();
                int pageY = reader.ReadInt32();
                if (grassIndex != expectedGrassIndex || resolution != expectedResolution || numSection != expectedSections || pageX != expectedPageX || pageY != expectedPageY)
                {
                    throw new InvalidDataException("Grass page does not match the baked Terrain.");
                }
                int length = reader.ReadInt32();
                if (length < 0 || length > MaxPayload) { throw new InvalidDataException("Invalid grass page length."); }
                byte[] density = reader.ReadBytes(length);
                GrassDensityPage page = CreateGrassPage(grassIndex, resolution, numSection, pageX, pageY, density);
                if (reader.BaseStream.Position != reader.BaseStream.Length) { throw new InvalidDataException("Grass page has trailing data."); }
                return page;
            }
        }

        // Records are stored in runtime order: cells first to last, Morton order inside each cell.
        public static byte[] EncodeTree(in int treeIndex, List<InstanceTransform> transforms, int[] cellCounts)
        {
            if (transforms == null) { throw new ArgumentNullException(nameof(transforms)); }
            if (cellCounts == null) { throw new ArgumentNullException(nameof(cellCounts)); }
            using (MemoryStream output = new MemoryStream(TreeHeaderSize + (cellCounts.Length * sizeof(int)) + (transforms.Count * TreeRecordSize)))
            {
                using (BinaryWriter writer = new BinaryWriter(output, System.Text.Encoding.UTF8, true))
                {
                    writer.Write(TreeKind);
                    writer.Write(TreeLayout);
                    writer.Write(treeIndex);
                    writer.Write(cellCounts.Length);
                    writer.Write(transforms.Count);
                    for (int i = 0; i < cellCounts.Length; ++i) { writer.Write(cellCounts[i]); }
                    for (int i = 0; i < transforms.Count; ++i)
                    {
                        InstanceTransform value = transforms[i];
                        writer.Write(value.position.x); writer.Write(value.position.y); writer.Write(value.position.z);
                        writer.Write(value.rotation.x); writer.Write(value.rotation.y); writer.Write(value.rotation.z);
                        writer.Write(value.scale.x); writer.Write(value.scale.y); writer.Write(value.scale.z);
                    }
                }
                return output.ToArray();
            }
        }

        internal static unsafe TreeAssetView OpenTree(NativeArray<byte> bytes, in int expectedTreeIndex)
        {
            int* header = (int*)bytes.GetUnsafeReadOnlyPtr();
            if (bytes.Length < TreeHeaderSize || header[0] != TreeKind || header[1] != TreeLayout)
            {
                throw new InvalidDataException("Foliage asset does not match this package; rebake this Terrain.");
            }
            if (header[2] != expectedTreeIndex) { throw new InvalidDataException("Tree asset species does not match the Terrain."); }
            TreeAssetView view;
            view.cellCount = header[3];
            view.instanceCount = header[4];
            view.cellCounts = header + 5;
            if (view.cellCount < 0 || view.instanceCount < 0 ||
                bytes.Length != TreeHeaderSize + ((long)view.cellCount * sizeof(int)) + ((long)view.instanceCount * TreeRecordSize))
            {
                throw new InvalidDataException("Tree asset length does not match its candidates.");
            }
            view.transforms = (InstanceTransform*)(view.cellCounts + view.cellCount);
            long total = 0;
            for (int i = 0; i < view.cellCount; ++i)
            {
                if (view.cellCounts[i] <= 0) { throw new InvalidDataException("Tree asset has an empty cell."); }
                total += view.cellCounts[i];
            }
            if (total != view.instanceCount) { throw new InvalidDataException("Tree asset cells do not match its candidates."); }
            return view;
        }

        private static byte[] Pack(in int kind, in int layout, byte[] payload)
        {
            using (MemoryStream output = new MemoryStream())
            {
                using (BinaryWriter writer = new BinaryWriter(output, System.Text.Encoding.UTF8, true))
                {
                    writer.Write(kind);
                    writer.Write(layout);
                    writer.Write(payload.Length);
                    writer.Write(Hash(payload));
                    using (DeflateStream compressed = new DeflateStream(output, CompressionLevel.Optimal, true))
                    {
                        compressed.Write(payload, 0, payload.Length);
                    }
                }
                return output.ToArray();
            }
        }

        private static BinaryReader OpenPayload(byte[] bytes, in int kind, in int layout)
        {
            if (bytes == null) { throw new ArgumentNullException(nameof(bytes)); }
            using (MemoryStream input = new MemoryStream(bytes, false))
            using (BinaryReader reader = new BinaryReader(input))
            {
                if (reader.ReadInt32() != kind || reader.ReadInt32() != layout)
                {
                    throw new InvalidDataException("Foliage asset does not match this package; rebake this Terrain.");
                }
                int length = reader.ReadInt32();
                uint expectedHash = reader.ReadUInt32();
                if (length < 0 || length > MaxPayload) { throw new InvalidDataException("Invalid foliage asset length."); }
                byte[] payload = new byte[length];
                using (DeflateStream compressed = new DeflateStream(input, CompressionMode.Decompress, true))
                {
                    int position = 0;
                    while (position < length)
                    {
                        int read = compressed.Read(payload, position, length - position);
                        if (read == 0) { throw new EndOfStreamException("Foliage asset is truncated."); }
                        position += read;
                    }
                    if (compressed.ReadByte() != -1) { throw new InvalidDataException("Foliage asset length mismatch."); }
                }
                if (Hash(payload) != expectedHash) { throw new InvalidDataException("Foliage asset checksum mismatch."); }
                return new BinaryReader(new MemoryStream(payload, false));
            }
        }

        private static uint Hash(byte[] bytes)
        {
            uint hash = 2166136261u;
            for (int i = 0; i < bytes.Length; ++i) { hash = (hash ^ bytes[i]) * 16777619u; }
            return hash;
        }
    }
}
