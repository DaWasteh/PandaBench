using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace PandaBench.App.Interop;

internal static class NativeIconHelper
{
    private const int ImageIcon = 1;
    private const int IconSmall = 0;
    private const int IconBig = 1;
    private const int WmSetIcon = 0x0080;

    private const int SmCxIcon = 11;
    private const int SmCyIcon = 12;
    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeFallback = 19;

    private static readonly IntPtr IdiApplication = new(32512);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImageW(IntPtr hInst, IntPtr name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconFromResourceEx(byte[] pbIconBits, uint cbIconBits, bool fIcon, uint dwVersion, int cxDesired, int cyDesired, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void SetAppUserModelId(string appId)
    {
        try
        {
            _ = SetCurrentProcessExplicitAppUserModelID(appId);
        }
        catch
        {
            // Non-fatal on unsupported platforms/environments.
        }
    }

    public static (IntPtr SmallIcon, IntPtr BigIcon) ApplyWindowIcons(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return (IntPtr.Zero, IntPtr.Zero);
        }

        var cxSmall = Math.Max(16, GetSystemMetrics(SmCxSmIcon));
        var cySmall = Math.Max(16, GetSystemMetrics(SmCySmIcon));
        var cxBig = Math.Max(32, GetSystemMetrics(SmCxIcon));
        var cyBig = Math.Max(32, GetSystemMetrics(SmCyIcon));

        var smallIcon = IntPtr.Zero;
        var bigIcon = IntPtr.Zero;

        if (!IsDotNetHostProcess())
        {
            var hMod = GetModuleHandleW(null);
            if (hMod != IntPtr.Zero)
            {
                smallIcon = LoadImageW(hMod, IdiApplication, ImageIcon, cxSmall, cySmall, 0);
                bigIcon = LoadImageW(hMod, IdiApplication, ImageIcon, cxBig, cyBig, 0);
            }
        }

        if (smallIcon == IntPtr.Zero || bigIcon == IntPtr.Zero)
        {
            var exeCandidate = ResolveAppExePath();
            if (!string.IsNullOrWhiteSpace(exeCandidate) && File.Exists(exeCandidate))
            {
                if (ExtractIconExW(exeCandidate, 0, out var extBig, out var extSmall, 1) > 0)
                {
                    if (smallIcon == IntPtr.Zero)
                    {
                        smallIcon = extSmall;
                    }
                    else if (extSmall != IntPtr.Zero)
                    {
                        DestroyIcon(extSmall);
                    }

                    if (bigIcon == IntPtr.Zero)
                    {
                        bigIcon = extBig;
                    }
                    else if (extBig != IntPtr.Zero)
                    {
                        DestroyIcon(extBig);
                    }
                }
            }
        }

        if (smallIcon == IntPtr.Zero)
        {
            smallIcon = CreateIconFromEmbeddedPackUri(cxSmall, cySmall);
        }

        if (bigIcon == IntPtr.Zero)
        {
            bigIcon = CreateIconFromEmbeddedPackUri(cxBig, cyBig);
        }

        if (smallIcon != IntPtr.Zero)
        {
            SendMessageW(hwnd, WmSetIcon, new IntPtr(IconSmall), smallIcon);
        }

        if (bigIcon != IntPtr.Zero)
        {
            SendMessageW(hwnd, WmSetIcon, new IntPtr(IconBig), bigIcon);
        }

        return (smallIcon, bigIcon);
    }

    public static void ApplyImmersiveDarkTitleBar(IntPtr hwnd, bool isDark)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var useDark = isDark ? 1 : 0;
            var hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
            if (hr != 0)
            {
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeFallback, ref useDark, sizeof(int));
            }
        }
        catch
        {
            // Ignore on older Windows builds without DWM dark title bar attribute.
        }
    }

    private static bool IsDotNetHostProcess()
    {
        var procPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(procPath))
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(procPath);
        return string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveAppExePath()
    {
        if (!IsDotNetHostProcess() && !string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            return Environment.ProcessPath;
        }

        var candidate = Path.Combine(AppContext.BaseDirectory, "PandaBench.App.exe");
        if (File.Exists(candidate))
        {
            return candidate;
        }

        var friendlyCandidate = Path.Combine(AppContext.BaseDirectory, "PandaBench.exe");
        return File.Exists(friendlyCandidate) ? friendlyCandidate : null;
    }

    private static IntPtr CreateIconFromEmbeddedPackUri(int desiredWidth, int desiredHeight)
    {
        try
        {
            var streamInfo = Application.GetResourceStream(
                new Uri("pack://application:,,,/PandaBench.App;component/assets/PandaBench.ico", UriKind.Absolute));
            if (streamInfo?.Stream is null)
            {
                return IntPtr.Zero;
            }

            using var ms = new MemoryStream();
            streamInfo.Stream.CopyTo(ms);
            var icoBytes = ms.ToArray();
            if (icoBytes.Length < 22)
            {
                return IntPtr.Zero;
            }

            var reserved = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(0, 2));
            var type = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(2, 2));
            var count = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(4, 2));
            if (reserved != 0 || type != 1 || count == 0 || icoBytes.Length < 6 + count * 16)
            {
                return IntPtr.Zero;
            }

            var bestIdx = -1;
            var bestScore = int.MaxValue;
            var bestSize = 0;
            var bestOffset = 0;

            for (var i = 0; i < count; i++)
            {
                var entryOffset = 6 + i * 16;
                int width = icoBytes[entryOffset];
                if (width == 0) width = 256;
                var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(entryOffset + 6, 2));
                var bytesInRes = BinaryPrimitives.ReadInt32LittleEndian(icoBytes.AsSpan(entryOffset + 8, 4));
                var imgOffset = BinaryPrimitives.ReadInt32LittleEndian(icoBytes.AsSpan(entryOffset + 12, 4));

                if (bytesInRes <= 0 || imgOffset < 0 || imgOffset + bytesInRes > icoBytes.Length)
                {
                    continue;
                }

                // Prefer exact match or smallest entry >= desiredWidth, highest bpp tie-break.
                var penalty = width >= desiredWidth
                    ? (width - desiredWidth) * 100
                    : (desiredWidth - width) * 1000 + 50_000;
                penalty -= Math.Min(bitCount, (ushort)32);

                if (penalty < bestScore)
                {
                    bestScore = penalty;
                    bestIdx = i;
                    bestSize = bytesInRes;
                    bestOffset = imgOffset;
                }
            }

            if (bestIdx < 0)
            {
                return IntPtr.Zero;
            }

            var slice = new byte[bestSize];
            Buffer.BlockCopy(icoBytes, bestOffset, slice, 0, bestSize);
            return CreateIconFromResourceEx(slice, (uint)slice.Length, fIcon: true, 0x00030000, desiredWidth, desiredHeight, 0);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }
}
