using Content.Server.Hands.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Inventory;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Combat.Ranged;

// Reloads the NPC's gun from TargetKey, a held hand or storage. Supports magazines, power cells and ballistic ammo.
public sealed partial class ReloadGunOperator : HTNOperator
{
    [Dependency] private IEntityManager _entManager = default!;

    // Key that holds the ammo entity to load.
    [DataField("targetKey")]
    public string TargetKey = "Target";

    // Load ammo already held in another hand instead of TargetKey.
    [DataField]
    public bool UseHeldAmmo;

    // Take ammo out of the NPC's inventory or worn storage.
    [DataField]
    public bool UseStorageAmmo;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var hands = _entManager.System<HandsSystem>();
        var slots = _entManager.System<ItemSlotsSystem>();
        var gun = _entManager.System<SharedGunSystem>();
        var inventory = _entManager.System<InventorySystem>();

        if (UseHeldAmmo)
        {
            if (!NPCReloadHelper.TryGetHeldReload(owner, _entManager, hands, slots, gun, out _, out _, out _))
            {
                return (false, null);
            }

            return (true, null);
        }

        if (UseStorageAmmo)
        {
            if (!NPCReloadHelper.TryGetStorageReload(owner, _entManager, hands, slots, gun, inventory, out _, out _, out _))
            {
                return (false, null);
            }

            return (true, null);
        }

        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var ammo, _entManager) ||
            _entManager.Deleted(ammo))
        {
            return (false, null);
        }

        if (!NPCReloadHelper.TryGetReloadTarget(owner, ammo, _entManager, hands, slots, gun, out _, out _))
        {
            return (false, null);
        }

        return (true, null);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var hands = _entManager.System<HandsSystem>();
        var slots = _entManager.System<ItemSlotsSystem>();
        var gun = _entManager.System<SharedGunSystem>();
        var inventory = _entManager.System<InventorySystem>();

        EntityUid ammo = default;
        EntityUid gunUid;
        string? slotId;

        if (UseHeldAmmo)
        {
            if (!NPCReloadHelper.TryGetHeldReload(owner, _entManager, hands, slots, gun, out gunUid, out ammo, out slotId))
            {
                return HTNOperatorStatus.Failed;
            }
        }
        else if (UseStorageAmmo)
        {
            if (!NPCReloadHelper.TryGetStorageReload(owner, _entManager, hands, slots, gun, inventory, out gunUid, out ammo, out slotId))
            {
                return HTNOperatorStatus.Failed;
            }

            // Ammo is inserted straight out of storage, so no free hand is needed here
            // (this also keeps reloading working while a two-handed gun is wielded).
        }
        else
        {
            if (!blackboard.TryGetValue<EntityUid>(TargetKey, out ammo, _entManager) ||
                _entManager.Deleted(ammo) ||
                !NPCReloadHelper.TryGetReloadTarget(owner, ammo, _entManager, hands, slots, gun, out gunUid, out slotId))
            {
                return HTNOperatorStatus.Failed;
            }
        }

        if (slotId != null)
        {
            // Drop the ammo first so we have a free hand to eject into.
            if (hands.IsHolding(owner, ammo, out _) && !hands.TryDrop(owner, ammo))
            {
                return HTNOperatorStatus.Failed;
            }

            // Eject whatever is currently occupying the slot (empty magazine, depleted power cell, etc.).
            if (slots.GetItemOrNull(gunUid, slotId) != null &&
                !slots.TryEject(gunUid, slotId, owner, out _))
            {
                return HTNOperatorStatus.Failed;
            }

            if (!slots.TryInsert(gunUid, slotId, ammo, owner))
            {
                return HTNOperatorStatus.Failed;
            }
        }
        else
        {
            if (!_entManager.TryGetComponent<BallisticAmmoProviderComponent>(gunUid, out var ballistic))
            {
                return HTNOperatorStatus.Failed;
            }

            if (hands.IsHolding(owner, ammo, out _) && !hands.TryDrop(owner, ammo))
            {
                return HTNOperatorStatus.Failed;
            }

            if (!gun.TryBallisticInsert((gunUid, ballistic), ammo, owner))
            {
                return HTNOperatorStatus.Failed;
            }
        }

        // Swap back to the gun so follow-up tasks (bolt racking, firing) use it.
        hands.TrySelect(owner, gunUid);
        blackboard.Remove<EntityUid>(TargetKey);

        return HTNOperatorStatus.Finished;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);

        // The replacement plan may want this value so only dump it if we're successful.
        if (status != HTNOperatorStatus.BetterPlan)
        {
            blackboard.Remove<EntityUid>(TargetKey);
        }
    }
}
