using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PulchraCompanion
{
    /// <summary>
    /// Her hideout animations on her ZZZ skeleton, exported from Blender by tools/export_zzz_hideout.py. Each frame
    /// holds every bone's position, rotation and (version 2) scale in her own space, parents first, so playing is
    /// writing them back in order. The clips named <see cref="WalkClip"/> and <see cref="IdleClip"/> are her loops
    /// while she moves and stands; the others are activities at spots, grouped into sets by the sequence file.
    /// </summary>
    internal static class HideoutAnimation
    {
        public const string FileName = "pulchra_hideout.anim";
        /// <summary>Her activities made on her ZZZ skeleton in hideout_anim.blend (tools/export_hideout_activities.py).</summary>
        public const string ActivitiesFileName = "pulchra_activities.anim";
        public const string PetClip = "Pulchra_Gets_Pet";
        public const string SequenceFileName = "pulchra_hideout_sequence.json";
        public const string WalkClip = "Walk";
        public const string IdleClip = "Idle";

        public class Clip
        {
            public string Name;
            public float Fps;
            public int FrameCount;
            public Vector3 AnchorPosition;
            public float AnchorYaw;
            /// <summary>Her own travel speed in m/s, taken out of the clip; 0 when she stands.</summary>
            public float Speed;
            public string[] BonePaths;
            /// <summary>Floats per bone and frame: 7 (position, rotation) or 10 (and scale).</summary>
            public int Stride;
            /// <summary>Frame-major: position x y z, rotation x y z w, [scale x y z], for each bone.</summary>
            public float[] Values;

            /// <summary>Played at its anchor (spots); otherwise where she stands, facing as she faces (version 3).</summary>
            public bool Anchored = true;

            public bool Loop => Name == WalkClip || Name == IdleClip;
        }

        private static List<Clip> _clips;

        /// <summary>Read the file again on the next request, so a new export shows on the next hideout visit.</summary>
        public static void Reload()
        {
            _clips = null;
        }

        public static IReadOnlyList<Clip> Clips(string folder)
        {
            if (_clips == null)
            {
                _clips = new List<Clip>();
                foreach (string name in new[] { FileName, ActivitiesFileName })
                {
                    string path = Path.Combine(folder, name);
                    if (!File.Exists(path))
                    {
                        Plugin.Log.LogInfo($"Hideout animations: no {path}");
                        continue;
                    }
                    int before = _clips.Count;
                    try
                    {
                        Read(path);
                    }
                    catch (Exception ex)
                    {
                        // One file failing keeps the other's clips.
                        Plugin.Log.LogError($"Hideout animations in {name} failed to load: {ex}");
                        _clips.RemoveRange(before, _clips.Count - before);
                    }
                }
            }
            return _clips;
        }

        private static void Read(string path)
        {
            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                int version;
                if (new string(reader.ReadChars(4)) != "PLAN" || (version = reader.ReadInt32()) < 1 || version > 3)
                {
                    Plugin.Log.LogError("Hideout animations: unknown format");
                    return;
                }
                int count = reader.ReadInt32();
                for (int c = 0; c < count; c++)
                {
                    var clip = new Clip { Name = ReadString(reader), Fps = reader.ReadSingle(), FrameCount = reader.ReadInt32() };
                    clip.AnchorPosition = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    clip.AnchorYaw = reader.ReadSingle();
                    clip.Speed = version >= 2 ? reader.ReadSingle() : 0f;
                    clip.Anchored = version < 3 || reader.ReadInt32() != 0;
                    clip.Stride = version >= 2 ? 10 : 7;
                    clip.BonePaths = new string[reader.ReadInt32()];
                    for (int b = 0; b < clip.BonePaths.Length; b++)
                    {
                        clip.BonePaths[b] = ReadString(reader);
                    }
                    clip.Values = new float[clip.FrameCount * clip.BonePaths.Length * clip.Stride];
                    byte[] bytes = reader.ReadBytes(clip.Values.Length * 4);
                    if (bytes.Length != clip.Values.Length * 4)
                    {
                        throw new EndOfStreamException($"clip '{clip.Name}' is cut short");
                    }
                    Buffer.BlockCopy(bytes, 0, clip.Values, 0, bytes.Length);
                    _clips.Add(clip);
                    Plugin.Log.LogInfo($"Hideout animation '{clip.Name}': {clip.FrameCount} frames at {clip.Fps} fps, {clip.BonePaths.Length} bones, anchor {clip.AnchorPosition} facing {clip.AnchorYaw:F0}{(clip.Speed > 0f ? $", travel {clip.Speed:F2} m/s" : "")}{(clip.Anchored ? "" : ", in place")}");
                }
            }
        }

        /// <summary>
        /// Her clip sets from hideout_sequence.json: {"sets": [["sit down", "sitting", "stand up"], [...]]}. A set plays
        /// in order, then a random set follows, so clips of different sets never mix. A plain array of names is one set.
        /// Without the file, every clip given, in the file's order, is one set. Give only activity clips, not her loops.
        /// </summary>
        public static List<List<Clip>> Sets(string folder, IReadOnlyList<Clip> clips)
        {
            var all = clips.Count > 0 ? new List<List<Clip>> { new List<Clip>(clips) } : new List<List<Clip>>();
            string path = Path.Combine(folder, SequenceFileName);
            if (!File.Exists(path))
            {
                return all;
            }
            var result = new List<List<Clip>>();
            try
            {
                JToken root = JToken.Parse(File.ReadAllText(path));
                JToken setsToken = root is JArray ? new JArray(root) : root["sets"];
                foreach (JToken setToken in setsToken ?? new JArray())
                {
                    var set = new List<Clip>();
                    foreach (string name in setToken.Values<string>())
                    {
                        Clip clip = clips.FirstOrDefault(c => c.Name == name);
                        if (clip != null)
                        {
                            set.Add(clip);
                        }
                        else
                        {
                            Plugin.Log.LogWarning($"Hideout sequence: no clip '{name}' in {FileName}");
                        }
                    }
                    if (set.Count > 0)
                    {
                        result.Add(set);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Hideout sequence {path} could not be read, playing every clip: {ex.Message}");
                return all;
            }
            return result.Count > 0 ? result : all;
        }

        private static string ReadString(BinaryReader reader) =>
            Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
    }

}
