using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace ScreenBeat;

record MouseCharge(int Percent, bool OnBattery, long ObservedAt);

sealed class MouseBattery : IDisposable
{
    static readonly Guid HidInterface = new("4d1e55b2-f16f-11cf-88cb-001111000030");
    readonly CancellationTokenSource stop = new();
    readonly Task reader;
    MouseCharge? current;

    public MouseBattery() => reader = Task.Run(() => Monitor(stop.Token));

    public MouseCharge? Current
    {
        get
        {
            var reading = Volatile.Read(ref current);
            return reading != null && Environment.TickCount64 - reading.ObservedAt < 45_000 ? reading : null;
        }
    }

    async Task Monitor(CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                foreach (var path in ReceiverPaths())
                {
                    using var handle = CreateFile(path, 0x80000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
                    if (handle.IsInvalid || !HidD_GetPreparsedData(handle, out var descriptor)) continue;
                    HidCaps caps;
                    int result;
                    try { result = HidP_GetCaps(descriptor, out caps); }
                    finally { HidD_FreePreparsedData(descriptor); }
                    if (result != 0x00110000 || caps.UsagePage != 0x000A || caps.InputLength < 5) continue;

                    using var stream = new FileStream(handle, FileAccess.Read, caps.InputLength, isAsync: true);
                    var report = new byte[caps.InputLength];
                    MouseCharge? previous = null;
                    while (await stream.ReadAsync(report.AsMemory(), cancellation) is var length && length > 0)
                    {
                        if (Decode(report.AsSpan(0, length), Environment.TickCount64) is not { } sample) continue;
                        if (sample.OnBattery && previous?.Percent == sample.Percent && previous.OnBattery)
                            Volatile.Write(ref current, sample);
                        previous = sample;
                        if (!sample.OnBattery && Volatile.Read(ref current) is { } recent)
                            Volatile.Write(ref current, recent with { OnBattery = false, ObservedAt = sample.ObservedAt });
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }

            try { await Task.Delay(TimeSpan.FromSeconds(4), cancellation); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
        }
    }

    public static MouseCharge? Decode(ReadOnlySpan<byte> report, long now)
    {
        // Xenta FA60 receiver input format documented by BatteryTray. The receiver pushes these reports.
        if (report.Length < 5 || report[0] != 3 || report[1] == 0
            || report[2] is not (0x40 or 0x41 or 0x43) || report[3] is not (1 or 2 or 3)) return null;
        int percent = report[1] == 0x10 ? report[4] * 10 : report[4];
        return percent <= 100 ? new MouseCharge(percent, report[3] == 1, now) : null;
    }

    static string[] ReceiverPaths()
    {
        var guid = HidInterface;
        if (CM_Get_Device_Interface_List_Size(out uint size, ref guid, null, 0) != 0 || size <= 1) return [];
        var buffer = new char[size];
        if (CM_Get_Device_Interface_List(ref guid, null, buffer, size, 0) != 0) return [];
        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(path => path.Contains("vid_1d57&pid_fa60&mi_02", StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    public void Dispose()
    {
        stop.Cancel();
        _ = reader.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    struct HidCaps
    {
        [FieldOffset(2)] public ushort UsagePage;
        [FieldOffset(4)] public ushort InputLength;
    }

    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW", CharSet = CharSet.Unicode)]
    static extern uint CM_Get_Device_Interface_List_Size(out uint size, ref Guid guid, string? device, uint flags);
    [DllImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_ListW", CharSet = CharSet.Unicode)]
    static extern uint CM_Get_Device_Interface_List(ref Guid guid, string? device, [Out] char[] buffer, uint size, uint flags);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr descriptor);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_FreePreparsedData(IntPtr descriptor);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr descriptor, out HidCaps caps);
}
