using MdSharp.Core.Audio;
using MdSharp.Core.Bus;
using MdSharp.Core.Timing;
using MdSharp.Core.Video;

namespace MdSharp.Core.Bus
{
    public sealed partial class GenesisBus
    {
        public Action<ushort, byte, ushort>? Z80MemoryReadObserver { get; set; }
        public Action<ushort, byte, ushort>? Z80MemoryWriteObserver { get; set; }

        internal byte DebugReadWorkRam(int offset) => _workRam[offset & 0xFFFF];
        internal void DebugWriteWorkRam(int offset, byte value) => _workRam[offset & 0xFFFF] = value;
        internal byte DebugReadZ80Ram(int offset) => _z80Ram[offset & 0x1FFF];
        internal void DebugWriteZ80Ram(int offset, byte value) => _z80Ram[offset & 0x1FFF] = value;

        // Side-effect-free 68000 bus peek: never triggers observers, VDP reads or bank switches.
        internal byte DebugPeekM68kByte(uint address)
        {
            uint masked = address & 0x00FF_FFFFu;
            if (masked < 0x40_0000u)
                return Cartridge.ReadByte(masked);
            if (masked is >= 0xA0_0000u and <= 0xA0_1FFFu)
                return _z80Ram[masked & 0x1FFFu];
            if (masked is >= 0xA0_2000u and <= 0xA0_3FFFu)
                return _z80Ram[masked & 0x1FFFu];
            if (masked is >= 0xA0_4000u and <= 0xA0_4003u)
                return (masked & 3u) <= 2u ? Ym2612.Status : (byte)0xFF;
            if (masked == 0xA1_1100u)
                return (byte)(Z80BusGranted ? 0x00 : 0x01);
            if (masked == 0xA1_1200u)
                return (byte)(Z80ResetAsserted ? 0x00 : 0x01);
            if (masked >= 0xE0_0000u)
                return _workRam[masked & 0xFFFFu];
            return 0xFF;
        }

        // Side-effect-free 68000 debugger poke (WRAM and Z80 RAM); bypasses observers.
        internal void DebugPokeM68kByte(uint address, byte value)
        {
            uint masked = address & 0x00FF_FFFFu;
            if (masked >= 0xE0_0000u)
            {
                _workRam[masked & 0xFFFFu] = value;
                return;
            }
            if (masked is >= 0xA0_0000u and <= 0xA0_3FFFu)
            {
                _z80Ram[masked & 0x1FFFu] = value;
                return;
            }
            if (masked < 0x40_0000u)
            {
                Cartridge.TryWriteByte(masked, value);
            }
        }

        internal byte DebugPeekZ80Byte(ushort address)
        {
            if (address <= 0x3FFF)
                return _z80Ram[address & 0x1FFF];
            if (address is >= 0x4000 and <= 0x5FFF)
                return (address & 3) <= 2 ? Ym2612.Status : (byte)0xFF;
            if (address >= 0x8000)
                return DebugPeekM68kByte(((uint)(_z80BankRegister & 0x1FF) << 15) | (uint)(address & 0x7FFF));
            return 0xFF;
        }

        internal void DebugPokeZ80Byte(ushort address, byte value)
        {
            if (address <= 0x3FFF)
                _z80Ram[address & 0x1FFF] = value;
            else if (address >= 0x8000)
                DebugPokeM68kByte(((uint)(_z80BankRegister & 0x1FF) << 15) | (uint)(address & 0x7FFF), value);
        }
    }
}

namespace MdSharp.Core.Video
{
    public sealed partial class Vdp
    {
        public Action<string, uint, ushort>? DebugWriteObserver { get; set; }

        internal void DebugWriteVramByte(int address, byte value) => _vram[address & 0xFFFF] = value;

        internal void DebugWriteCramByte(int address, byte value)
        {
            int idx = (address >> 1) & 0x3F;
            ushort current = _cram[idx];
            ushort updated = (address & 1) == 0
                ? (ushort)((current & 0x00FF) | (value << 8))
                : (ushort)((current & 0xFF00) | value);
            _cram[idx] = (ushort)(updated & 0x0EEE);
        }

        internal void DebugWriteVsramByte(int address, byte value)
        {
            int idx = (address >> 1) % 40;
            ushort current = _vsram[idx];
            ushort updated = (address & 1) == 0
                ? (ushort)((current & 0x00FF) | (value << 8))
                : (ushort)((current & 0xFF00) | value);
            _vsram[idx] = (ushort)(updated & 0x07FF);
        }

        internal void DebugWriteRegister(int index, byte value) => _registers[index & 0x1F] = value;
    }
}

namespace MdSharp.Core.Audio
{
    public sealed partial class Ym2612
    {
        private readonly bool[] _channelMuted = new bool[6];

