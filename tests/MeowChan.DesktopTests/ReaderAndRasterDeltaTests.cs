namespace MeowChan.DesktopTests;

/// <summary>
/// P53-PERF-V12 regression tests for the reader (P-043), inspector (P-056), media raster (P-058) and archive list (P-084).
/// Each point keeps its cases in its own partial file. The class runs in the non-parallel localization collection
/// because the cases share the UI dispatcher (<c>BooruComponentDispatcher</c>) and localized texts.
/// </summary>
[Collection("Localization")]
public partial class ReaderAndRasterDeltaTests
{
}
