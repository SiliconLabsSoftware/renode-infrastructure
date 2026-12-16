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
using Antmicro.Renode.Logging;

namespace Antmicro.Renode.Peripherals.Miscellaneous.SiLabs
{
    public class SiLabs_KSU_1 : SiLabsPeripheral, ISiLabs_KeyStorage
    {
        public SiLabs_KSU_1(Machine machine) : base(machine)
        {
            IRQ = new GPIO();
        }

        public override void Reset()
        {
            keyStorage.Clear();
            irkEccErrKeySlot = 0;
            crypto0EccErrKeySlot = 0;
            crypto1EccErrKeySlot = 0;
            rootEccErrRamAddr = 0;

            // Resets every register field, INFO.SETUPDONE included, and updates the interrupt line.
            base.Reset();
        }

        public byte[] GetKey(uint slot)
        {
            this.Log(LogLevel.Noisy, "GetKey(): slot={0} size={1}", slot, keyStorage.Count);

            if(!ContainsKey(slot))
            {
                throw new Exception($"Key not found in slot {slot}");
            }
            return keyStorage[slot];
        }

        public void AddKey(uint slot, byte[] key)
        {
            keyStorage[slot] = key;
            // Models the SE writing INFO.SETUPDONE after provisioning a KSU key.
            UpdateSetupDone();
            this.Log(LogLevel.Noisy, "AddKey(): slot={0} size={1} setupDone={2}", slot, keyStorage.Count, setupDone.Value);
        }

        public void RemoveKey(uint slot)
        {
            this.Log(LogLevel.Noisy, "RemoveKey(): slot={0} size={1}", slot, keyStorage.Count);

            if(!ContainsKey(slot))
            {
                throw new Exception($"Key not found in slot {slot}");
            }
            keyStorage.Remove(slot);
            // Clear SETUPDONE once the last KSU key is gone.
            UpdateSetupDone();
            this.Log(LogLevel.Noisy, "RemoveKey() done: slot={0} size={1} setupDone={2}", slot, keyStorage.Count, setupDone.Value);
        }

        public bool ContainsKey(uint slot)
        {
            bool ret = keyStorage.ContainsKey(slot);
            this.Log(LogLevel.Noisy, "ContainsKey(): slot={0} present={1} size={2}", slot, ret, keyStorage.Count);
            return ret;
        }

        public override bool Enabled
        {
            get => enable != null && enable.Value;
            set
            {
                if(enable != null)
                {
                    enable.Value = value;
                }
            }
        }

        // The IRK, CRYPTO0 and CRYPTO1 error interrupts are ORed together.
        public GPIO IRQ { get; }

