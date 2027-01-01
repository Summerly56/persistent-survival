using Content.Server.Hands.Systems;
using Content.Server.Medical;
using Content.Server.NPC.Components;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Medical;
using Content.Shared.Mobs.Systems;
using Content.Shared.PowerCell;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Timing;
using Content.Shared.Traits.Assorted;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Specific;

// Revives a dead teammate: strips outer clothing, defibs, injects revival medipens, then defibs once more.
public sealed partial class ReviveTeammateOperator : HTNOperator, IHtnConditionalShutdown
{
    [Dependency] private IEntityManager _entManager = default!;
    private HandsSystem _hands = default!;
    private InjectorSystem _injector = default!;
    private InventorySystem _inventory = default!;
    private MobStateSystem _mobState = default!;
    private DefibrillatorSystem _defib = default!;
    private ItemToggleSystem _toggle = default!;
    private UseDelaySystem _useDelay = default!;
    private PowerCellSystem _powerCell = default!;
    private SharedDoAfterSystem _doAfter = default!;
    private SharedStorageSystem _storage = default!;
    private SharedRottingSystem _rotting = default!;

    // Medipens injected into the body, in order, before the final defib.
    private static readonly string[] RevivalMedipens =
    {
        NPCRescueHelper.EpinephrineMedipenProtoId,
        "PunctAutoInjector",
        "BurnAutoInjector",
    };

    private const string StageKey = "RescueReviveStage";
    private const string ZapsKey = "RescueReviveZaps";
    private const string DefibKey = "RescueReviveDefib";
    private const string DefibStorageKey = "RescueReviveDefibStorage";
    private const string DoAfterKey = "RescueReviveDoAfter";

    private const int StagePreZaps = 1;
    private const int StageInject = 2;
    private const int StagePostZaps = 3;

    [DataField("shutdownState")]
    public HTNPlanState ShutdownState { get; private set; } = HTNPlanState.TaskFinished | HTNPlanState.PlanFinished;

    // Target entity to revive.
    [DataField("targetKey", required: true)]
    public string TargetKey = string.Empty;

    // Defib uses before injecting the medipens.
    [DataField("preZaps")]
    public int PreZaps = 3;

