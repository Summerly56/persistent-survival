using Content.Server.Fluids.EntitySystems;
using Content.Server.Hands.Systems;
using Content.Server.NPC.Queries;
using Content.Server.NPC.Queries.Considerations;
using Content.Server.NPC.Queries.Curves;
using Content.Server.NPC.Queries.Queries;
using Content.Server.Nutrition.Components;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Examine;
using Content.Shared.Fluids.Components;
using Content.Shared.Humanoid;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.NPC.Components;
using Content.Shared.NPC.Systems;
using Content.Shared.Nutrition.Components;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared.Power;
using Content.Shared.Power.Components;
using Content.Shared.Stealth;
using Content.Shared.Stealth.Components;
using Content.Shared.Storage.Components;
using Content.Shared.Stunnable;
using Content.Shared.Temperature.Components;
using Content.Shared.Tools.Systems;
using Content.Shared.Traits.Assorted;
using Content.Shared.Turrets;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Whitelist;
using Microsoft.Extensions.ObjectPool;
using Robust.Server.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using System.Linq;
using Content.Shared.Tag; // Persistence: Firebots can target reagent fires

namespace Content.Server.NPC.Systems;

/// <summary>
/// Handles utility queries for NPCs.
/// </summary>
public sealed partial class NPCUtilitySystem : EntitySystem
{
    [Dependency] private ContainerSystem _container = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private IngestionSystem _ingestion = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private NpcFactionSystem _npcFaction = default!;
    [Dependency] private PuddleSystem _puddle = default!;
    [Dependency] private PullingSystem _pulling = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private WeldableSystem _weldable = default!;
    [Dependency] private ExamineSystemShared _examine = default!;
    [Dependency] private EntityWhitelistSystem _whitelistSystem = default!;
    [Dependency] private MobThresholdSystem _thresholdSystem = default!;
    [Dependency] private TurretTargetSettingsSystem _turretTargetSettings = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private SatiationSystem _satiation = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private SharedStealthSystem _stealth = default!;
    [Dependency] private InjectorSystem _injector = default!;
    [Dependency] private SharedRottingSystem _rotting = default!;

    [Dependency] private EntityQuery<PuddleComponent> _puddleQuery; // Persistence
    [Dependency] private EntityQuery<TransformComponent> _xformQuery; // Persistence

    private const string ReagentFireProtoId = "ReagentFire";

    private ObjectPool<HashSet<EntityUid>> _entPool =
        new DefaultObjectPool<HashSet<EntityUid>>(new SetPolicy<EntityUid>(), 256);

    // Temporary caches.
    private List<EntityUid> _entityList = new();
    private HashSet<Entity<IComponent>> _entitySet = new();
    private List<EntityPrototype.ComponentRegistryEntry> _compTypes = new();

    /// <summary>
    /// Runs the UtilityQueryPrototype and returns the best-matching entities.
    /// </summary>
    /// <param name="bestOnly">Should we only return the entity with the best score.</param>
    public UtilityResult GetEntities(
        NPCBlackboard blackboard,
        string proto,
        bool bestOnly = true)
    {
        // TODO: PickHostilesop or whatever needs to juse be UtilityQueryOperator

        var weh = ProtoMan.Index<UtilityQueryPrototype>(proto);
        var ents = _entPool.Get();

        foreach (var query in weh.Query)
        {
            switch (query)
            {
                case UtilityQueryFilter filter:
                    Filter(blackboard, ents, filter);
                    break;
                default:
                    Add(blackboard, ents, query);
                    break;
            }
        }

        if (ents.Count == 0)
        {
            _entPool.Return(ents);
            return UtilityResult.Empty;
        }

        var results = new Dictionary<EntityUid, float>();
        var highestScore = 0f;

        foreach (var ent in ents)
        {
            if (results.Count > weh.Limit)
                break;

            var score = 1f;

            foreach (var con in weh.Considerations)
            {
                var conScore = GetScore(blackboard, ent, con);
                var curve = con.Curve;
                var curveScore = GetScore(curve, conScore);

                var adjusted = GetAdjustedScore(curveScore, weh.Considerations.Count);
                score *= adjusted;

                // If the score is too low OR we only care about best entity then early out.
                // Due to the adjusted score only being able to decrease it can never exceed the highest from here.
                if (score <= 0f || bestOnly && score <= highestScore)
                {
                    break;
                }
            }

            if (score <= 0f)
                continue;

            highestScore = MathF.Max(score, highestScore);
            results.Add(ent, score);
        }

        var result = new UtilityResult(results);
        blackboard.Remove<EntityUid>(NPCBlackboard.UtilityTarget);
        _entPool.Return(ents);
        return result;
    }

