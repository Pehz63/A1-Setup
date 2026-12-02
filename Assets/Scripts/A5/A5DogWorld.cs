using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Meta.XR.MRUtilityKit;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

using SceneLabels = Meta.XR.MRUtilityKit.MRUKAnchor.SceneLabels;

/// <summary>Provides navigation and placement for the dog prefab.</summary>
public sealed class A5DogWorld : MonoBehaviour
{
    [Header("Voxel models")]
    [SerializeField] private Material voxelMaterial;

    private SceneNavigation navigation;
    private NavMeshAgent agent;
    private OVRCameraRig cameraRig;
    private Transform voxelModels;
    private GameObject buildingModel;
    private Renderer[] visuals;
    private Transform[] legs = Array.Empty<Transform>();
    private Quaternion[] legRestRotations = Array.Empty<Quaternion>();
    private MRUKRoom navigationRoom;
    private MRUKAnchor target;
    private Vector3 destination;
    private Action onArrival;

    private const SceneLabels RoomStructureLabels = SceneLabels.FLOOR | SceneLabels.CEILING |
        SceneLabels.WALL_FACE | SceneLabels.INNER_WALL_FACE | SceneLabels.INVISIBLE_WALL_FACE |
        SceneLabels.GLOBAL_MESH;

    public bool TryGetCurrentRoom(out MRUKRoom room, out string error)
    {
        room = MRUK.Instance != null ? MRUK.Instance.GetCurrentRoom() : null;
        error = room == null ? "Room data is unavailable. Wait for the room to load or complete Space Setup." : string.Empty;
        return room != null;
    }

    public bool IsCandidate(MRUKAnchor anchor) => CandidateLabel(anchor).HasValue;

    /// <summary>Returns stable IDs, anchor positions, and nearby relationships for room tools.</summary>
    public JArray BuildCandidateMetadata(IEnumerable<MRUKAnchor> anchors)
    {
        var matches = anchors.Select(anchor => (Anchor: anchor, Label: CandidateLabel(anchor)))
            .Where(item => item.Label.HasValue)
            .Select(item => new
            {
                Id = CandidateId(item.Anchor),
                Label = item.Label.Value,
                Position = CandidatePosition(item.Anchor),
                Distance = DistanceFromDog(item.Anchor)
            })
            .OrderBy(item => item.Distance).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();

        var counts = matches.GroupBy(anchor => anchor.Label).ToDictionary(group => group.Key, group => group.Count());
        var seen = new Dictionary<SceneLabels, int>();
        var viewer = Viewer;
        var frame = viewer != null ? viewer : transform;
        var forward = Vector3.ProjectOnPlane(frame.forward, Vector3.up);
        if (forward.sqrMagnitude < 0.0001f)
            forward = Vector3.Cross(frame.right, Vector3.up);
        forward.Normalize();
        var right = Vector3.Cross(Vector3.up, forward);
        var origin = frame.position;
        var offsets = matches.Select(anchor =>
        {
            var delta = anchor.Position - origin;
            return new Vector3(Vector3.Dot(delta, right), delta.y, Vector3.Dot(delta, forward));
        }).ToArray();

        var candidates = new JArray();
        for (var i = 0; i < matches.Length; i++)
        {
            var anchor = matches[i];
            var offset = offsets[i];
            seen.TryGetValue(anchor.Label, out var ordinal);
            seen[anchor.Label] = ++ordinal;
            var name = DisplayName(anchor.Label);
            candidates.Add(new JObject
            {
                ["id"] = anchor.Id,
                ["label"] = anchor.Label.ToString(),
                ["name"] = counts[anchor.Label] > 1 ? $"{name} {ordinal}" : name,
                ["distanceMeters"] = anchor.Distance,
                ["worldPositionMeters"] = new JObject
                {
                    ["x"] = Math.Round(anchor.Position.x, 2),
                    ["y"] = Math.Round(anchor.Position.y, 2),
                    ["z"] = Math.Round(anchor.Position.z, 2)
                },
                ["relativePositionMeters"] = new JObject
                {
                    ["reference"] = viewer != null ? "headset" : "dog",
                    ["right"] = Math.Round(offset.x, 2),
                    ["up"] = Math.Round(offset.y, 2),
                    ["forward"] = Math.Round(offset.z, 2)
                }
            });
        }

        for (var i = 0; i < candidates.Count; i++)
            candidates[i]["relationships"] = NearbyRelationships(i, offsets, candidates);

        return candidates;
    }

