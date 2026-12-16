//
// Copyright (c) 2010-2026 Antmicro
// Copyright (c) 2010-2026 Silicon Labs
//
// This file is licensed under the MIT License.
// Full license text is available in 'licenses/MIT.txt'.
//

using System;
using System.Collections.Generic;

using Antmicro.Renode.Core;
using Antmicro.Renode.Core.Structure.Registers;
using Antmicro.Renode.Peripherals.Bus;
using Antmicro.Renode.Peripherals.Miscellaneous.SiLabs;
using Antmicro.Renode.Time;

namespace Antmicro.Renode.Peripherals.Timers
{
    [AllowedTranslations(AllowedTranslation.ByteToDoubleWord | AllowedTranslation.WordToDoubleWord)]
    public class SiLabs_UTIMER_1 : SiLabsPeripheral
    {
        public SiLabs_UTIMER_1(Machine machine) : base(machine, false)
        {
            IRQ = new GPIO();
            FastSwitchIRQ = new GPIO();
            SequencerIRQ = new GPIO();
            timer = new LimitTimer(machine.ClockSource, 1000000, this, "utimer", limit: 0xFFFFFFFFUL, direction: Direction.Ascending,
                                   enabled: false, workMode: WorkMode.OneShot, eventEnabled: true, autoUpdate: true);
            timer.LimitReached += OnCompare;
            compare1Timer = new LimitTimer(machine.ClockSource, 1000000, this, "utimer_comp1", limit: 0xFFFFFFFFUL, direction: Direction.Ascending,
                                           enabled: false, workMode: WorkMode.OneShot, eventEnabled: true, autoUpdate: true);
            compare1Timer.LimitReached += OnCompare1;
            registersCollection = BuildRegistersCollection();
        }

        public override void Reset()
        {
            base.Reset();
            timer.Enabled = false;
            timer.Value = 0;
            compare1Timer.Enabled = false;
            compare1Timer.Value = 0;
        }

        public GPIO IRQ { get; }

        public GPIO FastSwitchIRQ { get; }

        public GPIO SequencerIRQ { get; }

        protected override DoubleWordRegisterCollection BuildRegistersCollection()
        {
            var registerDictionary = new Dictionary<long, DoubleWordRegister>
            {
                {(long)Registers.IpVersion, new DoubleWordRegister(this, 0x1)
                    .WithValueField(0, 32, FieldMode.Read, name: "IPVERSION")
                },
                {(long)Registers.Enable, new DoubleWordRegister(this)
                    .WithFlag(0, out enabled, writeCallback: (_, value) => { if(!value) Stop(); }, name: "EN")
                    .WithFlag(1, FieldMode.Read, name: "DISABLING")
                    .WithReservedBits(2, 30)
                },
                {(long)Registers.SoftwareReset, new DoubleWordRegister(this)
                    .WithFlag(0, FieldMode.Set, writeCallback: (_, value) => { if(value) SoftReset(); }, name: "SWRST")
                    .WithFlag(1, FieldMode.Read, name: "RESETTING")
                    .WithReservedBits(2, 30)
                },
                {(long)Registers.Config, new DoubleWordRegister(this)
                    .WithReservedBits(0, 6)
                    .WithFlag(6, name: "DEBUGRUN")
                    .WithReservedBits(7, 1)
                    .WithFlag(8, name: "CLKSEL")
                    .WithReservedBits(9, 22)
                    .WithFlag(31, out compare0IsTop, name: "COMP0TOP")
                },
                {(long)Registers.Command, new DoubleWordRegister(this)
                    .WithFlag(0, FieldMode.Set, writeCallback: (_, value) => { if(value) Start(); }, name: "START")
                    .WithFlag(1, FieldMode.Set, writeCallback: (_, value) => { if(value) Stop(); }, name: "STOP")
                    .WithReservedBits(2, 30)
                },
                {(long)Registers.Status, new DoubleWordRegister(this)
                    .WithFlag(0, FieldMode.Read, valueProviderCallback: _ => timer.Enabled, name: "RUNNING")
                    .WithReservedBits(1, 3)
                    .WithFlag(4, FieldMode.Read, name: "TIMERLOCKSTATUS")
                    .WithReservedBits(5, 1)
                    .WithFlag(6, FieldMode.Read, name: "SYNCBUSY")
                    .WithReservedBits(7, 25)
                },
                {(long)Registers.InterruptFlags, new DoubleWordRegister(this)
                    .WithFlag(0, out overflowInterrupt, name: "OF")
                    .WithReservedBits(1, 3)
                    .WithFlag(4, out compare0Interrupt, name: "COMP0IF")
                    .WithFlag(5, out compare1Interrupt, name: "COMP1IF")
                    .WithReservedBits(6, 26)
                    .WithChangeCallback((_, __) => UpdateInterrupts())
                },
                {(long)Registers.InterruptEnable, new DoubleWordRegister(this)
                    .WithFlag(0, out overflowInterruptEnable, name: "OFIEN")
                    .WithReservedBits(1, 3)
                    .WithFlag(4, out compare0InterruptEnable, name: "COMP0IEN")
                    .WithFlag(5, out compare1InterruptEnable, name: "COMP1IEN")
                    .WithReservedBits(6, 26)
                    .WithChangeCallback((_, __) => UpdateInterrupts())
                },
                {(long)Registers.Lock, new DoubleWordRegister(this)
                    .WithValueField(0, 16, name: "LOCKKEY")
                    .WithReservedBits(16, 16)
                },
                {(long)Registers.Counter, new DoubleWordRegister(this)
                    .WithValueField(0, 32, valueProviderCallback: _ => timer.Value,
                        writeCallback: (_, value) => { timer.Value = value; }, name: "CNT")
                },
                {(long)Registers.Compare0, new DoubleWordRegister(this)
                    .WithValueField(0, 32, out compare0, writeCallback: (_, value) => ApplyCompare(value), name: "COMP0")
                },
                {(long)Registers.Compare1, new DoubleWordRegister(this)
                    .WithValueField(0, 32, out compare1, writeCallback: (_, __) => { if(timer.Enabled) StartCompare1(); }, name: "COMP1")
                },
            };
            return new DoubleWordRegisterCollection(this, registerDictionary);
        }

