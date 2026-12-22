using System.Runtime.InteropServices;

namespace AgentSessionMonitor.Core;

internal static class VsCodeDatabase
{
    internal static byte[]? ReadIndex(string path)
    {
        IntPtr database = IntPtr.Zero;
        IntPtr statement = IntPtr.Zero;
        try
        {
            // Read-only mode also reads committed WAL data without copying or modifying the database.
            Check(sqlite3_open_v2(path, out database, 1, IntPtr.Zero));
            Check(sqlite3_busy_timeout(database, 100));
            Check(sqlite3_prepare_v2(database,
                "SELECT value FROM ItemTable WHERE key = 'chat.ChatSessionStore.index'", -1, out statement, IntPtr.Zero));
            var result = sqlite3_step(statement);
            if (result == 101)
                return null;
            if (result != 100)
                Check(result);
            var length = sqlite3_column_bytes(statement, 0);
            if (length <= 0 || length > 8 * 1024 * 1024)
                throw new InvalidDataException("VS Code's chat index has an invalid size.");
            var bytes = new byte[length];
            Marshal.Copy(sqlite3_column_blob(statement, 0), bytes, 0, length);
            return bytes;
        }
        finally
        {
            if (statement != IntPtr.Zero)
                sqlite3_finalize(statement);
            if (database != IntPtr.Zero)
                sqlite3_close_v2(database);
        }
    }

    private static void Check(int result)
    {
        if (result != 0)
            throw new IOException($"Cannot read VS Code's chat index (SQLite error {result}).");
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        out IntPtr database, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_busy_timeout(IntPtr database, int milliseconds);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
        int length, out IntPtr statement, IntPtr tail);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr statement, int column);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_blob(IntPtr statement, int column);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close_v2(IntPtr database);
}
