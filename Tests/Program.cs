using System.Net;
using System.Net.Sockets;
using System.Text;
using Beamly;

static void Check(bool ok)
{
    if (!ok) throw new Exception("Assertion failed.");
}

if (args.Length > 0 && args[0] == "--discover") {
    var results = await CameraDiscovery.FindAsync(args.ElementAtOrDefault(1),null,CancellationToken.None);
    foreach (var item in results) Console.WriteLine($"{item.Model} at {item.Address} via {item.Method}");
    Console.WriteLine($"{results.Length} cameras found");
    return;
}

if (args is ["--camera-info", var address]) {
    var profile = Inventory.Profile();
    CameraInfo info;
    try {
        info = new Camera(address, Inventory.Identity(profile)).ReadCameraInfo(log: Console.WriteLine);
    } catch (Exception e) {
        Console.Error.WriteLine(e is OperationCanceledException ? "Camera connection timed out." : e.Message);
        Environment.ExitCode = 1;
        return;
    }
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(info with { Serial = info.Serial.Length > 0 ? "present" : "" }));
    Console.WriteLine(string.Join(" ", info.Properties.Select(c => c.ToString("X4"))));
    Console.WriteLine(string.Join(" ", info.Operations.Select(c => c.ToString("X4"))));
    return;
}

if (args is ["--probe-thumbnail", var ip, var name]) {
    var profile = Inventory.Profile();
    var live = new Camera(ip, Inventory.Identity(profile));

    live.Thumbnails(null,0,1,(_,bytes) => {
        if (bytes == null) throw new IOException("Thumbnail unavailable.");
        Console.WriteLine($"{bytes.Length} bytes {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))}");
    }, fileName:name); return;
}

var sender = IPAddress.Parse("192.168.1.68");
string location = $"http://{sender}:49152/upnp/CameraDevDesc.xml";
var announce = $"NOTIFY * HTTP/1.1\r\nLocation: {location}\r\nNTS: ssdp:alive\r\n\r\n";
Check(CameraDiscovery.Description(announce,sender)?.AbsoluteUri == location);
Check(CameraDiscovery.Description($"HTTP/1.1 200 OK\r\nLOCATION: {location}\r\n",sender)?.Host == sender.ToString());
Check(CameraDiscovery.Description(announce.Replace("alive","byebye"),sender) == null);
Check(CameraDiscovery.Description(announce,IPAddress.Parse("192.168.1.69")) == null);
Check(CameraDiscovery.Description(announce.Replace("/upnp/","/other/"),sender) == null);
var udn = Guid.NewGuid();
string description = $"<root xmlns='urn:schemas-upnp-org:device-1-0'><device><manufacturer>Canon</manufacturer><modelName>Canon EOS 80D</modelName><UDN>uuid:{udn}</UDN></device></root>";
Check(CameraDiscovery.Identify(description,sender.ToString(),"Test")?.Id == udn);
Check(CameraDiscovery.Identify(description.Replace("80D","70D"),sender.ToString(),"Test") == null);
Check(CameraDiscovery.Identify(description.Replace(udn.ToString(),"invalid"),sender.ToString(),"Test") == null);
Console.WriteLine("Passed SSDP responses, announcements, sender checks and Canon identification.");

var profiles = Directory.CreateTempSubdirectory();
try {
    var former = profiles.CreateSubdirectory("CardCheck").FullName;
    var client = Guid.NewGuid();
    File.WriteAllText(Path.Combine(former, "camera-client.txt"), client.ToString());
    var profile = Inventory.Profile(profiles.FullName);
    Check(profile == Path.Combine(profiles.FullName, "Beamly") && Inventory.Identity(profile) == client);
    Check(File.Exists(Path.Combine(former, "camera-client.txt")));
    File.WriteAllText(Path.Combine(former, "camera-client.txt"), Guid.NewGuid().ToString());
    Check(Inventory.Identity(Inventory.Profile(profiles.FullName)) == client);
    Check(profiles.GetDirectories().Length == 2);
} finally { profiles.Delete(true); }
Console.WriteLine("Passed one-time settings copy from the former CardCheck folder.");