        protected override void UpdateInterrupts()
        {
            var pending = (overflowInterrupt.Value && overflowInterruptEnable.Value)
                       || (compare0Interrupt.Value && compare0InterruptEnable.Value)
                       || (compare1Interrupt.Value && compare1InterruptEnable.Value);
            IRQ.Set(pending);
            FastSwitchIRQ.Set(pending);
            SequencerIRQ.Set(pending);
        }

        protected override Type RegistersType => typeof(Registers);

        private void Start()
        {
            if(!enabled.Value)
            {
                return;
            }
            timer.Frequency = HfxoFrequency;
            ApplyCompare(compare0.Value);
            timer.Enabled = compare0.Value != 0;
            StartCompare1();
        }

        private void Stop()
        {
            timer.Enabled = false;
            compare1Timer.Enabled = false;
        }

        // COMP1 is a second compare on the same counter. It fires at most once per count cycle, and only if it is
        // reached before the counter stops or wraps at COMP0. With COMP0 at zero the counter does not run, so
        // COMP1 does not either.
        private void StartCompare1(ulong? startCount = null)
        {
            compare1Timer.Enabled = false;
            var count = startCount ?? timer.Value;
            if(compare0.Value == 0 || compare1.Value == 0 || compare1.Value <= count || compare1.Value > compare0.Value)
            {
                return;
            }
            compare1Timer.Frequency = timer.Frequency;
            compare1Timer.Limit = compare1.Value;
            compare1Timer.Value = count;
            compare1Timer.Enabled = true;
        }

        private void OnCompare1()
        {
            compare1Timer.Enabled = false;
            compare1Interrupt.Value = true;
            UpdateInterrupts();
        }

        private void SoftReset()
        {
            timer.Enabled = false;
            timer.Value = 0;
            compare1Timer.Enabled = false;
            compare1Timer.Value = 0;
            registersCollection.Reset();
        }

        private void ApplyCompare(ulong value)
        {
            if(value == 0)
            {
                timer.Enabled = false;
                compare1Timer.Enabled = false;
                return;
            }
            timer.Limit = value;
            timer.Mode = compare0IsTop.Value ? WorkMode.Periodic : WorkMode.OneShot;
        }

        private void OnCompare()
        {
            compare0Interrupt.Value = true;
            if(compare0IsTop.Value)
            {
                // COMP0 is TOP: reaching it is an overflow and the counter wraps to zero.
                overflowInterrupt.Value = true;
                StartCompare1(0);
            }
            else
            {
                timer.Enabled = false;
                compare1Timer.Enabled = false;
            }
            UpdateInterrupts();
        }
        private IFlagRegisterField enabled;
        private IValueRegisterField compare0;
        private IValueRegisterField compare1;
        private IFlagRegisterField compare0IsTop;
        private IFlagRegisterField compare0Interrupt;
        private IFlagRegisterField compare0InterruptEnable;
        private IFlagRegisterField compare1Interrupt;
        private IFlagRegisterField compare1InterruptEnable;
        private IFlagRegisterField overflowInterrupt;
        private IFlagRegisterField overflowInterruptEnable;

        private readonly LimitTimer timer;
        private readonly LimitTimer compare1Timer;

        private enum Registers : long
        {
            IpVersion        = 0x000,
            Enable           = 0x004,
            SoftwareReset    = 0x008,
            Config           = 0x00C,
            Command          = 0x010,
            Status           = 0x014,
            InterruptFlags   = 0x018,
            InterruptEnable  = 0x01C,
            Lock             = 0x020,
            Counter          = 0x024,
            Compare0         = 0x02C,
            Compare1         = 0x034,
        }
    }
}
