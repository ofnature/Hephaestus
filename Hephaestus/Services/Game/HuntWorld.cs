using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Hephaestus.Features.Materials;

namespace Hephaestus.Services.Game;

/// <summary>
/// What a <see cref="HuntTrip"/> reads and does: Orion's gates for the hunting, and for the way back to
/// town the reads and the teleport of <see cref="RetainerWorld"/> - the town a hunt returns to IS the
/// bell plaza a retainer trip goes to (a city aetheryte this character has attuned).
/// </summary>
public sealed class HuntWorld : IHuntWorld
{
    private readonly OrionHuntClient _orion;
    private readonly RetainerWorld _travel;
    private readonly ICondition _condition;
    private readonly IPluginLog _log;

    public HuntWorld(OrionHuntClient orion, RetainerWorld travel, ICondition condition, IPluginLog log)
    {
        _log = log;
        _orion = orion;
        _travel = travel;
        _condition = condition;
    }

    public string? StartHunt(uint itemId, int target) => _orion.Start(itemId, target);

    public bool Hunting => _orion.Running;

    public string HuntStatus => _orion.StatusText;

    public void StopHunt() => _orion.Stop();

    public int Held(uint itemId) => _travel.Held(itemId);

    public bool Dead => _condition[ConditionFlag.Unconscious];

    public uint Territory => _travel.Territory;

    public bool Ready => _travel.Ready;

    public bool Travelling => _travel.Travelling;

    public (uint AetheryteId, uint Territory)? Town
        => _travel.RouteToABell() is { } route ? (route.AetheryteId, route.Territory) : null;

    public bool Teleport(uint aetheryteId)
    {
        var taken = _travel.Teleport(aetheryteId);
        _log.Information("Hephaestus: hunt over - teleporting back to town, aetheryte {0}{1}", aetheryteId, taken ? "" : " (Lifestream did not take it)");
        return taken;
    }

    public void AbortTravel() => _travel.AbortTravel();
}
