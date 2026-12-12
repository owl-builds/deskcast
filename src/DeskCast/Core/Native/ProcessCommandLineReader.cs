using System.Runtime.InteropServices;
using System.Text;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Native;

/// <summary>
/// Нативное чтение командной строки x64-процесса через PEB (без WMI).
/// </summary>
internal static class ProcessCommandLineReader
{
    private const int PebProcessParametersOffsetX64 = 0x20;
    private const int ProcessParametersCommandLineOffsetX64 = 0x70;
    private const int MaxCommandLineBytes = 32_768;

    public static string? TryReadCommandLine(uint pid, IAppLogger? logger = null)
    {
        if (!Environment.Is64BitProcess || pid == 0)
        {
            return null;
        }

        try
        {
            using SafeKernelHandle hProcess = NativeMethods.OpenProcess(
                NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION | NativeConstants.PROCESS_VM_READ,
                false,
                pid);

            if (hProcess.IsInvalid)
            {
                return null;
            }

            // Не читаем x64-смещения PEB у 32-битных (WoW64) процессов.
            if (!NativeMethods.IsWow64Process(hProcess, out bool isWow64) || isWow64)
            {
                return null;
            }

            var pbi = new PROCESS_BASIC_INFORMATION();
            int status = NativeMethods.NtQueryInformationProcess(
                hProcess,
                NativeConstants.ProcessBasicInformation,
                ref pbi,
                (uint)Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(),
                out _);

            if (status != 0 || pbi.PebBaseAddress == nint.Zero)
            {
                return null;
            }

            nint processParametersPtr = ReadIntPtr(hProcess, nint.Add(pbi.PebBaseAddress, PebProcessParametersOffsetX64));
            if (processParametersPtr == nint.Zero)
            {
                return null;
            }

            if (!TryReadUnicodeString(
                    hProcess,
                    nint.Add(processParametersPtr, ProcessParametersCommandLineOffsetX64),
                    out UNICODE_STRING cmdUnicode) ||
                cmdUnicode.Length == 0 ||
                cmdUnicode.Length > MaxCommandLineBytes ||
                cmdUnicode.Buffer == nint.Zero)
            {
                return null;
            }

            byte[] cmdBytes = new byte[cmdUnicode.Length];
            if (!NativeMethods.ReadProcessMemory(hProcess, cmdUnicode.Buffer, cmdBytes, cmdUnicode.Length, out nint bytesRead) ||
                bytesRead.ToInt64() <= 0)
            {
                return null;
            }

            int actualBytes = (int)Math.Min(cmdBytes.Length, bytesRead.ToInt64());
            return Encoding.Unicode.GetString(cmdBytes, 0, actualBytes).TrimEnd('\0');
        }
        catch (Exception ex)
        {
            logger?.Debug($"Не удалось прочитать командную строку PID {pid}: {ex.Message}");
            return null;
        }
    }

    private static nint ReadIntPtr(SafeKernelHandle hProcess, nint address)
    {
        byte[] buffer = new byte[8];
        if (!NativeMethods.ReadProcessMemory(hProcess, address, buffer, buffer.Length, out nint read) ||
            read.ToInt64() != 8)
        {
            return nint.Zero;
        }

        return (nint)BitConverter.ToInt64(buffer, 0);
    }

    private static bool TryReadUnicodeString(SafeKernelHandle hProcess, nint address, out UNICODE_STRING result)
    {
        int size = Marshal.SizeOf<UNICODE_STRING>();
        byte[] buffer = new byte[size];
        if (!NativeMethods.ReadProcessMemory(hProcess, address, buffer, size, out nint read) ||
            read.ToInt64() != size)
        {
            result = default;
            return false;
        }

        GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            result = Marshal.PtrToStructure<UNICODE_STRING>(handle.AddrOfPinnedObject());
            return true;
        }
        finally
        {
            handle.Free();
        }
    }
}
