using Content.Server.Hands.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;

namespace Content.Server.NPC.HTN.Preconditions;

// Returns true if any held gun (or the NPC itself, if it is a gun) has ammo within the percent range.
public sealed partial class AnyHandGunAmmoPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;

    [DataField]
    public float MinPercent = 0f;

    [DataField]
    public float MaxPercent = 1f;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var hands = _entManager.System<HandsSystem>();

        foreach (var held in hands.EnumerateHeld(owner))
        {
            if (_entManager.HasComponent<GunComponent>(held) && IsInRange(held))
                return true;
        }

        // The NPC itself may be the gun (e.g. innate weapons or turrets).
        return _entManager.HasComponent<GunComponent>(owner) && IsInRange(owner);
    }

    private bool IsInRange(EntityUid gun)
    {
        var ammoEv = new GetAmmoCountEvent();
        _entManager.EventBus.RaiseLocalEvent(gun, ref ammoEv);
        var percent = ammoEv.Capacity == 0 ? 0f : ammoEv.Count / (float) ammoEv.Capacity;
        percent = System.Math.Clamp(percent, 0f, 1f);

        return MaxPercent >= percent && MinPercent <= percent;
    }
}
