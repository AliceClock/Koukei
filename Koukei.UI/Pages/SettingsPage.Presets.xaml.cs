using System;
using System.IO;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Koukei.UI.Pages;

public sealed partial class SettingsPage
{
    private async void ExportPreset_Click(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var picker = new FileSavePicker { SuggestedFileName = "Koukei-playback" };
        picker.FileTypeChoices.Add("JSON", new[] { ".json" });
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(Shell!));
        if (await picker.PickSaveFileAsync() is not { } file) return;
        await Windows.Storage.FileIO.WriteBytesAsync(file, PlaybackPreset.Export(_store.Current));
    });

    private async void ImportPreset_Click(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".json");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(Shell!));
        if (await picker.PickSingleFileAsync() is not { } file) return;
        PlaybackPreset preset;
        try
        {
            await using var stream = File.OpenRead(file.Path);
            if (stream.Length > PlaybackPreset.MaximumBytes) throw new InvalidDataException();
            var data = new byte[stream.Length];
            await stream.ReadExactlyAsync(data);
            preset = PlaybackPreset.Read(data);
        }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        {
            throw new InvalidDataException(T("PresetInvalid"), error);
        }
        if (!IsLoaded) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = T("ImportPreset/Text"), Content = T("PresetConfirm"),
            CloseButtonText = T("PlayerSettings_Cancel"), PrimaryButtonText = T("ImportPreset/Text"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await ApplyOptionsAsync(preset.Apply);
    });
}
