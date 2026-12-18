using System.Net.Sockets;
using System.Text;
using System.IO;

sealed class CameraSimulator(TcpListener server, Guid id)
{
    static void Check(bool ok)
    {
        if (!ok) throw new InvalidDataException("Unexpected camera request.");
    }

    static byte[] Read(BinaryReader r, uint expected)
    {
        int length = r.ReadInt32();
        Check(r.ReadUInt32() == expected);
        return r.ReadBytes(length - 8);
    }

    static void Packet(BinaryWriter w, uint type, byte[] body)
    {
        w.Write(8 + body.Length);
        w.Write(type);
        w.Write(body);
    }

    static byte[] ObjectInfo(string name, ushort format, uint size)
    {
        var header = new byte[53];
        BitConverter.GetBytes(format).CopyTo(header, 4);
        BitConverter.GetBytes(size).CopyTo(header, 8);
        header[52] = (byte)(name.Length + 1);
        return [..header, ..Encoding.Unicode.GetBytes(name + "\0")];
    }

    // EOS GetEvent list: property-changed records (0xC189) and the terminating empty record.
    static byte[] Events(params (uint prop, uint value)[] items) =>
        [..items.SelectMany(i => (byte[])[16,0,0,0, 0x89,0xc1,0,0, ..BitConverter.GetBytes(i.prop), ..BitConverter.GetBytes(i.value)]), 8,0,0,0, 0,0,0,0];