    private float GetScore(IUtilityCurve curve, float conScore)
    {
        switch (curve)
        {
            case BoolCurve:
                return conScore > 0f ? 1f : 0f;
            case InverseBoolCurve:
                return conScore.Equals(0f) ? 1f : 0f;
            case PresetCurve presetCurve:
                return GetScore(ProtoMan.Index<UtilityCurvePresetPrototype>(presetCurve.Preset).Curve, conScore);
            case QuadraticCurve quadraticCurve:
                return Math.Clamp(quadraticCurve.Slope * MathF.Pow(conScore - quadraticCurve.XOffset, quadraticCurve.Exponent) + quadraticCurve.YOffset, 0f, 1f);
            default:
                throw new NotImplementedException();
        }
    }

    private float GetScore(NPCBlackboard blackboard, EntityUid targetUid, UtilityConsideration consideration)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        switch (consideration)
        {
            case FoodValueCon foodValueConsideration:
            {
                // do we have a mouth available? Is the food item opened?
                if (!_ingestion.CanConsume(owner, targetUid))
                    return 0f;

                var avoidBadFood = !HasComp<IgnoreBadFoodComponent>(owner);

                // only eat when hungry or if it will eat anything
                if (TryComp<SatiationComponent>(owner, out var satiation) &&
                    _satiation.IsValueInRange((owner, satiation), SatiationSystem.Hunger, above: foodValueConsideration.HungerThreshold) &&
                    avoidBadFood)
                    return 0f;

                // no mouse don't eat the uranium-235
                if (avoidBadFood && HasComp<BadFoodComponent>(targetUid))
                    return 0f;

                var nutrition = _ingestion.TotalNutrition(targetUid, owner);
                if (nutrition == 0.0f)
                    return 0f;

                return 1f;
            }
            case DrinkValueCon drinkValueConsideration:
            {
                // can't drink closed drinks and can't drink with a mask on...
                if (!_ingestion.CanConsume(owner, targetUid))
                    return 0f;

                // only drink when thirsty
                if (TryComp<SatiationComponent>(owner, out var satiation) &&
                    _satiation.IsValueInRange((owner, satiation), SatiationSystem.Thirst, above: drinkValueConsideration.ThirstThreshold))
                    return 0f;

                // no janicow don't drink the blood puddle
                if (HasComp<BadDrinkComponent>(targetUid))
                    return 0f;

                // needs to have something that will satiate thirst, mice wont try to drink 100% pure mutagen.
                // We don't check if the solution is metabolizable cause all drinks should be currently.
                // If that changes then simply use the other overflow.
                var hydration = _ingestion.TotalHydration(targetUid);
                if (hydration <= 1.0f)
                    return 0f;

                return 1f;
            }
            case OrderedTargetCon:
            {
                if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.CurrentOrderedTarget, out var orderedTarget, EntityManager))
                    return 0f;

                if (targetUid != orderedTarget)
                    return 0f;

