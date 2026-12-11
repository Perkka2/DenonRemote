using System.Runtime.InteropServices;

namespace DenonRemote.Tray.Mac;

/// <summary>
/// Just enough of the Objective-C runtime to call AppKit from C#: look a class or a
/// selector up by name, and send a message. Each <c>Send</c> overload is one argument
/// shape, because the call has to be laid out exactly as the method expects.
/// </summary>
internal static class ObjC
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";

    [DllImport(Lib)] private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Lib)] private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Lib)] public static extern IntPtr objc_allocateClassPair(IntPtr super, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, nint extra);
    [DllImport(Lib)] public static extern void objc_registerClassPair(IntPtr cls);
    [DllImport(Lib)] public static extern bool class_addMethod(IntPtr cls, IntPtr sel, IntPtr imp, [MarshalAs(UnmanagedType.LPUTF8Str)] string types);
    [DllImport("/usr/lib/libSystem.dylib")] public static extern IntPtr dlopen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, IntPtr a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, IntPtr a, IntPtr b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, IntPtr a, IntPtr b, IntPtr c, IntPtr d);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, IntPtr a, IntPtr b, double c, IntPtr d);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, double a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, double a, double b);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, double a, double b, double c, IntPtr d, IntPtr e);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, [MarshalAs(UnmanagedType.LPUTF8Str)] string a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, byte[] a, nint length);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, IntPtr[] a, nint count);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, Rect a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr o, IntPtr sel, Size a);
    [DllImport(Lib, EntryPoint = "objc_msgSend")] public static extern double SendDouble(IntPtr o, IntPtr sel);

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect(double x, double y, double w, double h) { public double X = x, Y = y, W = w, H = h; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Size(double w, double h) { public double W = w, H = h; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void Callback(IntPtr self, IntPtr sel, IntPtr sender);

    public static IntPtr Cls(string name) => objc_getClass(name);
    public static IntPtr Sel(string name) => sel_registerName(name);
    public static IntPtr Str(string text) => Send(Cls("NSString"), Sel("stringWithUTF8String:"), text);
    public static IntPtr Yes => 1;
    public static IntPtr No => 0;
    public static IntPtr Flag(bool on) => on ? 1 : 0;

    public static string? Text(IntPtr nsString) =>
        nsString == 0 ? null : Marshal.PtrToStringUTF8(Send(nsString, Sel("UTF8String")));

    public static IntPtr Array(params IntPtr[] items) =>
        Send(Cls("NSArray"), Sel("arrayWithObjects:count:"), items, items.Length);

    /// <summary>An NSImage from picture bytes, or zero when they are not a picture.</summary>
    public static IntPtr Image(byte[] bytes)
    {
        var data = Send(Cls("NSData"), Sel("dataWithBytes:length:"), bytes, bytes.Length);
        var image = Send(Send(Cls("NSImage"), Sel("alloc")), Sel("initWithData:"), data);
        return image == 0 ? 0 : Send(image, Sel("autorelease"));
    }

    /// <summary>One of the system's own symbols, such as "play.fill".</summary>
    public static IntPtr Symbol(string name) =>
        Send(Cls("NSImage"), Sel("imageWithSystemSymbolName:accessibilityDescription:"), Str(name), IntPtr.Zero);
}
