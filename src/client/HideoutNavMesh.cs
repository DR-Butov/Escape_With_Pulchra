using System;
using Object = UnityEngine.Object;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Comfort.Common;
using EFT;
using EFT.Hideout;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;

namespace PulchraCompanion
{
    /// <summary>
    /// The hideout has no navmesh, so one is built on entry from the colliders the player walks against, in the
    /// background. It must be removed on leaving: raid bots path on the navmesh, and ours would overlay their map.
    /// A debug view shows it, with the path from her to the point the player looks at.
    /// </summary>
    internal class HideoutNavMesh
    {
        // Around the whole hideout, measured from the extracted scene: x -13..17, y 0..5, z -23..37 for nearly
        // every object, with margin. Outliers far outside are props of the overview and need no navmesh.
        private static readonly Bounds HideoutBounds = new Bounds(new Vector3(2f, 3f, 7f), new Vector3(50f, 16f, 80f));
        private const float AgentRadius = 0.25f;
        private const float AgentHeight = 1.7f;
        // She stepped onto a 45 cm bench and walked up sloped colliders at 0.4 m and 45 degrees (first test).
        private const float AgentSlope = 35f;
        private const float AgentClimb = 0.25f;
        private const float MinRegionArea = 1f;
        private const float SampleDistance = 1.5f;
        private const float ViewLift = 0.03f;
        private const float LookDistance = 40f;
        private const float PathRefreshSeconds = 0.25f;
        private const int VertexWeldDecimals = 3;
        private const int TransparentQueue = 3000;
        private const string DoorLayer = "DoorLowPolyCollider";
        private const string DumpFileName = "navmesh_dump.obj";
        private const string HandFloorFile = "hideout_floor.bin";
        // The floor once the emergency wall is cleared to its last level (6), opening the second room (NavFloor2);
        // hideout_floor.bin (NavFloor1) before that. Its lower levels keep rubble where the open floor runs.
        private const string OpenFloorFile = "hideout_floor_open.bin";
        // The open floor with the weapon stand standing on it (NavFloor3), once the stand is built (level 1 or more).
        private const string StandFloorFile = "hideout_floor_stand.bin";
        // The closed floor with the weapon stand on it (NavFloor4): the stand needs no cleared wall.
        private const string ClosedStandFloorFile = "hideout_floor_closed_stand.bin";
        private const int WallOpenLevel = 6;
        // The drawn floor is taken as it is: the builder's smallest sensible margin, on voxels fine enough to follow it.
        private const float HandAgentRadius = 0.05f;
        private const float HandVoxelSize = 0.025f;
        // Pieces apart from the player's below this area are tops of furniture; larger ones are kept and logged.
        private const float SmallIslandArea = 6f;
        // The not-walkable box around an island: past its edge by the agent's radius it was eroded by, and from a
        // little below to a little above it, so the floor under a table stays.
        private const float IslandMargin = AgentRadius + 0.05f;
        private const float IslandBelow = 0.1f;
        private const float IslandAbove = 0.3f;
        private const int NotWalkableArea = 1;
        // The floor is flooded out from the player on cells this wide, with a body this thick: thin enough to pass
        // a doorway, thick enough that two neighbouring cells cannot both miss a wall between them.
        private const float FloodCell = 0.25f;
        private const float FloodRadius = 0.2f;
        // The hideout's rooms come to about 1000 m2; a flood well beyond that went out through an opening.
        private const float FloodWarnArea = 1500f;
        // Nearly every object of the hideout lies in this box (see HideoutBounds): a flood beyond it got out of the
        // rooms, and the way it went is logged.
        private static readonly Rect RoomsBox = Rect.MinMaxRect(-13f, -23f, 17.5f, 37f);
        private const float RouteLogStep = 1f;

        private NavMeshData _data;
        private NavMeshDataInstance _instance;
        private AsyncOperation _build;
        private Stopwatch _clock;
        private NavMeshBuildSettings _settings;
        private List<NavMeshBuildSource> _sources;
        private int _pass;
        private int _removedIslands;
        private Mesh _floor;
        private List<Vector3> _targets;
        private GameObject _view;
        private LineRenderer _path;
        // Kept apart from the view object, so they are freed even if the scene destroys the view first.
        private Mesh _viewMesh;
        private Material _surfaceMaterial;
        private Material _pathMaterial;
        private float _pathAt;