using var server = new TcpListener(IPAddress.Loopback, 0);
server.Start();
var id = Guid.NewGuid();
var simulator = new CameraSimulator(server,id);
var fake = simulator.Simulate();
var camera = new Camera("127.0.0.1", id, ((IPEndPoint)server.LocalEndpoint).Port);
var files = camera.Scan();
await fake;
Check(files.Count == 3);
Check(files[0].Captured == new DateOnly(2026, 12, 2) && files[1].Captured == null);
foreach (var eos in new[] { false, true }) {
    fake = simulator.Simulate(cameraInfo: !eos, eosInfo: eos);
    var body = camera.ReadCameraInfo();
    await fake;
    Check(body.Battery == (eos ? 93 : 72) && body.Clock == "20261217T194000" && body.Cards.Count == 1);
}
Console.WriteLine("Passed standard and EOS battery and clock readings.");
var root = Directory.CreateTempSubdirectory();
try {
    var dated = root.CreateSubdirectory("02_12_2026");
    File.WriteAllBytes(Path.Combine(dated.FullName, "img_0001.cr2"), [1,2]);
    File.WriteAllBytes(Path.Combine(root.FullName, "IMG_0001.CR2"), [1]);
    File.WriteAllBytes(Path.Combine(root.FullName, "MVI_0002.MOV"), [1]);
    var rows = Inventory.Compare(files, Inventory.Local(root.FullName));
    Check(rows.Select(r => r.Status).SequenceEqual(["Match", "Missing", "Possibly incomplete"]));
    Check(rows[0].Location.StartsWith("02_12_2026"));
    Check(rows[0].Locations.First().Size == 2);
    var conflict = Inventory.Compare([files[0] with { Size = 3 }], Inventory.Local(root.FullName)).Single();
    Check(conflict.Status == "Possibly incomplete" && conflict.Locations.Select(x => x.Size).Order().SequenceEqual([1L, 2L]));
    Check(Inventory.Compare(files, [new(files[0].Name, null, "02_12_2026/IMG_0001.CR2")])[0].Status == "Unknown size");
    Check(Inventory.Compare([files[0] with { Captured = null }], Inventory.Local(root.FullName))[0].Status == "Ambiguous");
    Check(Inventory.Compare([files[0]], [new(files[0].Name, 2, "02_12_2019/IMG_0001.CR2")])[0].Status == "Other folder");
    var trailer = new byte[100];
    trailer[0] = trailer[^2] = 255;
    trailer[1] = trailer[^1] = 217;
    "CANON OPTIONAL DATA"u8.CopyTo(trailer.AsSpan(2));
    "CANON OPTIONAL DATA"u8.CopyTo(trailer.AsSpan(36));
    trailer[29] = trailer[59] = 6;
    void CheckTrailer(byte[] data, string expected) {
        File.WriteAllBytes(Path.Combine(dated.FullName, "img_0001.cr2"), data);
        Check(Inventory.Compare([files[0]], Inventory.Local(root.FullName))[0].Status == expected);
    }
    CheckTrailer(trailer, "Canon metadata appended");
    CheckTrailer(trailer[..^1], "Larger");
    trailer[59]++;
    CheckTrailer(trailer, "Larger");
    trailer[59]--;
    trailer[2] = 0;
    CheckTrailer(trailer, "Larger");
    if (File.Exists("ref/IMG_1100_archive.CR2") && File.Exists("ref/IMG_1100.CR2")) {
        var original = new FileInfo("ref/IMG_1100.CR2");
        File.Copy("ref/IMG_1100_archive.CR2", Path.Combine(dated.FullName, original.Name));
        var test = new Entry(original.Name, original.Length, "", files[0].Captured);
        Check(Inventory.Compare([test], Inventory.Local(root.FullName))[0].Status == "Canon metadata appended");
    }
    Console.WriteLine("Passed simulated PTP/IP inventory and recursive archive comparison.");
    var payload = new byte[17000001];
    new Random(42).NextBytes(payload);
    var reference = Path.Combine(root.FullName, "reference.cr2");
    File.WriteAllBytes(reference, payload);
    var target = Path.Combine(root.FullName, "download.cr2");
    foreach (bool disconnect in new[] { true, false }) {
        fake = simulator.Simulate(payload, disconnect, badHash: true);
        try {
            camera.Download("IMG_0001.CR2", target, Path.Combine(root.FullName, "IMG_0001.CR2"));
            throw new Exception("Accepted interrupted or mismatched download.");
        } catch (EndOfStreamException) when (disconnect) { }
          catch (InvalidDataException e) when (!disconnect && e.Message.Contains("SHA-256")) { }
        await fake;
        Check(!File.Exists(target) && !root.EnumerateFiles("*.part").Any());
    }
    fake = simulator.Simulate(payload);
    camera.Download("img_0001.cr2", target, reference);
    await fake;
    try {
        camera.Download("IMG_0001.CR2", target);
        throw new Exception("Accepted existing target.");
    } catch (IOException e) when (e.Message.Contains("already exists")) { }
    Check(File.ReadAllBytes(target).SequenceEqual(payload));
    foreach (bool disconnect in new[] { true, false }) {
        var batchRoot = Path.Combine(root.FullName, disconnect ? "partial" : "full");
        fake = simulator.Simulate(payload, disconnect, true);
        try {
            int saved = camera.Batch(batchRoot, items => items.Take(2));
            Check(!disconnect && saved == 2);
        } catch (EndOfStreamException) when (disconnect) { }
        await fake;
        Check(File.ReadAllBytes(Path.Combine(batchRoot, "02_12_2026", "IMG_0001.CR2")).SequenceEqual(payload));
        Check(File.Exists(Path.Combine(batchRoot, "Undated", "IMG_0001.JPG")) == !disconnect);
        Check(!Directory.EnumerateFiles(batchRoot, "*.part", SearchOption.AllDirectories).Any());
    }
    Console.WriteLine("Passed two-file batch and interrupted second download.");
    Console.WriteLine("Passed large transfer, interruption, hash mismatch, cleanup and overwrite tests.");
} finally { root.Delete(true); }







