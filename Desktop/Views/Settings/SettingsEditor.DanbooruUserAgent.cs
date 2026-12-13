using MeowChan.Desktop.Booru;

namespace MeowChan;

public partial class SettingsEditor
{
    private DanbooruUserAgentPanel? _danbooruUserAgentPanel;
    internal DanbooruUserAgentPreference? DanbooruUserAgent { get; set; }

    private void ShowDanbooruUserAgentSettings()
    {
        if (_danbooruUserAgentPanel is null && DanbooruUserAgent is { } preference)
        {
            _danbooruUserAgentPanel = new(preference);
            DanbooruUserAgentHost.Content = _danbooruUserAgentPanel;
            SettingsDanbooruAgentTopic.IsVisible = true;
            InvalidateSearchIndex();
        }
    }
}
