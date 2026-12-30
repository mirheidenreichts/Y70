using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Y70Panel;

/// <summary>Welche Programme gerade Prozessor und Datenträger beanspruchen. Ein einziger Systemaufruf für alle Prozesse, daher sekündlich bezahlbar.</summary>
public sealed class ProcessSampler
{
    const int SystemProcessInformation = 5, TooSmall = unchecked((int)0xC0000004);
    Dictionary<(long Pid, long Created), (long Cpu, long Io)> _before = [];
    readonly Dictionary<string, string> _names = [];
    long _at;
    int _size = 1 << 20;

    public ProcUse[] Sample()
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            int status;
            do
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                buffer = Marshal.AllocHGlobal(_size);
                status = NtQuerySystemInformation(SystemProcessInformation, buffer, _size, out int needed);
                if (status == TooSmall) _size = Math.Max(needed + 65536, _size * 2);
            } while (status == TooSmall && _size < 1 << 27);
            if (status != 0) return [];

            long now = Stopwatch.GetTimestamp();
            double seconds = _at == 0 ? 0 : (now - _at) / (double)Stopwatch.Frequency;
            _at = now;
            var next = new Dictionary<(long, long), (long, long)>(_before.Count + 32);
            var use = new Dictionary<string, (double Cores, double Io)>();
            for (var p = buffer; ;)
            {
                // Aufbau von SYSTEM_PROCESS_INFORMATION (x64)
                long pid = Marshal.ReadInt64(p, 80), created = Marshal.ReadInt64(p, 32);
                long cpu = Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48);
                long io = Marshal.ReadInt64(p, 232) + Marshal.ReadInt64(p, 240);
                next[(pid, created)] = (cpu, io);
                if (pid != 0 && seconds > 0)
                {
                    var old = _before.TryGetValue((pid, created), out var o) ? o : (Cpu: cpu, Io: io);
                    double cores = (cpu - old.Cpu) / 1e7 / seconds, bps = (io - old.Io) / seconds;
                    if (cores > 0.02 || bps > 100_000)
                    {
                        string name = Name(Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, 64), Marshal.ReadInt16(p, 56) / 2) ?? "System");
                        var sum = use.GetValueOrDefault(name);
                        use[name] = (sum.Cores + cores, sum.Io + bps);
                    }
                }
                int step = Marshal.ReadInt32(p);
                if (step == 0) break;
                p += step;
            }
            _before = next;
            var all = use.Select(u => new ProcUse(u.Key, (float)u.Value.Cores, u.Value.Io)).ToArray();
            return [.. all.OrderByDescending(x => x.Cores).Take(4).Union(all.OrderByDescending(x => x.IoBps).Take(2))];
        }
        catch (Exception e) { Log.Write($"Prozesse: {e.Message}"); return []; }
        finally { if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); }
    }

    // Namen wiederverwenden, statt für jede Sekunde Verlauf neue Zeichenketten zu behalten
    string Name(string raw)
    {
        if (_names.TryGetValue(raw, out var name)) return name;
        return _names[raw] = raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? raw[..^4] : raw;
    }

    [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int kind, IntPtr buffer, int size, out int needed);
}
