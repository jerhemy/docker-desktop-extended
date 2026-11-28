namespace DockerDesktopExtended.App.ViewModels;

/// <summary>The "All contexts" entry at the top of the sidebar context dropdown.</summary>
public sealed class AllContextsChoice
{
    public static readonly AllContextsChoice Instance = new();
    private AllContextsChoice() { }

    public string Name => "All contexts";
    public string Detail => "Every engine, merged";
}
