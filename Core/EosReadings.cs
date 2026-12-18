namespace Beamly;

public sealed partial class Camera
{
    // Canon EOS GetEvent records: length, type, then for 0xC189 the property code and its value.
    static IEnumerable<(uint prop, byte[] value)> EosProperties(byte[] b)
    {
        for (int pos=0;pos+8<=b.Length;) {
            uint len = U(b,pos), kind = U(b,pos+4);
            if (len<8 || len>b.Length-pos) yield break;
            if (kind==0xc189 && len>=12) yield return (U(b,pos+8),b[(pos+12)..(pos+(int)len)]);
            pos+=(int)len;
        }
    }

    // 0xD113 is the camera's local time and 0xD17C its UTC time, both as seconds since 1970.
    internal static (DateTime? local, DateTime? utc) EosTimes(byte[] events)
    {
        DateTime? local = null, utc = null;
        foreach (var (prop,value) in EosProperties(events)) {
            if (value.Length < 4 || U(value) == 0) continue;
            if (prop == 0xd113) local = DateTime.UnixEpoch.AddSeconds(U(value));
            if (prop == 0xd17c) utc = DateTime.UnixEpoch.AddSeconds(U(value));
        }
        return (local,utc);
    }

    void InspectEos(Stream s, ushort[] ops, Action<string> log)
    {
        byte[] Read(ushort op,params uint[] args) {
            if (!ops.Contains(op)) return [];
            try { return Request(s,op,args); }
            catch (ResponseError e) { log(e.Message); return []; }
        }
        void Dump(string key,byte[] data,int max=32) =>
            log($"{key} ({data.Length}) {Convert.ToHexString(data.AsSpan(0,Math.Min(max,data.Length)))}");
        Dump("Battery descriptor",Read(0x1014,0x5001));
        Dump("EOS capabilities",Read(0x9108),48);
        // Remote and event modes are enabled by ReadCameraInfo; without them GetEvent returns nothing.
        // RequestDevicePropValue (0x9127) stalled the 80D's connection, so it is not used here.
        var b = Read(0x9116);
        var codes = new HashSet<uint>();
        foreach (var (prop,value) in EosProperties(b)) {
            codes.Add(prop);
            if (prop is 0xd111 or 0xd113 or 0xd17c or 0xd1d8 or 0xd1a6 or 0xd21c)
                Dump($"EOS {prop:X4}",value,prop is 0xd1a6 or 0xd21c ? 8 : 48);
        }
        log($"Event bytes {b.Length}, properties: {string.Join(" ",codes.Select(x=>x.ToString("X4")))}");
    }
}
