using System.Text;
using MdCore = MdSharp.Core.MegaDrive;
using MdSharp.Core.Input;
using MdSharp.Core.State;

namespace Zafiro.MegaDrive.Debug.Emulator;

internal static class MachineSnapshot
{
    private const uint Magic = 0x5A4D4453; // ZMDS
    private const int FormatVersion = 1;

    public static byte[] Save(MegaDriveMachine machine, string romHash)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write(FormatVersion);
        w.Write(romHash);
        w.Write(machine.Standard);
        w.Write(machine.Instructions);
        w.Write(machine.Cycles);
        w.Write((int)machine.Core.Bus.Controller1.Pressed);
        w.Write((int)machine.Core.Bus.Controller2.Pressed);
        w.Write(machine.Core.Bus.Controller1.SixButtonEnabled);
        w.Write(machine.Core.Bus.Controller2.SixButtonEnabled);

        var step = machine.Core.CaptureDebugStepState();
        w.Write(step.InFrame);
        w.Write(step.Scanline);
        w.Write(step.InHBlank);
        w.Write(step.SliceConsumed);
        w.Write(step.SliceBudget);
        w.Write(step.LineCycleOffset);
        w.Write(step.Z80InterruptPending);

        SaveStateSerializer.Save(machine.Core, ms);
        w.Flush();
        return ms.ToArray();
    }

    public static void Load(MegaDriveMachine machine, string romHash, byte[] data)
    {
        using var ms = new MemoryStream(data, writable: false);
        using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);
        if (r.ReadUInt32() != Magic)
            throw new InvalidDataException("Not a Zafiro.MegaDrive.Debug snapshot.");
        if (r.ReadInt32() != FormatVersion)
            throw new InvalidDataException("Incompatible snapshot version.");
        if (r.ReadString() != romHash)
            throw new InvalidOperationException("Snapshot ROM hash does not match the loaded ROM.");
        if (r.ReadString() != machine.Standard)
            throw new InvalidOperationException("Snapshot video standard does not match the loaded session.");

        var instructions = r.ReadInt64();
        var cycles = r.ReadInt64();
        var p1 = (GenesisButton)r.ReadInt32();
        var p2 = (GenesisButton)r.ReadInt32();
        var p1Six = r.ReadBoolean();
        var p2Six = r.ReadBoolean();

        var step = new MdCore.DebugStepState(
            r.ReadBoolean(), r.ReadInt32(), r.ReadBoolean(),
            r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadBoolean());

        SaveStateSerializer.Load(machine.Core, ms);
        machine.Core.RestoreDebugStepState(step);
        machine.Core.Bus.Controller1.Pressed = p1;
        machine.Core.Bus.Controller2.Pressed = p2;
        machine.Core.Bus.Controller1.SixButtonEnabled = p1Six;
        machine.Core.Bus.Controller2.SixButtonEnabled = p2Six;
        machine.RestoreCounters(instructions, cycles);
    }
}
