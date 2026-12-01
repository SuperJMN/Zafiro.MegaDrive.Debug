using Zafiro.MegaDrive.Debug.Core;

namespace Zafiro.MegaDrive.Debug.Emulator;

internal sealed class BusMonitor
{
    private readonly Dictionary<(string Space, uint Address), BusAccess> lastWriters = [];
    private Watchpoint[] watchpoints = [];
    private List<BusAccess>? trace;
    private string? traceSpace;
    private bool traceFmOnly, tracePsgOnly;
    private int traceLimit;

    public bool Tracing => trace != null;
    public bool TraceTruncated { get; private set; }
    public bool HasWatchpoints => watchpoints.Length > 0;
    public bool HasReadWatchpoints { get; private set; }
    public bool HasZ80Watchpoints { get; private set; }
    public bool HasVdpWatchpoints { get; private set; }
    public bool HasAudioWatchpoints { get; private set; }
    public int? HitWatchpointId { get; private set; }
    public BusAccess? HitAccess { get; private set; }

    public bool NeedsM68kWriteObserver => HasWatchpoints || trace != null || TrackLastWriters;
    public bool NeedsM68kReadObserver => HasReadWatchpoints;
    public bool NeedsZ80Observer => HasZ80Watchpoints || traceSpace is "z80" or "audio";
    public bool NeedsVdpObserver => HasVdpWatchpoints || traceSpace is "vram" or "cram" or "vsram" or "vdp";
    public bool NeedsAudioObserver => HasAudioWatchpoints || traceSpace == "audio";
    public bool TrackLastWriters { get; set; } = true;

    public void SetWatchpoints(IEnumerable<Watchpoint> items)
    {
        watchpoints = items.ToArray();
        HasReadWatchpoints = watchpoints.Any(w => w.Access is "read" or "readwrite");
        HasZ80Watchpoints = watchpoints.Any(w => w.Space == "z80");
        HasVdpWatchpoints = watchpoints.Any(w => w.Space is "vram" or "cram" or "vsram" or "vdp");
        HasAudioWatchpoints = watchpoints.Any(w => w.Space == "audio");
    }

    public void ClearHit() { HitWatchpointId = null; HitAccess = null; }
    public void ClearLastWriters() => lastWriters.Clear();

    public void BeginTrace(string space, int maxEntries, bool fmOnly = false, bool psgOnly = false)
    {
        trace = [];
        traceSpace = space;
        traceLimit = maxEntries;
        traceFmOnly = fmOnly;
        tracePsgOnly = psgOnly;
        TraceTruncated = false;
    }

    public BusAccess[] EndTrace()
    {
        var result = trace?.ToArray() ?? [];
        trace = null;
        traceSpace = null;
        traceFmOnly = false;
        tracePsgOnly = false;
        return result;
    }

    public BusAccess? FindLastWriter(string space, uint address)
        => lastWriters.GetValueOrDefault((space, address));

    public void Record(BusAccess access)
    {
        if (access.Access == "write" && TrackLastWriters)
        {
            lastWriters[(access.Space, access.Address)] = access;
            if (access.Space == "m68k" && access.Address >= 0xE0_0000u)
                lastWriters[("wram", access.Address & 0xFFFFu)] = access with { Space = "wram", Address = access.Address & 0xFFFFu };
        }

        if (trace != null && access.Access == "write" && MatchesTrace(access))
        {
            if (trace.Count < traceLimit) trace.Add(access);
            else TraceTruncated = true;
        }

        if (HitWatchpointId != null || watchpoints.Length == 0) return;

        foreach (var wp in watchpoints)
        {
            if (MatchesWatchpoint(wp, access))
            {
                HitWatchpointId = wp.Id;
                HitAccess = access;
                break;
            }
        }
    }

    private bool MatchesTrace(BusAccess access)
    {
        if (traceSpace == "wram" && access.Space == "m68k" && access.Address >= 0xE0_0000u)
            return true;
        if (access.Space != traceSpace) return false;
        if (traceFmOnly) return access.Chip == "ym2612";
        if (tracePsgOnly) return access.Chip == "psg";
        return true;
    }

    private static bool MatchesWatchpoint(Watchpoint wp, BusAccess access)
    {
        if (wp.Access != "readwrite" && wp.Access != access.Access) return false;

        if (wp.Space == access.Space)
            return access.Address >= wp.Start && access.Address <= wp.End;

        if (wp.Space == "wram" && access.Space == "m68k" && access.Address >= 0xE0_0000u)
        {
            var offset = access.Address & 0xFFFFu;
            return offset >= wp.Start && offset <= wp.End;
        }

        return false;
    }
}
