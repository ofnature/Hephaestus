using System;
using System.Runtime.InteropServices;

namespace Hephaestus.Services;

/// <summary>
/// How many PHYSICAL cores this machine has. .NET only reports the logical ones
/// (<see cref="Environment.ProcessorCount"/>), which is twice as many on most processors.
/// Fail-open: 0 = not known, and the caller falls back on the logical count.
/// </summary>
public static class CpuCores
{
    private const int RelationProcessorCore = 0;

    /// <summary>SYSTEM_LOGICAL_PROCESSOR_INFORMATION on x64: a mask, a relationship, and a 16-byte union.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        public nuint Mask;
        public int Relationship;
        public ulong UnionLow;
        public ulong UnionHigh;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformation([Out] Info[]? buffer, ref uint length);

    public static int Physical()
    {
        try
        {
            uint length = 0;
            GetLogicalProcessorInformation(null, ref length); // fails on purpose: it answers with the size it wants
            var size = (uint)Marshal.SizeOf<Info>();
            if (length == 0 || length % size != 0)
                return 0;

            var buffer = new Info[length / size];
            if (!GetLogicalProcessorInformation(buffer, ref length))
                return 0;

            var cores = 0;
            foreach (var entry in buffer)
            {
                if (entry.Relationship == RelationProcessorCore)
                    cores++;
            }

            return cores;
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
