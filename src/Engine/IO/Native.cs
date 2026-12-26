using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SciRescue.Engine.IO;

static unsafe partial class Native
{
    public const uint GenericRead = 0x80000000;
    public const uint ShareAll = 7;
    public const uint OpenExisting = 3;
    public const uint NoBuffering = 0x20000000;

    public const uint GetDriveGeometryEx = 0x000700A0;
    public const uint GetDriveLayoutEx = 0x00070050;
    public const uint GetLengthInfo = 0x0007405C;
    public const uint StorageQueryProperty = 0x002D1400;
    public const uint StorageGetDeviceNumber = 0x002D1080;
    public const uint VolumeGetDiskExtents = 0x00560000;
    public const uint AllowExtendedDasdIo = 0x00090083;
    public const uint SetSparse = 0x000900C4;

    [LibraryImport("kernel32", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadFile(SafeFileHandle file, byte* buffer, uint count, out uint read, NativeOverlapped* overlapped);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeviceIoControl(SafeFileHandle device, uint code, void* input, uint inputSize, void* output, uint outputSize, out uint returned, nint overlapped);

    [LibraryImport("kernel32", EntryPoint = "GetVolumeInformationW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetVolumeInformation(string root, char* name, uint nameSize, out uint serial, out uint maxComponent, out uint flags, char* fileSystem, uint fileSystemSize);

    [LibraryImport("kernel32", EntryPoint = "GetVolumePathNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetVolumePathName(string file, char* root, uint size);

    [LibraryImport("kernel32", EntryPoint = "GetVolumeNameForVolumeMountPointW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetVolumeNameForVolumeMountPoint(string mount, char* name, uint size);

    [LibraryImport("kernel32")]
    public static partial uint SetThreadExecutionState(uint flags);

    public static SafeFileHandle Open(string path, uint access, uint flags = 0) =>
        CreateFile(path, access, ShareAll, 0, OpenExisting, flags, 0);

    public static byte[]? Query(SafeFileHandle device, uint code, ReadOnlySpan<byte> input, int outputSize)
    {
        var output = new byte[outputSize];
        fixed (byte* i = input)
        fixed (byte* o = output)
        {
            if (!DeviceIoControl(device, code, i, (uint)input.Length, o, (uint)outputSize, out var n, 0)) return null;
            return output[..(int)n];
        }
    }

    public static (string Label, string FileSystem, uint Serial)? VolumeInfo(string root)
    {
        char* name = stackalloc char[261];
        char* fs = stackalloc char[261];
        return GetVolumeInformation(root, name, 261, out var serial, out _, out _, fs, 261)
            ? (new string(name), new string(fs), serial)
            : null;
    }

    public static string? VolumeDevicePath(string anyPath)
    {
        char* root = stackalloc char[1024];
        char* volume = stackalloc char[128];
        if (!GetVolumePathName(anyPath, root, 1024)) return null;
        return GetVolumeNameForVolumeMountPoint(new string(root), volume, 128) ? new string(volume).TrimEnd('\\') : null;
    }
}