        public void SetChannelMuted(int channel, bool muted)
        {
            if (channel is < 0 or >= 6) throw new ArgumentOutOfRangeException(nameof(channel));
            _channelMuted[channel] = muted;
        }

        public bool IsChannelMuted(int channel) => channel is >= 0 and < 6 && _channelMuted[channel];

        public string[] MutedChannels()
        {
            var list = new List<string>();
            for (var i = 0; i < 6; i++)
                if (_channelMuted[i]) list.Add($"fm{i + 1}");
            return list.ToArray();
        }
    }

    public sealed partial class Psg
    {
        private readonly bool[] _channelMuted = new bool[4];

        public void SetChannelMuted(int channel, bool muted)
        {
            if (channel is < 0 or >= 4) throw new ArgumentOutOfRangeException(nameof(channel));
            _channelMuted[channel] = muted;
        }

        public bool IsChannelMuted(int channel) => channel is >= 0 and < 4 && _channelMuted[channel];

        public string[] MutedChannels()
        {
            var list = new List<string>();
            for (var i = 0; i < 3; i++)
                if (_channelMuted[i]) list.Add($"tone{i + 1}");
            if (_channelMuted[3]) list.Add("noise");
            return list.ToArray();
        }
    }
}

namespace MdSharp.Core
{
    public sealed partial class MegaDrive
    {
        public bool DisableM68kLoopFastPaths { get; set; }

        private bool _debugInFrame;
        private int _debugScanline;
        private bool _debugInHBlank;
        private int _debugSliceConsumed;
        private int _debugSliceBudget;
        private int _debugLineCycleOffset;
        private bool _debugZ80InterruptPending;

        public sealed record DebugStepState(
            bool InFrame,
            int Scanline,
            bool InHBlank,
            int SliceConsumed,
            int SliceBudget,
            int LineCycleOffset,
            bool Z80InterruptPending);

        public bool IsMidFrame => _debugInFrame;

        public DebugStepState CaptureDebugStepState() => new(
            _debugInFrame, _debugScanline, _debugInHBlank, _debugSliceConsumed,
            _debugSliceBudget, _debugLineCycleOffset, _debugZ80InterruptPending);

        public void RestoreDebugStepState(DebugStepState state)
        {
            _debugInFrame = state.InFrame;
            _debugScanline = state.Scanline;
            _debugInHBlank = state.InHBlank;
            _debugSliceConsumed = state.SliceConsumed;
            _debugSliceBudget = state.SliceBudget;
            _debugLineCycleOffset = state.LineCycleOffset;
            _debugZ80InterruptPending = state.Z80InterruptPending;
        }

        public void ResetDebugStepState()
        {
            _debugInFrame = false;
            _debugScanline = 0;
            _debugInHBlank = false;
            _debugSliceConsumed = 0;
            _debugSliceBudget = 0;
            _debugLineCycleOffset = 0;
            _debugZ80InterruptPending = false;
        }

        // Executes a single M68k instruction step (or idle STOP batch) while keeping VDP scanlines,
        // HBlank/VBlank interrupts, Z80, YM2612 timers and frame boundaries synchronized.
        public int StepDebugInstruction(out bool frameCompleted)
        {
            frameCompleted = false;
            int totalScanlines = IsPal ? Video.Vdp.PalScanlines : Video.Vdp.NtscScanlines;

            if (!_debugInFrame)
            {
                BeginDebugFrame();
            }

            while (true)
            {
                if (_debugSliceConsumed < _debugSliceBudget)
                {
                    long lineStartMasterCycle = Scheduler.MasterCycles;
                    Bus.CurrentMasterCycle = lineStartMasterCycle + ((_debugLineCycleOffset + _debugSliceConsumed) * GenesisScheduler.M68kDivider);
                    Bus.CurrentScanlineMasterCycleOffset = (_debugLineCycleOffset + _debugSliceConsumed) * GenesisScheduler.M68kDivider;
                    Bus.CurrentM68kPc = MainCpu.PC & 0x00FF_FFFFu;
                    ServicePendingM68kInterrupts();

                    int elapsedM68kCycles;
                    if (MainCpu.Stopped && !Bus.HasPendingM68kWaitCycles)
                    {
                        elapsedM68kCycles = Math.Min(_debugSliceBudget - _debugSliceConsumed, MaxStoppedM68kIdleBatchCycles);
                        MainCpu.AddWaitCycles(elapsedM68kCycles);
                    }
                    else
                    {
                        int m68kCycles = MainCpu.Step();
                        int waitCycles = Bus.ConsumeM68kWaitCycles();
                        MainCpu.AddWaitCycles(waitCycles);
                        elapsedM68kCycles = m68kCycles + waitCycles;
                    }

                    _debugSliceConsumed += elapsedM68kCycles;
                    long sliceEndMasterCycle = lineStartMasterCycle + ((_debugLineCycleOffset + _debugSliceConsumed) * GenesisScheduler.M68kDivider);
                    RunZ80Until(lineStartMasterCycle, sliceEndMasterCycle, ref _z80MasterCycleCursor, ref _debugZ80InterruptPending, Z80InstructionObserver);
                    Bus.CurrentMasterCycle = sliceEndMasterCycle;
                    Bus.CurrentScanlineMasterCycleOffset = (_debugLineCycleOffset + _debugSliceConsumed) * GenesisScheduler.M68kDivider;

                    AdvanceSliceBoundaryIfComplete(totalScanlines, ref frameCompleted);
                    return elapsedM68kCycles;
                }

                AdvanceSliceBoundaryIfComplete(totalScanlines, ref frameCompleted);
                if (frameCompleted)
                {
                    return 0;
                }
            }
        }

