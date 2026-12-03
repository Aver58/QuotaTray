using System.Runtime.InteropServices;

namespace CodexQuotaTray;

internal sealed class StartupShortcut(string startupDirectory, string? executable)
{
    private const string Name = "CodexQuotaTray.lnk";
    private readonly string? _path = string.IsNullOrEmpty(startupDirectory) ? null : Path.Combine(startupDirectory, Name);

    internal bool IsEnabled => File.Exists(_path);

    internal void SetEnabled(bool enabled)
    {
        var path = _path ?? throw new IOException("无法找到当前用户的启动文件夹。");
        if (!enabled)
        {
            File.Delete(path);
            return;
        }

        if (string.IsNullOrEmpty(executable) || !File.Exists(executable))
            throw new IOException("无法找到额度组件的程序文件。");

        var folder = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Prepare the link outside the Startup folder before moving it into place.
        var temporary = Path.Combine(folder.Parent?.FullName ?? folder.FullName, $".QuotaTray-{Guid.NewGuid():N}.lnk");
        try
        {
            SaveLink(temporary, executable);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static readonly Guid ShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid ShellLinkW = new("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid PersistFile = new("0000010B-0000-0000-C000-000000000046");

    // Slots declared in the Windows SDK's IShellLinkW, IPersistFile and IUnknown interfaces.
    private const int QueryInterfaceSlot = 0, ReleaseSlot = 2;
    private const int SetWorkingDirectorySlot = 9, SetPathSlot = 20, SaveSlot = 6;
    private const uint ApartmentThreaded = 2, InProcessServer = 1;

    private static unsafe void SaveLink(string path, string executable)
    {
        Marshal.ThrowExceptionForHR(CoInitializeEx(0, ApartmentThreaded));
        try
        {
            Marshal.ThrowExceptionForHR(CoCreateInstance(in ShellLink, 0, InProcessServer, in ShellLinkW, out var link));
            try
            {
                var methods = *(nint**)link;
                var setPath = (delegate* unmanaged[Stdcall]<nint, char*, int>)methods[SetPathSlot];
                var setDirectory = (delegate* unmanaged[Stdcall]<nint, char*, int>)methods[SetWorkingDirectorySlot];
                fixed (char* target = executable, directory = Path.GetDirectoryName(executable))
                {
                    Marshal.ThrowExceptionForHR(setPath(link, target));
                    Marshal.ThrowExceptionForHR(setDirectory(link, directory));
                }

                var persistId = PersistFile;
                nint persist;
                var query = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)methods[QueryInterfaceSlot];
                Marshal.ThrowExceptionForHR(query(link, &persistId, &persist));
                try
                {
                    var save = (delegate* unmanaged[Stdcall]<nint, char*, int, int>)(*(nint**)persist)[SaveSlot];
                    fixed (char* file = path)
                        Marshal.ThrowExceptionForHR(save(persist, file, 0));
                }
                finally
                {
                    Release(persist);
                }
            }
            finally
            {
                Release(link);
            }
        }
        finally
        {
            CoUninitialize();
        }
    }

    private static unsafe void Release(nint instance)
    {
        var release = (delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)instance)[ReleaseSlot];
        release(instance);
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint mode);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);
}
