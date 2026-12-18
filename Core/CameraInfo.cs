using System.Text;

namespace Beamly;

public record CameraStorage(string Description, ulong? Capacity, ulong? Free);
public record CameraInfo(string Manufacturer, string Model, string Version, string Serial,
    ushort[] Operations, ushort[] Properties, IReadOnlyList<CameraStorage> Cards,
    int? Battery, string? Clock, TimeSpan? ClockDrift = null, TimeSpan? ZoneOffset = null);

public sealed partial class Camera
{
    static string PtpText(BinaryReader reader)
    {
        int count = reader.ReadByte();
        if (count == 0) return "";
        var bytes = reader.ReadBytes(count * 2);
        if (bytes.Length != count * 2) throw new InvalidDataException("Short camera string.");
        return Encoding.Unicode.GetString(bytes).TrimEnd('\0').Trim();
    }

    static ushort[] Codes(BinaryReader reader)
    {
        var count = reader.ReadUInt32();
        if (count > 65536) throw new InvalidDataException("Invalid capability list.");
        var items = new ushort[count];
        for (int i = 0; i < items.Length; i++) items[i] = reader.ReadUInt16();
        return items;
    }

    public CameraInfo ReadCameraInfo(CancellationToken token = default, Action<string>? log = null)
    {
        CameraInfo? info = null;
        Session(null, (s,_) => {
            using var r = new BinaryReader(new MemoryStream(Request(s,0x1001)));
            r.ReadUInt16(); // PTP version
            r.ReadUInt32(); // Vendor extension
            r.ReadUInt16();
            PtpText(r);
            r.ReadUInt16(); // Functional mode
            var operations = Codes(r);
            Codes(r); // Events
            var properties = Codes(r);
            Codes(r); // Capture formats
            Codes(r); // Image formats
            string maker = PtpText(r), model = PtpText(r), version = PtpText(r), serial = PtpText(r);
            var cards = new List<CameraStorage>();
            try {
                foreach (var id in Values(Request(s,0x1004))) {
                    token.ThrowIfCancellationRequested();
                    using var card = new BinaryReader(new MemoryStream(Request(s,0x1005,id)));
                    card.BaseStream.Position = 6;
                    var capacity = card.ReadUInt64();
                    var free = card.ReadUInt64();
                    card.ReadUInt32(); // Remaining images can be unknown.
                    cards.Add(new(PtpText(card),capacity is 0 or ulong.MaxValue ? null : capacity,
                        free == ulong.MaxValue ? null : free));
                }
            } catch (ResponseError) { /* Card unavailable. Body information is still useful. */ }

            byte[] Try(ushort op, params uint[] args)
            {
                try { return Request(s,op,args); }
                catch (ResponseError) { return []; }
            }
            var battery = properties.Contains((ushort)0x5001) ? Battery(s) : null;
            var time = properties.Contains((ushort)0x5011) ? Try(0x1015,0x5011) : [];
            string? clock = null;
            TimeSpan? drift = null, zone = null;
            if (time.Length > 0) {
                using var value = new BinaryReader(new MemoryStream(time));
                clock = PtpText(value);
            }
            // EOS bodies report their clock only through the event list, after remote and event modes are enabled.
            if (clock == null && EnableEvents(s,operations)) {
                for (int attempt = 0; attempt < 3 && clock == null; attempt++) {
                    token.ThrowIfCancellationRequested();
                    if (attempt > 0) Thread.Sleep(300);
                    var (local,utc) = EosTimes(Try(0x9116));
                    if (local is not DateTime shown) continue;
                    clock = shown.ToString("yyyyMMdd'T'HHmmss",System.Globalization.CultureInfo.InvariantCulture);
                    if (utc is DateTime camera) {
                        drift = camera - DateTime.UtcNow;
                        zone = shown - camera;
                    }
                }
            }
            if (log != null) InspectEos(s,operations,log);
            info = new(maker,model,version,serial,operations,properties,cards,battery,clock,drift,zone);
        },token,skipScan:true);
        return info!;
    }
}

public sealed partial class Camera
{
    // The 80D refuses GetDevicePropValue (0x1015) for the battery, but its UINT8
    // descriptor (0x1014) carries the current level.
    int? Battery(Stream s)
    {
        byte[] level;
        try { level = Request(s,0x1015,0x5001); }
        catch (ResponseError) {
            try { level = Request(s,0x1014,0x5001) is [_,_,2,0,_,_,var current,..] ? [current] : []; }
            catch (ResponseError) { level = []; }
        }
        return level is [<= 100] ? level[0] : null;
    }

    bool EnableEvents(Stream s, ushort[] operations)
    {
        if (!operations.Contains((ushort)0x9114) || !operations.Contains((ushort)0x9115)
            || !operations.Contains((ushort)0x9116)) return false;
        try { Request(s,0x9114,1); Request(s,0x9115,1); return true; }
        catch (ResponseError) { return false; }
    }

    /// <summary>
    /// Sets the camera clock from this PC. Only the time is written: the camera's time zone and
    /// daylight saving settings are left as they are. Returns the camera's UTC time read back afterwards.
    /// </summary>
    public DateTime? SetClock(CancellationToken token = default)
    {
        DateTime? result = null;
        Session(null, (s,_) => {
            using var r = new BinaryReader(new MemoryStream(Request(s,0x1001)));
            r.BaseStream.Position = 8;
            PtpText(r);
            r.ReadUInt16();
            var operations = Codes(r);
            if (!operations.Contains((ushort)0x9110) || !EnableEvents(s,operations))
                throw new IOException("This camera does not accept clock changes over Wi-Fi.");
            var (local,utc) = EosTimes(Request(s,0x9116));
            if (local == null) throw new IOException("The camera did not report its clock.");
            // Prefer the UTC clock (0xD17C) where the body has one; the camera derives local time from it.
            var now = DateTime.UtcNow;
            uint prop = utc != null ? 0xd17cu : 0xd113u;
            var value = utc != null ? now : DateTime.SpecifyKind(now.ToLocalTime(),DateTimeKind.Unspecified);
            var seconds = (uint)Math.Round((value - DateTime.UnixEpoch).TotalSeconds);
            token.ThrowIfCancellationRequested();
            RequestOut(s,0x9110,[..BitConverter.GetBytes(12u),..BitConverter.GetBytes(prop),..BitConverter.GetBytes(seconds)]);
            for (int attempt = 0; attempt < 5 && result == null; attempt++) {
                Thread.Sleep(300);
                var (newLocal,newUtc) = EosTimes(Request(s,0x9116));
                result = utc != null ? newUtc : newLocal?.Add(now - value);
            }
        },token,skipScan:true);
        return result;
    }
}
