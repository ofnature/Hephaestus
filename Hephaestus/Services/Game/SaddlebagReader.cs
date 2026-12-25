using System;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Hephaestus.Services.Game;

/// <summary>
/// What the chocobo saddlebag holds - for a fleet request's answer ("Saar has 300 in the saddlebag"), nothing
/// else. The game loads the saddlebag only when its window is opened, so a container not loaded this session is
/// UNKNOWN and counts as nothing. Nothing here opens the saddlebag or moves anything out of it.
/// </summary>
public sealed unsafe class SaddlebagReader
{
    private static readonly InventoryType[] Bags =
    {
        InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2,
    };

    /// <summary>How many of an item the loaded saddlebag pages hold, NQ and HQ together.</summary>
    public int Held(uint itemId)
    {
        try
        {
            var manager = InventoryManager.Instance();
            if (manager == null)
                return 0;

            var total = 0;
            foreach (var bag in Bags)
            {
                var container = manager->GetInventoryContainer(bag);
                if (container == null || !container->IsLoaded)
                    continue;

                for (var slot = 0; slot < container->Size; slot++)
                {
                    var item = container->GetInventorySlot(slot);
                    if (item != null && item->ItemId == itemId)
                        total += (int)item->Quantity;
                }
            }

            return total;
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