        protected override DoubleWordRegisterCollection BuildRegistersCollection()
        {
            var registerDictionary = new Dictionary<long, DoubleWordRegister>
            {
                {(long)Registers.IpVersion, new DoubleWordRegister(this, 1)
                    .WithValueField(0, 32, FieldMode.Read, name: "IPVERSION")
                },
                {(long)Registers.Enable, new DoubleWordRegister(this)
                    .WithFlag(0, out enable, name: "EN")
                    .WithFlag(1, FieldMode.Read, valueProviderCallback: _ => false, name: "DISABLING")
                    .WithReservedBits(2, 30)
                },
                {(long)Registers.Control, new DoubleWordRegister(this)
                    .WithFlag(0, name: "RETNCTRL")
                    .WithReservedBits(1, 31)
                },
                {(long)Registers.IrkCommand, new DoubleWordRegister(this)
                    .WithFlag(0, FieldMode.Write, writeCallback: (_, value) =>
                        {
                            if(value)
                            {
                                irkEccErrKeySlot = 0;
                            }
                        }, name: "CLEARECC")
                    .WithReservedBits(1, 31)
                },
                {(long)Registers.Crypto0Command, new DoubleWordRegister(this)
                    .WithFlag(0, FieldMode.Write, writeCallback: (_, value) =>
                        {
                            if(value)
                            {
                                crypto0EccErrKeySlot = 0;
                            }
                        }, name: "CLEARECC")
                    .WithReservedBits(1, 31)
                },
                {(long)Registers.Crypto1Command, new DoubleWordRegister(this)
                    .WithFlag(0, FieldMode.Write, writeCallback: (_, value) =>
                        {
                            if(value)
                            {
                                crypto1EccErrKeySlot = 0;
                            }
                        }, name: "CLEARECC")
                    .WithReservedBits(1, 31)
                },
                {(long)Registers.Info, new DoubleWordRegister(this)
                    .WithFlag(0, out setupDone, name: "SETUPDONE")
                    .WithReservedBits(1, 31)
                },
                {(long)Registers.Status, new DoubleWordRegister(this)
                    // Key requests are served instantly, so the lock is acknowledged as soon as it is requested.
                    .WithFlag(0, FieldMode.Read, valueProviderCallback: _ => keyRequestLock.Value, name: "KEYREQLOCKACK")
                    .WithReservedBits(1, 31)
                },
                // The interrupt flag and enable registers are plain read/write (__IOM) bits, not write-1-to-clear:
                // software clears a flag through the CLR alias and the model keeps whatever it is told.
                {(long)Registers.IrkInterruptEnable, new DoubleWordRegister(this)
                    .WithFlag(0, out irkInvalidCryptoIdInterruptEnable, name: "IRKINVALIDCRYPTOIDIEN")
                    .WithFlag(1, out irkInvalidKeySlotInterruptEnable, name: "IRKINVALIDKEYSLOTIEN")
                    .WithFlag(2, out irkKeySizeErrInterruptEnable, name: "IRKKEYSIZEERRIEN")
                    .WithFlag(3, out irkEcc1BErrInterruptEnable, name: "IRKECC1BERRIEN")
                    .WithFlag(4, out irkEcc2BErrInterruptEnable, name: "IRKECC2BERRIEN")
                    .WithReservedBits(5, 27)
                    .WithChangeCallback((_, __) => UpdateInterrupts())
                },
                {(long)Registers.IrkInterruptFlags, new DoubleWordRegister(this)
                    .WithFlag(0, out irkInvalidCryptoIdInterrupt, name: "IRKINVALIDCRYPTOIDIF")
                    .WithFlag(1, out irkInvalidKeySlotInterrupt, name: "IRKINVALIDKEYSLOTIF")
                    .WithFlag(2, out irkKeySizeErrInterrupt, name: "IRKKEYSIZEERRIF")
                    .WithFlag(3, out irkEcc1BErrInterrupt, name: "IRKECC1BERRIF")
                    .WithFlag(4, out irkEcc2BErrInterrupt, name: "IRKECC2BERRIF")
                    .WithReservedBits(5, 27)
                    .WithChangeCallback((_, __) => UpdateInterrupts())
                },
                {(long)Registers.Crypto0InterruptEnable, new DoubleWordRegister(this)
                    .WithFlag(0, out crypto0InvalidCryptoIdInterruptEnable, name: "CRYPTO0INVALIDCRYPTOIDIEN")
                    .WithFlag(1, out crypto0InvalidKeySlotInterruptEnable, name: "CRYPTO0INVALIDKEYSLOTIEN")
                    .WithFlag(2, out crypto0Ecc1BErrInterruptEnable, name: "CRYPTO0ECC1BERRIEN")
                    .WithFlag(3, out crypto0Ecc2BErrInterruptEnable, name: "CRYPTO0ECC2BERRIEN")
                    .WithReservedBits(4, 28)
                    .WithChangeCallback((_, __) => UpdateInterrupts())
                },
                {(long)Registers.Crypto0InterruptFlags, new DoubleWordRegister(this)
                    .WithFlag(0, out crypto0InvalidCryptoIdInterrupt, name: "CRYPTO0INVALIDCRYPTOIDIF")
                    .WithFlag(1, out crypto0InvalidKeySlotInterrupt, name: "CRYPTO0INVALIDKEYSLOTIF")
                    .WithFlag(2, out crypto0Ecc1BErrInterrupt, name: "CRYPTO0ECC1BERRIF")
                    .WithFlag(3, out crypto0Ecc2BErrInterrupt, name: "CRYPTO0ECC2BERRIF")
                    .WithReservedBits(4, 28)
                    .WithChangeCallback((_, __) => UpdateInterrupts())
                },
                {(long)Registers.Crypto1InterruptEnable, new DoubleWordRegister(this)
                    .WithFlag(0, out crypto1InvalidCryptoIdInterruptEnable, name: "CRYPTO1INVALIDCRYPTOIDIEN")
                    .WithFlag(1, out crypto1InvalidKeySlotInterruptEnable, name: "CRYPTO1INVALIDKEYSLOTIEN")
                    .WithFlag(2, out crypto1Ecc1BErrInterruptEnable, name: "CRYPTO1ECC1BERRIEN")
                    .WithFlag(3, out crypto1Ecc2BErrInterruptEnable, name: "CRYPTO1ECC2BERRIEN")
                    .WithReservedBits(4, 28)
                    .WithChangeCallback((_, __) => UpdateInterrupts())
                },
                {(long)Registers.Crypto1InterruptFlags, new DoubleWordRegister(this)
                    .WithFlag(0, out crypto1InvalidCryptoIdInterrupt, name: "CRYPTO1INVALIDCRYPTOIDIF")
                    .WithFlag(1, out crypto1InvalidKeySlotInterrupt, name: "CRYPTO1INVALIDKEYSLOTIF")
                    .WithFlag(2, out crypto1Ecc1BErrInterrupt, name: "CRYPTO1ECC1BERRIF")
                    .WithFlag(3, out crypto1Ecc2BErrInterrupt, name: "CRYPTO1ECC2BERRIF")
                    .WithReservedBits(4, 28)
                    .WithChangeCallback((_, __) => UpdateInterrupts())
                },
                {(long)Registers.IrkErrorSlot, new DoubleWordRegister(this)
                    .WithValueField(0, 8, FieldMode.Read, valueProviderCallback: _ => irkEccErrKeySlot, name: "IRKECCERRKEYSLOT")
                    .WithReservedBits(8, 24)
                },
                {(long)Registers.Crypto0ErrorSlot, new DoubleWordRegister(this)
                    .WithValueField(0, 8, FieldMode.Read, valueProviderCallback: _ => crypto0EccErrKeySlot, name: "CRYPTO0ECCERRKEYSLOT")
                    .WithReservedBits(8, 24)
                },
                {(long)Registers.Crypto1ErrorSlot, new DoubleWordRegister(this)
                    .WithValueField(0, 8, FieldMode.Read, valueProviderCallback: _ => crypto1EccErrKeySlot, name: "CRYPTO1ECCERRKEYSLOT")
                    .WithReservedBits(8, 24)
                },
                {(long)Registers.CoreReset, new DoubleWordRegister(this)
                    .WithFlag(0, FieldMode.Write, writeCallback: (_, value) =>
                        {
                            if(value)
                            {
                                this.Log(LogLevel.Debug, "CORERESET: the KSU state machine is not modeled, nothing to reset");
                            }
                        }, name: "CORERESET")
                    .WithReservedBits(1, 31)
                },
                {(long)Registers.Miscellaneous, new DoubleWordRegister(this, 0x7)
                    .WithValueField(0, 3, name: "SWAP")
                    .WithReservedBits(3, 29)
                },
                {(long)Registers.RootControl, new DoubleWordRegister(this, 0x6)
                    .WithFlag(0, out keyRequestLock, name: "KEYREQLOCK")
                    .WithFlag(1, name: "ECCEN")
                    .WithFlag(2, name: "ECCWEN")
                    .WithFlag(3, name: "ECCERRFAULTEN")
                    .WithFlag(4, name: "KEYREQERR1BITECCERR")
                    .WithReservedBits(5, 27)
                },
                {(long)Registers.RootCommand, new DoubleWordRegister(this)
                    .WithFlag(0, FieldMode.Write, writeCallback: (_, value) =>
                        {
                            if(value)
                            {
                                rootEccErrRamAddr = 0;
                            }
                        }, name: "CLEARECC")
                    .WithReservedBits(1, 31)
                },
                {(long)Registers.RootEccErrorRamAddress, new DoubleWordRegister(this)
                    .WithValueField(0, 32, FieldMode.Read, valueProviderCallback: _ => rootEccErrRamAddr, name: "ROOTECCERRRAMADDR")
                },
                {(long)Registers.RootBaseAddressMetadata, new DoubleWordRegister(this)
                    .WithReservedBits(0, 2)
                    .WithValueField(2, 30, name: "ROOTBASEADDRMETADATA")
                },
                {(long)Registers.RootStatus, new DoubleWordRegister(this)
                    .WithFlag(0, FieldMode.Read, valueProviderCallback: _ => false, name: "ROOTECC1BERR")
                    .WithFlag(1, FieldMode.Read, valueProviderCallback: _ => false, name: "ROOTECC2BERR")
                    .WithReservedBits(2, 30)
                },
            };
            return new DoubleWordRegisterCollection(this, registerDictionary);
        }

