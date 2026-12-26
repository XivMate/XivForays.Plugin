#if XIVFORAYS_DEV || XIVFORAYS_ROUTE
using XivMate.DataGathering.Forays.Dalamud.Core;

namespace XivMate.DataGathering.Forays.Dalamud.Services;

/// <summary>Which weaknesses this plugin knows (Core/WeaknessBook.cs): the signs ask it, the scan fills it.</summary>
internal sealed partial class CollectorOverlayService
{
    private WeaknessBook weaknessBook = null!;

    private void UseWeaknessSettings(Configuration.Configuration configuration)
    {
        weaknessBook = new WeaknessBook(WeaknessBook.ShippedLines(), configuration.WeaknessSeenByEnemy, configuration.Save,
            configuration.WeaknessNameOfEnemy, configuration.WeaknessSeen);
        enemies.Weaknesses = weaknessBook;
        board.Rules.WeaknessOf = weaknessBook.Known;
        board.Rules.WeaknessElsewhere = weaknessBook.Elsewhere;
    }
}
#endif
