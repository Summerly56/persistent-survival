using Content.Server.Atmos.EntitySystems;
using Content.Server.Body.Components;
using Content.Server.Body.Systems;
using Content.Server.NPC.Pathfinding;
using Content.Shared.NPC.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Specific;

// Picks a reachable, breathable point away from hostiles so a crit teammate can be dragged out of combat.
public sealed partial class PickRescueDestinationOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    private AtmosphereSystem _atmos = default!;
    private PathfindingSystem _pathfinding = default!;
    private NpcFactionSystem _npcFaction = default!;
    private SharedMapSystem _map = default!;
    private RespiratorSystem _respirator = default!;
    private SharedTransformSystem _transform = default!;

    // How far to search for hostiles to pick a direction away from combat.
    [DataField("hostileRange")]
    public float HostileRange = 20f;

    // How far to drag the teammate.
    [DataField("dragDistance")]
    public float DragDistance = 8f;

    // Blackboard key for the chosen destination.
    [DataField("outputKey")]
    public string OutputKey = "RescueDestination";

    // Blackboard key for how close we need to get to the destination.
    [DataField("rangeKey")]
    public string RangeKey = "MovementRange";

    private static readonly float[] CandidateAngles =
    {
        0f,
        MathF.PI / 4f,
        -MathF.PI / 4f,
        MathF.PI / 2f,
        -MathF.PI / 2f,
    };

    private static readonly float[] CandidateMultipliers = { 1f, 0.6f, 0.35f };

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _atmos = sysManager.GetEntitySystem<AtmosphereSystem>();
        _pathfinding = sysManager.GetEntitySystem<PathfindingSystem>();
        _npcFaction = sysManager.GetEntitySystem<NpcFactionSystem>();
        _map = sysManager.GetEntitySystem<SharedMapSystem>();
        _respirator = sysManager.GetEntitySystem<RespiratorSystem>();
        _transform = sysManager.GetEntitySystem<SharedTransformSystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entManager.TryGetComponent<TransformComponent>(owner, out var xform) ||
            xform.GridUid is not { } gridUid ||
            !_entManager.TryGetComponent<MapGridComponent>(gridUid, out var grid))
        {
            return (false, null);
        }

        var ownerMap = _transform.GetMapCoordinates(owner, xform);

        // Task 2's planning effect leaves OwnerCoordinates at the teammate's position.
        var originCoords = blackboard.GetValueOrDefault<EntityCoordinates>(NPCBlackboard.OwnerCoordinates, _entManager);
        var originMap = _transform.ToMapCoordinates(originCoords);

        if (originMap.MapId != ownerMap.MapId)
            return (false, null);

        var hasHostile = false;
        var closestDistance = float.MaxValue;
        MapCoordinates closestHostile = default;

        foreach (var hostile in _npcFaction.GetNearbyHostiles(owner, HostileRange))
        {
            if (!_entManager.TryGetComponent<TransformComponent>(hostile, out var hostileXform))
                continue;

            var hostileMap = _transform.GetMapCoordinates(hostile, hostileXform);

            if (hostileMap.MapId != originMap.MapId)
                continue;

            var distance = (hostileMap.Position - originMap.Position).LengthSquared();
            if (distance >= closestDistance)
                continue;

            closestDistance = distance;
            closestHostile = hostileMap;
            hasHostile = true;
        }

        // With no hostiles nearby, fall back to dragging the teammate away from where we approached from.
        var away = hasHostile
            ? originMap.Position - closestHostile.Position
            : originMap.Position - ownerMap.Position;
        away = away.LengthSquared() > 0.001f ? Vector2.Normalize(away) : Vector2.UnitX;

        var gridXform = _entManager.GetComponent<TransformComponent>(gridUid);
        var gridEnt = new Entity<TransformComponent?>(gridUid, gridXform);

        var start = _transform.ToCoordinates(gridEnt, originMap);
        var range = blackboard.GetValueOrDefault<float>(RangeKey, _entManager);
        var flags = _pathfinding.GetFlags(blackboard);
        var safeTiles = new Dictionary<Vector2i, bool>();
        (EntityCoordinates Destination, PathResultEvent Path)? fallback = null;

        foreach (var multiplier in CandidateMultipliers)
        {
            foreach (var angle in CandidateAngles)
            {
                var cos = MathF.Cos(angle);
                var sin = MathF.Sin(angle);
                var direction = new Vector2(away.X * cos - away.Y * sin, away.X * sin + away.Y * cos);
                var destMap = new MapCoordinates(originMap.Position + direction * (DragDistance * multiplier), originMap.MapId);
                var destination = _transform.ToCoordinates(gridEnt, destMap);
                var destinationTile = _map.CoordinatesToTile(gridUid, grid, destination);

                // Don't drag a teammate into space or an unpressurized/unbreathable tile.
                if (!IsSafeTile(owner, gridUid, grid, xform.MapUid, destinationTile, safeTiles))
                    continue;

                var path = await _pathfinding.GetPath(owner, start, destination, range, cancelToken, flags);

                if (path.Result != PathResult.Path)
                    continue;

                // The pathfinder returns a dummy direct path when the start or end tile has no polygon,
                // such as an off-grid or fully blocked destination.
                if (HasMissingPoly(path.Path))
                    continue;

                if (IsPathSafe(owner, gridUid, grid, xform.MapUid, path.Path, safeTiles))
                {
                    return (true, new Dictionary<string, object>
                    {
                        { OutputKey, destination },
                        { NPCBlackboard.PathfindKey, path },
                    });
                }

                // Prefer a route that stays in safe air, but keep a safe destination as a fallback
                // in case the teammate is already in a breached area.
                fallback ??= (destination, path);
            }
        }

        if (fallback is { } rescue)
        {
            return (true, new Dictionary<string, object>
            {
                { OutputKey, rescue.Destination },
                { NPCBlackboard.PathfindKey, rescue.Path },
            });
        }

        return (false, null);
    }

    private bool IsSafeTile(EntityUid breather, EntityUid gridUid, MapGridComponent grid, EntityUid? mapUid,
        Vector2i tile, Dictionary<Vector2i, bool> cache)
    {
        if (cache.TryGetValue(tile, out var safe))
            return safe;

        safe = IsSafeTile(breather, gridUid, grid, mapUid, tile);
        cache[tile] = safe;
        return safe;
    }

    private bool IsSafeTile(EntityUid breather, EntityUid gridUid, MapGridComponent grid, EntityUid? mapUid, Vector2i tile)
    {
        if (!_map.TryGetTileRef(gridUid, grid, tile, out var tileRef) || tileRef.Tile.IsEmpty)
            return false;

        if (_atmos.IsTileSpace(gridUid, mapUid, tile))
            return false;

        var mixture = _atmos.GetTileMixture(gridUid, mapUid, tile);
        if (mixture == null || !_atmos.IsMixtureProbablySafe(mixture))
            return false;

        if (!_entManager.TryGetComponent<RespiratorComponent>(breather, out _))
            return true;

        return _respirator.CanMetabolizeInhaledAir(breather, mixture);
    }

    private bool IsPathSafe(EntityUid breather, EntityUid gridUid, MapGridComponent grid, EntityUid? mapUid,
        List<PathPoly> path, Dictionary<Vector2i, bool> cache)
    {
        foreach (var poly in path)
        {
            var tile = _map.CoordinatesToTile(gridUid, grid, poly.Coordinates);
            if (!IsSafeTile(breather, gridUid, grid, mapUid, tile, cache))
                return false;
        }

        return true;
    }

    private static bool HasMissingPoly(List<PathPoly> path)
    {
        foreach (var poly in path)
        {
            if (poly.Box.Size.LengthSquared() <= 0f)
                return true;
        }

        return false;
    }
}