        protected override void UpdateInterrupts()
        {
            machine.ClockSource.ExecuteInLock(() =>
            {
                var pending = (irkInvalidCryptoIdInterrupt.Value && irkInvalidCryptoIdInterruptEnable.Value)
                              || (irkInvalidKeySlotInterrupt.Value && irkInvalidKeySlotInterruptEnable.Value)
                              || (irkKeySizeErrInterrupt.Value && irkKeySizeErrInterruptEnable.Value)
                              || (irkEcc1BErrInterrupt.Value && irkEcc1BErrInterruptEnable.Value)
                              || (irkEcc2BErrInterrupt.Value && irkEcc2BErrInterruptEnable.Value)
                              || (crypto0InvalidCryptoIdInterrupt.Value && crypto0InvalidCryptoIdInterruptEnable.Value)
                              || (crypto0InvalidKeySlotInterrupt.Value && crypto0InvalidKeySlotInterruptEnable.Value)
                              || (crypto0Ecc1BErrInterrupt.Value && crypto0Ecc1BErrInterruptEnable.Value)
                              || (crypto0Ecc2BErrInterrupt.Value && crypto0Ecc2BErrInterruptEnable.Value)
                              || (crypto1InvalidCryptoIdInterrupt.Value && crypto1InvalidCryptoIdInterruptEnable.Value)
                              || (crypto1InvalidKeySlotInterrupt.Value && crypto1InvalidKeySlotInterruptEnable.Value)
                              || (crypto1Ecc1BErrInterrupt.Value && crypto1Ecc1BErrInterruptEnable.Value)
                              || (crypto1Ecc2BErrInterrupt.Value && crypto1Ecc2BErrInterruptEnable.Value);
                IRQ.Set(pending);
            });
        }

