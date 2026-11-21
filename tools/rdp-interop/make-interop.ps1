# Builds Interop.RDPCOMAPILib.dll (the Windows Desktop Sharing API, rdpencom.dll) like tlbimp would, with no SDK:
# the projects embed its types (EmbedInteropTypes), so nothing extra ships with the programs.
param([string]$Out = (Join-Path $PSScriptRoot 'Interop.RDPCOMAPILib.dll'))
$ErrorActionPreference = 'Stop'
if (Test-Path $Out) { return }

Add-Type -TypeDefinition @'
using System;
using System.Reflection;
using System.Runtime.InteropServices;
public static class RdpTlb
{
    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void LoadTypeLibEx(string file, int kind, [MarshalAs(UnmanagedType.Interface)] out object lib);

    class Sink : ITypeLibImporterNotifySink
    {
        public void ReportEvent(ImporterEventKind k, int c, string m) { }
        public Assembly ResolveRef(object t) { return null; }
    }

    public static void Convert(string dll, string output)
    {
        object lib;
        LoadTypeLibEx(dll, 2 /* REGKIND_NONE */, out lib);
        var builder = new TypeLibConverter().ConvertTypeLibToAssembly(lib, output, TypeLibImporterFlags.SafeArrayAsSystemArray,
            new Sink(), null, null, "RDPCOMAPILib", null);
        builder.Save(System.IO.Path.GetFileName(output));
    }
}
'@
$dir = Split-Path $Out
Push-Location $dir   # AssemblyBuilder.Save writes to the current directory
try { [RdpTlb]::Convert("$env:SystemRoot\System32\rdpencom.dll", $Out) } finally { Pop-Location }
Write-Host "Created $Out"
