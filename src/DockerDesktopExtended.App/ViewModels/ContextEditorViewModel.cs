using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Contexts;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>The "Add context" / "Edit context" dialog.</summary>
public partial class ContextEditorViewModel : ObservableObject
{
    private static readonly EndpointKind[] Kinds = [EndpointKind.Ssh, EndpointKind.Tcp, EndpointKind.UnixSocket, EndpointKind.NamedPipe];

    private readonly DockerContextCli _cli;
    private readonly IReadOnlySet<string> _existingNames;
    private readonly DockerEndpoint? _original;

    /// <summary>For a new context.</summary>
    public ContextEditorViewModel(DockerContextCli cli, IReadOnlySet<string> existingNames)
    {
        _cli = cli;
        _existingNames = existingNames;
        IsNew = true;
        KindIndex = 0;
        Port = "";
        UseTls = true; // plain TCP is opt-in: an open docker socket is root on the host
    }

    /// <summary>For editing an existing context. The name can't change (Docker has no rename).</summary>
    public ContextEditorViewModel(DockerContextCli cli, DockerContextInfo context) : this(cli, new HashSet<string>())
    {
        IsNew = false;
        _original = context.Endpoint;
        Name = context.Name;
        Description = context.Description;

        var form = EndpointForm.From(context.Endpoint);
        KindIndex = Math.Max(0, Array.IndexOf(Kinds, form.Kind));
        User = form.User;
        Host = form.Host;
        Port = form.Port?.ToString() ?? "";
        SocketPath = form.SocketPath;
        PipeName = form.PipeName;

        HasExistingTls = context.Endpoint.HasTls;
        UseTls = HasExistingTls;
        SkipTlsVerify = context.Endpoint.SkipTlsVerify;
    }

    public bool IsNew { get; }
    public bool IsEdit => !IsNew;
    public string Title => IsNew ? "Add context" : $"Edit context “{Name}”";

    /// <summary>Set when the dialog should close; true if a context was saved.</summary>
    public event EventHandler<bool>? CloseRequested;

    // ---- Fields -------------------------------------------------------------

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Description { get; set; } = "";

    /// <summary>0 SSH, 1 TCP, 2 Unix socket, 3 Named pipe.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSsh), nameof(IsTcp), nameof(IsUnix), nameof(IsPipe), nameof(ShowHost), nameof(HostHint))]
    public partial int KindIndex { get; set; }

    public EndpointKind Kind => Kinds[Math.Clamp(KindIndex, 0, Kinds.Length - 1)];
    public bool IsSsh => Kind == EndpointKind.Ssh;
    public bool IsTcp => Kind == EndpointKind.Tcp;
    public bool IsUnix => Kind == EndpointKind.UnixSocket;
    public bool IsPipe => Kind == EndpointKind.NamedPipe;
    public bool ShowHost => IsSsh || IsTcp;

    public string HostHint => IsSsh
        ? "Uses your OpenSSH client, keys and ~/.ssh/config, like the docker CLI. Key or agent auth only (no password prompts). The host needs docker installed."
        : "The engine must be listening on TCP. Use TLS: an unprotected TCP socket gives root on the host to anyone who can reach it.";

