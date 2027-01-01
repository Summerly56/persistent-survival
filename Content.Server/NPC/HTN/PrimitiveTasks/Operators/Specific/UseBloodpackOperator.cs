using Content.Server.Hands.Systems;
using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.EntityConditions;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Medical.Healing;
using Content.Shared.Mobs.Systems;
using Content.Shared.Stacks;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Specific;

// Uses a carried blood pack on a critical teammate, with the same healing rules as a player using one.
public sealed partial class UseBloodpackOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;
    private HandsSystem _hands = default!;
    private MobStateSystem _mobState = default!;
    private DamageableSystem _damageable = default!;
    private BloodstreamSystem _bloodstream = default!;
    private SharedStackSystem _stacks = default!;
    private SharedStorageSystem _storage = default!;
    private SharedSolutionContainerSystem _solutionContainer = default!;
    private SharedEntityConditionsSystem _entityConditions = default!;

    private const string BloodpackProtoId = "Bloodpack";

    // Target entity to treat.
    [DataField("targetKey", required: true)]
    public string TargetKey = string.Empty;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _hands = sysManager.GetEntitySystem<HandsSystem>();
        _mobState = sysManager.GetEntitySystem<MobStateSystem>();
        _damageable = sysManager.GetEntitySystem<DamageableSystem>();
        _bloodstream = sysManager.GetEntitySystem<BloodstreamSystem>();
        _stacks = sysManager.GetEntitySystem<SharedStackSystem>();
        _storage = sysManager.GetEntitySystem<SharedStorageSystem>();
        _solutionContainer = sysManager.GetEntitySystem<SharedSolutionContainerSystem>();
        _entityConditions = sysManager.GetEntitySystem<SharedEntityConditionsSystem>();
    }

    public override Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        // Never reject the rescue plan just because we're out of blood packs; Update will just skip.
        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) || _entManager.Deleted(target))
            return Task.FromResult<(bool, Dictionary<string, object>?)>((false, null));

        return Task.FromResult<(bool, Dictionary<string, object>?)>((true, null));
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var target, _entManager) || _entManager.Deleted(target))
            return HTNOperatorStatus.Failed;

        // Blood packs are only for teammates that are still down, not corpses.
        if (!_mobState.IsCritical(target))
            return HTNOperatorStatus.Finished;

        if (!NPCRescueHelper.TryFindCarriedItem(owner, _entManager, IsUsableBloodpack, out var bloodpack, out var storage))
            return HTNOperatorStatus.Finished;

        if (!_entManager.TryGetComponent<HealingComponent>(bloodpack, out var healing) ||
            !_entManager.TryGetComponent<StackComponent>(bloodpack, out var stack))
        {
            return HTNOperatorStatus.Finished;
        }

        if (!NeedsHealing(target, healing))
            return HTNOperatorStatus.Finished;

        var pickedUp = false;
        if (!_hands.IsHolding(owner, bloodpack, out _))
        {
            if (!_hands.TryPickupAnyHand(owner, bloodpack, checkActionBlocker: false))
                return HTNOperatorStatus.Finished;

            pickedUp = true;
        }

        while (stack.Count > 0 && _mobState.IsCritical(target) && NeedsHealing(target, healing))
        {
            if (!ApplyHealing(owner, target, healing))
                break;

            _stacks.ReduceCount((bloodpack, stack), 1);
        }

        // Put the blood pack back where it came from if it still has uses; otherwise it either
        // stays in hand or gets dropped so the NPC has its hand free again.
        if (_stacks.GetCount((bloodpack, stack)) > 0)
        {
            var stored = false;
            if (storage.IsValid() &&
                _entManager.HasComponent<StorageComponent>(storage) &&
                _storage.CanInsert(storage, bloodpack, out _))
            {
                stored = _storage.Insert(storage, bloodpack, out _, user: owner);
            }

            if (!stored && pickedUp)
                _hands.TryDrop(owner, bloodpack, checkActionBlocker: false, doDropInteraction: false);
        }

        return HTNOperatorStatus.Finished;
    }

    private bool IsUsableBloodpack(EntityUid item)
    {
        if (!_entManager.TryGetComponent<MetaDataComponent>(item, out var meta) ||
            meta.EntityPrototype?.ID != BloodpackProtoId)
        {
            return false;
        }

        if (!_entManager.TryGetComponent<StackComponent>(item, out var stack) || stack.Count <= 0)
            return false;

        return _entManager.HasComponent<HealingComponent>(item);
    }

    // Mirrors HealingSystem's checks for when the item can still heal the target.
    private bool NeedsHealing(EntityUid target, HealingComponent healing)
    {
        if (!_entManager.TryGetComponent<DamageableComponent>(target, out var damageable))
            return false;

        var hasDamage = false;
        var damageableDict = _damageable.GetAllDamage((target, damageable)).DamageDict;
        foreach (var type in healing.Damage.DamageDict.Keys)
        {
            if (damageableDict.TryGetValue(type, out var amount) && amount > 0)
            {
                hasDamage = true;
                break;
            }
        }

        if (!hasDamage && _entManager.TryGetComponent<BloodstreamComponent>(target, out var bloodstream))
        {
            // Is ent missing blood that we can restore?
            if (healing.ModifyBloodLevel > 0
                && _solutionContainer.ResolveSolution(target, bloodstream.BloodSolutionName, ref bloodstream.BloodSolution, out _)
                && _bloodstream.GetBloodLevel((target, bloodstream)) < 1)
            {
                hasDamage = true;
            }

            // Is ent bleeding and can we stop it?
            if (!hasDamage && healing.BloodlossModifier < 0 && bloodstream.BleedAmount > 0)
                hasDamage = true;
        }

        if (!hasDamage)
            return false;

        if (healing.Conditions != null && !_entityConditions.TryConditions(target, healing.Conditions))
            return false;

        return true;
    }

    // Applies one use of the healing item, mirroring HealingSystem's do-after effect.
    private bool ApplyHealing(EntityUid owner, EntityUid target, HealingComponent healing)
    {
        if (!_entManager.TryGetComponent<DamageableComponent>(target, out _))
            return false;

        if (!_entManager.TryGetComponent<InjurableComponent>(target, out var injurable))
            return false;

        if (healing.DamageContainers is not null &&
            injurable.DamageContainer is not null &&
            !healing.DamageContainers.Contains(injurable.DamageContainer.Value))
        {
            return false;
        }

        _entManager.TryGetComponent<BloodstreamComponent>(target, out var bloodstream);

        if (healing.BloodlossModifier != 0 && bloodstream != null)
            _bloodstream.TryModifyBleedAmount((target, bloodstream), healing.BloodlossModifier);

        if (healing.ModifyBloodLevel != 0 && bloodstream != null)
            _bloodstream.TryModifyBloodLevel((target, bloodstream), healing.ModifyBloodLevel);

        if (!_damageable.TryChangeDamage(target, healing.Damage * _damageable.UniversalTopicalsHealModifier, out _, true, origin: owner) &&
            healing.BloodlossModifier != 0)
        {
            return false;
        }

        return true;
    }
}