        protected override Type RegistersType => typeof(Registers);

        private void UpdateSetupDone()
        {
            setupDone.Value = keyStorage.Count > 0;
        }

        private IFlagRegisterField enable;
        // INFO.SETUPDONE is clear out of reset and is set once a KSU key is stored (AddKey), cleared when the
        // last one is removed (RemoveKey). It is intentionally not set at boot (RENODE-712). The KSU is not in
        // any EM2 power-down list of the EMU, so the register and the keys are retained across EM2.
        private IFlagRegisterField setupDone;
        private IFlagRegisterField keyRequestLock;

        private uint irkEccErrKeySlot;
        private uint crypto0EccErrKeySlot;
        private uint crypto1EccErrKeySlot;
        private uint rootEccErrRamAddr;

        private IFlagRegisterField irkInvalidCryptoIdInterruptEnable;
        private IFlagRegisterField irkInvalidCryptoIdInterrupt;
        private IFlagRegisterField irkInvalidKeySlotInterruptEnable;
        private IFlagRegisterField irkInvalidKeySlotInterrupt;
        private IFlagRegisterField irkKeySizeErrInterruptEnable;
        private IFlagRegisterField irkKeySizeErrInterrupt;
        private IFlagRegisterField irkEcc1BErrInterruptEnable;
        private IFlagRegisterField irkEcc1BErrInterrupt;
        private IFlagRegisterField irkEcc2BErrInterruptEnable;
        private IFlagRegisterField irkEcc2BErrInterrupt;

        private IFlagRegisterField crypto0InvalidCryptoIdInterruptEnable;
        private IFlagRegisterField crypto0InvalidCryptoIdInterrupt;
        private IFlagRegisterField crypto0InvalidKeySlotInterruptEnable;
        private IFlagRegisterField crypto0InvalidKeySlotInterrupt;
        private IFlagRegisterField crypto0Ecc1BErrInterruptEnable;
        private IFlagRegisterField crypto0Ecc1BErrInterrupt;
        private IFlagRegisterField crypto0Ecc2BErrInterruptEnable;
        private IFlagRegisterField crypto0Ecc2BErrInterrupt;

        private IFlagRegisterField crypto1InvalidCryptoIdInterruptEnable;
        private IFlagRegisterField crypto1InvalidCryptoIdInterrupt;
        private IFlagRegisterField crypto1InvalidKeySlotInterruptEnable;
        private IFlagRegisterField crypto1InvalidKeySlotInterrupt;
        private IFlagRegisterField crypto1Ecc1BErrInterruptEnable;
        private IFlagRegisterField crypto1Ecc1BErrInterrupt;
        private IFlagRegisterField crypto1Ecc2BErrInterruptEnable;
        private IFlagRegisterField crypto1Ecc2BErrInterrupt;

        private readonly Dictionary<uint, byte[]> keyStorage = new Dictionary<uint, byte[]>();

