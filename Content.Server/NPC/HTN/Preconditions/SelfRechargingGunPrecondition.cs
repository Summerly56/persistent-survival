using Content.Server.Weapons.Ranged.Systems;
using Content.Shared.Power.Components;
using Content.Shared.Weapons.Ranged.Components;

namespace Content.Server.NPC.HTN.Preconditions;

// Returns true if the NPC's selected gun recharges or refills its own ammo over time.
public sealed partial class SelfRechargingGunPrecondition : HTNPrecondition
{
    [Dependency] private IEntityManager _entManager = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entManager.System<GunSystem>().TryGetGun(owner, out var gun))
        {
            return false;
        }

        return _entManager.HasComponent<BatterySelfRechargerComponent>(gun) ||
               _entManager.HasComponent<BallisticAmmoSelfRefillerComponent>(gun) ||
               _entManager.HasComponent<RechargeBasicEntityAmmoComponent>(gun) ||
               _entManager.HasComponent<RechargeCycleAmmoComponent>(gun);
    }
}
