namespace Hephaestus.Features.Crafting;

/// <summary>
/// Whether quality is worth making on an item at all (2026-12-05, the user's 193 Magitek Repair Materials: every one
/// spent a first step filling a 2,500 quality bar on an item that has no high quality - 7 s a craft where one
/// step would do, and "0% HQ of 210 crafts" in the window).
///
/// The rule is Artisan's, not its code (its standard solver is only offered when the recipe can be high quality or
/// asks for a quality): quality does something when the item CAN BE HQ, when the recipe DEMANDS a quality (quests,
/// deliveries), when it is a COLLECTABLE (its quality is its collectability), or while the job still GAINS
/// EXPERIENCE - quality raises the experience of a craft, so a levelling character keeps making it. That last
/// one is a cautious pick: whether an item with no high quality pays that bonus was not measured.
/// </summary>
public static class QualityWorth
{
    /// <summary>True = the item is made for its progress alone.</summary>
    public static bool Nothing(bool canHq, int requiredQuality, bool collectable, bool gainsExperience)
        => !canHq && requiredQuality <= 0 && !collectable && !gainsExperience;
}
