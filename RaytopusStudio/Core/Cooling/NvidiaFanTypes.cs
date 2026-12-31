// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at https://mozilla.org/MPL/2.0/.
// Structure layouts from LibreHardwareMonitor (LibreHardwareMonitorLib/Interop/NvApi.cs), changed.
using System.Runtime.InteropServices;

namespace RaytopusStudio.Core.Cooling;

public sealed partial class NvidiaCooling
{
    const int MaxCoolers = 32;

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct CoolerStatusItem
    {
        public uint CoolerId, Rpm, MinLevel, MaxLevel, Level;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct CoolersStatus
    {
        public uint Version; public uint Count;
        public ulong R1, R2, R3, R4;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = MaxCoolers)] public CoolerStatusItem[] Items;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct CoolerControlItem
    {
        public uint CoolerId, Level, Mode; // 0 otomatik, 1 elle
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    struct CoolerControl
    {
        public uint Version; public uint Reserved; public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] Reserved2;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = MaxCoolers)] public CoolerControlItem[] Items;
    }
}
