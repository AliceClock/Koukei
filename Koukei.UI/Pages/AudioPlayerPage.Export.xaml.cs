using System;
using System.Threading.Tasks;
using Koukei.Audio;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;

namespace Koukei.UI.Pages;

public sealed partial class AudioPlayerPage
{
    private void CopyLyricLine(string text)
    {
        try
        {
            var data = new DataPackage();
            data.SetText(text);
            Clipboard.SetContent(data);
            Clipboard.Flush();
            LyricFeedback("LyricCopied");
        }
        catch (Exception) { LyricFeedback("LyricCopyFailed", true); }
    }

    private async Task ExportLyricsAsync(LyricExportFormat format)
    {
        if (_model.Path is not { } audioPath || _model.Lyrics.Lines.Count == 0 ||
            format != LyricExportFormat.Text && !_model.Lyrics.IsSynchronized) return;

        // Keep the document, calibration and protected paths together even if
        // continuous playback advances to another track while the dialog is open.
        var generation = _model.Generation;
        var export = new LyricExport(_model.Lyrics, format, audioPath, _model.Cue, _model.SidecarPath,
            _session.CurrentItem?.PreferredAttachmentPath, _model.Preferences.OffsetMilliseconds, _model.Preferences.Rate);
        try
        {
            var type = T(format == LyricExportFormat.Text ? "LyricFileText" : "LyricFileLrc");
            var name = format == LyricExportFormat.Calibrated ? T("LyricFileCalibrated") : type;
            var picker = new FileSavePicker(XamlRoot.ContentIslandEnvironment.AppWindowId)
            {
                SuggestedFileName = export.SuggestedName(name),
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ShowOverwritePrompt = true
            };
            picker.FileTypeChoices.Add(type, new[] { export.Extension });
            picker.DefaultFileExtension = export.Extension;
            if (await picker.PickSaveFileAsync() is not { } file) return;
            var destination = file.Path;
            var saved = await Task.Run(() => export.Save(destination));
            if (_loaded && generation == _model.Generation)
                LyricFeedback(saved ? "LyricExported" : "LyricExportProtected", !saved);
        }
        catch (Exception)
        {
            if (_loaded && generation == _model.Generation) LyricFeedback("LyricExportFailed", true);
        }
    }
}
