using System;

namespace MeowChan;

public partial class Config
{
    internal const int InspectorTileCountDefault = 48, InspectorTileCountMinimum = 6, InspectorTileCountMaximum = 240;
    internal const int InspectorTileSizeDefault = 72, InspectorTileSizeMinimum = 56, InspectorTileSizeMaximum = 120;
    private int _inspectorTileCount = InspectorTileCountDefault;
    private int _inspectorTileSize = InspectorTileSizeDefault;

    public int InspectorTileCount
    {
        get => _inspectorTileCount;
        set => _inspectorTileCount = Math.Clamp(value, InspectorTileCountMinimum, InspectorTileCountMaximum);
    }

    public int InspectorTileSize
    {
        get => _inspectorTileSize;
        set => _inspectorTileSize = Math.Clamp(value, InspectorTileSizeMinimum, InspectorTileSizeMaximum);
    }
}
