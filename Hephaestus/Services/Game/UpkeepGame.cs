using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Hephaestus.Features.Crafting;
using Item = Lumina.Excel.Sheets.Item;

namespace Hephaestus.Services.Game;

/// <summary>
/// Thin fail-open adapter for the food and medicine a recipe asks for: whether ITS buff is on the character, how
/// many are in the bags, and using one. The decision is <see cref="CraftRun"/>'s (its upkeep step).
///
/// The calls are field-proven elsewhere, none is new here:
/// the buff is status 48 (Well Fed) / 49 (Medicated) and its Param names the ItemFood row, + 10,000 for a
/// high-quality item (Artisan, Autocraft/ConsumableChecker.cs IsFooded / IsPotted) - so a meal eaten for something
/// else is not taken for the recipe's; an item is used as the hotbar uses it, an item action on ourselves
/// (Daedalus's CrucibleFood.Eat, which Korha's Crucible runs eat with).
/// NOT SEEN IN GAME from here when written (2026-11-30). Every use is logged with what the buff read before it:
/// "Hephaestus upkeep: ..." in dalamud.log is where to look if a buff is ever not recognised.
/// </summary>
public sealed unsafe class UpkeepGame
{
    private const uint WellFed = 48;
    private const uint Medicated = 49;
    private const uint HqItemOffset = 1_000_000;
    private const int HqParamOffset = 10_000;

    private readonly IObjectTable _objects;
    private readonly ICondition _condition;
    private readonly IDataManager _data;
    private readonly IPluginLog _log;
    private readonly Dictionary<(uint ItemId, bool Hq), (string Name, int Param)> _known = new();

    public UpkeepGame(IObjectTable objects, ICondition condition, IDataManager data, IPluginLog log)
    {
        _objects = objects;
        _condition = condition;
        _data = data;
        _log = log;
    }

    /// <summary>What was last used, or why nothing has been.</summary>
    public string Status { get; private set; } = "Idle — no food or medicine used yet.";

    /// <summary>Kneeling at the craft: the game takes no item until the log is closed and the character has stood up.</summary>
    public bool InStance => _condition[ConditionFlag.Crafting] || _condition[ConditionFlag.PreparingToCraft];

    /// <param name="itemId">0 = the recipe asks for none: the answer is "not wanted".</param>
    public ConsumableState Read(uint itemId, bool hq, bool medicine)
    {
        if (itemId == 0)
            return default;

        try
        {
            var (name, param) = Known(itemId, hq);
            var (present, shown, left) = Buff(medicine);
            var inventory = InventoryManager.Instance();
            var held = inventory == null ? 0 : Math.Max(0, inventory->GetInventoryItemCount(itemId, hq));
            var active = present && param != 0 && shown == param;
            return new ConsumableState(true, name, active, active ? left : 0f, held);
        }
        catch
        {
            // Fail open to "not wanted": the craft goes on as it did before upkeep existed.
            return default;
        }
    }

    /// <returns>True when the game accepted the use. Whether it WORKED is the run's call: it watches the buff and the bags.</returns>
    public bool Use(uint itemId, bool hq, bool medicine)
    {
        try
        {
            var (name, param) = Known(itemId, hq);
            var (present, shown, left) = Buff(medicine);
            var actions = ActionManager.Instance();
            var accepted = actions != null && actions->UseAction(ActionType.Item, hq ? itemId + HqItemOffset : itemId, 0xE0000000, 0xFFFF);

            var before = present ? $"buff {shown} with {left:0} s left" : "no buff";
            Status = $"{DateTime.Now:HH:mm:ss} used {name} ({(accepted ? "accepted" : "refused")}); before it: {before}, wanted {param}";
            _log.Information("Hephaestus upkeep: {Line}", Status);
            return accepted;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Hephaestus: using a consumable threw");
            return false;
        }
    }

    /// <summary>The buff of that kind on the character: is there one, what its Param says, how long it has left.</summary>
    private (bool Present, int Param, float SecondsLeft) Buff(bool medicine)
    {
        var player = _objects.LocalPlayer;
        if (player == null)
            return (false, 0, 0f);

        var wanted = medicine ? Medicated : WellFed;
        foreach (var status in player.StatusList)
        {
            if (status.StatusId == wanted)
                return (true, status.Param, status.RemainingTime);
        }

        return (false, 0, 0f);
    }

    /// <summary>The item's name as shown, and the Param its buff carries; Param 0 = not a food or medicine at all.</summary>
    private (string Name, int Param) Known(uint itemId, bool hq)
    {
        if (_known.TryGetValue((itemId, hq), out var known))
            return known;

        var name = $"item {itemId}";
        var param = 0;
        if (_data.GetExcelSheet<Item>().GetRowOrDefault(itemId) is { } item)
        {
            name = item.Name.ExtractText();
            if (item.ItemAction.ValueNullable is { } action)
            {
                // ItemAction data: [0] = status, [1] = ItemFood row, [2] = duration.
                int row = hq ? action.DataHQ[1] : action.Data[1];
                param = row == 0 ? 0 : row + (hq ? HqParamOffset : 0);
            }
        }

        known = (hq ? $"{name} (HQ)" : name, param);
        _known[(itemId, hq)] = known;
        return known;
    }
}
