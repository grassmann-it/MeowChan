using System;

namespace MeowChan;

public partial class Config
{
    internal const int ContactSheetMaxTilesDefault = 100;
    internal const int ContactSheetMaxTilesMinimum = 1;
    internal const int ContactSheetMaxTilesMaximum = 500;

    public int ContactSheetMaxTiles { get; set; } = ContactSheetMaxTilesDefault;

    internal void NormalizeMediaContactSheetLimits() =>
        ContactSheetMaxTiles = Math.Clamp(ContactSheetMaxTiles, ContactSheetMaxTilesMinimum, ContactSheetMaxTilesMaximum);

    internal void ValidateMediaContactSheetLimits()
    {
        if (ContactSheetMaxTiles is < ContactSheetMaxTilesMinimum or > ContactSheetMaxTilesMaximum)
            throw new ArgumentOutOfRangeException(nameof(ContactSheetMaxTiles),
                $"ContactSheetMaxTiles must be between {ContactSheetMaxTilesMinimum} and {ContactSheetMaxTilesMaximum}.");
    }
}