    [ObservableProperty] public partial string User { get; set; } = "";
    [ObservableProperty] public partial string Host { get; set; } = "";
    [ObservableProperty] public partial string Port { get; set; } = "";
    [ObservableProperty] public partial string SocketPath { get; set; } = "/var/run/docker.sock";
    [ObservableProperty] public partial string PipeName { get; set; } = "docker_engine";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTlsFiles))]
    public partial bool UseTls { get; set; }

    [ObservableProperty] public partial string CaFile { get; set; } = "";
    [ObservableProperty] public partial string CertFile { get; set; } = "";
    [ObservableProperty] public partial string KeyFile { get; set; } = "";
    [ObservableProperty] public partial bool SkipTlsVerify { get; set; }

    /// <summary>Editing a context that already has certificates: leaving the file boxes empty keeps them.</summary>
    public bool HasExistingTls { get; }
    public bool ShowTlsFiles => IsTcp && UseTls;

    // ---- Status -------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => !string.IsNullOrEmpty(Error);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestResult))]
    public partial string? TestResult { get; set; }

    [ObservableProperty] public partial bool TestSucceeded { get; set; }

    public bool HasTestResult => !string.IsNullOrEmpty(TestResult);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(TestCommand))]
    public partial bool IsBusy { get; set; }

    private bool NotBusy => !IsBusy;

    // ---- Commands -----------------------------------------------------------

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task TestAsync()
    {
        TestResult = null;
        if (!TryBuild(out var spec, requireName: false)) return;

        IsBusy = true;
        TestResult = "Connecting…";
        TestSucceeded = false;
        string? tempTls = null;
        try
        {
            tempTls = StageTlsForTest(spec);
            using var client = new DockerEngineClient(new DockerEndpoint(spec.Host, spec.SkipTlsVerify, tempTls ?? ExistingTlsDirectory()));
            var health = await client.CheckHealthAsync();
            TestSucceeded = health.IsOnline;
            TestResult = health.IsOnline
                ? $"Connected: engine {health.Info!.ServerVersion} on {health.Info.OperatingSystem}, {health.Info.ContainersRunning} running, {health.Latency.TotalMilliseconds:0} ms."
                : $"Couldn't connect: {health.Error}";
        }
        catch (Exception ex)
        {
            TestResult = $"Couldn't connect: {DockerEngineClient.Describe(ex)}";
        }
        finally
        {
            if (tempTls is not null) try { Directory.Delete(tempTls, recursive: true); } catch { /* temp */ }
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task SaveAsync()
    {
        if (!TryBuild(out var spec, requireName: true)) return;

        IsBusy = true;
        try
        {
            if (IsNew) await _cli.CreateAsync(spec);
            else await _cli.UpdateAsync(spec);
            CloseRequested?.Invoke(this, true);
        }
        catch (Exception ex)
        {
            Error = ex.Message.Replace("Error: ", "").Trim();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, false);

    // ---- Building the spec ----------------------------------------------------

    // Docker's own rule for context names.
    private static readonly Regex NamePattern = new("^[a-zA-Z0-9][a-zA-Z0-9_.+-]*$");

    private bool TryBuild(out ContextSpec spec, bool requireName)
    {
        spec = null!;
        Error = null;

        var name = Name.Trim();
        if (requireName && IsNew)
        {
            if (name.Length == 0) { Error = "Enter a name."; return false; }
            if (!NamePattern.IsMatch(name)) { Error = "Names start with a letter or digit and use only letters, digits, _ . + -"; return false; }
            if (name == DockerContextInfo.DefaultName) { Error = "\"default\" is reserved for the DOCKER_HOST context."; return false; }
            if (_existingNames.Contains(name)) { Error = $"A context named \"{name}\" already exists."; return false; }
        }

        int? port = null;
        if (ShowHost && Port.Trim().Length > 0)
        {
            if (!int.TryParse(Port.Trim(), out var p)) { Error = "Port must be a number."; return false; }
            port = p;
        }

        var (url, error) = new EndpointForm
        {
            Kind = Kind, User = User, Host = Host, Port = port, SocketPath = SocketPath, PipeName = PipeName,
        }.Build();
        if (url is null) { Error = error; return false; }

        string? ca = null, cert = null, key = null;
        if (IsTcp && UseTls)
        {
            ca = Blank(CaFile); cert = Blank(CertFile); key = Blank(KeyFile);
            foreach (var f in new[] { ca, cert, key })
                if (f is not null && !File.Exists(f)) { Error = $"File not found: {f}"; return false; }
            if ((cert is null) != (key is null)) { Error = "A client certificate needs both the cert and key files."; return false; }

            // Editing with no new files picked: hand the CLI the files it already stores, so they're kept.
            if (ca is null && cert is null && ExistingTlsDirectory() is { } dir)
            {
                ca = ExistingFile(dir, "ca.pem");
                cert = ExistingFile(dir, "cert.pem");
                key = ExistingFile(dir, "key.pem");
            }
            if (ca is null && cert is null && !SkipTlsVerify)
            {
                Error = "For TLS, choose the CA certificate (and client cert/key if the engine requires them), or tick \"Skip verification\".";
                return false;
            }
        }

        spec = new ContextSpec(name, Description.Trim(), url, ca, cert, key, IsTcp && UseTls && SkipTlsVerify);
        return true;
    }

    private string? ExistingTlsDirectory() =>
        HasExistingTls && _original?.TlsDirectory is { } d && Directory.Exists(d) ? d : null;

    private static string? ExistingFile(string dir, string name) =>
        Path.Combine(dir, name) is var p && File.Exists(p) ? p : null;

    private static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>
    /// The engine client looks for ca.pem/cert.pem/key.pem in one folder (the CLI's layout);
    /// picked files can be named anything, so copy them into a temporary folder for the test.
    /// </summary>
    private static string? StageTlsForTest(ContextSpec spec)
    {
        if (spec.CaFile is null && spec.CertFile is null) return null;
        var dir = Directory.CreateTempSubdirectory("dockerctx-tls-").FullName;
        if (spec.CaFile is { } ca) File.Copy(ca, Path.Combine(dir, "ca.pem"));
        if (spec.CertFile is { } cert) File.Copy(cert, Path.Combine(dir, "cert.pem"));
        if (spec.KeyFile is { } key) File.Copy(key, Path.Combine(dir, "key.pem"));
        return dir;
    }
}