    private static Vector3 CandidatePosition(MRUKAnchor anchor)
    {
        if (!anchor.VolumeBounds.HasValue && anchor.PlaneRect is Rect plane)
            return anchor.transform.TransformPoint(plane.center);

        return anchor.GetAnchorCenter();
    }

    private static JArray NearbyRelationships(int index, Vector3[] offsets, JArray candidates)
    {
        const float directionTolerance = 0.2f;
        const float nearDistance = 1.5f;
        var neighbors = Enumerable.Range(0, offsets.Length)
            .Where(other => other != index)
            .Select(other => (Index: other, Delta: offsets[index] - offsets[other]))
            .Select(item => (item.Index, item.Delta, Distance: new Vector2(item.Delta.x, item.Delta.z).magnitude))
            .OrderBy(item => item.Distance).ThenBy(item => item.Index).Take(3);

        var relationships = new JArray();
        foreach (var neighbor in neighbors)
        {
            var relations = new JArray();
            if (neighbor.Delta.x < -directionTolerance) relations.Add("left_of");
            if (neighbor.Delta.x > directionTolerance) relations.Add("right_of");
            if (neighbor.Delta.z < -directionTolerance) relations.Add("in_front_of");
            if (neighbor.Delta.z > directionTolerance) relations.Add("behind");
            if (neighbor.Distance <= nearDistance) relations.Add("near");

            var other = candidates[neighbor.Index];
            relationships.Add(new JObject
            {
                ["targetId"] = (string)other["id"],
                ["targetName"] = (string)other["name"],
                ["relations"] = relations,
                ["horizontalCenterDistanceMeters"] = Math.Round(neighbor.Distance, 2)
            });
        }

        return relationships;
    }

    public bool TryResolveTarget(string targetId, out MRUKRoom room, out MRUKAnchor anchor, out string error)
    {
        anchor = null;
        if (!TryGetCurrentRoom(out room, out error)) return false;

        foreach (var candidate in room.Anchors)
        {
            if (!IsCandidate(candidate) || !string.Equals(CandidateId(candidate), targetId, StringComparison.Ordinal))
                continue;

            anchor = candidate;
            return true;
        }

        error = "That target is unavailable in the current room. Look for mapped objects again.";
        return false;
    }

    public bool TryStartWalk(MRUKRoom room, MRUKAnchor anchor, out string error) =>
        TryStartWalk(room, anchor, null, out error);

    public bool TryGetPreset(string modelName, out IReadOnlyList<Vector3Int> blocks, out string error) =>
        A5VoxelModels.TryGetPreset(modelName, out blocks, out error);

    public bool TryReadCustomBlocks(JArray input, out IReadOnlyList<Vector3Int> blocks, out string error) =>
        A5VoxelModels.TryReadCustomBlocks(input, out blocks, out error);

    public bool TryStartBuild(MRUKRoom room, MRUKAnchor anchor, string modelName,
        IReadOnlyList<Vector3Int> blocks, out string error)
    {
        if (anchor == null || !anchor.HasAnyLabel(SceneLabels.TABLE))
        {
            error = "Choose a mapped table for the build.";
            return false;
        }

        if (!A5VoxelModels.TryGetPlacement(anchor, blocks, out _, out error)) return false;

        return TryStartWalk(room, anchor, () =>
        {
            if (A5VoxelModels.TryGetPlacement(anchor, blocks, out var placement, out var placementError))
            {
                StartCoroutine(BuildModel(modelName, blocks, placement));
            }
            else
            {
                ShowActivity(placementError);
            }
        }, out error);
    }

    private IEnumerator BuildModel(string modelName, IReadOnlyList<Vector3Int> blocks,
        (Pose pose, Vector2 centerOffset) placement)
    {
        if (voxelModels == null)
        {
            var root = new GameObject("Voxel Models");
            SceneManager.MoveGameObjectToScene(root, gameObject.scene);
            voxelModels = root.transform;
        }

        buildingModel = new GameObject($"Voxel {modelName}");
        buildingModel.transform.SetParent(voxelModels, worldPositionStays: false);
        buildingModel.transform.SetPositionAndRotation(placement.pose.position, placement.pose.rotation);

        ShowActivity($"Building the {modelName}…");
        yield return A5VoxelModels.SpawnBlocks(buildingModel.transform, voxelMaterial, blocks, placement.centerOffset);
        buildingModel = null;
        ShowActivity($"Finished building the {modelName}.");
    }

