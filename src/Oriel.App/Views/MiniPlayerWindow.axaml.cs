// SPDX-License-Identifier: GPL-3.0-or-later
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Oriel.App.Views;

/// <summary>
/// The mini player: a small always-on-top window with the track, cover and media buttons. It shares the phone bar's
/// <see cref="ViewModels.DeviceViewModel"/>. Drag anywhere to move it; it opens where it was last left.
/// </summary>
public partial class MiniPlayerWindow : Window
{
    public MiniPlayerWindow()
    {
        InitializeComponent();
        Root.PointerEntered += (_, _) => CloseButton.IsVisible = true;
        Root.PointerExited += (_, _) => CloseButton.IsVisible = false;
    }

    /// <summary>Opens at <paramref name="x"/>, <paramref name="y"/> when that is still on a screen, else bottom right of the main screen.</summary>
    public void PlaceAt(int? x, int? y)
    {
        var size = new PixelSize((int)Math.Ceiling(Width * DesktopScaling), (int)Math.Ceiling(Height * DesktopScaling));
        if (x is { } px && y is { } py && Screens.All.Any(s => s.WorkingArea.Contains(new PixelRect(new PixelPoint(px, py), size))))
        {
            Position = new PixelPoint(px, py);
            return;
        }
        if (Screens.Primary is { } screen)
        {
            var area = screen.WorkingArea;
            var margin = (int)(16 * screen.Scaling);
            Position = new PixelPoint(area.Right - size.Width - margin, area.Bottom - size.Height - margin);
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Buttons handle their own presses; anywhere else drags the window.
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }
}
