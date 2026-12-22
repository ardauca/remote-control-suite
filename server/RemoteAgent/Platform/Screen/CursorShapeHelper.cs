using System.Runtime.InteropServices;

namespace RemoteAgent.Platform.Screen;

/// <summary>
/// Reads Win32 cursor visibility, normalized position, and cursor shape ID:
/// 0 = arrow, 1 = ibeam, 2 = hand, 3 = wait, 4 = resizeNS, 5 = resizeEW, 6 = crosshair.
/// </summary>
internal static class CursorShapeHelper
{
    public const byte ShapeArrow = 0;
    public const byte ShapeIBeam = 1;
    public const byte ShapeHand = 2;
    public const byte ShapeWait = 3;
    public const byte ShapeResizeNS = 4;
    public const byte ShapeResizeEW = 5;
    public const byte ShapeCrosshair = 6;

    private const int CursorShowing = 0x00000001;

    private const int IdcArrow = 32512;
    private const int IdcIBeam = 32513;
    private const int IdcWait = 32514;
    private const int IdcCross = 32515;
    private const int IdcSizeNS = 32645;
    private const int IdcSizeWE = 32644;
    private const int IdcHand = 32649;
    private const int IdcAppStarting = 32650;

    private static readonly Dictionary<IntPtr, byte> SystemCursorHandles = BuildCursorHandleMap();

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfoNative
    {
        public int CbSize;
        public int Flags;
        public IntPtr HCursor;
        public PointNative PtScreenPos;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorInfo(out CursorInfoNative pci);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

    private static Dictionary<IntPtr, byte> BuildCursorHandleMap()
    {
        var map = new Dictionary<IntPtr, byte>();
        TryRegister(map, IdcArrow, ShapeArrow);
        TryRegister(map, IdcIBeam, ShapeIBeam);
        TryRegister(map, IdcHand, ShapeHand);
        TryRegister(map, IdcWait, ShapeWait);
        TryRegister(map, IdcAppStarting, ShapeWait);
        TryRegister(map, IdcSizeNS, ShapeResizeNS);
        TryRegister(map, IdcSizeWE, ShapeResizeEW);
        TryRegister(map, IdcCross, ShapeCrosshair);
        return map;
    }

    private static void TryRegister(Dictionary<IntPtr, byte> map, int resourceId, byte shape)
    {
        try
        {
            var handle = LoadCursor(IntPtr.Zero, new IntPtr(resourceId));
            if (handle != IntPtr.Zero)
            {
                map[handle] = shape;
            }
        }
        catch
        {
            // Ignore in restricted/headless sessions
        }
    }

    public static (ushort NormX, ushort NormY, bool Visible, byte Shape) GetCursorState(
        int monitorX,
        int monitorY,
        int monitorWidth,
        int monitorHeight)
    {
        try
        {
            var ci = new CursorInfoNative { CbSize = Marshal.SizeOf<CursorInfoNative>() };
            if (!GetCursorInfo(out ci))
            {
                return (0, 0, false, ShapeArrow);
            }

            bool visible = (ci.Flags & CursorShowing) != 0;
            int relX = ci.PtScreenPos.X - monitorX;
            int relY = ci.PtScreenPos.Y - monitorY;

            ushort normX = monitorWidth > 0
                ? (ushort)Math.Clamp((relX * 65535.0) / monitorWidth, 0, 65535)
                : (ushort)0;
            ushort normY = monitorHeight > 0
                ? (ushort)Math.Clamp((relY * 65535.0) / monitorHeight, 0, 65535)
                : (ushort)0;

            byte shape = SystemCursorHandles.TryGetValue(ci.HCursor, out var mapped)
                ? mapped
                : ShapeArrow;

            return (normX, normY, visible, shape);
        }
        catch
        {
            return (0, 0, false, ShapeArrow);
        }
    }
}
