using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace PulchraCompanion
{
    /// <summary>
    /// Readable copies of the hideout's collider meshes, from tools/extract_hideout_colliders.py. The built game keeps
    /// most collider meshes unreadable, and the navmesh builder skips those, so their walls would be missing. A copy is
    /// found by mesh name and vertex count, and by the nearest bounds when several share both.
    /// </summary>
    internal static class HideoutColliderMeshes
    {
        public const string FileName = "hideout_colliders.bin";

        private class Entry
        {
            public Vector3 Centre;
            public Vector3 Extents;
            public Vector3[] Vertices;
            public int[] Indices;
            public Mesh Mesh;
        }

        private static Dictionary<string, List<Entry>> _entries;

        /// <summary>Reads the file once per session. Returns false when it is missing or unreadable.</summary>
        public static bool Load(string folder)
        {
            if (_entries != null)
            {
                return _entries.Count > 0;
            }
            _entries = new Dictionary<string, List<Entry>>();
            string path = Path.Combine(folder, FileName);
            if (!File.Exists(path))
            {
                Plugin.Log.LogWarning($"Hideout navmesh: no {path}, walls of unreadable colliders will be missing");
                return false;
            }
            try
            {
                using (var reader = new BinaryReader(File.OpenRead(path)))
                {
                    if (new string(reader.ReadChars(4)) != "PLCC" || reader.ReadInt32() != 1)
                    {
                        Plugin.Log.LogError($"Hideout navmesh: {FileName} has an unknown format");
                        return false;
                    }
                    int count = reader.ReadInt32();
                    for (int m = 0; m < count; m++)
                    {
                        string name = Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
                        var entry = new Entry { Vertices = new Vector3[reader.ReadInt32()] };
                        entry.Centre = ReadVector(reader);
                        entry.Extents = ReadVector(reader);
                        for (int i = 0; i < entry.Vertices.Length; i++)
                        {
                            entry.Vertices[i] = ReadVector(reader);
                        }
                        entry.Indices = new int[reader.ReadInt32()];
                        for (int i = 0; i < entry.Indices.Length; i++)
                        {
                            entry.Indices[i] = reader.ReadInt32();
                        }
                        string key = Key(name, entry.Vertices.Length);
                        if (!_entries.TryGetValue(key, out List<Entry> list))
                        {
                            _entries[key] = list = new List<Entry>();
                        }
                        list.Add(entry);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Hideout navmesh: {FileName} failed to load: {ex.Message}");
                _entries.Clear();
                return false;
            }
            return true;
        }

        /// <summary>A readable copy of an unreadable mesh, or null when the file has none for it.</summary>
        public static Mesh ReadableCopy(Mesh original)
        {
            if (_entries == null || !_entries.TryGetValue(Key(original.name, original.vertexCount), out List<Entry> list))
            {
                return null;
            }
            Bounds bounds = original.bounds;
            Entry best = null;
            float bestDistance = float.MaxValue;
            foreach (Entry entry in list)
            {
                float distance = (entry.Centre - bounds.center).sqrMagnitude + (entry.Extents - bounds.extents).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = entry;
                }
            }
            if (best.Mesh == null)
            {
                best.Mesh = new Mesh { name = original.name + " (readable)", indexFormat = IndexFormat.UInt32, vertices = best.Vertices, triangles = best.Indices };
            }
            return best.Mesh;
        }

        private static string Key(string name, int vertexCount) => name + "#" + vertexCount;

        private static Vector3 ReadVector(BinaryReader reader) =>
            new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
    }
}
