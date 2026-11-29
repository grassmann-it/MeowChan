using System;

namespace MeowChan;

public partial class Config
{
    internal const int InspectorTileCountDefault = 48, InspectorTileCountMinimum = 6, InspectorTileCountMaximum = 240;
    internal const int InspectorTileSizeDefault = 72, InspectorTileSizeMinimum = 56, InspectorTileSizeMaximum = 120;
    internal const int InspectorPostLimitDefault = 24, InspectorPostLimitMinimum = 5, InspectorPostLimitMaximum = 100;
    private int _inspectorPostLimit = InspectorPostLimitDefault;
    private int _inspectorTileCount = InspectorTileCountDefault;
    private int _inspectorTileSize = InspectorTileSizeDefault;

    public int InspectorPostLimit
    {
        get => _inspectorPostLimit;
        set => _inspectorPostLimit = Math.Clamp(value, InspectorPostLimitMinimum, InspectorPostLimitMaximum);
    }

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
