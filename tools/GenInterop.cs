using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

class Sink : ITypeLibImporterNotifySink
{
    public void ReportEvent(ImporterEventKind eventKind, int eventCode, string eventMsg) { }
    public Assembly ResolveRef(object typeLib)
    {
        try { return Assembly.Load("stdole"); } catch { return null; }
    }
}

static class GenInterop
{
    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode)]
    static extern int LoadTypeLibEx(string file, int regkind, out ITypeLib tl);

    static int Main(string[] args)
    {
        string tlbFile = args[0], outPath = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        ITypeLib tl;
        int hr = LoadTypeLibEx(tlbFile, 2 /* REGKIND_NONE */, out tl);
        if (hr != 0) { Console.WriteLine("LoadTypeLibEx failed 0x" + hr.ToString("X8")); return 1; }
        var conv = new TypeLibConverter();
        var asm = conv.ConvertTypeLibToAssembly((object)tl, outPath, TypeLibImporterFlags.None, new Sink(), null, null, "MSTSCLib", new Version(1, 0, 0, 0));
        string dir = Path.GetDirectoryName(outPath); Environment.CurrentDirectory = dir; asm.Save(Path.GetFileName(outPath));
        Console.WriteLine("Saved " + outPath);
        return 0;
    }
}