        public bool Ready => _data != null && _build != null && _build.isDone && _pass == 2;

        /// <summary>Starts the build. The targets are her spots: reaching them is logged once it is done.</summary>
        public void Build(Player player, List<Vector3> targets)
        {
            Remove();
            _targets = targets;
            _clock = Stopwatch.StartNew();
            var sources = new List<NavMeshBuildSource>();
            // Doors are left out: the navmesh is the layout, and whether a door is open is decided when she walks.
            int mask = LayersMaskController.PlayerStaticCollisionsMask & ~(1 << LayerMask.NameToLayer(DoorLayer));
            NavMeshBuilder.CollectSources(HideoutBounds, mask, NavMeshCollectGeometry.PhysicsColliders, 0, new List<NavMeshBuildMarkup>(), sources);
            int collected = sources.Count;
            Transform playerRoot = ((Component)player).transform;
            sources.RemoveAll(s => s.component == null
                || (s.component is Collider collider && collider.isTrigger)
                || s.component.transform.IsChildOf(playerRoot));
            int kept = sources.Count;
            // A built game cannot read a mesh without Read/Write, and the builder skips such a collider: put a readable
            // copy extracted from the game files in its place.
            HideoutColliderMeshes.Load(Plugin.ModelFolder);
            int replaced = 0, unreadable = 0;
            for (int i = 0; i < sources.Count; i++)
            {
                NavMeshBuildSource source = sources[i];
                if (!(source.component is MeshCollider meshCollider) || meshCollider.sharedMesh == null || meshCollider.sharedMesh.isReadable)
                {
                    continue;
                }
                Mesh copy = HideoutColliderMeshes.ReadableCopy(meshCollider.sharedMesh);
                if (copy == null)
                {
                    unreadable++;
                    continue;
                }
                source.sourceObject = copy;
                sources[i] = source;
                replaced++;
            }
            Plugin.Log.LogInfo($"Hideout navmesh: {replaced} unreadable collider meshes replaced by extracted copies");

            // The player walks on a plane the size of the scene ('SceneContent/Quad', 94 x 128 m) under the hideout,
            // and the navmesh spread over it outside the walls and back in through the openings. The style's floor
            // has no collider in game (its scene copy is switched off). So the plane is left out below, and the floor
            // is the part of it the player can walk to. Things on the floor (tables,
            // benches, firewood) are left out by the same flood: where a body does not fit, there is no floor.
            // A floor drawn by hand in Blender (tools/export_hideout_floor.py) wins over the flood.
            Mesh handFloor = HandFloor();
            if (handFloor != null)
            {
                BuildFromHandFloor(handFloor);
                return;
            }
            Mesh floor = FloodFloor(player.Position, playerRoot);
            if (floor != null)
            {
                sources.Add(new NavMeshBuildSource { shape = NavMeshBuildSourceShape.Mesh, sourceObject = floor, transform = Matrix4x4.identity, area = 0 });
            }
            var skipped = new List<string>();
            sources.RemoveAll(s =>
            {
                if (!(s.component is Collider collider))
                {
                    return false;
                }
                Bounds b = collider.bounds;
                bool covers = b.size.x >= HideoutBounds.size.x && b.size.z >= HideoutBounds.size.z;
                if (covers)
                {
                    skipped.Add(s.component.name);
                }
                return covers;
            });
            Plugin.Log.LogInfo($"Hideout navmesh: left out as larger than the hideout: {string.Join(", ", skipped)}");
            if (unreadable > 0)
            {
                Plugin.Log.LogWarning($"Hideout navmesh: {unreadable} mesh colliders cannot be read and have no copy; they will be missing from it");
            }

            _settings = NavMesh.GetSettingsByID(0);
            _settings.agentRadius = AgentRadius;
            _settings.agentHeight = AgentHeight;
            _settings.agentSlope = AgentSlope;
            _settings.agentClimb = AgentClimb;
            _settings.minRegionArea = MinRegionArea;
            _sources = sources;
            _data = new NavMeshData(_settings.agentTypeID);
            _instance = NavMesh.AddNavMeshData(_data);
            _pass = 1;
            _build = NavMeshBuilder.UpdateNavMeshDataAsync(_data, _settings, _sources, HideoutBounds);

            var layers = new StringBuilder();
            for (int layer = 0; layer < 32; layer++)
            {
                if ((mask & (1 << layer)) != 0)
                {
                    layers.Append(LayerMask.LayerToName(layer)).Append(' ');
                }
            }
            Plugin.Log.LogInfo($"Hideout navmesh: building for agent type {_settings.agentTypeID} from {kept} colliders ({collected - kept} triggers or the player's left out), layers {layers.ToString().TrimEnd()}");
        }

