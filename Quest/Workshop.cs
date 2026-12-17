using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace QuestRange;

record State(bool Eye, int Rapid, int Cooldown);

sealed class Workshop : IDisposable
{
    readonly TcpClient client = new() { NoDelay = true, SendTimeout = 500 };
    readonly int nonce = Random.Shared.Next(1, 1000000);
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Task reader;
    volatile State? state;
    volatile ushort version;
    long nextPing, lastReply;

    public Workshop()
    {
        client.Connect(IPAddress.Loopback, 29000);
        reader = ReadFrames();
    }

    public State? Poll()
    {
        if (reader.IsCompleted) reader.GetAwaiter().GetResult();
        long now = clock.ElapsedMilliseconds;
        if (version != 0 && now >= nextPing)
        {
            Send($"ping {nonce}");
            nextPing = now + 250;
        }
        if (now - Interlocked.Read(ref lastReply) > 4000)
            throw new IOException("No reply from quest_range. Load the local addon and close VConsole2.");
        return state;
    }

    public State ConnectAddon()
    {
        while (true)
        {
            if (Poll() is State s) return s;
            Thread.Sleep(20);
        }
    }

    internal static byte[] Frame(string action, ushort version)
    {
        var payload = Encoding.ASCII.GetBytes("quest_range " + action);
        byte[] frame = new byte[payload.Length + 13];
        "CMND"u8.CopyTo(frame);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), version);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(6), frame.Length);
        payload.CopyTo(frame, 12);
        return frame;
    }

    public void Send(string action)
    {
        client.GetStream().Write(Frame(action, version));
    }

    async Task ReadFrames()
    {
        var stream = client.GetStream();
        var header = new byte[12];
        while (true)
        {
            await stream.ReadExactlyAsync(header);
            int len = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(6));
            if (len is < 12 or > 1048576) throw new IOException("Invalid VConsole frame length");
            var type = Encoding.ASCII.GetString(header, 0, 4);
            byte[] body = new byte[len - 12];
            await stream.ReadExactlyAsync(body);
            if (type == "AINF") version = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
            if (type != "PRNT" || body.Length < 29) continue;
            string line = Encoding.UTF8.GetString(body, 28, body.Length - 28).TrimEnd('\0', '\r', '\n', ' ');
            if (line.Split(' ') is ["QUEST_RANGE", var n, "0" or "1", var r, var c] fields
                && n == nonce.ToString() && int.TryParse(r, out var rapid) && int.TryParse(c, out var cooldown))
            {
                Interlocked.Exchange(ref lastReply, clock.ElapsedMilliseconds);
                state = new State(fields[2] == "1", rapid, cooldown);
            }
        }
    }

    public void Dispose() => client.Dispose();
}
