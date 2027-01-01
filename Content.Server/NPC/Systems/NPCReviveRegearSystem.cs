using Content.Server.NPC.Components;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Shared.Containers;

namespace Content.Server.NPC.Systems;

// Puts stripped outer clothing (and its helmet) back on once a revived NPC can get back up.
public sealed class NPCReviveRegearSystem : EntitySystem
{
    [Dependency] private readonly InventorySystem _inventory = default!;
    [Dependency] private readonly SharedContainerSystem _container = default!;

    private const float UpdateInterval = 0.5f;
    private float _accumulator;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        _accumulator += frameTime;
        if (_accumulator < UpdateInterval)
            return;
        _accumulator -= UpdateInterval;

        var query = EntityQueryEnumerator<NPCNeedsRegearComponent>();
        while (query.MoveNext(out var uid, out var regear))
        {
            if (!TryComp<MobStateComponent>(uid, out var mobState) ||
                mobState.CurrentState is not (MobState.Alive or MobState.SoftCritical))
            {
                // Still down (HardCritical/Dead); wait until they can get back up.
                continue;
            }

            var clothing = regear.Clothing;
            if (clothing == EntityUid.Invalid || !Exists(clothing))
            {
                RemCompDeferred<NPCNeedsRegearComponent>(uid);
                continue;
            }

            if (_inventory.TryGetSlotEntity(uid, "outerClothing", out var outer))
            {
                // Slot is already occupied; if it's our clothing just finish the helmet step,
                // otherwise don't fight over the slot.
                if (outer != clothing)
                {
                    RemCompDeferred<NPCNeedsRegearComponent>(uid);
                    continue;
                }
            }
            else
            {
                // Someone else is carrying the clothing (e.g. picked it up or stored it); stop trying.
                if (_container.TryGetContainingContainer(clothing, out var container) && container.Owner != uid)
                {
                    RemCompDeferred<NPCNeedsRegearComponent>(uid);
                    continue;
                }

                if (!_inventory.TryEquip(uid, uid, clothing, "outerClothing", silent: true, force: true))
                {
                    RemCompDeferred<NPCNeedsRegearComponent>(uid);
                    continue;
                }
            }

            // Put the attached hardsuit helmet back on if the head slot is free.
            if (HasComp<ToggleableClothingComponent>(clothing) &&
                !_inventory.TryGetSlotEntity(uid, "head", out _))
            {
                RaiseLocalEvent(clothing, new ToggleClothingEvent { Performer = uid });
            }

            RemCompDeferred<NPCNeedsRegearComponent>(uid);
        }
    }
}
