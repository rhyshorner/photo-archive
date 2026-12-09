using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Microsoft.Win32;

namespace PhotoArchive.AiEvaluation;

internal static class HardwareProbe
{
    public static async Task<object> ReadAsync(CancellationToken token)
    {
        var gpus = new List<object>();
        string? cpu = null;
        string? vendor = null;
        if (OperatingSystem.IsWindows())
        {
            using var processor = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            cpu = processor?.GetValue("ProcessorNameString") as string;
            vendor = processor?.GetValue("VendorIdentifier") as string;
            using var display = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var name in display?.GetSubKeyNames() ?? [])
            {
                if (name.Length != 4 || !name.All(char.IsAsciiDigit))
                    continue;
                using var driver = display!.OpenSubKey(name);
                if (driver?.GetValue("DriverDesc") is string description)
                    gpus.Add(new { Description = description, Manufacturer = driver.GetValue("ProviderName"),
                        Driver = driver.GetValue("DriverVersion") });
            }
        }
        var nvidia = await CaptureAsync("nvidia-smi",
            "--query-gpu=name,memory.total,memory.free,driver_version,compute_cap --format=csv", token);
        var memory = ReadMemory();
        return new
        {
            OperatingSystem = RuntimeInformation.OSDescription, Architecture = RuntimeInformation.OSArchitecture,
            Cpu = cpu, Manufacturer = vendor, EffectiveLogicalProcessors = Environment.ProcessorCount,
            PhysicalCores = OperatingSystem.IsWindows() ? PhysicalCores() : null,
            X86ProcessFeatures = X86Base.IsSupported ? new
            {
                SSE42 = Sse42.IsSupported, AVX = Avx.IsSupported, AVX2 = Avx2.IsSupported,
                AVX512F = Avx512F.IsSupported, FMA = Fma.IsSupported
            } : null,
            Memory = memory, DisplayDriverRegistry = gpus,
            NvidiaSmiDeviceReport = nvidia,
            SharedGpuMemory = (long?)null,
            AvailableBytesOnRepositoryVolume = AvailableStorage(),
            RuntimeOnPath = new { Ollama = OnPath("ollama"), LlamaServer = OnPath("llama-server"),
                OnnxRuntime = (bool?)null },
            DotNet = RuntimeInformation.FrameworkDescription,
            VerifiedInferenceBackend = (string?)null
        };
    }

    private static long? AvailableStorage()
    {
        var volume = Path.GetPathRoot(Directory.GetCurrentDirectory());
        if (volume is null)
            return null;
        try { return new DriveInfo(volume).AvailableFreeSpace; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool OnPath(string name)
    {
        var exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(folder => File.Exists(Path.Combine(folder.Trim('"'), exe)));
    }

    private static async Task<string?> CaptureAsync(string executable, string arguments, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var process = Process.Start(new ProcessStartInfo(executable, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (process is null)
                return null;
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
                var error = process.StandardError.ReadToEndAsync(deadline.Token);
                await process.WaitForExitAsync(deadline.Token);
                await error;
                return process.ExitCode == 0 ? (await output).Trim() : null;
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                    process.Kill();
                cancellation.ThrowIfCancellationRequested();
                return null;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static int? PhysicalCores()
    {
        uint length = 0;
        GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref length);
        if (length is < 8 or > 1024 * 1024)
            return null;
        var buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!GetLogicalProcessorInformationEx(0, buffer, ref length))
                return null;
            var cores = 0;
            for (var offset = 0; offset <= (int)length - 8;)
            {
                var size = Marshal.ReadInt32(buffer, offset + 4);
                if (size < 8 || size > length - offset)
                    return null;
                cores++;
                offset += size;
            }
            return cores;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static SystemMemory? ReadMemory()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        var installed = GetPhysicallyInstalledSystemMemory(out var kib) ? (ulong?)(kib * 1024) : null;
        return GlobalMemoryStatusEx(ref status) ? new(installed, status.TotalPhysical, status.AvailablePhysical) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint length);
}

internal sealed record SystemMemory(ulong? InstalledBytes, ulong AddressableBytes, ulong AvailableBytes);
internal sealed record MemoryEvidence(int Samples, ulong? LowestAvailableBytes, ulong? EstimatedPeakSystemUsedBytes);

internal sealed class MemorySampler : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly Task<MemoryEvidence> sample;

    public MemorySampler() => sample = SampleAsync();

    public async Task<MemoryEvidence> FinishAsync()
    {
        await stop.CancelAsync();
        return await sample;
    }

    private async Task<MemoryEvidence> SampleAsync()
    {
        var count = 0;
        ulong? low = null;
        ulong? total = null;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            do
            {
                if (HardwareProbe.ReadMemory() is { } memory)
                {
                    count++;
                    total = memory.AddressableBytes;
                    low = Math.Min(low ?? memory.AvailableBytes, memory.AvailableBytes);
                }
            } while (await timer.WaitForNextTickAsync(stop.Token));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        return new(count, low, total - low);
    }

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}
