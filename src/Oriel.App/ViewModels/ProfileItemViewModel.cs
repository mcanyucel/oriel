// SPDX-License-Identifier: GPL-3.0-or-later
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oriel.Core.Config;

namespace Oriel.App.ViewModels;

public sealed partial class ProfileItemViewModel(MainViewModel main, AppProfile profile, EffectiveSettings settings) : ViewModelBase
{
    public AppProfile Profile => profile;
    public string Name => profile.DisplayName;
    public string Package => profile.Package;
    public string Initial => Name.Length > 0 ? char.ToUpperInvariant(Name[0]).ToString() : "?";

    public string Summary
    {
        get
        {
            var parts = new List<string> { settings.Display };
            parts.Add(settings.KeepActive ? "keeps phone awake" : "wake on demand");
            if (settings.Audio) parts.Add("audio on PC");
            if (settings.AlwaysOnTop) parts.Add("on top");
            if (settings.VideoCodec is { } codec) parts.Add(codec);
            if (settings.VideoBitRate is { } rate) parts.Add(rate + "bps");
            if (settings.MaxFps is { } fps) parts.Add($"max {fps} fps");
            return string.Join(" · ", parts);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchText))]
    public partial bool IsRunning { get; set; }

    public string LaunchText => IsRunning ? "Show" : "Open";

    [RelayCommand]
    private void Launch() => main.LaunchOrFocus(profile);

    [RelayCommand]
    private void Edit() => main.EditProfile(profile);
}
