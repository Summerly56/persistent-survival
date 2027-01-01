using Content.Server.Atmos.EntitySystems;
using Content.Server.Body.Systems;
using Content.Server.NPC.Components;
using Content.Shared.Body.Components;
using Content.Shared.Internals;
using Content.Shared.Mobs.Systems;

namespace Content.Server.NPC.Systems;

// Auto-toggles internals for flagged NPCs based on whether the surrounding air can be breathed.
public sealed class NPCAutoInternalsSystem : EntitySystem
{
    [Dependency] private readonly AtmosphereSystem _atmos = default!;
    [Dependency] private readonly InternalsSystem _internals = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly RespiratorSystem _respirator = default!;

    private const float UpdateInterval = 0.5f;
    private float _accumulator;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        _accumulator += frameTime;
        if (_accumulator < UpdateInterval)
            return;
        _accumulator -= UpdateInterval;

        var query = EntityQueryEnumerator<NPCAutoInternalsComponent, InternalsComponent>();
        while (query.MoveNext(out var uid, out _, out var internals))
        {
            // Only living NPCs actually breathe.
            if (!_mobState.IsAlive(uid))
                continue;

            if (internals.BreathTools.Count == 0)
                continue;

            // Query the ambient air directly; while internals are working, the usual inhaler lookup
            // is intercepted and returns the tank gas instead of the surrounding atmosphere.
            var ambient = _atmos.GetContainingMixture(uid, excite: true);
            var canBreatheAmbient = ambient != null && _respirator.CanMetabolizeInhaledAir(uid, ambient);

            if (canBreatheAmbient)
            {
                if (_internals.AreInternalsWorking(uid, internals))
                    _internals.DisconnectTank((uid, internals), forced: true);

                continue;
            }

            if (_internals.AreInternalsWorking(uid, internals))
                continue;

            var tank = _internals.FindBestGasTank(uid);
            if (tank == null)
                continue;

            // Don't hook up a tank whose gas also can't be breathed.
            if (!_respirator.CanMetabolizeInhaledAir(uid, tank.Value.Comp.Air))
                continue;

            _internals.TrySetInternals(uid, ToggleMode.On, internals);
        }
    }
}
