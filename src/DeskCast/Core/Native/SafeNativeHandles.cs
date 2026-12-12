using Microsoft.Win32.SafeHandles;

namespace DeskCast.Core.Native;

/// <summary>
/// Безопасная обёртка над нативным дескриптором ядра (процесс, токен).
/// </summary>
internal sealed class SafeKernelHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private SafeKernelHandle() : base(ownsHandle: true)
    {
    }

    public SafeKernelHandle(nint handle, bool ownsHandle = true) : base(ownsHandle)
    {
        SetHandle(handle);
    }

    protected override bool ReleaseHandle()
    {
        return NativeMethods.CloseHandle(handle);
    }
}