        private enum Registers
        {
            IpVersion                                 = 0x0000,
            Enable                                    = 0x0004,
            Control                                   = 0x0008,
            IrkCommand                                = 0x000C,
            Crypto0Command                            = 0x0010,
            Crypto1Command                            = 0x0014,
            Info                                      = 0x0018,
            Status                                    = 0x001C,
            IrkInterruptEnable                        = 0x0020,
            IrkInterruptFlags                         = 0x0024,
            Crypto0InterruptEnable                    = 0x0028,
            Crypto0InterruptFlags                     = 0x002C,
            Crypto1InterruptEnable                    = 0x0030,
            Crypto1InterruptFlags                     = 0x0034,
            IrkErrorSlot                              = 0x0038,
            Crypto0ErrorSlot                          = 0x003C,
            Crypto1ErrorSlot                          = 0x0040,
            CoreReset                                 = 0x0044,
            Miscellaneous                             = 0x0048,
            RootControl                               = 0x0080,
            RootCommand                               = 0x0084,
            RootEccErrorRamAddress                    = 0x0088,
            RootBaseAddressMetadata                   = 0x008C,
            RootStatus                                = 0x0090,
            // Set registers
            IpVersion_Set                             = 0x1000,
            Enable_Set                                = 0x1004,
            Control_Set                               = 0x1008,
            IrkCommand_Set                            = 0x100C,
            Crypto0Command_Set                        = 0x1010,
            Crypto1Command_Set                        = 0x1014,
            Info_Set                                  = 0x1018,
            Status_Set                                = 0x101C,
            IrkInterruptEnable_Set                    = 0x1020,
            IrkInterruptFlags_Set                     = 0x1024,
            Crypto0InterruptEnable_Set                = 0x1028,
            Crypto0InterruptFlags_Set                 = 0x102C,
            Crypto1InterruptEnable_Set                = 0x1030,
            Crypto1InterruptFlags_Set                 = 0x1034,
            IrkErrorSlot_Set                          = 0x1038,
            Crypto0ErrorSlot_Set                      = 0x103C,
            Crypto1ErrorSlot_Set                      = 0x1040,
            CoreReset_Set                             = 0x1044,
            Miscellaneous_Set                         = 0x1048,
            RootControl_Set                           = 0x1080,
            RootCommand_Set                           = 0x1084,
            RootEccErrorRamAddress_Set                = 0x1088,
            RootBaseAddressMetadata_Set               = 0x108C,
            RootStatus_Set                            = 0x1090,
            // Clear registers
            IpVersion_Clr                             = 0x2000,
            Enable_Clr                                = 0x2004,
            Control_Clr                               = 0x2008,
            IrkCommand_Clr                            = 0x200C,
            Crypto0Command_Clr                        = 0x2010,
            Crypto1Command_Clr                        = 0x2014,
            Info_Clr                                  = 0x2018,
            Status_Clr                                = 0x201C,
            IrkInterruptEnable_Clr                    = 0x2020,
            IrkInterruptFlags_Clr                     = 0x2024,
            Crypto0InterruptEnable_Clr                = 0x2028,
            Crypto0InterruptFlags_Clr                 = 0x202C,
            Crypto1InterruptEnable_Clr                = 0x2030,
            Crypto1InterruptFlags_Clr                 = 0x2034,
            IrkErrorSlot_Clr                          = 0x2038,
            Crypto0ErrorSlot_Clr                      = 0x203C,
            Crypto1ErrorSlot_Clr                      = 0x2040,
            CoreReset_Clr                             = 0x2044,
            Miscellaneous_Clr                         = 0x2048,
            RootControl_Clr                           = 0x2080,
            RootCommand_Clr                           = 0x2084,
            RootEccErrorRamAddress_Clr                = 0x2088,
            RootBaseAddressMetadata_Clr               = 0x208C,
            RootStatus_Clr                            = 0x2090,
            // Toggle registers
            IpVersion_Tgl                             = 0x3000,
            Enable_Tgl                                = 0x3004,
            Control_Tgl                               = 0x3008,
            IrkCommand_Tgl                            = 0x300C,
            Crypto0Command_Tgl                        = 0x3010,
            Crypto1Command_Tgl                        = 0x3014,
            Info_Tgl                                  = 0x3018,
            Status_Tgl                                = 0x301C,
            IrkInterruptEnable_Tgl                    = 0x3020,
            IrkInterruptFlags_Tgl                     = 0x3024,
            Crypto0InterruptEnable_Tgl                = 0x3028,
            Crypto0InterruptFlags_Tgl                 = 0x302C,
            Crypto1InterruptEnable_Tgl                = 0x3030,
            Crypto1InterruptFlags_Tgl                 = 0x3034,
            IrkErrorSlot_Tgl                          = 0x3038,
            Crypto0ErrorSlot_Tgl                      = 0x303C,
            Crypto1ErrorSlot_Tgl                      = 0x3040,
            CoreReset_Tgl                             = 0x3044,
            Miscellaneous_Tgl                         = 0x3048,
            RootControl_Tgl                           = 0x3080,
            RootCommand_Tgl                           = 0x3084,
            RootEccErrorRamAddress_Tgl                = 0x3088,
            RootBaseAddressMetadata_Tgl               = 0x308C,
            RootStatus_Tgl                            = 0x3090,
        }
    }
}
