using Content.Server.Hands.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Mobs.Systems;
using Content.Shared.Storage;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Specific;

// Injects a rescued teammate with the NPC's stabilization medipens, skipping if none are left or not needed.
public sealed partial class InjectTeammateOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    private InjectorSystem _injector = default!;
    private MobStateSystem _mobState = default!;

    // Disposable medipens used on crit teammates, in order. Prefilled syringes are reserved for revivals.
    private static readonly string[] StabilizationMedipens =
    {
        "CombatMedipen",
        "PunctAutoInjector",
    };

    // Target entity to inject.
    [DataField("targetKey", required: true)]
    public string TargetKey = string.Empty;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _injector = sysManager.GetEntitySystem<InjectorSystem>();
        _mobState = sysManager.GetEntitySystem<MobStateSystem>();
    }

    public override Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        // Never reject the rescue plan just because we're out of medipens; Update will just skip the injection.
        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) || _entManager.Deleted(target))
            return Task.FromResult<(bool, Dictionary<string, object>?)>((false, null));

        return Task.FromResult<(bool, Dictionary<string, object>?)>((true, null));
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) || _entManager.Deleted(target))
            return HTNOperatorStatus.Failed;

        // Don't waste a medipen on someone who died or already stabilized.
        if (!_mobState.IsCritical(target))
            return HTNOperatorStatus.Finished;

        var hands = _entManager.System<HandsSystem>();

        foreach (var protoId in StabilizationMedipens)
        {
            if (!TryFindMedipen(owner, protoId, out var medipen))
                continue;

            var pickedUp = false;

            if (!hands.IsHolding(owner, medipen, out _))
            {
                if (!hands.TryPickupAnyHand(owner, medipen, checkActionBlocker: false))
                    continue;

                pickedUp = true;
            }

            var injected = _injector.TryInjectImmediate(medipen, owner, target);

            // Drop the medipen once it's empty so the NPC gets its hand back, or put it back
            // down if it couldn't be injected in the first place.
            if (injected ? !_injector.HasInjectableContents(medipen) : pickedUp)
                hands.TryDrop(owner, medipen, checkActionBlocker: false, doDropInteraction: false);
        }

        return HTNOperatorStatus.Finished;
    }

    private bool TryFindMedipen(EntityUid owner, string protoId, out EntityUid medipen)
    {
        var hands = _entManager.System<HandsSystem>();

        foreach (var held in hands.EnumerateHeld(owner))
        {
            if (IsUsableMedipen(held, protoId))
            {
                medipen = held;
                return true;
            }
        }

        medipen = EntityUid.Invalid;
        var inventory = _entManager.System<InventorySystem>();

        foreach (var item in inventory.GetHandOrInventoryEntities(owner))
        {
            if (hands.IsHolding(owner, item, out _))
                continue;

            if (TryFindMedipenInItem(item, protoId, out medipen))
                return true;
        }

        return false;
    }

    private bool TryFindMedipenInItem(EntityUid item, string protoId, out EntityUid medipen)
    {
        medipen = EntityUid.Invalid;

        // Look inside belts, backpacks, medkits and other storage items.
        if (_entManager.TryGetComponent<StorageComponent>(item, out var storage))
        {
            foreach (var contained in storage.Container.ContainedEntities)
            {
                if (TryFindMedipenInItem(contained, protoId, out medipen))
                    return true;
            }

            return false;
        }

        if (!IsUsableMedipen(item, protoId))
            return false;

        medipen = item;
        return true;
    }

    private bool IsUsableMedipen(EntityUid item, string protoId)
    {
        // Only the specific disposable medipens are used; prefilled syringes also trash
        // themselves when empty, so they must not be matched here.
        if (!_entManager.TryGetComponent<MetaDataComponent>(item, out var meta) ||
            meta.EntityPrototype?.ID != protoId)
        {
            return false;
        }

        return _injector.HasInjectableContents(item);
    }
}
