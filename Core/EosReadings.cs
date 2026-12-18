namespace CardCheck;

public sealed partial class Camera
{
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
        void Poll() {
            var b = Read(0x9116);
            var codes = new HashSet<uint>();
            for (int pos=0;pos+8<=b.Length;) {
                uint len = U(b,pos), kind = U(b,pos+4);
                if (len<8 || len>b.Length-pos) break;
                if (kind==0xc189 && len>=12) {
                    var prop=U(b,pos+8);
                    codes.Add(prop);
                    if (prop is 0xd111 or 0xd113 or 0xd17c or 0xd1d8 or 0xd1a6 or 0xd21c)
                        Dump($"EOS {prop:X4}",b[(pos+12)..(pos+(int)len)],prop is 0xd1a6 or 0xd21c ? 8 : 48);
                }
                pos+=(int)len;
            }
            log($"Event bytes {b.Length}, properties: {string.Join(" ",codes.Select(x=>x.ToString("X4")))}");
        }
        Poll();
        foreach (uint prop in new uint[]{0xd113,0xd111,0xd17c,0xd1d8,0xd1a6})
            Read(0x9127,prop);
        Thread.Sleep(200);
        Poll();
    }
}
