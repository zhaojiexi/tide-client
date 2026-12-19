# Offline. Use a real, already signed public release manifest and an isolated app home.
param([string]$Manifest = (Join-Path $PSScriptRoot '..\bin\tide-update.json'))
$ErrorActionPreference = 'Stop'
$root = Split-Path -LiteralPath $PSScriptRoot
$manifestPath = (Resolve-Path -LiteralPath $Manifest).Path
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$temporary = Join-Path ([IO.Path]::GetTempPath()) ('tide-offer-' + [Guid]::NewGuid().ToString('N'))
$out = (New-Item -ItemType Directory -Path $temporary).FullName
$spec = Join-Path $out 'OfferSpec.cs'
$exe = Join-Path $out 'OfferSpec.exe'
try {
    @'
using System;
using System.IO;
using System.Reflection;
using System.Text;
using Tide;

namespace Tide {
    static class Program {
        internal static string AppHome, Version;
        internal static string Sha256(Stream data) { throw new Exception("No executable expected"); }
    }
    static class CosMirror { internal static string Root { get { throw new Exception("Offline test"); } } }
}

static class OfferSpec
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static void Main(string[] args)
    {
        Program.AppHome = args[0];
        Program.Version = "0.0.0";
        var raw = File.ReadAllBytes(args[1]);
        var path = Path.Combine(Program.AppHome, "client-offer.json");
        var flags = BindingFlags.NonPublic | BindingFlags.Static;
        var type = typeof(ReleaseUpdater);
        var info = (ReleaseUpdater.Package)type.GetMethod("VerifyManifest", flags).Invoke(null, new object[]{raw});
        Action<ReleaseUpdater.Package> save = offer => type.GetMethod("SaveOffer", flags).Invoke(null, new object[]{offer});
        Check(ReleaseUpdater.CachedOffer() == null, "missing cache");
        save(info);
        Check(ReleaseUpdater.CachedOffer().version == info.version, "signed update recovered offline");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-359));
        Check(ReleaseUpdater.CachedOffer() != null, "valid after 5h59m");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-6));
        Check(ReleaseUpdater.CachedOffer() == null, "expired at 6h");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Check(ReleaseUpdater.CachedOffer() == null, "future timestamp");
        save(info);
        Program.Version = info.version;
        Check(ReleaseUpdater.CachedOffer() == null, "installed version");
        Program.Version = "0.0.0";
        File.WriteAllText(path, Encoding.UTF8.GetString(raw).Replace(info.version, "99.99.99"));
        Check(ReleaseUpdater.CachedOffer() == null, "modified manifest rejected");
        File.WriteAllBytes(path, new byte[8193]);
        Check(ReleaseUpdater.CachedOffer() == null, "oversize cache rejected");
        save(info);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) {
            save(info);
            Check(ReleaseUpdater.CachedOffer() == null, "locked cache does not throw");
        }
        Check(Directory.GetFiles(Program.AppHome, "*.tmp").Length == 0, "no abandoned temporary files");
        save(null);
        Check(!File.Exists(path), "successful no-update clears old offer");
    }
}
'@ | Set-Content -LiteralPath $spec -Encoding UTF8
    & $compiler /nologo /codepage:65001 /target:exe "/out:$exe" /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll `
        "/resource:$root\native\update-key.xml,update-key.xml" "$root\native\ReleaseUpdater.cs" $spec
    if ($LASTEXITCODE) { throw 'Cached offer test compilation failed.' }
    & $exe $out $manifestPath
    if ($LASTEXITCODE) { throw 'Cached offer tests failed.' }
} finally {
    foreach ($file in @($spec, $exe, (Join-Path $out 'client-offer.json'))) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($out, $false)
}