    private static SceneLabels? CandidateLabel(MRUKAnchor anchor)
    {
        if (anchor == null) return null;

        var labels = anchor.Label & ~RoomStructureLabels;
        return labels == 0 ? null : labels;
    }

    private static string CandidateId(MRUKAnchor anchor) => anchor.Anchor.Uuid.ToString("N");

    private static string DisplayName(SceneLabels label) => label switch
    {
        SceneLabels.DOOR_FRAME => "door",
        SceneLabels.WINDOW_FRAME => "window",
        SceneLabels.OTHER => "object",
        SceneLabels.UNKNOWN => "unknown object",
        _ => label.ToString().ToLowerInvariant().Replace('_', ' ')
    };

    private float DistanceFromDog(MRUKAnchor anchor)
    {
        var distance = anchor.GetClosestSurfacePosition(transform.position, out _);
        return float.IsNaN(distance) || float.IsInfinity(distance)
            ? Vector3.Distance(transform.position, anchor.GetAnchorCenter())
            : Mathf.Abs(distance);
    }

    private Transform Viewer => cameraRig != null ? cameraRig.centerEyeAnchor : null;

    private void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        if (agent == null) agent = gameObject.AddComponent<NavMeshAgent>();
        agent.enabled = false;
        agent.radius = 0.15f;
        agent.height = 0.55f;
        agent.speed = 0.85f;
        agent.acceleration = 3f;
        agent.angularSpeed = 480f;
        agent.stoppingDistance = 0.07f;
        agent.autoTraverseOffMeshLink = false;
        agent.autoRepath = false;

        cameraRig = FindFirstObjectByType<OVRCameraRig>();
        visuals = GetComponentsInChildren<Renderer>();
        legs = GetComponentsInChildren<Transform>(true)
            .Where(item => item.name.StartsWith("Leg ", StringComparison.Ordinal)).ToArray();
        legRestRotations = legs.Select(leg => leg.localRotation).ToArray();

