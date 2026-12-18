using System.Text;

namespace CardCheck;

public record CameraStorage(string Description, ulong? Capacity, ulong? Free);
public record CameraInfo(string Manufacturer, string Model, string Version, string Serial,
    ushort[] Operations, ushort[] Properties, IReadOnlyList<CameraStorage> Cards,
    int? Battery, string? Clock);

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
            byte[] Property(ushort code) => properties.Contains(code) ? Try(0x1015,code) : [];
            var level = Property(0x5001);
            // The 80D refuses GetDevicePropValue but its UINT8 battery descriptor carries the current value.
            if (level.Length == 0 && properties.Contains((ushort)0x5001) && Try(0x1014,0x5001) is [_,_,2,0,_,_,var current,..])
                level = [current];
            int? battery = level is [<= 100] ? level[0] : null;
            var time = Property(0x5011);
            string? clock = null;
            if (time.Length > 0) {
                using var value = new BinaryReader(new MemoryStream(time));
                clock = PtpText(value);
            }
            // EOS bodies report their clock only through the event list, after remote and event modes are enabled.
            bool Enable(ushort op)
            {
                if (!operations.Contains(op)) return false;
                try { Request(s,op,1); return true; }
                catch (ResponseError) { return false; }
            }
            if (clock == null && operations.Contains((ushort)0x9116) && Enable(0x9114) && Enable(0x9115)) {
                for (int attempt = 0; attempt < 3 && clock == null; attempt++) {
                    token.ThrowIfCancellationRequested();
                    if (attempt > 0) Thread.Sleep(300);
                    clock = EosClock(Try(0x9116));
                }
            }
            if (log != null) InspectEos(s,operations,log);
            info = new(maker,model,version,serial,operations,properties,cards,battery,clock);
        },token,skipScan:true);
        return info!;
    }
}

