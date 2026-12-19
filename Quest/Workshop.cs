using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using StereoKit;

namespace QuestRange;

enum Kind { None, Bow, Blade }

// Visible enemy unit relative to the local hero origin, sent by the local Lua addon over VConsole.
// Kind: 1 = creep/basic, 2 = hero, 3 = building.
readonly record struct EnemyUnit(Vec3 Offset, float Hp, int Kind, float Radius, float Top);

sealed record EnemySnapshot(float Reach, EnemyUnit[] Units, long ReceivedAt);

// Yaw is the Dota camera yaw: the hero's facing when first person starts.
record State(bool Eye, int Rapid, int Cooldown, Kind Kind, int Hero, Attack Attack, int Yaw);

// The last Lua sample is authoritative. Between packets only advance the visual clock.
readonly record struct Attack(int WaitMs, int PeriodMs, string Lock, string Result, long ReceivedAt)
{
    public int Remaining(long now) => Lock == "Paused" ? WaitMs
        : (int)Math.Max(0, WaitMs - Math.Max(0, now - ReceivedAt));

    public string Label(long now)
    {
        if (Lock != "Free") return Lock.ToUpperInvariant();
        int ms = Remaining(now);
        if (ms == 0) return Result switch
        {
            "Range" => "OUT OF RANGE", "Miss" => "NO TARGET", _ => "READY"
        };
        string action = Result switch { "Early" => "EARLY", "Attack" => "ATTACK", _ => "WAIT" };
        return FormattableString.Invariant($"{action}   {Math.Ceiling(ms / 10.0) / 100:F2}s");
    }
}

sealed class Workshop : IDisposable
{
    readonly TcpClient client = new() { NoDelay = true, SendTimeout = 500 };
    readonly int nonce = Random.Shared.Next(1, 1000000);
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Task reader;
    volatile State? state;
    volatile EnemySnapshot? enemies;
    volatile ushort version;
    long nextPing, lastReply;
    int contact;
    public bool TakeContact() => Interlocked.Exchange(ref contact, 0) != 0;

    public EnemySnapshot? Units => enemies is { } s && Environment.TickCount64 - s.ReceivedAt < 1000 ? s : null;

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

    // Dota opens the console port before the map loads the addon, and the hero spawns later still.
    public static Workshop Join(Action<string> status)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            if (Process.GetProcessesByName("dota2").Length == 0) throw new IOException("Dota 2 закрыта.");
            if (timer.Elapsed > TimeSpan.FromMinutes(10)) throw new IOException("За 10 минут Дота не загрузила героя.");
            Workshop? link = null;
            try
            {
                link = new Workshop();
                while (link.ConnectAddon().Hero == 0)
                {
                    status("WAITING FOR HERO");
                    Thread.Sleep(250);
                }
                return link;
            }
            catch (Exception e) when (e is SocketException or IOException)
            {
                link?.Dispose();
                status("LOADING DOTA");
                Thread.Sleep(1000);
            }
        }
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
            if (line == $"QUEST_HIT {nonce}") Interlocked.Exchange(ref contact, 1);
            if (ParseUnits(line, nonce) is EnemySnapshot u) enemies = u;
            if (Parse(line, nonce) is State s)
            {
                Interlocked.Exchange(ref lastReply, clock.ElapsedMilliseconds);
                state = s;
            }
        }
    }

    // QUEST_UNITS nonce reach dx,dy,dz,hp1000,kind,radius,top;...  (or '-' when none)
    internal static EnemySnapshot? ParseUnits(string line, int nonce)
    {
        if (!line.StartsWith("QUEST_UNITS ", StringComparison.Ordinal)) return null;
        var parts = line.Split(' ');
        if (parts.Length != 4 || parts[1] != nonce.ToString(CultureInfo.InvariantCulture)
            || !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float reach)
            || reach < 0) return null;
        if (parts[3] == "-") return new EnemySnapshot(reach, [], Environment.TickCount64);
        var entries = parts[3].Split(';', StringSplitOptions.RemoveEmptyEntries);
        var list = new List<EnemyUnit>(entries.Length);
        foreach (var entry in entries)
        {
            var f = entry.Split(',');
            if (f.Length != 7
                || !float.TryParse(f[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float dx)
                || !float.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float dy)
                || !float.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float dz)
                || !int.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hp)
                || !int.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int kind)
                || !float.TryParse(f[5], NumberStyles.Float, CultureInfo.InvariantCulture, out float radius)
                || !float.TryParse(f[6], NumberStyles.Float, CultureInfo.InvariantCulture, out float top))
                continue;
            list.Add(new EnemyUnit(new Vec3(dx, dy, dz), Math.Clamp(hp / 1000f, 0f, 1f), kind, radius, top));
        }
        return new EnemySnapshot(reach, list.ToArray(), Environment.TickCount64);
    }

    // QUEST_RANGE nonce eye rapid_s cooldown_s kind hero wait_ms period_ms lock result yaw
    internal static State? Parse(string line, int nonce)
    {
        if (line.Split(' ') is not ["QUEST_RANGE", var n, var eye, var r, var c, var k, var h,
            var w, var p, var block, var result, var y]
            || n != nonce.ToString(CultureInfo.InvariantCulture) || eye is not ("0" or "1")
            || !int.TryParse(r, out var rapid) || !int.TryParse(c, out var cooldown)
            || !int.TryParse(k, out var kind) || kind is < 0 or > 2 || !int.TryParse(h, out var hero)
            || !int.TryParse(w, out int wait) || !int.TryParse(p, out int period) || wait < 0 || period < wait
            || block is not ("Free" or "Paused" or "Dead" or "Stunned" or "Disarmed" or "Channeling")
            || result is not ("Idle" or "Attack" or "Early" or "Miss" or "Range")
            || !int.TryParse(y, out int yaw) || yaw is < 0 or >= 360) return null;
        return new State(eye == "1", rapid, cooldown, (Kind)kind, hero,
            new Attack(wait, period, block, result, Environment.TickCount64), yaw);
    }

    public void Dispose() => client.Dispose();
}
