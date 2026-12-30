using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32.SafeHandles;

namespace KinPulse.App.Services;

/// <summary>
/// MSI-Afterburner-style silent CPU temperature sensor bridge:
/// - Runs headless via `KinPulse.App.exe --sensor-daemon` (zero WPF windows/resources).
/// - Elevated once via Windows Task Scheduler (`CoreKin\KinPulseSensor`) so sign-in has zero UAC popups.
/// - Exposes a user-SID-isolated, medium-integrity named pipe (`CoreKin.KinPulse.SensorV1`)
///   so unelevated KinPulse (and KinBar Full Diagnostics) read exact Ryzen/Intel CPU package temps.
/// - 0% idle CPU: hardware sensors are polled strictly on demand (cached 1.2s).
/// </summary>
public static class PawnIoSensorBridge
{
    public const string PipeName = "CoreKin.KinPulse.SensorV1";
    public const string TaskName = @"CoreKin\KinPulseSensor";
    public const string PinnedPawnIoSetupSha256 = "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032";
    private const string DaemonMutexName = @"Local\CoreKin.KinPulse.SensorDaemon";
    private const string FullPipePath = @"\\.\pipe\" + PipeName;

    public static string BundledPawnIoSetupPath =>
        Path.Combine(AppContext.BaseDirectory, "redist", "PawnIO_setup.exe");

    public static bool HasBundledPawnIoSetup() => File.Exists(BundledPawnIoSetupPath);

    public static bool NeedsSensorSetup() =>
        (!IsPawnIoInstalled() && HasBundledPawnIoSetup()) ||
        (IsPawnIoInstalled() && !IsTaskInstalled());

