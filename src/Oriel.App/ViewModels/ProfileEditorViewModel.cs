// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oriel.Core.Config;

namespace Oriel.App.ViewModels;

public sealed record Choice(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Edits one app profile. Settings equal to what the app would inherit from "defaults" are saved as unset,
/// so changing a default later still applies to them.
/// </summary>
public sealed partial class ProfileEditorViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly AppProfile _profile;
    private readonly EffectiveSettings _inherited;

    public ProfileEditorViewModel(MainViewModel main, AppProfile profile, bool isNew)
    {
        _main = main;
        _profile = profile;
        IsNew = isNew;
        _inherited = EffectiveSettings.Resolve(null, main.Config.Defaults);
        var s = EffectiveSettings.Resolve(profile, main.Config.Defaults);

        Name = profile.Name ?? "";
        Package = profile.Package;
        Display = profile.Display ?? "";
        Audio = s.Audio;
        KeepActive = s.KeepActive;
        TurnScreenOff = s.TurnScreenOff;
        ForceRestart = s.ForceRestart;
        AlwaysOnTop = s.AlwaysOnTop;
        NoSystemDecorations = s.NoSystemDecorations;
        ImePolicy = Pick(ImeChoices, profile.ImePolicy);
        VideoCodec = Pick(CodecChoices, profile.VideoCodec);
        VideoBitRate = profile.VideoBitRate ?? "";
        MaxFps = profile.MaxFps ?? "";
        ExtraArgs = string.Join(Environment.NewLine, profile.ExtraArgs ?? []);
    }

    public bool IsNew { get; }
    public string Title => IsNew ? "New app" : $"Edit {_profile.DisplayName}";
    public string IdText => $"Shortcut id: {_profile.Id}  (launch.ps1 {_profile.Id})";
    public string DisplayPlaceholder => _inherited.Display;

    private static readonly IReadOnlyList<Choice> ImeChoices =
    [
        new("", "Default"),
        new("local", "In the app window"),
        new("fallback", "On the phone's own screen"),
        new("hide", "Hidden (type on the PC)"),
    ];

    private static readonly IReadOnlyList<Choice> CodecChoices =
    [
        new("", "Default (H.264)"),
        new("h264", "H.264"),
        new("h265", "H.265"),
        new("av1", "AV1 (needs a recent phone)"),
    ];

    private static readonly IReadOnlyList<Choice> PresetChoices =
    [
        new("720x1000/240", "Phone"),
        new("450x900/150", "Narrow"),
        new("1000x1000/240", "Square"),
        new("1600x900/320", "Landscape"),
    ];

    public IReadOnlyList<Choice> ImePolicies => ImeChoices;
    public IReadOnlyList<Choice> VideoCodecs => CodecChoices;
    public IReadOnlyList<Choice> DisplayPresets => PresetChoices;

    [ObservableProperty] public partial string Name { get; set; }
    [ObservableProperty] public partial string Package { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LayoutHint))]
    public partial string Display { get; set; }

    [ObservableProperty] public partial bool Audio { get; set; }
    [ObservableProperty] public partial bool KeepActive { get; set; }
    [ObservableProperty] public partial bool TurnScreenOff { get; set; }
    [ObservableProperty] public partial bool ForceRestart { get; set; }
    [ObservableProperty] public partial bool AlwaysOnTop { get; set; }
    [ObservableProperty] public partial bool NoSystemDecorations { get; set; }
    [ObservableProperty] public partial Choice ImePolicy { get; set; }
    [ObservableProperty] public partial Choice VideoCodec { get; set; }
    [ObservableProperty] public partial string VideoBitRate { get; set; }
    [ObservableProperty] public partial string MaxFps { get; set; }
    [ObservableProperty] public partial string ExtraArgs { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool IsConfirmingDelete { get; set; }

    public string LayoutHint
    {
        get
        {
            var text = string.IsNullOrWhiteSpace(Display) ? _inherited.Display : Display;
            return DisplaySpec.TryParse(text) is { } spec
                ? $"Android sees {spec.DescribeLayout()}. Under 600 dp wide gives the phone layout."
                : "Width x height in pixels, then / DPI, e.g. 720x1000/240.";
        }
    }

    [RelayCommand]
    private void UsePreset(string value) => Display = value;

    [RelayCommand]
    private void Save()
    {
        var package = Package.Trim();
        var display = Display.Trim();
        var rate = VideoBitRate.Trim();
        var fps = MaxFps.Trim();

        Error = !AppPickerViewModel.PackageName().IsMatch(package) ? "Enter a package name, e.g. org.wikipedia."
            : display.Length > 0 && DisplaySpec.TryParse(display) is null ? "Display must look like 720x1000/240 (DPI optional)."
            : rate.Length > 0 && !BitRate().IsMatch(rate) ? "Bit rate must look like 8M, 16M or 16000000."
            : fps.Length > 0 && !Digits().IsMatch(fps) ? "Max FPS must be a number."
            : null;
        if (Error is not null) return;

        var p = _profile;
        p.Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim();
        p.Package = package;
        p.Display = display.Length > 0 ? display : null;
        p.Audio = Override(Audio, _inherited.Audio);
        p.KeepActive = Override(KeepActive, _inherited.KeepActive);
        p.TurnScreenOff = Override(TurnScreenOff, _inherited.TurnScreenOff);
        p.ForceRestart = Override(ForceRestart, _inherited.ForceRestart);
        p.AlwaysOnTop = Override(AlwaysOnTop, _inherited.AlwaysOnTop);
        p.NoSystemDecorations = Override(NoSystemDecorations, _inherited.NoSystemDecorations);
        p.ImePolicy = NullIfEmpty(ImePolicy.Value);
        p.VideoCodec = NullIfEmpty(VideoCodec.Value);
        p.VideoBitRate = NullIfEmpty(rate);
        p.MaxFps = NullIfEmpty(fps);
        var extra = ExtraArgs.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        p.ExtraArgs = extra.Count > 0 ? extra : null;

        if (!_main.SaveProfile(p, IsNew)) Error = "Could not save; see the message at the bottom of the window.";
    }

    [RelayCommand]
    private void Cancel() => _main.ClosePanel();

    [RelayCommand]
    private void Delete()
    {
        if (!IsConfirmingDelete)
        {
            IsConfirmingDelete = true;
            return;
        }
        _main.DeleteProfile(_profile);
    }

    private static bool? Override(bool value, bool inherited) => value == inherited ? null : value;

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static Choice Pick(IReadOnlyList<Choice> choices, string? value) =>
        choices.FirstOrDefault(c => string.Equals(c.Value, value?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? choices[0];

    [GeneratedRegex(@"^\d+(\.\d+)?[KkMm]?$")]
    private static partial Regex BitRate();

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex Digits();
}
