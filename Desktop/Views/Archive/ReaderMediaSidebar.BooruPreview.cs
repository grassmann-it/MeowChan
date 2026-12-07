using System;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;

namespace MeowChan.Desktop;

internal sealed partial class ReaderMediaSidebar
{
    private BooruPreviewPresentation? _booruPicturePresentation;

    private Func<bool>? _canRevealBooruPicture;

    internal void SetBooruPictureTreatment(BooruPreviewTreatment treatment, bool resetReveal = false, Func<bool>? canReveal = null)
    {
        _canRevealBooruPicture = canReveal;
        if (_booruPicturePresentation is null && treatment != BooruPreviewTreatment.Show)
        {
            int index = _frame.Children.IndexOf(_image);
            _frame.Children.RemoveAt(index);
            _booruPicturePresentation = new(_image, () => _canRevealBooruPicture?.Invoke() != false, shortcutContext: "reader");
            _frame.Children.Insert(index, _booruPicturePresentation);
        }
        _booruPicturePresentation?.SetTreatment(treatment, resetReveal);
    }
}
