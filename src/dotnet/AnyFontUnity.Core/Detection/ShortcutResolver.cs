using System.Runtime.InteropServices;
using System.Text;

namespace AnyFontUnity.Core.Detection;

/// <summary>
/// Resolves Windows shell shortcut (.lnk) files via COM IShellLinkW with full Unicode path support.
/// </summary>
public static class ShortcutResolver
{
    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private const uint SlgpRawPath = 0x4;
    private const int StgmRead = 0;
    private const int MaxPathLength = 4096;

    /// <summary>
    /// Attempts to resolve the target path of a Windows .lnk shortcut file.
    /// </summary>
    public static string? TryResolveShortcut(string lnkPath, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(lnkPath) || !File.Exists(lnkPath))
        {
            error = "Shortcut file does not exist.";
            return null;
        }

        object? shellLinkObj = null;
        try
        {
            Type? shellLinkType = Type.GetTypeFromCLSID(ClsidShellLink);
            if (shellLinkType is null)
            {
                error = "Windows ShellLink COM class is unavailable.";
                return null;
            }

            shellLinkObj = Activator.CreateInstance(shellLinkType);
            if (shellLinkObj is not IShellLinkW shellLink || shellLinkObj is not IPersistFile persistFile)
            {
                error = "Failed to acquire IShellLinkW/IPersistFile COM interfaces.";
                return null;
            }

            Marshal.ThrowExceptionForHR(persistFile.Load(lnkPath, StgmRead));

            var buffer = new StringBuilder(MaxPathLength);
            int hr = shellLink.GetPath(buffer, buffer.Capacity, IntPtr.Zero, 0);
            if (hr != 0 || buffer.Length == 0)
            {
                buffer.Clear();
                hr = shellLink.GetPath(buffer, buffer.Capacity, IntPtr.Zero, SlgpRawPath);
            }

            string target = buffer.ToString().Trim();
            if (hr != 0 || string.IsNullOrEmpty(target))
            {
                error = "Shortcut does not point to a file system target.";
                return null;
            }

            return Environment.ExpandEnvironmentVariables(target);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
        finally
        {
            if (shellLinkObj is not null && Marshal.IsComObject(shellLinkObj))
            {
                Marshal.FinalReleaseComObject(shellLinkObj);
            }
        }
    }

    internal static void CreateShortcut(string lnkPath, string targetPath, string? workingDirectory = null)
    {
        Exception? threadException = null;

        void Execute()
        {
            object? shellLinkObj = null;
            try
            {
                Type? shellLinkType = Type.GetTypeFromCLSID(ClsidShellLink)
                    ?? throw new InvalidOperationException("Windows ShellLink COM class is unavailable.");

                shellLinkObj = Activator.CreateInstance(shellLinkType);
                var shellLink = (IShellLinkW)shellLinkObj!;
                var persistFile = (IPersistFile)shellLinkObj!;

                Marshal.ThrowExceptionForHR(shellLink.SetPath(targetPath));
                string? workDir = workingDirectory ?? Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(workDir))
                {
                    Marshal.ThrowExceptionForHR(shellLink.SetWorkingDirectory(workDir));
                }

                Marshal.ThrowExceptionForHR(persistFile.Save(lnkPath, true));
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
            finally
            {
                if (shellLinkObj is not null && Marshal.IsComObject(shellLinkObj))
                {
                    Marshal.FinalReleaseComObject(shellLinkObj);
                }
            }
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            Execute();
        }
        else
        {
            var staThread = new Thread(Execute) { IsBackground = true };
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
            staThread.Join();
        }

        if (threadException is not null)
        {
            throw threadException;
        }
    }

    [ComImport]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        [PreserveSig]
        int GetClassID(out Guid pClassID);

        [PreserveSig]
        int IsDirty();

        [PreserveSig]
        int Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);

        [PreserveSig]
        int Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);

        [PreserveSig]
        int SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);

        [PreserveSig]
        int GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig]
        int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);

        [PreserveSig]
        int GetIDList(out IntPtr ppidl);

        [PreserveSig]
        int SetIDList(IntPtr pidl);

        [PreserveSig]
        int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);

        [PreserveSig]
        int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);

        [PreserveSig]
        int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);

        [PreserveSig]
        int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);

        [PreserveSig]
        int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);

        [PreserveSig]
        int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);

        [PreserveSig]
        int GetHotkey(out ushort pwHotkey);

        [PreserveSig]
        int SetHotkey(ushort wHotkey);

        [PreserveSig]
        int GetShowCmd(out int piShowCmd);

        [PreserveSig]
        int SetShowCmd(int iShowCmd);

        [PreserveSig]
        int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);

        [PreserveSig]
        int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);

        [PreserveSig]
        int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);

        [PreserveSig]
        int Resolve(IntPtr hwnd, uint fFlags);

        [PreserveSig]
        int SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
