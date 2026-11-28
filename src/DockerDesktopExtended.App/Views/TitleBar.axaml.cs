using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace DockerDesktopExtended.App.Views;

/// <summary>
/// The app's own title bar, used in place of the native one. The host window sets
/// <c>WindowDecorations="BorderOnly"</c> (native resize border, no system title bar) and
/// <c>ExtendClientAreaToDecorationsHint="True"</c>, then puts this control at the top.
/// Dragging uses <see cref="Window.BeginMoveDrag"/>, which hands off to the OS's own
/// window move, so Windows Snap still works.
/// </summary>
public partial class TitleBar : UserControl
{
    public static readonly StyledProperty<object?> ExtraContentProperty =
        AvaloniaProperty.Register<TitleBar, object?>(nameof(ExtraContent));

    private Window? _window;

    public TitleBar()
    {
        InitializeComponent();
        MinimizeButton.Click += (_, _) => { if (_window is not null) _window.WindowState = WindowState.Minimized; };
        MaximizeButton.Click += (_, _) => ToggleMaximize();
        CloseButton.Click += (_, _) => _window?.Close();
        DragArea.PointerPressed += OnDragAreaPressed;
    }

    /// <summary>Content shown after the title, e.g. the current context.</summary>
    public object? ExtraContent
    {
        get => GetValue(ExtraContentProperty);
        set => SetValue(ExtraContentProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ExtraContentProperty) Extra.Content = change.NewValue;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is null) return;

        TitleText.Text = _window.Title;
        _window.PropertyChanged += OnWindowPropertyChanged;
        // Dialogs that can't resize get no minimize / maximize.
        MaximizeButton.IsVisible = _window.CanResize;
        MinimizeButton.IsVisible = _window.CanResize;
        UpdateMaximizeIcon();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is not null) _window.PropertyChanged -= OnWindowPropertyChanged;
        _window = null;
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.TitleProperty) TitleText.Text = _window?.Title;
        else if (e.Property == Window.WindowStateProperty) UpdateMaximizeIcon();
        else if (e.Property == Window.CanResizeProperty && _window is not null)
            MaximizeButton.IsVisible = MinimizeButton.IsVisible = _window.CanResize;
    }

    private void OnDragAreaPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_window is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        // Presses on controls (caption buttons, the context picker, the cog menu) are theirs,
        // not a drag: BeginMoveDrag captures the pointer, so they'd never see the release
        // that opens them, and a double-click would maximize instead.
        if (e.Handled || (e.Source is Visual v && (IsInside(v, MinimizeButton, MaximizeButton, CloseButton) || IsOnControl(v)))) return;

        if (e.ClickCount == 2 && _window.CanResize)
        {
            ToggleMaximize();
            e.Handled = true;
            return;
        }
        _window.BeginMoveDrag(e);
        e.Handled = true;
    }

    private void ToggleMaximize()
    {
        if (_window is null || !_window.CanResize) return;
        _window.WindowState = _window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void UpdateMaximizeIcon()
    {
        var maximized = _window?.WindowState == WindowState.Maximized;
        MaximizeIcon.Data = (Geometry?)Application.Current?.FindResource(maximized ? "CaptionRestore" : "CaptionMaximize");
        ToolTip.SetTip(MaximizeButton, maximized ? "Restore" : "Maximize");
    }

    /// <summary>True when the press is on something interactive between the source and the drag area.</summary>
    private bool IsOnControl(Visual v)
    {
        for (var cur = v; cur is not null && cur != DragArea; cur = cur.GetVisualParent())
            if (cur is Avalonia.Controls.Primitives.TemplatedControl { Focusable: true } or Button or ComboBox or TextBox)
                return true;
        return false;
    }

    private static bool IsInside(Visual v, params Visual[] parents)
    {
        for (var cur = v; cur is not null; cur = cur.GetVisualParent())
            if (parents.Contains(cur)) return true;
        return false;
    }
}