        /// <summary>
        /// The navmesh is the drawn floor itself, one to one: no colliders, and almost no margin at its edges, since the
        /// drawing already says where she may stand. One pass: a drawn piece apart from the player is meant to be there.
        /// </summary>
        private void BuildFromHandFloor(Mesh floor)
        {
            _settings = NavMesh.GetSettingsByID(0);
            _settings.agentRadius = HandAgentRadius;
            _settings.agentHeight = AgentHeight;
            _settings.agentSlope = AgentSlope;
            _settings.agentClimb = AgentClimb;
            _settings.minRegionArea = 0f;
            _settings.overrideVoxelSize = true;
            _settings.voxelSize = HandVoxelSize;
            Bounds bounds = floor.bounds;
            bounds.Expand(new Vector3(1f, 2f * AgentHeight, 1f));
            _sources = new List<NavMeshBuildSource>
            {
                new NavMeshBuildSource { shape = NavMeshBuildSourceShape.Mesh, sourceObject = floor, transform = Matrix4x4.identity, area = 0 }
            };
            _data = new NavMeshData(_settings.agentTypeID);
            _instance = NavMesh.AddNavMeshData(_data);
            _pass = 2;
            _build = NavMeshBuilder.UpdateNavMeshDataAsync(_data, _settings, _sources, bounds);
            Plugin.Log.LogInfo($"Hideout navmesh: building from the drawn floor alone, edge margin {HandAgentRadius} m, voxel {HandVoxelSize} m");
        }

        /// <summary>
        /// Call every frame. After the first pass, small pieces she cannot reach from the player (tops of tables, boxes,
        /// shelves) are covered by not-walkable boxes and the navmesh is built again; after the second, it reports.
        /// </summary>
        public void Tick(Vector3 playerPosition)
        {
            if (_clock == null || _build == null || !_build.isDone)
            {
                return;
            }
            if (_pass == 1)
            {
                List<Piece> islands = Pieces(NavMesh.CalculateTriangulation())
                    .Where(p => p.Area < SmallIslandArea && !Reachable(playerPosition, p.Inside)).ToList();
                var sources = new List<NavMeshBuildSource>(_sources);
                foreach (Piece island in islands)
                {
                    Vector3 size = island.Bounds.size + new Vector3(2f * IslandMargin, 0f, 2f * IslandMargin);
                    size.y += IslandBelow + IslandAbove;
                    Vector3 centre = island.Bounds.center + Vector3.up * ((IslandAbove - IslandBelow) / 2f);
                    sources.Add(new NavMeshBuildSource
                    {
                        shape = NavMeshBuildSourceShape.ModifierBox,
                        transform = Matrix4x4.Translate(centre),
                        size = size,
                        area = NotWalkableArea
                    });
                }
                _removedIslands = islands.Count;
                _pass = 2;
                _build = NavMeshBuilder.UpdateNavMeshDataAsync(_data, _settings, sources, HideoutBounds);
                return;
            }
            long milliseconds = _clock.ElapsedMilliseconds;
            _clock = null;
            _sources = null;
            Report(playerPosition, milliseconds);
            Dump();
        }

        /// <summary>The navmesh goes first, so nothing in the view can keep it alive into a raid.</summary>
        public void Remove()
        {
            if (_data != null)
            {
                if (_build != null && !_build.isDone)
                {
                    NavMeshBuilder.Cancel(_data);
                }
                _instance.Remove();
                Object.Destroy(_data);
                _data = null;
                Plugin.Log.LogInfo("Hideout navmesh: removed");
            }
            _build = null;
            _clock = null;
            _sources = null;
            _pass = 0;
            if (_floor != null)
            {
                Object.Destroy(_floor);
                _floor = null;
            }
            HideView();
        }