        // MRUK bakes in world coordinates, so the navigation object stays at the scene origin.
        var navRoot = new GameObject("Dog Navigation");
        SceneManager.MoveGameObjectToScene(navRoot, gameObject.scene);
        navRoot.SetActive(false);
        navigation = navRoot.AddComponent<SceneNavigation>();
        navigation.NavigableSurfaces = SceneLabels.FLOOR;
        navigation.SceneObstacles = SceneLabels.TABLE | SceneLabels.COUCH | SceneLabels.OTHER | SceneLabels.STORAGE |
            SceneLabels.BED | SceneLabels.SCREEN | SceneLabels.LAMP | SceneLabels.PLANT | SceneLabels.INNER_WALL_FACE;
        navigation.AgentRadius = agent.radius;
        navigation.AgentHeight = agent.height;
        navigation.AgentClimb = 0.05f;
        navigation.Agents = new List<NavMeshAgent> { agent };
        navRoot.SetActive(true);
    }

    private void OnEnable()
    {
        if (navigation != null) navigation.OnNavMeshInitialized.AddListener(PlaceOnFloor);
    }

    private void OnDisable()
    {
        if (navigation != null) navigation.OnNavMeshInitialized.RemoveListener(PlaceOnFloor);
        StopWalk();
        if (buildingModel != null)
        {
            StopAllCoroutines();
            Destroy(buildingModel);
            buildingModel = null;
        }
    }

    private void OnDestroy()
    {
        if (navigation != null) Destroy(navigation.gameObject);
    }

    private bool TryStartWalk(MRUKRoom room, MRUKAnchor anchor, Action arrival, out string error)
    {
        if (target != null || buildingModel != null)
        {
            error = "The dog is busy. Try again when it finishes.";
            return false;
        }

        if (room == null || anchor == null || navigationRoom != room || !agent.isOnNavMesh)
        {
            error = "The dog is waiting for a walkable floor in this room.";
            return false;
        }

        var path = new NavMeshPath();
        if (!TryFindPath(room, anchor, path, out destination) || !agent.SetPath(path))
        {
            error = "The dog cannot reach a clear spot beside that object.";
            return false;
        }

        target = anchor;
        onArrival = arrival;
        error = string.Empty;
        ShowActivity("Walking…");
        return true;
    }

    private void ShowActivity(string message) => Debug.Log($"[Dog] {message}", this);

    private NavMeshQueryFilter FloorFilter => new NavMeshQueryFilter
    {
        agentTypeID = agent.agentTypeID,
        areaMask = agent.areaMask
    };

    private void PlaceOnFloor()
    {
        var currentRoom = MRUK.Instance != null ? MRUK.Instance.GetCurrentRoom() : null;
        if (navigationRoom == currentRoom && agent.isOnNavMesh) return;

        StopWalk();
        navigationRoom = currentRoom;
        agent.enabled = false;
        if (currentRoom == null || currentRoom.FloorAnchors.Count == 0) return;

        var floorCenter = currentRoom.FloorAnchors[0].GetAnchorCenter();
        var viewer = Viewer;
        var nearViewer = viewer != null ? viewer.position + Vector3.ProjectOnPlane(viewer.forward, Vector3.up) : floorCenter;
        nearViewer.y = floorCenter.y;
        if (!TryFindSpawn(currentRoom, nearViewer, out var spawn) &&
            !TryFindSpawn(currentRoom, floorCenter, out spawn))
        {
            ShowActivity("No walkable floor found.");
            return;
        }

        transform.position = spawn;
        agent.enabled = true;
        foreach (var renderer in visuals) renderer.enabled = agent.isOnNavMesh;
        ShowActivity(agent.isOnNavMesh ? "Ready" : "No walkable floor found.");
    }

    private bool TryFindSpawn(MRUKRoom room, Vector3 origin, out Vector3 position)
    {
        // Try the intended spot and then points one meter around it to avoid spawning inside a mapped volume.
        for (var i = 0; i <= 8; i++)
        {
            var offset = i == 0 ? Vector3.zero : Quaternion.Euler(0f, (i - 1) * 45f, 0f) * Vector3.forward;
            if (NavMesh.SamplePosition(origin + offset, out var hit, 0.8f, FloorFilter) &&
                room.IsPositionInRoom(hit.position, testVerticalBounds: false) &&
                !room.IsPositionInSceneVolume(hit.position + Vector3.up * agent.height * 0.5f))
            {
                position = hit.position;
                return true;
            }
        }

        position = default;
        return false;
    }

    private bool TryFindPath(MRUKRoom room, MRUKAnchor anchor, NavMeshPath path, out Vector3 point)
    {
        var center = anchor.GetAnchorCenter();
        var towardDog = Vector3.ProjectOnPlane(transform.position - center, Vector3.up).normalized;
        if (towardDog == Vector3.zero) towardDog = Vector3.forward;

        // Try the near side first, then other sides. Project the anchor footprint onto each direction.
        foreach (var angle in ApproachAngles)
        {
            var direction = Quaternion.Euler(0f, angle, 0f) * towardDog;
            var extent = HorizontalExtent(anchor, direction);
            var probe = center + direction * (extent + agent.radius + 0.22f);
            probe.y = transform.position.y;
            if (!NavMesh.SamplePosition(probe, out var hit, 0.32f, FloorFilter) ||
                Vector3.Dot(hit.position - center, direction) < extent + agent.radius * 0.5f ||
                !room.IsPositionInRoom(hit.position, testVerticalBounds: false) ||
                room.IsPositionInSceneVolume(hit.position + Vector3.up * agent.height * 0.5f) ||
                !agent.CalculatePath(hit.position, path) || path.status != NavMeshPathStatus.PathComplete)
                continue;

            point = hit.position;
            return true;
        }

        point = default;
        return false;
    }

    private static readonly int[] ApproachAngles = { 0, 45, -45, 90, -90, 135, -135, 180 };

    private static float HorizontalExtent(MRUKAnchor anchor, Vector3 direction)
    {
        var extents = anchor.VolumeBounds?.extents ??
            (anchor.PlaneRect.HasValue ? (Vector3)(anchor.PlaneRect.Value.size * 0.5f) : Vector3.zero);

        return Mathf.Abs(Vector3.Dot(anchor.transform.TransformVector(Vector3.right * extents.x), direction)) +
            Mathf.Abs(Vector3.Dot(anchor.transform.TransformVector(Vector3.up * extents.y), direction)) +
            Mathf.Abs(Vector3.Dot(anchor.transform.TransformVector(Vector3.forward * extents.z), direction));
    }

    private void Update()
    {
        AnimateLegs();
        if (ReferenceEquals(target, null)) return;

        if (target == null || !agent.isOnNavMesh || MRUK.Instance == null || MRUK.Instance.GetCurrentRoom() != navigationRoom)
        {
            StopWalk();
            ShowActivity("Walk interrupted.");
            return;
        }

        if (agent.pathPending) return;

        var nearGoal = Vector3.Distance(transform.position, destination) <= agent.stoppingDistance + 0.06f;
        if (nearGoal && agent.velocity.sqrMagnitude < 0.01f)
        {
            var arrival = onArrival;
            StopWalk();
            ShowActivity("Arrived.");
            arrival?.Invoke();
        }
        else if (!nearGoal && (!agent.hasPath || agent.pathStatus != NavMeshPathStatus.PathComplete))
        {
            StopWalk();
            ShowActivity("The path became unavailable.");
        }
    }

    private void AnimateLegs()
    {
        var walking = agent.isOnNavMesh && agent.velocity.sqrMagnitude > 0.01f;
        var swing = walking ? 22f * Mathf.Sin(Time.time * 15f) : 0f;
        for (var i = 0; i < legs.Length; i++)
            legs[i].localRotation = legRestRotations[i] * Quaternion.Euler(swing * (i < 2 ? 1f : -1f), 0f, 0f);
    }

    private void StopWalk()
    {
        target = null;
        onArrival = null;
        if (agent != null && agent.isOnNavMesh) agent.ResetPath();
    }

    /// <summary>Provided presets, layout validation, and tabletop placement.</summary>
    private static class A5VoxelModels
    {
        private const int GridSize = 5;
        private const int MaxBlocks = 24;
        private const float BlockSize = 0.06f;
        private const float EdgeMargin = 0.03f;

        private static readonly IReadOnlyDictionary<string, IReadOnlyList<Vector3Int>> Presets =
            new Dictionary<string, IReadOnlyList<Vector3Int>>(StringComparer.OrdinalIgnoreCase)
            {
                ["tower"] = Array.AsReadOnly(new[] { Block(0, 0), Block(0, 1), Block(0, 2), Block(0, 3) }),
                ["staircase"] = Array.AsReadOnly(new[] { Block(0, 0), Block(1, 0), Block(1, 1), Block(2, 0), Block(2, 1), Block(2, 2) }),
                ["arch"] = Array.AsReadOnly(new[] { Block(0, 0), Block(3, 0), Block(0, 1), Block(3, 1),
                    Block(0, 2), Block(1, 2), Block(2, 2), Block(3, 2) })
            };

        private static Vector3Int Block(int x, int y) => new Vector3Int(x, y, 0);

        public static bool TryGetPreset(string name, out IReadOnlyList<Vector3Int> blocks, out string error)
        {
            if (Presets.TryGetValue(name?.Trim() ?? string.Empty, out blocks))
            {
                error = string.Empty;
                return true;
            }

            error = "Choose a tower, staircase, or arch.";
            return false;
        }

        public static bool TryReadCustomBlocks(JArray input, out IReadOnlyList<Vector3Int> blocks, out string error)
        {
            blocks = null;
            if (input == null || input.Count == 0 || input.Count > MaxBlocks)
            {
                error = $"Provide 1 to {MaxBlocks} blocks.";
                return false;
            }

            var layout = new List<Vector3Int>(input.Count);
            var seen = new HashSet<Vector3Int>();
            var hasBase = false;
            foreach (var item in input)
            {
                if (item is not JObject block || !TryReadCoordinate(block["x"], out var x) ||
                    !TryReadCoordinate(block["y"], out var y) || !TryReadCoordinate(block["z"], out var z))
                {
                    error = $"Every block needs integer x, y, and z coordinates from 0 to {GridSize - 1}.";
                    return false;
                }

                var position = new Vector3Int(x, y, z);
                if (!seen.Add(position))
                {
                    error = "Each block position must be unique.";
                    return false;
                }

                layout.Add(position);
                hasBase |= y == 0;
            }

            if (!hasBase)
            {
                error = "At least one block must have y equal to 0.";
                return false;
            }

            blocks = layout.AsReadOnly();
            error = string.Empty;
            return true;
        }

        private static bool TryReadCoordinate(JToken token, out int coordinate)
        {
            coordinate = 0;
            return token?.Type == JTokenType.Integer && int.TryParse(token.ToString(), out coordinate) &&
                coordinate >= 0 && coordinate < GridSize;
        }

        public static bool TryGetPlacement(MRUKAnchor anchor, IReadOnlyList<Vector3Int> blocks,
            out (Pose pose, Vector2 centerOffset) placement, out string error)
        {
            placement = default;
            if (anchor == null || !TryGetTabletop(anchor, out var top, out var tableSize))
            {
                error = "That table has no usable tabletop in the room map.";
                return false;
            }

            if (blocks == null || blocks.Count == 0)
            {
                error = "The voxel model is empty.";
                return false;
            }

            var minimum = blocks[0];
            var maximum = blocks[0];
            foreach (var block in blocks)
            {
                minimum = Vector3Int.Min(minimum, block);
                maximum = Vector3Int.Max(maximum, block);
            }

            var width = (maximum.x - minimum.x + 1) * BlockSize;
            var depth = (maximum.z - minimum.z + 1) * BlockSize;
            if (width + 2f * EdgeMargin > tableSize.x || depth + 2f * EdgeMargin > tableSize.y)
            {
                error = "The voxel model does not fit on that tabletop.";
                return false;
            }

            var blockCenter = new Vector2((minimum.x + maximum.x) * 0.5f, (minimum.z + maximum.z) * 0.5f);
            var buildOrigin = top.position + top.up * (BlockSize * 0.5f + 0.002f);
            placement = (new Pose(buildOrigin, top.rotation), blockCenter);
            error = string.Empty;
            return true;
        }

        private static bool TryGetTabletop(MRUKAnchor anchor, out Pose top, out Vector2 size)
        {
            top = default;
            size = default;
            var frame = anchor.transform;
            if (anchor.VolumeBounds is Bounds box)
            {
                var axes = new[] { frame.right, frame.up, frame.forward };
                var upAxis = 0;
                for (var i = 1; i < axes.Length; i++)
                {
                    if (Mathf.Abs(axes[i].y) > Mathf.Abs(axes[upAxis].y)) upAxis = i;
                }

                if (Mathf.Abs(axes[upAxis].y) < 0.95f) return false;
                var rightAxis = (upAxis + 1) % 3;
                var depthAxis = (upAxis + 2) % 3;
                var center = box.center;
                var direction = Mathf.Sign(axes[upAxis].y);
                center[upAxis] += direction * box.extents[upAxis];
                var up = axes[upAxis] * direction;
                top = new Pose(frame.TransformPoint(center), Quaternion.LookRotation(Vector3.Cross(axes[rightAxis], up), up));
                size = new Vector2(box.size[rightAxis] * Mathf.Abs(frame.lossyScale[rightAxis]),
                    box.size[depthAxis] * Mathf.Abs(frame.lossyScale[depthAxis]));
                return true;
            }

            if (anchor.PlaneRect is not Rect plane || Mathf.Abs(frame.forward.y) < 0.95f) return false;
            var normal = frame.forward * Mathf.Sign(frame.forward.y);
            top = new Pose(frame.TransformPoint(plane.center), Quaternion.LookRotation(Vector3.Cross(frame.right, normal), normal));
            size = new Vector2(plane.width * Mathf.Abs(frame.lossyScale.x), plane.height * Mathf.Abs(frame.lossyScale.y));
            return true;
        }

        public static IEnumerator SpawnBlocks(Transform model, Material material, IReadOnlyList<Vector3Int> blocks,
            Vector2 centerOffset)
        {
            var delay = new WaitForSeconds(0.2f);
            var placed = 0;
            foreach (var block in blocks.OrderBy(block => block.y))
            {
                if (placed > 0) yield return delay;

                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                placed++;
                cube.name = $"Block {placed}";
                cube.transform.SetParent(model, worldPositionStays: false);
                cube.transform.localPosition = new Vector3(block.x - centerOffset.x, block.y,
                    block.z - centerOffset.y) * BlockSize;
                cube.transform.localScale = Vector3.one * BlockSize;
                if (material != null) cube.GetComponent<Renderer>().sharedMaterial = material;
                UnityEngine.Object.Destroy(cube.GetComponent<Collider>());
            }
        }
    }
}
