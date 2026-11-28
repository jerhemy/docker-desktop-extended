using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace DockerDesktopExtended.App.Views;

/// <summary>A small modal "enter a name" dialog. Returns null if cancelled.</summary>
public sealed class PromptWindow : Window
{
    private PromptWindow(string title, string message, string initial)
    {
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowDecorations = WindowDecorations.BorderOnly;
        ExtendClientAreaToDecorationsHint = true;

        var input = new TextBox { Text = initial };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("accent");
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Close(input.Text);
        cancel.Click += (_, _) => Close(null);

        var body = new StackPanel
        {
            Margin = new Thickness(24, 16, 24, 20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                input,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, ok } },
            },
        };
        var bar = new TitleBar();
        DockPanel.SetDock(bar, Dock.Top);
        Content = new DockPanel { Children = { bar, body } };

        Opened += (_, _) =>
        {
            input.Focus();
            // Select the name without its extension, like Explorer's rename.
            var dot = initial.LastIndexOf('.');
            input.SelectionStart = 0;
            input.SelectionEnd = dot > 0 ? dot : initial.Length;
        };
    }

    public static Task<string?> AskAsync(Window owner, string title, string message, string initial = "") =>
        new PromptWindow(title, message, initial).ShowDialog<string?>(owner);
}