    private const uint PIPE_ACCESS_DUPLEX = 0x00000003;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    private const uint PIPE_TYPE_BYTE = 0x00000000;
    private const uint PIPE_READMODE_BYTE = 0x00000000;
    private const uint PIPE_WAIT = 0x00000000;
    private const uint PIPE_UNLIMITED_INSTANCES = 255;
    private const uint SDDL_REVISION_1 = 1;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    public static bool IsPawnIoInstalled()
    {
        try
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return File.Exists(Path.Combine(pf, "PawnIO", "PawnIOLib.dll"));
        }
        catch
        {
            return false;
        }
    }

    public static bool IsDaemonAlive()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
            client.Connect(80);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsTaskInstalled()
    {
        if (IsDaemonAlive()) return true;
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{TaskName}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            p.WaitForExit(3000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static double? TryQueryCpuTempC()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
            client.Connect(120);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), 64, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, false, 128, leaveOpen: true);
            writer.WriteLine("TEMP");
            string? line = reader.ReadLine();
            if (string.IsNullOrWhiteSpace(line)) return null;
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.TryGetProperty("cpuTempC", out var el) && el.ValueKind == JsonValueKind.Number)
            {
                double val = el.GetDouble();
                if (double.IsFinite(val) && val is >= 10 and <= 125) return val;
            }
        }
        catch { }
        return null;
    }

    public static bool SendExitSignal()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
            client.Connect(250);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), 64, leaveOpen: true) { AutoFlush = true };
            writer.WriteLine("EXIT");
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool InstallAndStartTask(out string error) => LaunchElevatedSetup(out error);

    public static bool LaunchElevatedSetup(out string error)
    {
        error = string.Empty;
        try
        {
            string exePath = Path.Combine(AppContext.BaseDirectory, "KinPulse.App.exe");
            if (!File.Exists(exePath))
            {
                error = "KinPulse.App.exe was not found.";
                return false;
            }

            string userSid = WindowsIdentity.GetCurrent().User?.Value
                ?? throw new InvalidOperationException("Unable to determine current Windows user SID.");

            var psi = new ProcessStartInfo(exePath, $"--setup-sensor --user-sid {userSid}")
            {
                Verb = "runas",
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                error = "Could not start the elevated sensor setup.";
                return false;
            }
            proc.WaitForExit();
            if (proc.ExitCode != 0)
            {
                error = $"Sensor setup exited with code {proc.ExitCode}.";
                return false;
            }

            for (int i = 0; i < 25; i++)
            {
                if (IsDaemonAlive()) return true;
                Thread.Sleep(150);
            }
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            error = "Administrator permission was cancelled.";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static int RunElevatedSetup(string[] args)
    {
        string? xmlPath = null;
        try
        {
            string? requestedSid = null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--user-sid", StringComparison.OrdinalIgnoreCase))
                {
                    requestedSid = args[i + 1];
                    break;
                }
            }

            string targetSid = !string.IsNullOrWhiteSpace(requestedSid)
                ? new SecurityIdentifier(requestedSid).Value
                : (WindowsIdentity.GetCurrent().User?.Value
                    ?? throw new InvalidOperationException("Unable to determine current Windows user SID."));

            if (!IsPawnIoInstalled())
            {
                string setupPath = BundledPawnIoSetupPath;
                if (!File.Exists(setupPath)) return 2;

                string actualHash;
                using (var fs = File.OpenRead(setupPath))
                    actualHash = Convert.ToHexString(SHA256.HashData(fs));
                if (!string.Equals(actualHash, PinnedPawnIoSetupSha256, StringComparison.OrdinalIgnoreCase))
                    return 3;

                var installPsi = new ProcessStartInfo(setupPath, "-install -silent")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(setupPath)!
                };
                using var installProc = Process.Start(installPsi);
                if (installProc is null) return 4;
                if (!installProc.WaitForExit(120_000)) return 4;
                if (installProc.ExitCode is not (0 or 3010)) return 4;
                if (!IsPawnIoInstalled()) return 4;
            }

            string exePath = Path.Combine(AppContext.BaseDirectory, "KinPulse.App.exe");
            if (!File.Exists(exePath)) return 5;

            string escapedExe = SecurityElement.Escape(exePath)!;
            string escapedDir = SecurityElement.Escape(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))!;
            string escapedSid = SecurityElement.Escape(targetSid)!;

            string xml = $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Author>CoreKin Technologies</Author>
    <Description>Silent PawnIO CPU temperature sensor helper for KinPulse and KinBar.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{escapedSid}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{escapedSid}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>true</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>{escapedExe}</Command>
      <Arguments>--sensor-daemon</Arguments>
      <WorkingDirectory>{escapedDir}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
""";
            xmlPath = Path.Combine(Path.GetTempPath(), $"kinpulse-sensor-{Guid.NewGuid():N}.xml");
            File.WriteAllText(xmlPath, xml, Encoding.Unicode);

            var createPsi = new ProcessStartInfo("schtasks.exe", $"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var createProc = Process.Start(createPsi))
            {
                if (createProc is null) return 5;
                createProc.WaitForExit(30_000);
                if (createProc.ExitCode != 0) return 5;
            }

            var runPsi = new ProcessStartInfo("schtasks.exe", $"/Run /TN \"{TaskName}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var runProc = Process.Start(runPsi))
            {
                runProc?.WaitForExit(15_000);
            }

            return 0;
        }
        catch
        {
            return 1;
        }
        finally
        {
            if (xmlPath is not null)
                try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
        }
    }

    public static bool UninstallTask(out string error)
    {
        error = string.Empty;
        try
        {
            SendExitSignal();
            var psi = new ProcessStartInfo("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F")
            {
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                error = "Could not remove the scheduled task.";
                return false;
            }
            proc.WaitForExit();
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            error = "Administrator permission was cancelled.";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static int RunDaemon()
    {
        using var single = new Mutex(true, DaemonMutexName, out bool isOwner);
        if (!isOwner) return 0;

        Computer? computer = null;
        try
        {
            computer = new Computer { IsCpuEnabled = true };
            computer.Open();

            string userSid = WindowsIdentity.GetCurrent().User?.Value ?? "OW";
            // Grant full access ONLY to the current user SID, with a Medium Mandatory Integrity label
            // so unelevated KinPulse/KinBar processes of the same user can connect without UAC.
            string sddl = $"D:(A;;GA;;;{userSid})S:(ML;;NW;;;ME)";

            long cacheExpiresTick = 0;
            double? cachedTemp = null;
            bool running = true;

            while (running)
            {
                using var server = CreateMediumIntegrityPipeServer(sddl);
                if (server is null)
                {
                    Thread.Sleep(500);
                    continue;
                }

                try
                {
                    server.WaitForConnection();
                    using var reader = new StreamReader(server, Encoding.UTF8, false, 128, leaveOpen: true);
                    using var writer = new StreamWriter(server, new UTF8Encoding(false), 128, leaveOpen: true) { AutoFlush = true };

                    string? cmd = reader.ReadLine()?.Trim();
                    if (string.Equals(cmd, "EXIT", StringComparison.OrdinalIgnoreCase))
                    {
                        running = false;
                        break;
                    }

                    if (string.Equals(cmd, "TEMP", StringComparison.OrdinalIgnoreCase))
                    {
                        long now = Environment.TickCount64;
                        if (now >= cacheExpiresTick)
                        {
                            cacheExpiresTick = now + 1200;
                            cachedTemp = ReadBestCpuTemp(computer);
                        }
                        string payload = cachedTemp.HasValue
                            ? $"{{\"cpuTempC\":{cachedTemp.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}}}"
                            : "{\"cpuTempC\":null}";
                        writer.WriteLine(payload);
                    }
                }
                catch { }
            }
            return 0;
        }
        catch
        {
            return 1;
        }
        finally
        {
            try { computer?.Close(); } catch { }
            try { single.ReleaseMutex(); } catch { }
        }
    }

    private static double? ReadBestCpuTemp(Computer computer)
    {
        double? tctlOrTdie = null;
        double? packageTemp = null;
        double? fallbackMax = null;

        foreach (var hw in computer.Hardware)
        {
            if (hw.HardwareType != HardwareType.Cpu) continue;
            hw.Update();
            foreach (var sensor in hw.Sensors)
            {
                if (sensor.SensorType != SensorType.Temperature || sensor.Value is not float raw) continue;
                if (!float.IsFinite(raw) || raw < 10f || raw > 125f) continue;

                string name = sensor.Name ?? string.Empty;
                if (name.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Tdie", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Tctl", StringComparison.OrdinalIgnoreCase))
                {
                    if (tctlOrTdie is null || raw > tctlOrTdie) tctlOrTdie = raw;
                }
                else if (name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                {
                    if (packageTemp is null || raw > packageTemp) packageTemp = raw;
                }
                else if (fallbackMax is null || raw > fallbackMax)
                {
                    fallbackMax = raw;
                }
            }
        }

        return tctlOrTdie ?? packageTemp ?? fallbackMax;
    }

    private static NamedPipeServerStream? CreateMediumIntegrityPipeServer(string sddl)
    {
        IntPtr pSd = IntPtr.Zero;
        try
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SDDL_REVISION_1, out pSd, out _))
                return null;

            var sa = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                lpSecurityDescriptor = pSd,
                bInheritHandle = false
            };

            IntPtr hPipe = CreateNamedPipeW(
                FullPipePath,
                PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED,
                PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT,
                PIPE_UNLIMITED_INSTANCES,
                512,
                512,
                0,
                ref sa);

            if (hPipe == IntPtr.Zero || hPipe == INVALID_HANDLE_VALUE)
                return null;

            var safeHandle = new SafePipeHandle(hPipe, ownsHandle: true);
            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, safeHandle);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (pSd != IntPtr.Zero) LocalFree(pSd);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bInheritHandle;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSDRevision,
        out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateNamedPipeW(
        string lpName,
        uint dwOpenMode,
        uint dwPipeMode,
        uint nMaxInstances,
        uint nOutBufferSize,
        uint nInBufferSize,
        uint nDefaultTimeOut,
        ref SECURITY_ATTRIBUTES lpSecurityAttributes);
}
