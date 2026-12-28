using System.Runtime.InteropServices;
using System.Text;

namespace MultiPlayer.Engine.Mpv;

internal enum MpvFormat
{
    None = 0,
    String = 1,
    OsdString = 2,
    Flag = 3,
    Int64 = 4,
    Double = 5,
    Node = 6,
    NodeArray = 7,
    NodeMap = 8,
    ByteArray = 9
}

internal enum MpvEventId
{
    None = 0,
    Shutdown = 1,
    LogMessage = 2,
    GetPropertyReply = 3,
    SetPropertyReply = 4,
    CommandReply = 5,
    StartFile = 6,
    EndFile = 7,
    FileLoaded = 8,
    ClientMessage = 16,
    VideoReconfig = 17,
    AudioReconfig = 18,
    Seek = 20,
    PlaybackRestart = 21,
    PropertyChange = 22,
    QueueOverflow = 24,
    Hook = 25
}

public enum MpvEndFileReason
{
    Eof = 0,
    Stop = 2,
    Quit = 3,
    Error = 4,
    Redirect = 5
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEvent
{
    public MpvEventId EventId;
    public int Error;
    public ulong ReplyUserData;
    public nint Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventProperty
{
    public nint Name;
    public MpvFormat Format;
    public nint Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventEndFile
{
    public MpvEndFileReason Reason;
    public int Error;
    public long PlaylistEntryId;
    public long PlaylistInsertId;
    public int PlaylistInsertNumEntries;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventLogMessage
{
    public nint Prefix;
    public nint Level;
    public nint Text;
    public int LogLevel;
}

[StructLayout(LayoutKind.Explicit, Size = 16)]
internal struct MpvNode
{
    [FieldOffset(0)] public nint StringPtr;
    [FieldOffset(0)] public int Flag;
    [FieldOffset(0)] public long Int64;
    [FieldOffset(0)] public double Double;
    [FieldOffset(0)] public nint ListPtr;
    [FieldOffset(8)] public MpvFormat Format;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvNodeList
{
    public int Num;
    public nint Values;
    public nint Keys;
}

internal sealed class MpvSafeHandle : SafeHandle
{
    public MpvSafeHandle() : base(nint.Zero, ownsHandle: true) { }

    public MpvSafeHandle(nint handle) : base(nint.Zero, ownsHandle: true)
    {
        SetHandle(handle);
    }

    public override bool IsInvalid => handle == nint.Zero;

    protected override bool ReleaseHandle()
    {
        if (handle != nint.Zero)
        {
            MpvNative.mpv_terminate_destroy(handle);
            handle = nint.Zero;
        }

        return true;
    }
}

internal static partial class MpvNative
{
    private const string DllName = "libmpv-2.dll";

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint mpv_create();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_initialize(MpvSafeHandle ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_terminate_destroy(nint ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_wakeup(MpvSafeHandle ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint mpv_wait_event(MpvSafeHandle ctx, double timeout);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint mpv_error_string(int error);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_free(nint data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_request_log_messages(MpvSafeHandle ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string minLevel);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_option_string(
        MpvSafeHandle ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property_string(
        MpvSafeHandle ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property(
        MpvSafeHandle ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        nint data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint mpv_get_property_string(
        MpvSafeHandle ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_get_property(
        MpvSafeHandle ctx,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format,
        nint data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_observe_property(
        MpvSafeHandle ctx,
        ulong replyUserData,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        MpvFormat format);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command(MpvSafeHandle ctx, nint[] args);

    public static string GetErrorString(int errorCode)
    {
        nint ptr = mpv_error_string(errorCode);
        return ptr == nint.Zero ? $"mpv error {errorCode}" : Marshal.PtrToStringUTF8(ptr) ?? $"mpv error {errorCode}";
    }

    public static string? GetPropertyString(MpvSafeHandle ctx, string name)
    {
        nint ptr = mpv_get_property_string(ctx, name);
        if (ptr == nint.Zero)
            return null;
        try
        {
            return Marshal.PtrToStringUTF8(ptr);
        }
        finally
        {
            mpv_free(ptr);
        }
    }

    public static unsafe bool TryGetPropertyInt64(MpvSafeHandle ctx, string name, out long value)
    {
        long temp = 0;
        int err = mpv_get_property(ctx, name, MpvFormat.Int64, (nint)(&temp));
        value = temp;
        return err >= 0;
    }

    public static unsafe bool TryGetPropertyDouble(MpvSafeHandle ctx, string name, out double value)
    {
        double temp = 0;
        int err = mpv_get_property(ctx, name, MpvFormat.Double, (nint)(&temp));
        value = temp;
        return err >= 0;
    }

    public static unsafe bool TryGetPropertyFlag(MpvSafeHandle ctx, string name, out bool value)
    {
        int temp = 0;
        int err = mpv_get_property(ctx, name, MpvFormat.Flag, (nint)(&temp));
        value = temp != 0;
        return err >= 0;
    }

    public static unsafe int SetPropertyDouble(MpvSafeHandle ctx, string name, double value) =>
        mpv_set_property(ctx, name, MpvFormat.Double, (nint)(&value));

    public static unsafe int SetPropertyInt64(MpvSafeHandle ctx, string name, long value) =>
        mpv_set_property(ctx, name, MpvFormat.Int64, (nint)(&value));

    public static unsafe int SetPropertyFlag(MpvSafeHandle ctx, string name, bool value)
    {
        int flag = value ? 1 : 0;
        return mpv_set_property(ctx, name, MpvFormat.Flag, (nint)(&flag));
    }

    /// <summary>
    /// Sets a string-list property (such as "audio-files") using MPV_FORMAT_NODE_ARRAY,
    /// avoiding all option-string delimiter issues (commas, semicolons, '=', '%' in YouTube URLs).
    /// </summary>
    public static unsafe int SetPropertyStringArray(MpvSafeHandle ctx, string name, IReadOnlyList<string> items)
    {
        var allocatedStrings = new List<nint>(items.Count);
        nint valuesBuffer = nint.Zero;

        try
        {
            var nodes = new MpvNode[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(items[i]);
                nint mem = Marshal.AllocHGlobal(utf8.Length + 1);
                Marshal.Copy(utf8, 0, mem, utf8.Length);
                Marshal.WriteByte(mem, utf8.Length, 0);
                allocatedStrings.Add(mem);

                nodes[i] = new MpvNode
                {
                    StringPtr = mem,
                    Format = MpvFormat.String
                };
            }

            if (items.Count > 0)
            {
                int nodeSize = Marshal.SizeOf<MpvNode>();
                valuesBuffer = Marshal.AllocHGlobal(nodeSize * items.Count);
                for (int i = 0; i < items.Count; i++)
                {
                    Marshal.StructureToPtr(nodes[i], valuesBuffer + (i * nodeSize), false);
                }
            }

            var list = new MpvNodeList
            {
                Num = items.Count,
                Values = valuesBuffer,
                Keys = nint.Zero
            };

            var rootNode = new MpvNode
            {
                ListPtr = (nint)(&list),
                Format = MpvFormat.NodeArray
            };

            return mpv_set_property(ctx, name, MpvFormat.Node, (nint)(&rootNode));
        }
        finally
        {
            if (valuesBuffer != nint.Zero)
                Marshal.FreeHGlobal(valuesBuffer);
            foreach (nint ptr in allocatedStrings)
                Marshal.FreeHGlobal(ptr);
        }
    }

    public static int Command(MpvSafeHandle ctx, params string[] commandArgs)
    {
        var pointers = new nint[commandArgs.Length + 1];
        try
        {
            for (int i = 0; i < commandArgs.Length; i++)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(commandArgs[i]);
                nint mem = Marshal.AllocHGlobal(utf8.Length + 1);
                Marshal.Copy(utf8, 0, mem, utf8.Length);
                Marshal.WriteByte(mem, utf8.Length, 0);
                pointers[i] = mem;
            }

            pointers[^1] = nint.Zero;
            return mpv_command(ctx, pointers);
        }
        finally
        {
            for (int i = 0; i < commandArgs.Length; i++)
            {
                if (pointers[i] != nint.Zero)
                    Marshal.FreeHGlobal(pointers[i]);
            }
        }
    }
}