        /// <summary>
        /// The floor the player can walk to, flooded out from him on a grid with the physics he walks by: a cell is
        /// taken when there is ground within a step of its neighbour's and a body fits above it. Walls and doors stop
        /// it, so it stays inside the rooms although the ground there is a plane the size of the scene. One square per
        /// cell, at its ground's height. The queries work on the game's own colliders, readable or not.
        /// </summary>
        private Mesh FloodFloor(Vector3 start, Transform playerRoot)
        {
            var clock = Stopwatch.StartNew();
            // Without doors, as in the navmesh itself: a room behind a door closed now must still get its floor.
            int mask = LayersMaskController.PlayerStaticCollisionsMask & ~(1 << LayerMask.NameToLayer(DoorLayer));
            Vector3 min = HideoutBounds.min;
            int nx = Mathf.CeilToInt(HideoutBounds.size.x / FloodCell);
            int nz = Mathf.CeilToInt(HideoutBounds.size.z / FloodCell);
            var ground = new float[nx * nz];
            var seen = new bool[nx * nz];
            var reached = new List<int>();
            var queue = new Queue<int>();
            var hits = new RaycastHit[16];
            var overlaps = new Collider[16];
            var from = new int[nx * nz];
            int escaped = -1;

            Vector3 Centre(int cell) => new Vector3(min.x + (cell % nx + 0.5f) * FloodCell, 0f, min.z + (cell / nx + 0.5f) * FloodCell);

            // The highest ground within a step up or down of the given height, not counting the player himself.
            bool GroundAt(Vector3 p, float fromY, out float y)
            {
                y = float.NegativeInfinity;
                var origin = new Vector3(p.x, fromY + AgentClimb + 0.05f, p.z);
                int n = Physics.RaycastNonAlloc(origin, Vector3.down, hits, 2f * AgentClimb + 0.1f, mask, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    if (!hits[i].collider.transform.IsChildOf(playerRoot) && hits[i].point.y > y)
                    {
                        y = hits[i].point.y;
                    }
                }
                return !float.IsNegativeInfinity(y);
            }

            bool BodyFits(Vector3 feet)
            {
                Vector3 bottom = feet + Vector3.up * (FloodRadius + AgentClimb + 0.05f);
                Vector3 top = feet + Vector3.up * (AgentHeight - FloodRadius);
                int n = Physics.OverlapCapsuleNonAlloc(bottom, top, FloodRadius, overlaps, mask, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    if (!overlaps[i].transform.IsChildOf(playerRoot))
                    {
                        return false;
                    }
                }
                return true;
            }

            int sx = Mathf.FloorToInt((start.x - min.x) / FloodCell), sz = Mathf.FloorToInt((start.z - min.z) / FloodCell);
            if (sx < 0 || sz < 0 || sx >= nx || sz >= nz || !GroundAt(Centre(sz * nx + sx), start.y, out float startY))
            {
                Plugin.Log.LogWarning($"Hideout navmesh: no ground under the player at {Format(start)}; the floor will be missing");
                return null;
            }
            int first = sz * nx + sx;
            from[first] = first;
            ground[first] = startY;
            seen[first] = true;
            queue.Enqueue(first);
            int[] dx = { 1, -1, 0, 0 }, dz = { 0, 0, 1, -1 };
            while (queue.Count > 0)
            {
                int cell = queue.Dequeue();
                reached.Add(cell);
                int cx = cell % nx, cz = cell / nx;
                for (int d = 0; d < 4; d++)
                {
                    int x = cx + dx[d], z = cz + dz[d];
                    if (x < 0 || z < 0 || x >= nx || z >= nz)
                    {
                        continue;
                    }
                    int next = z * nx + x;
                    if (seen[next])
                    {
                        continue;
                    }
                    Vector3 p = Centre(next);
                    if (!GroundAt(p, ground[cell], out float y))
                    {
                        continue;
                    }
                    p.y = y;
                    // Checked once: a cell in a wall stays one from every side. A cell without ground is tried
                    // again from other sides, since a step can be too high from one and fine from another.
                    seen[next] = true;
                    if (!BodyFits(p))
                    {
                        continue;
                    }
                    ground[next] = y;
                    from[next] = cell;
                    if (!RoomsBox.Contains(new Vector2(p.x, p.z)))
                    {
                        // Not taken: whatever is out there is not the hideout's.
                        escaped = escaped < 0 ? next : escaped;
                        continue;
                    }
                    queue.Enqueue(next);
                }
            }

            var vertices = new List<Vector3>(reached.Count * 4);
            var triangles = new List<int>(reached.Count * 12);
            float half = FloodCell / 2f;
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (int cell in reached)
            {
                Vector3 c = Centre(cell);
                float y = ground[cell];
                minX = Mathf.Min(minX, c.x);
                maxX = Mathf.Max(maxX, c.x);
                minZ = Mathf.Min(minZ, c.z);
                maxZ = Mathf.Max(maxZ, c.z);
                int v = vertices.Count;
                vertices.Add(new Vector3(c.x - half, y, c.z - half));
                vertices.Add(new Vector3(c.x - half, y, c.z + half));
                vertices.Add(new Vector3(c.x + half, y, c.z + half));
                vertices.Add(new Vector3(c.x + half, y, c.z - half));
                // Both windings: whichever the builder takes as facing up is walkable.
                triangles.AddRange(new[] { v, v + 1, v + 2, v, v + 2, v + 3 });
                triangles.AddRange(new[] { v, v + 2, v + 1, v, v + 3, v + 2 });
            }
            _floor = new Mesh { name = "PulchraFloor", indexFormat = IndexFormat.UInt32 };
            _floor.SetVertices(vertices);
            _floor.SetTriangles(triangles, 0);
            float area = reached.Count * FloodCell * FloodCell;
            Plugin.Log.LogInfo($"Hideout navmesh: floor flooded from the player, {area:F0} m2 in {FloodCell} m cells, "
                + $"x {minX:F1}..{maxX:F1}, z {minZ:F1}..{maxZ:F1}, {clock.ElapsedMilliseconds} ms");
            if (area > FloodWarnArea)
            {
                Plugin.Log.LogWarning("Hideout navmesh: the floor is larger than the hideout's, it may have got out through an opening");
            }
            if (escaped >= 0)
            {
                // From the player to the first cell outside, a point every metre or so: it shows the opening.
                var route = new List<int>();
                for (int cell = escaped; ; cell = from[cell])
                {
                    route.Add(cell);
                    if (cell == first)
                    {
                        break;
                    }
                }
                route.Reverse();
                var text = new StringBuilder("Hideout navmesh: the floor got out of the rooms; the way it went:");
                int every = Mathf.Max(1, Mathf.RoundToInt(RouteLogStep / FloodCell));
                for (int i = 0; i < route.Count; i += every)
                {
                    Vector3 c = Centre(route[i]);
                    c.y = ground[route[i]];
                    text.Append(' ').Append(Format(c));
                }
                Plugin.Log.LogWarning(text.ToString());
            }
            return _floor;
        }

