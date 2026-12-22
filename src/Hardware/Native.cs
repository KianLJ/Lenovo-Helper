using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LenovoHelper.Hardware;

static unsafe class Native
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, void* input, int inputSize, void* output, int outputSize, out int returned, nint overlapped);

    public static SafeFileHandle OpenDevice(string path)
    {
        var handle = CreateFileW(path, 0xC0000000, 3, 0, 3, 0, 0);
        return handle.IsInvalid ? throw new Win32Exception() : handle;
    }

    public static bool TryIo<TIn, TOut>(SafeFileHandle device, uint code, TIn input, out TOut output) where TIn : unmanaged where TOut : unmanaged
    {
        TOut result = default;
        bool ok = DeviceIoControl(device, code, &input, sizeof(TIn), &result, sizeof(TOut), out _, 0);
        output = result;
        return ok;
    }
}
