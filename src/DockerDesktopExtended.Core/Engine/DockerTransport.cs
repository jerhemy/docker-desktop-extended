using System.IO.Pipes;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using DockerDesktopExtended.Core.Contexts;

namespace DockerDesktopExtended.Core.Engine;

/// <summary>
/// Builds an <see cref="HttpMessageHandler"/> that speaks the Docker Engine API over
/// whatever transport a context uses. The API itself is plain HTTP in every case;
/// only the way the bytes get there differs.
/// </summary>
public static class DockerTransport
{
    /// <summary>Base address for transports where the HTTP host header is meaningless.</summary>
    public static readonly Uri LocalBaseAddress = new("http://docker/");

    public static (HttpMessageHandler Handler, Uri BaseAddress) Create(DockerEndpoint endpoint)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };

        switch (endpoint.Kind)
        {
            case EndpointKind.NamedPipe:
            {
                var (server, pipe) = endpoint.ParseNamedPipe();
                handler.ConnectCallback = async (_, ct) =>
                {
                    var stream = new NamedPipeClientStream(server, pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
                    try
                    {
                        await stream.ConnectAsync(5_000, ct).ConfigureAwait(false);
                        return stream;
                    }
                    catch
                    {
                        await stream.DisposeAsync().ConfigureAwait(false);
                        throw;
                    }
                };
                return (handler, LocalBaseAddress);
            }

            case EndpointKind.UnixSocket:
            {
                var path = endpoint.ParseUnixSocketPath();
                handler.ConnectCallback = async (_, ct) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct).ConfigureAwait(false);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                };
                return (handler, LocalBaseAddress);
            }

            case EndpointKind.Ssh:
            {
                var (user, host, port) = endpoint.ParseSsh();
                // Each pooled connection is one ssh process, and every open log stream holds one.
                handler.MaxConnectionsPerServer = 8;
                handler.ConnectCallback = (_, _) =>
                    ValueTask.FromResult<Stream>(SshDialStdioStream.Start(user, host, port));
                return (handler, LocalBaseAddress);
            }

            case EndpointKind.Tcp:
            {
                var (host, port) = endpoint.ParseTcp();
                var useTls = endpoint.HasTls || endpoint.Host.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                if (useTls) ConfigureTls(handler, endpoint);
                return (handler, new Uri($"{(useTls ? "https" : "http")}://{host}:{port}/"));
            }

            default:
                handler.Dispose();
                throw new NotSupportedException($"Unsupported Docker endpoint: {endpoint.Host}");
        }
    }

    private static void ConfigureTls(SocketsHttpHandler handler, DockerEndpoint endpoint)
    {
        var ssl = handler.SslOptions;

        if (endpoint.CertPath is { } certPath && endpoint.KeyPath is { } keyPath)
        {
            using var pem = X509Certificate2.CreateFromPemFile(certPath, keyPath);
            // Windows' TLS stack can't use the ephemeral key from a PEM import; round-trip via PKCS#12.
            var cert = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
            ssl.ClientCertificates = [cert];
        }

        if (endpoint.SkipTlsVerify)
        {
            ssl.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }
        else if (endpoint.CaPath is { } caPath)
        {
            var ca = X509CertificateLoader.LoadCertificateFromFile(caPath);
            ssl.RemoteCertificateValidationCallback = (_, cert, _, errors) =>
            {
                if (cert is null) return false;
                if (errors == SslPolicyErrors.None) return true;

                // Docker hosts typically use a private CA: trust exactly the context's ca.pem.
                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(ca);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                var ok = chain.Build(new X509Certificate2(cert));
                return ok && (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None;
            };
        }
    }
}