        private void BeginDebugFrame()
        {
            Vdp.BeginFrame(IsPal);
            Psg.BeginAudioFrame(Scheduler.MasterCycles, Scheduler.MasterCycles + Scheduler.MasterCyclesPerFrame);
            Ym2612.BeginAudioFrame(Scheduler.MasterCycles, Scheduler.MasterCycles + Scheduler.MasterCyclesPerFrame);
            Scheduler.BeginFrame();
            if (_z80MasterCycleCursor < Scheduler.MasterCycles)
            {
                _z80MasterCycleCursor = Scheduler.MasterCycles;
            }

            _debugZ80InterruptPending = false;
            Bus.MasterCyclesPerScanline = Scheduler.MasterCyclesPerScanline;
            Bus.BeginLightGunFrame();
            _debugInFrame = true;
            _debugScanline = 0;
            BeginDebugScanlineActive(0);
        }

        private void BeginDebugScanlineActive(int line)
        {
            Vdp.Interrupts interrupts = Vdp.StepScanline(line, IsPal);
            Bus.UpdateLightGunForScanline(line);

            if ((interrupts & Video.Vdp.Interrupts.Horizontal) != 0 && HBlankInterruptEnabled())
            {
                if (MainCpu.RequestInterrupt(4))
                {
                    Vdp.AcknowledgeM68kInterrupt(4);
                }
            }

            if ((interrupts & Video.Vdp.Interrupts.Vertical) != 0)
            {
                _debugZ80InterruptPending = true;
                if (VBlankInterruptEnabled())
                {
                    QueueM68kInterrupt(GetM68kVBlankInterruptLevel());
                }
            }

            int activeLineCycles = Scheduler.ActiveDisplayM68kCycles;
            int activeDmaDebt = Vdp.ConsumeDmaCycleDebt(activeLineCycles);
            _debugInHBlank = false;
            _debugLineCycleOffset = 0;
            _debugSliceConsumed = 0;
            _debugSliceBudget = Math.Max(0, activeLineCycles - activeDmaDebt);
        }

        private void BeginDebugScanlineHBlank()
        {
            Vdp.SetHBlank(true);
            int activeLineCycles = Scheduler.ActiveDisplayM68kCycles;
            int hblankLineCycles = Math.Max(1, Scheduler.M68kCyclesPerScanline - activeLineCycles);
            int hblankDmaDebt = Vdp.ConsumeDmaCycleDebt(hblankLineCycles);
            _debugInHBlank = true;
            _debugLineCycleOffset = activeLineCycles;
            _debugSliceConsumed = 0;
            _debugSliceBudget = Math.Max(0, hblankLineCycles - hblankDmaDebt);
        }

        private void AdvanceSliceBoundaryIfComplete(int totalScanlines, ref bool frameCompleted)
        {
            while (_debugInFrame && _debugSliceConsumed >= _debugSliceBudget)
            {
                if (!_debugInHBlank)
                {
                    BeginDebugScanlineHBlank();
                }
                else
                {
                    Vdp.SetHBlank(false);
                    Ym2612.Step(Scheduler.M68kCyclesPerScanline);
                    Bus.CurrentMasterCycle = Scheduler.MasterCycles + Scheduler.MasterCyclesPerScanline;
                    Bus.SyncSvpToCurrentMasterCycle();
                    Scheduler.AdvanceScanline();
                    _debugScanline++;

                    if (_debugScanline >= totalScanlines)
                    {
                        Frames++;
                        _debugInFrame = false;
                        _debugScanline = 0;
                        _debugInHBlank = false;
                        _debugSliceConsumed = 0;
                        _debugSliceBudget = 0;
                        _debugLineCycleOffset = 0;
                        frameCompleted = true;
                        break;
                    }

                    BeginDebugScanlineActive(_debugScanline);
                }
            }
        }
    }
}
