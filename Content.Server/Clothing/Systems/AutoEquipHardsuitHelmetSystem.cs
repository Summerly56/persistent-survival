using Content.Server.Clothing.Components;
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Roles;

namespace Content.Server.Clothing.Systems;

// Toggles out the attached helmet of a hardsuit when the wearer's starting gear is equipped.
public sealed class AutoEquipHardsuitHelmetSystem : EntitySystem
{
    [Dependency] private readonly InventorySystem _inventory = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<AutoEquipHardsuitHelmetComponent, StartingGearEquippedEvent>(OnStartingGearEquipped);
    }

    private void OnStartingGearEquipped(EntityUid uid, AutoEquipHardsuitHelmetComponent component, ref StartingGearEquippedEvent args)
    {
        if (!_inventory.TryGetSlotEntity(uid, "outerClothing", out var outer) || outer is not { } outerUid)
            return;

        if (!HasComp<ToggleableClothingComponent>(outerUid))
            return;

        RaiseLocalEvent(outerUid, new ToggleClothingEvent { Performer = uid });
    }
}
