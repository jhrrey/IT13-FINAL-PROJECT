using Microsoft.Maui.Controls.Shapes;

namespace VetCare.Views.Controls;

/// <summary>
/// A 20px checkbox drawn as a rounded box with a check icon (WinUI's CheckBox keeps a wide native frame).
/// Orange when checked. <see cref="IsLocked"/> makes it read-only: gray, with a small lock beside it.
/// </summary>
public sealed class CheckMark : ContentView
{
    private readonly Border _box;
    private readonly LucideIcon _check;
    private readonly LucideIcon _lock;
    private bool _isChecked;
    private bool _isLocked;

    public CheckMark(bool isChecked = false, bool isLocked = false, string description = null)
    {
        _check = new LucideIcon { Icon = "check", StrokeColor = Colors.White, WidthRequest = 14, HeightRequest = 14, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
        _box = new Border
        {
            WidthRequest = 20,
            HeightRequest = 20,
            StrokeThickness = 1.5,
            StrokeShape = new RoundRectangle { CornerRadius = 5 },
            VerticalOptions = LayoutOptions.Center,
            Content = _check
        };
        _lock = new LucideIcon { Icon = "lock", StrokeColor = ThemeResources.Color("Muted"), WidthRequest = 13, HeightRequest = 13, VerticalOptions = LayoutOptions.Center };
        Content = new HorizontalStackLayout { Spacing = 5, VerticalOptions = LayoutOptions.Center, Children = { _box, _lock } };

        var tap = new TapGestureRecognizer();
        tap.Tapped += (s, e) =>
        {
            if (_isLocked) return;
            IsChecked = !IsChecked;
            Changed?.Invoke(this, IsChecked);
        };
        GestureRecognizers.Add(tap);
        HandCursor.Apply(this);
        if (description != null) SemanticProperties.SetDescription(this, description);

        _isChecked = isChecked;
        _isLocked = isLocked;
        Paint();
    }

    public event EventHandler<bool> Changed;

    public bool IsChecked
    {
        get => _isChecked;
        set { _isChecked = value; Paint(); }
    }

    public bool IsLocked
    {
        get => _isLocked;
        set { _isLocked = value; Paint(); }
    }

    private void Paint()
    {
        string on = _isLocked ? "Muted" : "Orange";
        _box.BackgroundColor = _isChecked ? ThemeResources.Color(on) : ThemeResources.Color("Surface");
        _box.Stroke = ThemeResources.Color(_isChecked ? on : "BorderColor");
        _check.IsVisible = _isChecked;
        _lock.IsVisible = _isLocked;
    }
}
