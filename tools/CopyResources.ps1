# Copies the icon and version resources of one EXE into another.
param([Parameter(Mandatory=$true)][string]$From, [Parameter(Mandatory=$true)][string]$To)
$ErrorActionPreference = 'Stop'
Add-Type @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class ResourceCopy
{
    delegate bool NameProc(IntPtr module, IntPtr type, IntPtr name, IntPtr state);
    delegate bool LangProc(IntPtr module, IntPtr type, IntPtr name, ushort language, IntPtr state);
    [DllImport("kernel32", SetLastError=true, CharSet=CharSet.Unicode)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
    [DllImport("kernel32")] static extern bool FreeLibrary(IntPtr module);
    [DllImport("kernel32")] static extern bool EnumResourceNames(IntPtr module, IntPtr type, NameProc callback, IntPtr state);
    [DllImport("kernel32")] static extern bool EnumResourceLanguages(IntPtr module, IntPtr type, IntPtr name, LangProc callback, IntPtr state);
    [DllImport("kernel32")] static extern IntPtr FindResourceEx(IntPtr module, IntPtr type, IntPtr name, ushort language);
    [DllImport("kernel32")] static extern IntPtr LoadResource(IntPtr module, IntPtr resource);
    [DllImport("kernel32")] static extern IntPtr LockResource(IntPtr data);
    [DllImport("kernel32")] static extern uint SizeofResource(IntPtr module, IntPtr resource);
    [DllImport("kernel32", SetLastError=true, CharSet=CharSet.Unicode)] static extern IntPtr BeginUpdateResource(string path, bool deleteExisting);
    [DllImport("kernel32", SetLastError=true)] static extern bool UpdateResource(IntPtr update, IntPtr type, IntPtr name, ushort language, byte[] data, uint size);
    [DllImport("kernel32", SetLastError=true)] static extern bool EndUpdateResource(IntPtr update, bool discard);

    sealed class Item { public IntPtr Type, Name; public ushort Language; public byte[] Data; }
    // Icon images, icon groups and version details. All use numeric ids.
    static readonly int[] Types = { 3, 14, 16 };

    static List<Item> Read(string path)
    {
        var module = LoadLibraryEx(path, IntPtr.Zero, 2);
        if (module == IntPtr.Zero) throw new Win32Exception();
        var items = new List<Item>();
        try
        {
            foreach (var type in Types)
                EnumResourceNames(module, (IntPtr)type, (m, t, name, s) =>
                {
                    if (((ulong)name.ToInt64() >> 16) != 0) return true;
                    EnumResourceLanguages(m, t, name, (mm, tt, nn, language, ss) =>
                    {
                        var found = FindResourceEx(mm, tt, nn, language);
                        var data = new byte[SizeofResource(mm, found)];
                        Marshal.Copy(LockResource(LoadResource(mm, found)), data, 0, data.Length);
                        items.Add(new Item { Type = tt, Name = nn, Language = language, Data = data });
                        return true;
                    }, IntPtr.Zero);
                    return true;
                }, IntPtr.Zero);
        }
        finally { FreeLibrary(module); }
        return items;
    }

    public static void Copy(string from, string to)
    {
        var source = Read(from);
        var old = Read(to);
        var update = BeginUpdateResource(to, false);
        if (update == IntPtr.Zero) throw new Win32Exception();
        foreach (var item in old) UpdateResource(update, item.Type, item.Name, item.Language, null, 0);
        foreach (var item in source)
            if (!UpdateResource(update, item.Type, item.Name, item.Language, item.Data, (uint)item.Data.Length)) throw new Win32Exception();
        if (!EndUpdateResource(update, false)) throw new Win32Exception();
    }
}
'@
[ResourceCopy]::Copy((Resolve-Path -LiteralPath $From).Path, (Resolve-Path -LiteralPath $To).Path)
