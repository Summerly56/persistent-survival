using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Combat;

// Stops pulling whatever this NPC is currently dragging.
public sealed partial class StopPullOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    private PullingSystem _pulling = default!;
    private EntityQuery<PullableComponent> _pullableQuery;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _pulling = sysManager.GetEntitySystem<PullingSystem>();
        _pullableQuery = _entManager.GetEntityQuery<PullableComponent>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (_pulling.GetPulling(owner) is { } pulled &&
            _pullableQuery.TryGetComponent(pulled, out var pullable))
        {
            _pulling.TryStopPull(pulled, pullable, owner);
        }

        return HTNOperatorStatus.Finished;
    }
}
