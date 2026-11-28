using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace DockerDesktopExtended.App.Views;

/// <summary>A small modal yes/no dialog (Avalonia has no built-in message box).</summary>
public sealed class ConfirmWindow : Window
{
    private ConfirmWindow(string title, string message, string confirmText, bool destructive)
    {
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowDecorations = WindowDecorations.BorderOnly;
        ExtendClientAreaToDecorationsHint = true;

        var confirm = new Button { Content = confirmText, IsDefault = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (destructive)
        {
            confirm.Background = (IBrush?)Application.Current?.FindResource("OfflineBrush") ?? Brushes.IndianRed;
            confirm.Foreground = Brushes.White;
        }
        else
        {
            confirm.Classes.Add("accent");
        }
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        confirm.Click += (_, _) => Close(true);
        cancel.Click += (_, _) => Close(false);

        var body = new StackPanel
        {
            Margin = new Thickness(24, 16, 24, 20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancel, confirm },
                },
            },
        };
        var bar = new TitleBar();
        DockPanel.SetDock(bar, Dock.Top);
        Content = new DockPanel { Children = { bar, body } };
    }

    public static Task<bool> AskAsync(Window owner, string title, string message, string confirmText, bool destructive = false) =>
        new ConfirmWindow(title, message, confirmText, destructive).ShowDialog<bool>(owner);
}
