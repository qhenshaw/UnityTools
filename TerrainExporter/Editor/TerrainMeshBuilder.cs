using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityTools.TerrainExporter.Editor
{
    public enum TerrainPivot
    {
        [InspectorName("Terrain Corner")] TerrainCorner,
        [InspectorName("World Origin")] WorldOrigin,
        [InspectorName("Center (Base Height)")] Center,
    }

    // Builds a regular grid mesh from a terrain's heightmap.
    //
    // The grid takes every Step-th heightmap sample and always the last one, so the mesh covers the whole terrain at any
    // step. A quad is cut if any hole cell under it is a hole. Normals come from the full-resolution terrain, UVs run 0-1
    // across it, and tangents are computed from those. Vertices are relative to the chosen pivot (see PivotOffset).
    public static class TerrainMeshBuilder
    {
        // The heightmap sample indices along one axis: 0, step, 2*step, ..., and always the last sample.
        public static List<int> GridIndices(int resolution, int step)
        {
            step = Mathf.Max(1, step);
            var indices = new List<int>();
            for (int i = 0; i < resolution - 1; i += step)
                indices.Add(i);
            indices.Add(resolution - 1);
            return indices;
        }

        // Vertex and triangle counts before holes are cut, for the window's preview.
        public static (int vertices, int triangles) EstimateCounts(TerrainData data, int step)
        {
            int n = GridIndices(data.heightmapResolution, step).Count;
            return (n * n, (n - 1) * (n - 1) * 2);
        }

        // The pivot's position in terrain-local space. Vertices are stored relative to it.
        public static Vector3 PivotOffset(Terrain terrain, TerrainPivot pivot)
        {
            Vector3 size = terrain.terrainData.size;
            switch (pivot)
            {
                case TerrainPivot.WorldOrigin: return -terrain.transform.position;
                case TerrainPivot.Center: return new Vector3(size.x * 0.5f, 0f, size.z * 0.5f);
                default: return Vector3.zero;
            }
        }

        public static Mesh Build(Terrain terrain, int step, TerrainPivot pivot)
        {
            TerrainData data = terrain.terrainData;
            int res = data.heightmapResolution;
            Vector3 size = data.size;
            Vector3 offset = PivotOffset(terrain, pivot);

            List<int> grid = GridIndices(res, step);
            int n = grid.Count;
            float[,] heights = data.GetHeights(0, 0, res, res); // [z, x]

            // Vertices, in terrain-local meters relative to the pivot.
            var positions = new Vector3[n * n];
            var normals = new Vector3[n * n];
            var uvs = new Vector2[n * n];
            for (int zi = 0; zi < n; zi++)
            {
                int z = grid[zi];
                float v = z / (float)(res - 1);
                for (int xi = 0; xi < n; xi++)
                {
                    int x = grid[xi];
                    float u = x / (float)(res - 1);
                    int i = zi * n + xi;
                    positions[i] = new Vector3(u * size.x, heights[z, x] * size.y, v * size.z) - offset;
                    normals[i] = data.GetInterpolatedNormal(u, v);
                    uvs[i] = new Vector2(u, v);
                }
            }

            // Triangles, skipping quads with a hole under them. The hole map is one cell per heightmap quad (true = solid).
            bool[,] solid = data.GetHoles(0, 0, res - 1, res - 1); // [z, x]
            var triangles = new List<int>((n - 1) * (n - 1) * 6);
            for (int zi = 0; zi < n - 1; zi++)
            {
                for (int xi = 0; xi < n - 1; xi++)
                {
                    if (HasHole(solid, grid[xi], grid[xi + 1], grid[zi], grid[zi + 1]))
                        continue;

                    int i00 = zi * n + xi, i10 = i00 + 1, i01 = i00 + n, i11 = i01 + 1;
                    triangles.Add(i00); triangles.Add(i01); triangles.Add(i10);
                    triangles.Add(i10); triangles.Add(i01); triangles.Add(i11);
                }
            }

            Compact(ref positions, ref normals, ref uvs, triangles);

            var mesh = new Mesh { name = terrain.name, indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        // True if any hole cell in [x0, x1) x [z0, z1) is a hole.
        static bool HasHole(bool[,] solid, int x0, int x1, int z0, int z1)
        {
            if (solid == null)
                return false;
            for (int z = z0; z < z1; z++)
                for (int x = x0; x < x1; x++)
                    if (!solid[z, x])
                        return true;
            return false;
        }

        // Drops vertices no triangle uses (the ones only holes touched) and remaps the triangles.
        static void Compact(ref Vector3[] positions, ref Vector3[] normals, ref Vector2[] uvs, List<int> triangles)
        {
            var used = new bool[positions.Length];
            foreach (int t in triangles)
                used[t] = true;

            var remap = new int[positions.Length];
            int count = 0;
            for (int i = 0; i < remap.Length; i++)
                remap[i] = used[i] ? count++ : -1;

            if (count == positions.Length)
                return;

            var p = new Vector3[count];
            var nm = new Vector3[count];
            var uv = new Vector2[count];
            for (int i = 0; i < remap.Length; i++)
            {
                if (remap[i] < 0)
                    continue;
                p[remap[i]] = positions[i];
                nm[remap[i]] = normals[i];
                uv[remap[i]] = uvs[i];
            }
            for (int i = 0; i < triangles.Count; i++)
                triangles[i] = remap[triangles[i]];

            positions = p;
            normals = nm;
            uvs = uv;
        }
    }
}