        /// <summary>An area's level in the player's hideout; -1 when it cannot be read.</summary>
        private static int AreaLevel(EAreaType type)
        {
            if (!Singleton<HideoutRepresentation>.Instantiated)
            {
                Plugin.Log.LogWarning($"Hideout navmesh: the hideout's areas are not loaded, so the level of {type} is unknown");
                return -1;
            }
            try
            {
                foreach (AreaData area in Singleton<HideoutRepresentation>.Instance.AreaDatas)
                {
                    if (area?.Template != null && area.Template.Type == type)
                    {
                        return area.CurrentLevel;
                    }
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning($"Hideout navmesh: the level of {type} could not be read: {ex.Message}");
            }
            return -1;
        }

        /// <summary>
        /// The floor drawn by hand over the hideout in the animation scene, or null when there is no such file or it
        /// cannot be read. Both windings, so whichever way the faces were drawn, the top is walkable.
        /// </summary>
        private Mesh HandFloor()
        {
            bool open = AreaLevel(EAreaType.EmergencyWall) >= WallOpenLevel;
            bool stand = AreaLevel(EAreaType.WeaponStand) >= 1;
            string file = HandFloorFile;
            if (open && stand && File.Exists(Path.Combine(Plugin.ModelFolder, StandFloorFile)))
            {
                file = StandFloorFile;
            }
            else if (open && File.Exists(Path.Combine(Plugin.ModelFolder, OpenFloorFile)))
            {
                file = OpenFloorFile;
            }
            else if (!open && stand && File.Exists(Path.Combine(Plugin.ModelFolder, ClosedStandFloorFile)))
            {
                file = ClosedStandFloorFile;
            }
            Plugin.Log.LogInfo($"Hideout navmesh: the emergency wall is {(open ? "cleared" : "not cleared yet")}, the weapon stand {(stand ? "built" : "not built")}, floor {file}");
            string path = Path.Combine(Plugin.ModelFolder, file);
            if (!File.Exists(path))
            {
                return null;
            }
            try
            {
                using (var reader = new BinaryReader(File.OpenRead(path)))
                {
                    if (new string(reader.ReadChars(4)) != "PLNF" || reader.ReadInt32() != 1)
                    {
                        Plugin.Log.LogError($"Hideout navmesh: {file} has an unknown format; flooding the floor instead");
                        return null;
                    }
                    var vertices = new Vector3[reader.ReadInt32()];
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        vertices[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    }
                    var indices = new int[reader.ReadInt32()];
                    for (int i = 0; i < indices.Length; i++)
                    {
                        indices[i] = reader.ReadInt32();
                    }
                    var both = new int[indices.Length * 2];
                    float area = 0f;
                    for (int t = 0; t < indices.Length; t += 3)
                    {
                        both[t] = indices[t];
                        both[t + 1] = indices[t + 1];
                        both[t + 2] = indices[t + 2];
                        both[indices.Length + t] = indices[t];
                        both[indices.Length + t + 1] = indices[t + 2];
                        both[indices.Length + t + 2] = indices[t + 1];
                        area += Vector3.Cross(vertices[indices[t + 1]] - vertices[indices[t]], vertices[indices[t + 2]] - vertices[indices[t]]).magnitude / 2f;
                    }
                    _floor = new Mesh { name = "PulchraHandFloor", indexFormat = IndexFormat.UInt32, vertices = vertices, triangles = both };
                    Plugin.Log.LogInfo($"Hideout navmesh: floor drawn by hand, {area:F0} m2, {indices.Length / 3} triangles, from {path}");
                    return _floor;
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError($"Hideout navmesh: {file} failed to load ({ex.Message}); flooding the floor instead");
                return null;
            }
        }

        private static bool Reachable(Vector3 from, Vector3 to)
        {
            if (!NavMesh.SamplePosition(from, out NavMeshHit start, SampleDistance, NavMesh.AllAreas))
            {
                return false;
            }
            var path = new NavMeshPath();
            return NavMesh.CalculatePath(start.position, to, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete;
        }

        private void Report(Vector3 playerPosition, long milliseconds)
        {
            NavMeshTriangulation mesh = NavMesh.CalculateTriangulation();
            int triangles = mesh.indices.Length / 3;
            List<Piece> pieces = Pieces(mesh);
            float total = pieces.Sum(p => p.Area);
            List<Piece> apart = pieces.Where(p => !Reachable(playerPosition, p.Inside)).ToList();
            var text = new StringBuilder($"Hideout navmesh: built in {milliseconds} ms, {mesh.vertices.Length} vertices, {triangles} triangles, {total:F0} m2 walkable; "
                + $"{_removedIslands} small islands removed, {apart.Count} pieces left she cannot reach from the player ({apart.Sum(p => p.Area):F0} m2)");
            foreach (Piece piece in apart.Take(8))
            {
                text.Append($"\n  apart: {piece.Area:F1} m2 around {Format(piece.Bounds.center)}");
            }
            bool fromPlayer = NavMesh.SamplePosition(playerPosition, out NavMeshHit start, SampleDistance, NavMesh.AllAreas);
            text.Append(fromPlayer ? $"\n  player on it ({start.distance:F2} m off)" : $"\n  nothing within {SampleDistance} m of the player");
            if (fromPlayer && _targets != null)
            {
                foreach (Vector3 target in _targets)
                {
                    text.Append($"\n  to {Format(target)}: {DescribePath(start.position, target)}");
                }
            }
            Plugin.Log.LogInfo(text.ToString());
        }

        /// <summary>Writes the navmesh as an OBJ file beside the plugin, Unity coordinates, for checking it offline.</summary>
        private static void Dump()
        {
            try
            {
                NavMeshTriangulation mesh = NavMesh.CalculateTriangulation();
                var text = new StringBuilder();
                foreach (Vector3 v in mesh.vertices)
                {
                    text.Append(FormattableString.Invariant($"v {v.x:F3} {v.y:F3} {v.z:F3}\n"));
                }
                for (int t = 0; t < mesh.indices.Length; t += 3)
                {
                    text.Append($"f {mesh.indices[t] + 1} {mesh.indices[t + 1] + 1} {mesh.indices[t + 2] + 1}\n");
                }
                string path = Path.Combine(Path.GetDirectoryName(Plugin.ModelFolder), DumpFileName);
                File.WriteAllText(path, text.ToString());
                Plugin.Log.LogInfo($"Hideout navmesh: written to {path}");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Hideout navmesh: could not write the dump: {ex.Message}");
            }
        }

        private static string DescribePath(Vector3 from, Vector3 to)
        {
            if (!NavMesh.SamplePosition(to, out NavMeshHit end, SampleDistance, NavMesh.AllAreas))
            {
                return $"no navmesh within {SampleDistance} m";
            }
            var path = new NavMeshPath();
            if (!NavMesh.CalculatePath(from, end.position, NavMesh.AllAreas, path))
            {
                return $"no path (navmesh {end.distance:F2} m off)";
            }
            float length = 0f;
            for (int i = 1; i < path.corners.Length; i++)
            {
                length += Vector3.Distance(path.corners[i - 1], path.corners[i]);
            }
            return $"{path.status}, {length:F1} m, {path.corners.Length} corners, navmesh {end.distance:F2} m off";
        }

        private class Piece
        {
            public float Area;
            public Bounds Bounds;
            /// <summary>The centre of its largest triangle: a point surely on the piece.</summary>
            public Vector3 Inside;
            public float LargestTriangle;
        }

        /// <summary>
        /// Pieces of triangles sharing welded vertices. Tile seams may split one walkable surface into several, so
        /// whether a piece is really apart is decided by a path, not by this.
        /// </summary>
        private static List<Piece> Pieces(NavMeshTriangulation mesh)
        {
            var weld = new Dictionary<Vector3Int, int>();
            var vertexId = new int[mesh.vertices.Length];
            float scale = Mathf.Pow(10f, VertexWeldDecimals);
            for (int i = 0; i < mesh.vertices.Length; i++)
            {
                Vector3 v = mesh.vertices[i];
                var key = new Vector3Int(Mathf.RoundToInt(v.x * scale), Mathf.RoundToInt(v.y * scale), Mathf.RoundToInt(v.z * scale));
                if (!weld.TryGetValue(key, out int id))
                {
                    id = weld.Count;
                    weld[key] = id;
                }
                vertexId[i] = id;
            }
            var parent = Enumerable.Range(0, weld.Count).ToArray();
            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }
                return x;
            }
            int[] indices = mesh.indices;
            for (int t = 0; t < indices.Length; t += 3)
            {
                int a = Find(vertexId[indices[t]]);
                parent[Find(vertexId[indices[t + 1]])] = a;
                parent[Find(vertexId[indices[t + 2]])] = a;
            }
            var pieces = new Dictionary<int, Piece>();
            for (int t = 0; t < indices.Length; t += 3)
            {
                Vector3 p0 = mesh.vertices[indices[t]], p1 = mesh.vertices[indices[t + 1]], p2 = mesh.vertices[indices[t + 2]];
                int root = Find(vertexId[indices[t]]);
                float area = Vector3.Cross(p1 - p0, p2 - p0).magnitude / 2f;
                if (!pieces.TryGetValue(root, out Piece piece))
                {
                    pieces[root] = piece = new Piece { Bounds = new Bounds(p0, Vector3.zero) };
                }
                piece.Area += area;
                piece.Bounds.Encapsulate(p0);
                piece.Bounds.Encapsulate(p1);
                piece.Bounds.Encapsulate(p2);
                if (area > piece.LargestTriangle)
                {
                    piece.LargestTriangle = area;
                    piece.Inside = (p0 + p1 + p2) / 3f;
                }
            }
            return pieces.Values.OrderByDescending(p => p.Area).ToList();
        }

        /// <summary>Shows or hides the navmesh, lifted a little off the floor, and her path to where the player looks.</summary>
        public void ToggleView(Vector3 herPosition)
        {
            if (_view != null)
            {
                HideView();
                return;
            }
            if (!Ready)
            {
                Plugin.Log.LogInfo("Hideout navmesh: not built yet");
                return;
            }
            Shader shader = Shader.Find("Standard");
            if (shader == null)
            {
                Plugin.Log.LogWarning("Hideout navmesh: no Standard shader, cannot show the view");
                return;
            }
            _surfaceMaterial = SeeThrough(shader, new Color(0.1f, 0.9f, 0.3f, 0.35f));
            _pathMaterial = SeeThrough(shader, new Color(1f, 0.2f, 0.8f, 0.9f));
            NavMeshTriangulation triangulation = NavMesh.CalculateTriangulation();
            var vertices = new Vector3[triangulation.vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                vertices[i] = triangulation.vertices[i] + Vector3.up * ViewLift;
            }
            _viewMesh = new Mesh { indexFormat = IndexFormat.UInt32, vertices = vertices, triangles = triangulation.indices };
            _viewMesh.RecalculateNormals();
            _view = new GameObject("PulchraNavMeshView");
            _view.AddComponent<MeshFilter>().sharedMesh = _viewMesh;
            _view.AddComponent<MeshRenderer>().sharedMaterial = _surfaceMaterial;
            var line = new GameObject("Path");
            line.transform.SetParent(_view.transform, false);
            _path = line.AddComponent<LineRenderer>();
            _path.sharedMaterial = _pathMaterial;
            _path.widthMultiplier = 0.05f;
            _path.positionCount = 0;
            _pathAt = 0f;
            UpdatePath(herPosition, true);
        }

        /// <summary>While the view is on: her path to the point the player looks at.</summary>
        public void UpdatePath(Vector3 herPosition, bool log = false)
        {
            if (_path == null || (!log && Time.time < _pathAt))
            {
                return;
            }
            _pathAt = Time.time + PathRefreshSeconds;
            Camera camera = Camera.main;
            if (camera == null || !Physics.Raycast(camera.transform.position, camera.transform.forward, out RaycastHit hit, LookDistance, LayersMaskController.HighPolyWithTerrainMask))
            {
                _path.positionCount = 0;
                return;
            }
            var path = new NavMeshPath();
            bool found = NavMesh.SamplePosition(herPosition, out NavMeshHit from, SampleDistance, NavMesh.AllAreas)
                && NavMesh.SamplePosition(hit.point, out NavMeshHit to, SampleDistance, NavMesh.AllAreas)
                && NavMesh.CalculatePath(from.position, to.position, NavMesh.AllAreas, path);
            Vector3[] corners = found ? path.corners : new Vector3[0];
            _path.positionCount = corners.Length;
            for (int i = 0; i < corners.Length; i++)
            {
                _path.SetPosition(i, corners[i] + Vector3.up * (ViewLift * 3f));
            }
            if (log)
            {
                Plugin.Log.LogInfo($"Hideout navmesh view on; her path to {Format(hit.point)}: " + (found ? DescribePath(from.position, hit.point) : "none"));
            }
        }

        private void HideView()
        {
            foreach (Object owned in new Object[] { _view, _viewMesh, _surfaceMaterial, _pathMaterial })
            {
                if (owned != null)
                {
                    Object.Destroy(owned);
                }
            }
            _view = null;
            _path = null;
            _viewMesh = null;
            _surfaceMaterial = null;
            _pathMaterial = null;
        }

        private static Material SeeThrough(Shader shader, Color color)
        {
            var material = new Material(shader) { color = color };
            material.SetFloat("_Mode", 2f);
            material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            material.SetInt("_ZWrite", 0);
            material.DisableKeyword("_ALPHATEST_ON");
            material.EnableKeyword("_ALPHABLEND_ON");
            material.renderQueue = TransparentQueue;
            return material;
        }

        private static string Format(Vector3 v) => $"({v.x:F2}, {v.y:F2}, {v.z:F2})";
    }
}
