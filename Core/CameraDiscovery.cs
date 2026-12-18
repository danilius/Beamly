using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Collections.Concurrent;

namespace Beamly;

public record FoundCamera(string Address, Guid Id, string Model, string Method);

public static class CameraDiscovery
{
    const string Service = "urn:schemas-canon-com:service:ICPO-SmartPhoneEOSSystemService:1";
    const string Path = "/upnp/CameraDevDesc.xml";
    static readonly IPEndPoint Group = new(IPAddress.Parse("239.255.255.250"),1900);
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect=false, UseProxy=false, UseCookies=false }) {
        MaxResponseContentBufferSize = 65536, Timeout = TimeSpan.FromMilliseconds(1500)
    };

    public static FoundCamera? Identify(string xml, string address, string method)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536
        });
        var device = XDocument.Load(reader).Descendants().FirstOrDefault(n=>n.Name.LocalName=="device");
        string Field(string key) => device?.Elements().FirstOrDefault(n=>n.Name.LocalName==key)?.Value.Trim() ?? "";
        var id = Field("UDN");
        if (!Field("manufacturer").Equals("Canon",StringComparison.OrdinalIgnoreCase) ||
            // Any EOS body using Canon's smartphone service; Beamly is tested on the 80D.
            !Field("modelName").StartsWith("Canon EOS ",StringComparison.OrdinalIgnoreCase) ||
            !id.StartsWith("uuid:",StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParse(id[5..],out var guid) || guid == Guid.Empty) return null;
        return new(address,guid,Field("modelName"),method);
    }

    public static Uri? Description(string packet, IPAddress sender)
    {
        if (packet.Length > 8192 || !(packet.StartsWith("HTTP/1.1 200 ",StringComparison.OrdinalIgnoreCase) ||
            packet.StartsWith("NOTIFY * HTTP/1.1",StringComparison.OrdinalIgnoreCase))) return null;
        if (packet.Contains("ssdp:byebye",StringComparison.OrdinalIgnoreCase)) return null;
        foreach (string line in packet.Split('\n')) {
            if (!line.StartsWith("LOCATION:",StringComparison.OrdinalIgnoreCase)) continue;
            if (Uri.TryCreate(line[9..].Trim(),UriKind.Absolute,out var uri) && uri.Scheme=="http" &&
                uri.Host == sender.ToString() && uri.UserInfo.Length == 0 && uri.PathAndQuery == Path &&
                uri.Fragment.Length == 0 && uri.Port > 0) return uri;
        }
        return null;
    }

    /// <summary>Optional diagnostics: replies skipped and errors that discovery otherwise treats as "not found".</summary>
    public static Action<string>? Log;

    // The mask comes from the prefix length: Android reports IPv4Mask as 0.0.0.0.
    static bool Local(IPAddress remote, UnicastIPAddressInformation local)
    {
        int prefix = Math.Clamp(local.PrefixLength, 0, 32);
        uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
        var bytes = local.Address.GetAddressBytes();
        uint address = (uint)(bytes[0] << 24 | bytes[1] << 16 | bytes[2] << 8 | bytes[3]) & mask;
        var network = new System.Net.IPNetwork(new IPAddress([(byte)(address >> 24), (byte)(address >> 16), (byte)(address >> 8), (byte)address]), prefix);
        return network.Contains(remote) && !remote.Equals(local.Address) && !IPAddress.IsLoopback(remote);
    }

    static async Task Listen(UnicastIPAddressInformation local, bool announcements,
        Func<Uri,string,Task> inspect, CancellationToken token)
    {
        try {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            if (announcements) {
                udp.Client.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any,1900));
                udp.JoinMulticastGroup(Group.Address,local.Address);
            } else {
                udp.Client.Bind(new IPEndPoint(local.Address,0));
                udp.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,local.Address.GetAddressBytes());
                udp.Client.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,1);
                foreach (var target in new[] { Service, "ssdp:all", "upnp:rootdevice", "urn:schemas-upnp-org:device:Basic:1" }) {
                    var query = $"M-SEARCH * HTTP/1.1\r\nHOST: {Group}\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: {target}\r\n\r\n";
                    await udp.SendAsync(Encoding.ASCII.GetBytes(query),Group,token);
                }
            }
            while (!token.IsCancellationRequested) {
                var reply = await udp.ReceiveAsync(token);
                var sender = reply.RemoteEndPoint.Address;
                if (!Local(sender,local)) { Log?.Invoke($"Ignored reply from {sender} on {local.Address}/{local.PrefixLength}"); continue; }
                if (Description(Encoding.ASCII.GetString(reply.Buffer),sender) is { } uri)
                    await inspect(uri,announcements ? "Announcement" : "M-SEARCH");
            }
        } catch (Exception e) when (e is SocketException or OperationCanceledException or NetworkInformationException) {
            if (e is not OperationCanceledException) Log?.Invoke($"{(announcements ? "Listen" : "Search")} on {local.Address}: {e.Message}");
        }
    }

    /// <summary>Light reachability check: reads the camera's UPnP description without opening a photo session.</summary>
    public static async Task<FoundCamera?> CheckAsync(string address, CancellationToken token)
    {
        if (!IPAddress.TryParse(address,out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return null;
        try {
            var xml = await Http.GetStringAsync(new Uri($"http://{ip}:49152{Path}"),token);
            return Identify(xml,ip.ToString(),"Check");
        } catch (Exception e) when (e is HttpRequestException or OperationCanceledException or XmlException or IOException) {
            if (e is not OperationCanceledException || !token.IsCancellationRequested) Log?.Invoke($"Check {ip}: {e.Message}");
            return null;
        }
    }

    public static async Task<FoundCamera[]> FindAsync(string? saved, Guid? preferred, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        var found = new ConcurrentDictionary<Guid,FoundCamera>();
        var seen = new ConcurrentDictionary<Uri,byte>();
        async Task Inspect(Uri uri,string method)
        {
            if (!seen.TryAdd(uri,0)) return;
            try {
                var xml = await Http.GetStringAsync(uri,timeout.Token);
                var item = Identify(xml,uri.Host,method);
                if (item == null) return;
                found[item.Id] = item;
                if (item.Id == preferred) timeout.Cancel();
                else if (preferred == null && found.Count == 1) timeout.CancelAfter(650);
            } catch (Exception e) when (e is HttpRequestException or OperationCanceledException or XmlException or IOException) {
                if (e is not OperationCanceledException) Log?.Invoke($"Description {uri}: {e.Message}");
                seen.TryRemove(uri,out _);
            }
        }

        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n=>n.OperationalStatus==OperationalStatus.Up && n.SupportsMulticast &&
                // Android does not report wlan0 as Wireless80211, so allow any non-loopback adapter there.
                (OperatingSystem.IsAndroid() ? n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    : n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211))
            .SelectMany(n=>n.GetIPProperties().UnicastAddresses)
            .Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork && a.PrefixLength>0).ToArray();
        var tasks = new List<Task>();
        foreach (var nic in adapters) {
            tasks.Add(Listen(nic,true,Inspect,timeout.Token));
            tasks.Add(Listen(nic,false,Inspect,timeout.Token));
        }
        if (IPAddress.TryParse(saved,out var ip) && ip.AddressFamily==AddressFamily.InterNetwork && adapters.Any(a=>Local(ip,a)))
            tasks.Add(Inspect(new Uri($"http://{ip}:49152{Path}"),"Saved address"));
        await Task.WhenAll(tasks);
        token.ThrowIfCancellationRequested();
        return found.Values.ToArray();
    }
}


