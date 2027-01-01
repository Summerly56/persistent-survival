using Content.Server.Hands.Systems;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Combat;

// Starts dragging the target. Stops when the plan finishes. Unwields a held item if needed to free a hand.
public sealed partial class StartPullOperator : HTNOperator, IHtnConditionalShutdown
{
    [Dependency] private IEntityManager _entManager = default!;
    private PullingSystem _pulling = default!;
    private HandsSystem _hands = default!;
    private SharedWieldableSystem _wieldable = default!;
    private EntityQuery<PullableComponent> _pullableQuery;
    private EntityQuery<PullerComponent> _pullerQuery;

    [DataField("shutdownState")]
    public HTNPlanState ShutdownState { get; private set; } = HTNPlanState.PlanFinished;

    // Key that holds the entity to start pulling.
    [DataField("targetKey", required: true)]
    public string TargetKey = string.Empty;

    // Tracks how long to retry after unwielding, since the virtual offhand item is only deleted at the end of the tick.
    [DataField("retryKey")]
    public string RetryKey = "PullRetry";

    // How long to keep retrying the pull after unwielding.
    [DataField("retryDuration")]
    public float RetryDuration = 0.5f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _pulling = sysManager.GetEntitySystem<PullingSystem>();
        _hands = sysManager.GetEntitySystem<HandsSystem>();
        _wieldable = sysManager.GetEntitySystem<SharedWieldableSystem>();
        _pullableQuery = _entManager.GetEntityQuery<PullableComponent>();
        _pullerQuery = _entManager.GetEntityQuery<PullerComponent>();
    }

    public override Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager))
            return Task.FromResult<(bool, Dictionary<string, object>?)>((false, null));

        if (!_pullableQuery.HasComponent(target))
            return Task.FromResult<(bool, Dictionary<string, object>?)>((false, null));

        // Never steal a target someone else is already dragging.
        var puller = _pulling.GetPuller(target);
        if (puller != null && puller != owner)
            return Task.FromResult<(bool, Dictionary<string, object>?)>((false, null));

        // Hands are checked separately below so we can release a two-handed wield to drag.
        if (!_pulling.CanPull(owner, target, checkHands: false))
            return Task.FromResult<(bool, Dictionary<string, object>?)>((false, null));

        if (_pullerQuery.TryGetComponent(owner, out var pullerComp) &&
            pullerComp.NeedsHands &&
            pullerComp.Pulling == null &&
            !CanFreeHand(owner))
        {
            return Task.FromResult<(bool, Dictionary<string, object>?)>((false, null));
        }

        return Task.FromResult<(bool, Dictionary<string, object>?)>((true, null));
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);

        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager))
            return;

        var puller = _pulling.GetPuller(target);
        if (puller != null && puller != owner)
            return;

        if (_pulling.GetPulling(owner) == target)
            return;

        if (TryStartPull(owner, target))
            return;

        if (TryUnwieldForPull(owner))
            blackboard.SetValue(RetryKey, RetryDuration);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager))
            return HTNOperatorStatus.Failed;

        if (_pulling.GetPulling(owner) == target)
        {
            blackboard.Remove<float>(RetryKey);
            return HTNOperatorStatus.Finished;
        }

        if (blackboard.TryGetValue<float>(RetryKey, out var retry, _entManager) && retry > 0f)
        {
            if (!_pullableQuery.HasComponent(target))
            {
                blackboard.Remove<float>(RetryKey);
                return HTNOperatorStatus.Failed;
            }

            if (TryStartPull(owner, target))
            {
                blackboard.Remove<float>(RetryKey);
                return HTNOperatorStatus.Finished;
            }

            retry -= frameTime;
            if (retry > 0f)
            {
                blackboard.SetValue(RetryKey, retry);
                return HTNOperatorStatus.Continuing;
            }

            blackboard.Remove<float>(RetryKey);
        }

        return HTNOperatorStatus.Failed;
    }

    public void ConditionalShutdown(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) &&
            _pulling.GetPulling(owner) == target &&
            _pullableQuery.TryGetComponent(target, out var pullable))
        {
            _pulling.TryStopPull(target, pullable, owner);
        }

        blackboard.Remove<float>(RetryKey);
        blackboard.Remove<EntityUid>(TargetKey);
    }

    private bool TryStartPull(EntityUid owner, EntityUid target)
    {
        var puller = _pulling.GetPuller(target);
        if (puller != null && puller != owner)
            return false;

        if (_pulling.GetPulling(owner) == target)
            return true;

        return _pulling.TryStartPull(owner, target);
    }

    // Whether the NPC has an empty hand or can get one by unwielding.
    private bool CanFreeHand(EntityUid owner)
    {
        if (_hands.TryGetEmptyHand(owner, out _))
            return true;

        foreach (var held in _hands.EnumerateHeld(owner))
        {
            if (_entManager.TryGetComponent<WieldableComponent>(held, out var wieldable) && wieldable.Wielded)
                return true;
        }

        return false;
    }

    // Unwields held items to free a hand for pulling.
    private bool TryUnwieldForPull(EntityUid owner)
    {
        var unwielded = false;

        foreach (var held in _hands.EnumerateHeld(owner))
        {
            if (_entManager.TryGetComponent<WieldableComponent>(held, out var wieldable) &&
                wieldable.Wielded &&
                _wieldable.TryUnwield((held, wieldable), owner))
            {
                unwielded = true;
            }
        }

        return unwielded;
    }
}