                return 1f;
            }
            case TargetAccessibleCon:
            {
                if (_container.TryGetContainingContainer(targetUid, out var container))
                {
                    if (container.Owner == owner)
                        return 0f;

                    if (TryComp<EntityStorageComponent>(container.Owner, out var storageComponent))
                    {
                        if (storageComponent is { Open: false } && _weldable.IsWelded(container.Owner))
                        {
                            return 0.0f;
                        }
                    }
                    else
                    {
                        // If we're in a container (e.g. held or whatever) then we probably can't get it. Only exception
                        // Is a locker / crate
                        // TODO: Some mobs can break it so consider that.
                        return 0.0f;
                    }
                }

                // TODO: Pathfind there, though probably do it in a separate con.
                return 1f;
            }
            case TargetAmmoMatchesCon:
            {
                return NPCReloadHelper.TryGetReloadTarget(owner, targetUid, EntityManager, _hands, _slots, _gun, out _, out _)
                    ? 1f
                    : 0f;
            }
            case TargetDistanceCon:
            {
                var radius = blackboard.GetValueOrDefault<float>(blackboard.GetVisionRadiusKey(EntityManager), EntityManager);

                if (!TryComp(targetUid, out TransformComponent? targetXform) ||
                    !TryComp(owner, out TransformComponent? xform))
                {
                    return 0f;
                }

                if (!targetXform.Coordinates.TryDistance(EntityManager, _transform, xform.Coordinates,
                        out var distance))
                {
                    return 0f;
                }

                return Math.Clamp(distance / radius, 0f, 1f);
            }
            case TargetIsVisibleCon:
            {
                if (!TryComp(targetUid, out StealthComponent? stealth))
                    return 1f; // If there is no StealthComponent, we see it.

                // Checking the visibility level
                var visibility = _stealth.GetVisibility(targetUid, stealth);
                return visibility >= 0.5f ? 1f : 0f; // Visibility threshold 0.5
            }
            case TargetAmmoCon:
            {
                // Loose ammunition (cartridges, shells, etc.).
                // CartridgeAmmoComponent derives from AmmoComponent but is its own component type,
                // so HasComp<AmmoComponent> won't match cartridges.
                if (TryComp<CartridgeAmmoComponent>(targetUid, out var cartridge))
                {
                    return cartridge.Spent ? 0f : 1f;
                }

                if (HasComp<AmmoComponent>(targetUid))
                {
                    return 1f;
                }

                // Power cells store their charge on a battery component.
                if (!HasComp<GunComponent>(targetUid) && HasComp<BatteryComponent>(targetUid))
                {
                    var chargeEv = new GetChargeEvent();
                    RaiseLocalEvent(targetUid, ref chargeEv);

                    if (chargeEv.MaxCharge <= 0f)
                        return 0f;

                    return Math.Clamp(chargeEv.CurrentCharge / chargeEv.MaxCharge, 0f, 1f);
                }

                // Guns and ammo providers (e.g. magazines) report their remaining ammo via GetAmmoCountEvent.
                if (!HasComp<GunComponent>(targetUid) &&
                    !HasComp<MagazineAmmoProviderComponent>(targetUid) &&
                    !HasComp<BallisticAmmoProviderComponent>(targetUid) &&
                    !HasComp<BatteryAmmoProviderComponent>(targetUid))
                {
                    return 0f;
                }

                var ev = new GetAmmoCountEvent();
                RaiseLocalEvent(targetUid, ref ev);

                if (ev.Count == 0)
                    return 0f;

                // Wat
                if (ev.Capacity == 0)
                    return 1f;

                return Math.Clamp((float)ev.Count / ev.Capacity, 0f, 1f);
            }
            case TargetHealthCon con:
            {
                if (!TryComp(targetUid, out DamageableComponent? damage) || !TryComp(targetUid, out MobThresholdsComponent? threshold))
                    return 0f;

                var totalDamage = _damageable.GetTotalDamage((targetUid, damage));
                if (con.TargetState != MobState.Invalid && _thresholdSystem.TryGetPercentageForState(targetUid, con.TargetState, totalDamage, out var percentage, threshold))
                    return Math.Clamp((float)(1 - percentage), 0f, 1f);
                if (_thresholdSystem.TryGetIncapPercentage(targetUid, totalDamage, out var incapPercentage, threshold))
                    return Math.Clamp((float)(1 - incapPercentage), 0f, 1f);
                return 0f;
            }
            case TargetInLOSCon:
            {
                var radius = blackboard.GetValueOrDefault<float>(blackboard.GetVisionRadiusKey(EntityManager), EntityManager);

                return _examine.InRangeUnOccluded(owner, targetUid, radius + 0.5f, null) ? 1f : 0f;
            }
            case TargetInLOSOrCurrentCon:
            {
                var radius = blackboard.GetValueOrDefault<float>(blackboard.GetVisionRadiusKey(EntityManager), EntityManager);
                const float bufferRange = 0.5f;

                if (blackboard.TryGetValue<EntityUid>("Target", out var currentTarget, EntityManager) &&
                    currentTarget == targetUid &&
                    TryComp(owner, out TransformComponent? xform) &&
                    TryComp(targetUid, out TransformComponent? targetXform) &&
                    xform.Coordinates.TryDistance(EntityManager, _transform, targetXform.Coordinates, out var distance) &&
                    distance <= radius + bufferRange)
                {
                    return 1f;
                }

                return _examine.InRangeUnOccluded(owner, targetUid, radius + bufferRange, null) ? 1f : 0f;
            }
            case TargetIsAliveCon:
            {
                return _mobState.IsAlive(targetUid) ? 1f : 0f;
            }
            case TargetIsCritCon:
            {
                return _mobState.IsCritical(targetUid) ? 1f : 0f;
            }
            case TargetIsCritOrDeadCon:
            {
                return _mobState.IsCritical(targetUid) || _mobState.IsDead(targetUid) ? 1f : 0f;
            }
            case TargetIsDeadCon:
            {
                return _mobState.IsDead(targetUid) ? 1f : 0f;
            }
            case TargetMeleeCon:
            {
                if (TryComp<MeleeWeaponComponent>(targetUid, out var melee))
                {
                    return melee.Damage.GetTotal().Float() * melee.AttackRate / 100f;
                }

                return 0f;
            }
            case TargetOnFireCon:
                {
                    if (TryComp(targetUid, out FlammableComponent? fire) && fire.OnFire)
                        return 1f;

                    // Persistence: Firebots can target reagent fires
                    if (TryComp(targetUid, out TagComponent? tags) && tags.Tags.AsReadOnly().Contains(ProtoMan.Index<TagPrototype>(ReagentFireProtoId)))
                        return 1f;

                    return 0f;
                }
            case TargetIsStunnedCon:
            {
                return HasComp<StunnedComponent>(targetUid) ? 1f : 0f;
            }
            case TurretTargetingCon:
            {
                if (!TryComp<TurretTargetSettingsComponent>(owner, out var turretTargetSettings) ||
                    _turretTargetSettings.EntityIsTargetForTurret((owner, turretTargetSettings), targetUid))
                    return 1f;

                return 0f;
            }
            case TargetLowTempCon con:
            {
                if (!TryComp<TemperatureComponent>(targetUid, out var temperature))
                    return 0f;

                return temperature.Temperature <= con.MinTemp ? 1f : 0f;
            }
            default:
                throw new NotImplementedException();
        }
    }

    private float GetAdjustedScore(float score, int considerations)
    {
        /*
        * Now using the geometric mean
        * for n scores you take the n-th root of the scores multiplied
        * e.g. a, b, c scores you take Math.Pow(a * b * c, 1/3)
        * To get the ACTUAL geometric mean at any one stage you'd need to divide by the running consideration count
        * however, the downside to this is it will fluctuate up and down over time.
        * For our purposes if we go below the minimum threshold we want to cut it off, thus we take a
        * "running geometric mean" which can only ever go down (and by the final value will equal the actual geometric mean).
        */

        var adjusted = MathF.Pow(score, 1 / (float)considerations);
        return Math.Clamp(adjusted, 0f, 1f);
    }

    private void Add(NPCBlackboard blackboard, HashSet<EntityUid> entities, UtilityQuery query)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var vision = blackboard.GetValueOrDefault<float>(blackboard.GetVisionRadiusKey(EntityManager), EntityManager);

        switch (query)
        {
            case ComponentQuery compQuery:
            {
                if (compQuery.Components.Count == 0)
                    return;

                var mapPos = _transform.GetMapCoordinates(owner, xform: Transform(owner));
                _compTypes.Clear();
                var i = -1;
                EntityPrototype.ComponentRegistryEntry compZero = default!;

                foreach (var compType in compQuery.Components.Values)
                {
                    i++;

                    if (i == 0)
                    {
                        compZero = compType;
                        continue;
                    }

                    _compTypes.Add(compType);
                }

                _entitySet.Clear();
                _lookup.GetEntitiesInRange(compZero.Component.GetType(), mapPos, vision, _entitySet);

                foreach (var comp in _entitySet)
                {
                    var ent = comp.Owner;

                    if (ent == owner)
                        continue;

                    var othersFound = true;

                    foreach (var compOther in _compTypes)
                    {
                        if (!HasComp(ent, compOther.Component.GetType()))
                        {
                            othersFound = false;
                            break;
                        }
                    }

                    if (!othersFound)
                        continue;

                    entities.Add(ent);
                }

                break;
            }
            case InventoryQuery:
            {
                if (!_inventory.TryGetContainerSlotEnumerator(owner, out var enumerator))
                    break;

                while (enumerator.MoveNext(out var slot))
                {
                    foreach (var child in slot.ContainedEntities)
                    {
                        RecursiveAdd(child, entities);
                    }
                }

                break;
            }
            case NearbyHostilesQuery:
                {
                    foreach (var ent in _npcFaction.GetNearbyHostiles(owner, vision))
                    {
                        entities.Add(ent);
                    }
                    break;
                }
            case NearbyCritFriendliesQuery:
                {
                    var mapPos = _transform.GetMapCoordinates(owner, xform: Transform(owner));
                    var canReviveDead = NPCRescueHelper.CanReviveDead(owner, EntityManager);

                    foreach (var ent in _lookup.GetEntitiesInRange<NpcFactionMemberComponent>(mapPos, vision))
                    {
                        if (ent.Owner == owner)
                            continue;

                        if (!HasComp<HumanoidProfileComponent>(ent.Owner))
                            continue;

                        var isCritical = _mobState.IsCritical(ent.Owner);
                        var isDead = _mobState.IsDead(ent.Owner);

                        // Dead friendlies are only worth dragging off if we can actually revive them.
                        if (!isCritical && !(isDead && canReviveDead))
                            continue;

                        if (isDead && (_rotting.IsRotten(ent.Owner) || HasComp<UnrevivableComponent>(ent.Owner)))
                            continue;

                        if (!_npcFaction.IsEntityFriendly(owner, ent.Owner))
                            continue;

                        var puller = _pulling.GetPuller(ent.Owner);
                        if (puller != null && puller != owner)
                            continue;

                        entities.Add(ent.Owner);
                    }

                    break;
                }
            case ComponentQueryAny compQueryAny: // Persistence: Firebots can target reagent fires
                {
                    if (compQueryAny.Components.Count == 0)
                        return;

                    var mapPos = _transform.GetMapCoordinates(owner, xform: _xformQuery.GetComponent(owner));
                    _compTypes.Clear();
                    _entitySet.Clear();
                    foreach (var comp in compQueryAny.Components.Values)
                    {
                        _lookup.GetEntitiesInRange(comp.Component.GetType(), mapPos, vision, _entitySet);
                    }

                    foreach (var ent in _entitySet)
                        entities.Add(ent);

                    break;
                }
            default:
                throw new NotImplementedException();
        }
    }

    private void RecursiveAdd(EntityUid uid, HashSet<EntityUid> entities)
    {
        // TODO: Probably need a recursive struct enumerator on engine.
        var xform = Transform(uid);
        var enumerator = xform.ChildEnumerator;
        entities.Add(uid);

        while (enumerator.MoveNext(out var child))
        {
            RecursiveAdd(child, entities);
        }
    }

    private void Filter(NPCBlackboard blackboard, HashSet<EntityUid> entities, UtilityQueryFilter filter)
    {
        switch (filter)
        {
            case ComponentFilter compFilter:
            {
                _entityList.Clear();

                foreach (var ent in entities)
                {
                    foreach (var comp in compFilter.Components)
                    {
                        var hasComp = HasComp(ent, comp.Value.Component.GetType());
                        if (!compFilter.RetainWithComp == hasComp)
                        {
                            _entityList.Add(ent);
                            break;
                        }
                    }
                }

                foreach (var ent in _entityList)
                {
                    entities.Remove(ent);
                }

                break;
            }
            case RemoveAnchoredFilter:
            {
                _entityList.Clear();

                foreach (var ent in entities)
                {
                    if (!TryComp(ent, out TransformComponent? xform))
                        continue;

                    if (xform.Anchored)
                        _entityList.Add(ent);
                }

                foreach (var ent in _entityList)
                {
                    entities.Remove(ent);
                }

                break;
            }
            case PuddleFilter:
            {
                _entityList.Clear();

                foreach (var ent in entities)
                {
                    if (!_puddleQuery.TryGetComponent(ent, out var puddleComp) ||
                        !_solutions.TryGetSolution(ent, puddleComp.SolutionName, out _, out var sol) ||
                        _puddle.CanFullyEvaporate(sol))
                    {
                        _entityList.Add(ent);
                    }
                }

                foreach (var ent in _entityList)
                {
                    entities.Remove(ent);
                }

                break;
            }
            default:
                throw new NotImplementedException();
        }
    }
}

public readonly record struct UtilityResult(Dictionary<EntityUid, float> Entities)
{
    public static readonly UtilityResult Empty = new(new Dictionary<EntityUid, float>());

    public readonly Dictionary<EntityUid, float> Entities = Entities;

    /// <summary>
    /// Returns the entity with the highest score.
    /// </summary>
    public EntityUid GetHighest()
    {
        if (Entities.Count == 0)
            return EntityUid.Invalid;

        return Entities.MaxBy(x => x.Value).Key;
    }

    /// <summary>
    /// Returns the entity with the lowest score. This does not consider entities with a 0 (invalid) score.
    /// </summary>
    public EntityUid GetLowest()
    {
        if (Entities.Count == 0)
            return EntityUid.Invalid;

        return Entities.MinBy(x => x.Value).Key;
    }

    /// <summary>
    /// Returns a GetEnumerable sorted in descending score.
    /// </summary>
    public IEnumerable<KeyValuePair<EntityUid, float>> GetEnumerable()
    {
        return Entities.OrderByDescending(x => x.Value);
    }
}