    // Defib uses after injecting the medipens.
    [DataField("postZaps")]
    public int PostZaps = 1;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _hands = sysManager.GetEntitySystem<HandsSystem>();
        _injector = sysManager.GetEntitySystem<InjectorSystem>();
        _inventory = sysManager.GetEntitySystem<InventorySystem>();
        _mobState = sysManager.GetEntitySystem<MobStateSystem>();
        _defib = sysManager.GetEntitySystem<DefibrillatorSystem>();
        _toggle = sysManager.GetEntitySystem<ItemToggleSystem>();
        _useDelay = sysManager.GetEntitySystem<UseDelaySystem>();
        _powerCell = sysManager.GetEntitySystem<PowerCellSystem>();
        _doAfter = sysManager.GetEntitySystem<SharedDoAfterSystem>();
        _storage = sysManager.GetEntitySystem<SharedStorageSystem>();
        _rotting = sysManager.GetEntitySystem<SharedRottingSystem>();
    }

    public override Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        // Keep the rescue plan valid even if the teammate is only crit; Update skips non-dead targets.
        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) || _entManager.Deleted(target))
            return Task.FromResult<(bool, Dictionary<string, object>?)>((false, null));

        return Task.FromResult<(bool, Dictionary<string, object>?)>((true, null));
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) || _entManager.Deleted(target))
        {
            Cleanup(owner, blackboard);
            return HTNOperatorStatus.Failed;
        }

        // Already stabilized, revived by someone else, or not dead in the first place.
        if (!_mobState.IsDead(target))
        {
            Cleanup(owner, blackboard);
            return HTNOperatorStatus.Finished;
        }

        // Don't waste supplies on a body that can never be brought back.
        if (_rotting.IsRotten(target) || _entManager.HasComponent<UnrevivableComponent>(target))
        {
            Cleanup(owner, blackboard);
            return HTNOperatorStatus.Failed;
        }

        if (!blackboard.TryGetValue<int>(StageKey, out var stage, _entManager))
        {
            if (!TryInit(owner, target, blackboard))
            {
                Cleanup(owner, blackboard);
                return HTNOperatorStatus.Failed;
            }

            stage = StagePreZaps;
        }

        switch (stage)
        {
            case StagePreZaps:
                return UpdateZapStage(owner, target, blackboard, PreZaps, StageInject);

            case StageInject:
                InjectRevivalPens(owner, target, blackboard);
                blackboard.SetValue(StageKey, StagePostZaps);
                return HTNOperatorStatus.Continuing;

            case StagePostZaps:
                var status = UpdateZapStage(owner, target, blackboard, PreZaps + PostZaps, 0);
                if (status == HTNOperatorStatus.Finished)
                    Cleanup(owner, blackboard);
                return status;

            default:
                Cleanup(owner, blackboard);
                return HTNOperatorStatus.Failed;
        }
    }

    public void ConditionalShutdown(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entManager))
            return;

        Cleanup(owner, blackboard);
    }

    private bool TryInit(EntityUid owner, EntityUid target, NPCBlackboard blackboard)
    {
        if (!NPCRescueHelper.TryFindDefibrillator(owner, _entManager, out var defib, out var defibStorage))
            return false;

        if (!_powerCell.HasActivatableCharge(defib))
            return false;

        if (!NPCRescueHelper.TryFindMedipen(owner, _entManager, _injector, NPCRescueHelper.EpinephrineMedipenProtoId, out _, out _))
            return false;

        blackboard.SetValue(DefibKey, defib);
        if (defibStorage.IsValid())
            blackboard.SetValue(DefibStorageKey, defibStorage);

        StripOuterClothing(owner, target);

        blackboard.SetValue(StageKey, StagePreZaps);
        blackboard.SetValue(ZapsKey, 0);
        return true;
    }

    // Runs the defib zaps for one stage. nextStage of 0 means this is the final stage.
    private HTNOperatorStatus UpdateZapStage(EntityUid owner, EntityUid target, NPCBlackboard blackboard, int requiredZaps, int nextStage)
    {
        if (!blackboard.TryGetValue<EntityUid>(DefibKey, out var defib, _entManager) || _entManager.Deleted(defib))
            return HTNOperatorStatus.Failed;

        if (!_entManager.TryGetComponent<DefibrillatorComponent>(defib, out var defibComp))
            return HTNOperatorStatus.Failed;

        var zaps = blackboard.GetValueOrDefault<int>(ZapsKey, _entManager);

        // Wait for an in-progress defib do-after.
        if (blackboard.TryGetValue<ushort>(DoAfterKey, out var doAfterId, _entManager))
        {
            var status = _doAfter.GetStatus(owner, doAfterId);

            if (status == DoAfterStatus.Running)
                return HTNOperatorStatus.Continuing;

            blackboard.Remove<ushort>(DoAfterKey);

            // The do-after ended. The zap only landed if the defib went on cooldown.
            var landed = status == DoAfterStatus.Finished;
            if (!landed &&
                _entManager.TryGetComponent<UseDelayComponent>(defib, out var defibDelay) &&
                _useDelay.IsDelayed((defib, defibDelay), defibComp.DelayId))
            {
                landed = true;
            }

            if (landed)
                blackboard.SetValue(ZapsKey, zaps + 1);

            return HTNOperatorStatus.Continuing;
        }

        if (zaps >= requiredZaps)
        {
            if (nextStage == 0)
                return HTNOperatorStatus.Finished;

            blackboard.SetValue(StageKey, nextStage);
            return HTNOperatorStatus.Continuing;
        }

        // Hold the defibrillator in the active hand, switched on.
        if (!EnsureDefibInHand(owner, defib))
            return HTNOperatorStatus.Failed;

        if (!_toggle.IsActivated(defib) && !_toggle.TryActivate(defib, showPopup: false))
            return HTNOperatorStatus.Failed;

        StripOuterClothing(owner, target);

        // Still on cooldown from the previous zap.
        if (_entManager.TryGetComponent<UseDelayComponent>(defib, out var useDelay) &&
            _useDelay.IsDelayed((defib, useDelay), defibComp.DelayId))
        {
            return HTNOperatorStatus.Continuing;
        }

        if (!_powerCell.HasActivatableCharge(defib))
            return HTNOperatorStatus.Failed;

        // Remember which do-after id TryStartZap is about to hand out.
        var hasDoAfterComp = _entManager.TryGetComponent<DoAfterComponent>(owner, out var doAfterComp);
        var nextId = hasDoAfterComp ? doAfterComp!.NextId : (ushort)0;

        if (!_defib.TryStartZap(defib, target, owner))
            return HTNOperatorStatus.Continuing;

        if (hasDoAfterComp)
            blackboard.SetValue(DoAfterKey, nextId);

        return HTNOperatorStatus.Continuing;
    }

    private void InjectRevivalPens(EntityUid owner, EntityUid target, NPCBlackboard blackboard)
    {
        // Free the hand holding the defibrillator so the medipens can be picked up.
        if (blackboard.TryGetValue<EntityUid>(DefibKey, out var defib, _entManager) &&
            !_entManager.Deleted(defib) &&
            _hands.IsHolding(owner, defib, out _))
        {
            _hands.TryDrop(owner, defib, checkActionBlocker: false, doDropInteraction: false);
        }

        foreach (var protoId in RevivalMedipens)
        {
            if (!NPCRescueHelper.TryFindMedipen(owner, _entManager, _injector, protoId, out var medipen, out _))
                continue;

            var pickedUp = false;

            if (!_hands.IsHolding(owner, medipen, out _))
            {
                if (!_hands.TryPickupAnyHand(owner, medipen, checkActionBlocker: false))
                    continue;

                pickedUp = true;
            }

            var injected = _injector.TryInjectImmediate(medipen, owner, target);

            // Drop the medipen once it's empty so the NPC gets its hand back, or put it back
            // down if it couldn't be injected in the first place.
            var shouldDrop = injected ? !_injector.HasInjectableContents(medipen) : pickedUp;
            if (shouldDrop && !_entManager.Deleted(medipen))
                _hands.TryDrop(owner, medipen, checkActionBlocker: false, doDropInteraction: false);
        }
    }

    private bool EnsureDefibInHand(EntityUid owner, EntityUid defib)
    {
        if (!_hands.IsHolding(owner, defib, out var hand))
        {
            if (!_hands.TryPickupAnyHand(owner, defib, checkActionBlocker: false) &&
                !_hands.TryForcePickupAnyHand(owner, defib, checkActionBlocker: false))
            {
                return false;
            }

            if (!_hands.IsHolding(owner, defib, out hand))
                return false;
        }

        // The defib do-after requires the active hand to hold the defibrillator.
        if (_hands.GetActiveItem(owner) != defib)
            _hands.TrySetActiveHand(owner, hand);

        return true;
    }

    private void StripOuterClothing(EntityUid owner, EntityUid target)
    {
        // Defibrillators can't shock through outer clothing (hardsuits, coats, ...).
        if (!_inventory.TryGetSlotEntity(target, "outerClothing", out _))
            return;

        if (!_inventory.TryUnequip(owner, target, "outerClothing", out var removed, silent: true, force: true) ||
            removed is not { } clothing)
        {
            return;
        }

        // Remember the stripped clothing so the revived NPC can put it (and its helmet) back on once it gets up.
        var regear = _entManager.EnsureComponent<NPCNeedsRegearComponent>(target);
        regear.Clothing = clothing;
    }

    private void Cleanup(EntityUid owner, NPCBlackboard blackboard)
    {
        if (blackboard.TryGetValue<EntityUid>(DefibKey, out var defib, _entManager) && !_entManager.Deleted(defib))
        {
            if (_hands.IsHolding(owner, defib, out _))
                _hands.TryDrop(owner, defib, checkActionBlocker: false, doDropInteraction: false);

            // Put the defibrillator back where it was carried, if possible.
            if (blackboard.TryGetValue<EntityUid>(DefibStorageKey, out var storage, _entManager) &&
                !_entManager.Deleted(storage) &&
                _entManager.HasComponent<StorageComponent>(storage) &&
                _storage.CanInsert(storage, defib, out _))
            {
                _storage.Insert(storage, defib, out _, user: owner);
            }
        }

        RemoveIfPresent<int>(blackboard, StageKey);
        RemoveIfPresent<int>(blackboard, ZapsKey);
        RemoveIfPresent<ushort>(blackboard, DoAfterKey);
        RemoveIfPresent<EntityUid>(blackboard, DefibKey);
        RemoveIfPresent<EntityUid>(blackboard, DefibStorageKey);
    }

    private void RemoveIfPresent<T>(NPCBlackboard blackboard, string key)
    {
        if (blackboard.TryGetValue<T>(key, out _, _entManager))
            blackboard.Remove<T>(key);
    }
}
