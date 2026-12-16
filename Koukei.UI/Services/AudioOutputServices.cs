using Koukei.Audio;

namespace Koukei.UI.Services;

// The settings page and music flyout edit the same output and persist the same preferences.
internal sealed record AudioOutputServices(IAudioOutputService Output, IPlaybackService Playback, AudioOutputPreferenceStore Preferences);