    public Task Simulate(byte[]? payload = null, bool interrupt = false, bool batch = false, bool badHash = false,
        Action? pauseScan = null, Action? pauseTransfer = null, bool retry = false, byte[]? thumbnail = null,
        bool cameraInfo = false, bool eosInfo = false, int? battery = null, bool declined = false, bool setClock = false,
        Action<uint>? beforePreview = null) => Task.Run(() => {
        using var command = server.AcceptTcpClient();
        var r = new BinaryReader(command.GetStream());
        var w = new BinaryWriter(command.GetStream());
        Check(Read(r, 1).Take(16).SequenceEqual(id.ToByteArray()));
        Packet(w, 2, [11,0,0,0]);
        using var events = server.AcceptTcpClient();
        Check(BitConverter.ToUInt32(Read(new BinaryReader(events.GetStream()), 3)) == 11);
        Packet(new BinaryWriter(events.GetStream()), 4, []);
        uint tx = 0;
        void Reply(ushort op, byte[]? data = null, uint handle = 2, ushort code = 0x2001)
        {
            var request = Read(r, 6);
            Check(BitConverter.ToUInt16(request, 4) == op && BitConverter.ToUInt32(request, 6) == tx);
            if (op == 0x1009) Check(BitConverter.ToUInt32(request, 10) == handle);
            var tid = BitConverter.GetBytes(tx++);
            if (data != null) {
                Packet(w, 9, [..tid, ..BitConverter.GetBytes(data.LongLength)]);
                int split = Math.Min(3,data.Length);
                Packet(w, 10, [..tid, ..data[..split]]);
                Packet(w, 12, [..tid, ..data[split..]]);
            }
            Packet(w, 7, [..BitConverter.GetBytes(code),..tid]);
        }
        Reply(0x1002);
        static byte[] Text(string value) => [(byte)(value.Length+1), ..Encoding.Unicode.GetBytes(value+"\0")];
        if (setClock) {
            Reply(0x1001, [100,0, 0,0,0,0, 0,0, 0, 0,0, 4,0,0,0, 16,145, 20,145, 21,145, 22,145,
                0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0, ..Text("Canon"),..Text("Canon EOS 80D"),..Text("3-1.1.0"),..Text("TEST")]);
            Reply(0x9114);
            Reply(0x9115);
            Reply(0x9116,Events((0xd113,1797560087),(0xd17c,1797556487)));
            // SetDevicePropValueEx with an outgoing data phase: size, property, value.
            var request = Read(r, 6);
            Check(BitConverter.ToUInt32(request) == 2 && BitConverter.ToUInt16(request, 4) == 0x9110 && BitConverter.ToUInt32(request, 6) == tx);
            var start = Read(r, 9);
            Check(BitConverter.ToUInt32(start) == tx && BitConverter.ToUInt64(start, 4) == 12);
            var end = Read(r, 12);
            Check(BitConverter.ToUInt32(end) == tx && end.Length == 16 && BitConverter.ToUInt32(end, 4) == 12 && BitConverter.ToUInt32(end, 8) == 0xd17c);
            uint written = BitConverter.ToUInt32(end, 12);
            Check(Math.Abs(DateTime.UnixEpoch.AddSeconds(written).Subtract(DateTime.UtcNow).TotalSeconds) < 5);
            Packet(w, 7, [1,32,..BitConverter.GetBytes(tx++)]);
            Reply(0x9116,Events((0xd17c,written),(0xd113,written+3600)));
            Reply(0x1003);
            return;
        }
        if (eosInfo) {
            // Observed 80D behaviour: values refused, battery in its descriptor, clock in EOS events.
            Reply(0x1001, [100,0, 0,0,0,0, 0,0, 0, 0,0,
                5,0,0,0, 1,16, 5,16, 20,145, 21,145, 22,145, 0,0,0,0, 1,0,0,0, 1,80,
                0,0,0,0, 0,0,0,0, ..Text("Canon"),..Text("Canon EOS 80D"),..Text("3-1.1.0"),..Text("TEST")]);
            Reply(0x1004,[1,0,0,0,1,0,1,0]);
            Reply(0x1005,[4,0,3,0,0,0,..BitConverter.GetBytes(64000000000UL),
                ..BitConverter.GetBytes(24000000000UL),255,255,255,255,..Text("SD"),0]);
            Reply(0x1015,code:0x2005);
            Reply(0x1014,[1,80, 2,0, 0, 93, 93, 2, 5,0, 100,75,50,25,0]);
            Reply(0x9114);
            Reply(0x9115);
            uint seconds = (uint)(new DateTime(2026,12,17,19,40,0) - DateTime.UnixEpoch).TotalSeconds;
            // Local time one hour ahead of the camera's UTC clock, as on the test 80D.
            Reply(0x9116,Events((0xd113,seconds),(0xd17c,seconds-3600)));
            Reply(0x1003);
            return;
        }
        if (cameraInfo) {
            Reply(0x1001, [100,0, 0,0,0,0, 0,0, 0, 0,0,
                2,0,0,0, 1,16, 5,16, 0,0,0,0, 2,0,0,0, 1,80, 17,80,
                0,0,0,0, 0,0,0,0, ..Text("Canon"),..Text("EOS 80D"),..Text("1.0.2"),..Text("TEST")]);
            Reply(0x1004,[1,0,0,0,1,0,1,0]);
            Reply(0x1005,[4,0,3,0,0,0,..BitConverter.GetBytes(64000000000UL),
                ..BitConverter.GetBytes(24000000000UL),255,255,255,255,..Text("SD"),0]);
            Reply(0x1015,[72]);
            Reply(0x1015,Text("20261217T194000"));
            if (thumbnail == null && pauseScan == null) { Reply(0x1003); return; }
        }
        void WaitForCancel(Action signal)
        {
            command.ReceiveTimeout = 5000;
            signal();
            try { Check(r.BaseStream.ReadByte() == -1); }
            catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
        }
        if (pauseScan != null) {
            Check(BitConverter.ToUInt16(Read(r,6),4) == 0x1004);
            WaitForCancel(pauseScan);
            return;
        }
        byte[] Info(uint handle) => handle switch {
            2 => [..ObjectInfo("IMG_0001.CR2", 0x3000, (uint)(payload?.Length ?? 2)), 16,
                  ..Encoding.Unicode.GetBytes("20261202T101112\0")],
            3 => ObjectInfo("IMG_0001.JPG", 0x3801, 42),
            4 => ObjectInfo("MVI_0002.MOV", 0x3000, 100),
            > 4 => ObjectInfo($"IMG_{handle:0000}.JPG", 0x3801, 42),
            _ => ObjectInfo("DCIM", 0x3001, 0)
        };
        if (thumbnail == null || cameraInfo) {
            Reply(0x1004, [1,0,0,0,1,0,1,0]);
            int count = beforePreview == null ? 4 : 16;
            Reply(0x1007, [..BitConverter.GetBytes(count), ..Enumerable.Range(1,count).SelectMany(i=>BitConverter.GetBytes(i))]);
            for (uint handle=1; handle<=count; handle++) Reply(0x1008,Info(handle));
        }
        if (thumbnail != null) {
            uint[] handles = beforePreview == null ? [2,4,3] : [2, ..Enumerable.Range(3,14).Reverse().Select(i=>(uint)i)];
            foreach (var handle in handles) {
                if (!cameraInfo) Reply(0x1008,Info(handle));
                var request = Read(r,6);
                Check(BitConverter.ToUInt16(request,4) == 0x100A && BitConverter.ToUInt32(request,10) == handle);
                beforePreview?.Invoke(handle);
                var tid = BitConverter.GetBytes(tx++);
                if (handle == 4) Packet(w,7,[10,32,..tid]);
                else {
                    Packet(w,9,[..tid,..BitConverter.GetBytes(thumbnail.LongLength)]);
                    Packet(w,12,[..tid,..thumbnail]);
                    Packet(w,7,[1,32,..tid]);
                }
            }
            Reply(0x1003);
            return;
        }
        if (battery is int level) {
            Reply(0x1015, [(byte)level]);
            if (declined) { Reply(0x1003); return; }
        }
        if (batch && !retry) Reply(0x1009, payload);
        if (interrupt || pauseTransfer != null) {
            Check(BitConverter.ToUInt16(Read(r, 6), 4) == 0x1009);
            Packet(w, 9, [..BitConverter.GetBytes(tx), ..BitConverter.GetBytes(batch ? 42L : payload!.LongLength)]);
            Packet(w, 10, [..BitConverter.GetBytes(tx), 1, 2, 3]);
            if (pauseTransfer != null) WaitForCancel(pauseTransfer);
            return;
        }
        if (batch) Reply(0x1009, new byte[42], 3);
        else if (payload != null) Reply(0x1009, payload);
        if (!badHash) Reply(0x1003);
    });
}
