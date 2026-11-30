using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Mono.Nat;

// Created only when the player chooses internet hosting. The LAN and guest paths
// have no dependency on a router API or external address service.
public sealed class InternetHosting : IDisposable
{
    const int LeaseSeconds = 600;
    static readonly SemaphoreSlim DiscoveryLock = new(1, 1);
    readonly CancellationTokenSource stop = new();
    readonly int port;
    readonly IPAddress gateway;
    readonly string ruleName = "BoroughDrive-" + Guid.NewGuid().ToString("N").Substring(0, 8);
    public string PublicIP { get; private set; }
    public string RouterStatus { get; private set; } = "Requesting a temporary router port…";
    public bool LookingUp { get; private set; }

    public InternetHosting(IPAddress local, IPAddress defaultGateway, int tcpPort)
    {
        port = tcpPort;
        gateway = defaultGateway;
        if (IsPublic(local)) {
            PublicIP = local.ToString();
            RouterStatus = "Allow the game through Windows Firewall for incoming connections.";
            return;
        }
        Lookup();
        _ = MaintainMapping(stop.Token);
    }

    public static bool IsPublic(IPAddress address)
    {
        if (address == null || address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] != 0 && b[0] != 10 && b[0] != 127 && b[0] < 224
            && !(b[0] == 100 && b[1] >= 64 && b[1] <= 127)
            && !(b[0] == 169 && b[1] == 254)
            && !(b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            && !(b[0] == 192 && (b[1] == 168 || (b[1] == 0 && (b[2] == 0 || b[2] == 2))))
            && !(b[0] == 198 && (b[1] == 18 || b[1] == 19 || (b[1] == 51 && b[2] == 100)))
            && !(b[0] == 203 && b[1] == 0 && b[2] == 113);
    }

    public void Lookup()
    {
        if (!LookingUp && !stop.IsCancellationRequested) _ = LookupAsync(stop.Token);
    }

    async Task LookupAsync(CancellationToken token)
    {
        LookingUp = true;
        try {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 256 };
            using var response = await http.GetAsync("https://api.ipify.org", token);
            if (!response.IsSuccessStatusCode) return;
            string text = (await response.Content.ReadAsStringAsync()).Trim();
            if (!token.IsCancellationRequested && PublicIP == null && IPAddress.TryParse(text, out var ip) && IsPublic(ip))
                PublicIP = ip.ToString();
        } catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException || e is System.IO.IOException) {
            // A manual address or a public address reported by the router still works.
        } finally { LookingUp = false; }
    }

    async Task<INatDevice> FindGateway(CancellationToken token)
    {
        if (gateway == null) return null;
        await DiscoveryLock.WaitAsync(token);
        var found = new TaskCompletionSource<INatDevice>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Discovered(object sender, DeviceEventArgs args) {
            if (args.Device.DeviceEndpoint.Address.Equals(gateway)) found.TrySetResult(args.Device);
        }
        NatUtility.DeviceFound += Discovered;
        try {
            NatUtility.StartDiscovery(NatProtocol.Upnp);
            var timeout = Task.Delay(3600, token);
            await Task.WhenAny(found.Task, timeout);
            token.ThrowIfCancellationRequested();
            return found.Task.IsCompleted ? await found.Task : null;
        } finally {
            NatUtility.DeviceFound -= Discovered;
            try { NatUtility.StopDiscovery(); } finally { DiscoveryLock.Release(); }
        }
    }

    async Task<Mapping> Existing(INatDevice device)
    {
        try { return await device.GetSpecificMappingAsync(Protocol.Tcp, port); }
        catch (MappingException e) when ((int)e.ErrorCode == 714) { return null; }
    }

    async Task MaintainMapping(CancellationToken token)
    {
        INatDevice router = null;
        Mapping owned = null;
        try {
            router = await FindGateway(token);
            if (router == null) {
                RouterStatus = "For internet access, forward TCP " + port + " to the LAN IP below.";
                return;
            }
            var wan = await router.GetExternalIPAsync();
            token.ThrowIfCancellationRequested();
            if (!IsPublic(wan)) {
                RouterStatus = "Upstream NAT detected. A public IPv4 or upstream port forward is required.";
                return;
            }
            PublicIP = wan.ToString();
            while (true) {
                token.ThrowIfCancellationRequested();
                var existing = await Existing(router);
                token.ThrowIfCancellationRequested();
                if (existing != null && existing.Description != ruleName) {
                    RouterStatus = "An existing router rule uses TCP " + port + ". Check that it points to your LAN IP.";
                    return;
                }
                owned = await router.CreatePortMapAsync(new Mapping(Protocol.Tcp, port, port, LeaseSeconds, ruleName));
                token.ThrowIfCancellationRequested();
                RouterStatus = "Router forwarded TCP " + port + ". Share your internet IP with your friend.";
                await Task.Delay(TimeSpan.FromSeconds(LeaseSeconds / 2), token);
            }
        } catch (OperationCanceledException) when (token.IsCancellationRequested) {
        } catch (Exception) {
            RouterStatus = "Automatic forwarding unavailable. Forward TCP " + port + " to your LAN IP.";
        } finally {
            if (router != null && owned != null) {
                try {
                    var current = await Existing(router);
                    if (current?.Description == ruleName) await router.DeletePortMapAsync(owned);
                } catch (Exception) {
                    // The finite lease also expires if the router is offline at shutdown.
                }
            }
        }
    }

    public void Dispose() { stop.Cancel(); }
}
