param([string]$BuildRoot = (Join-Path $PSScriptRoot '..\build\isolated'), [switch]$SimulateRestart)
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFrom((Join-Path $BuildRoot 'WinOptimizer.Core.dll'))
$a = [Reflection.Assembly]::LoadFrom((Join-Path $BuildRoot 'WinOptimizer.Infrastructure.dll'))
$operations = [WinOptimizer.Infrastructure.Features.Cleaner.WindowsRegistryHiveOperations]::new()
$method = $a.GetType('WinOptimizer.Infrastructure.Features.Cleaner.RegistryHiveCompactor').GetMethod(
    'CompactOffline', [Reflection.BindingFlags]'Static,NonPublic')
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class PrivateHiveFixture {
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    public static extern int RegLoadAppKey(string file,out SafeRegistryHandle key,uint access,uint flags,uint reserved);
    [DllImport("offreg.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int OROpenHive(string path,out System.IntPtr h);
    [DllImport("offreg.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int ORSaveHive(System.IntPtr h,string path,uint major,uint minor);
    [DllImport("offreg.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int OROpenKey(System.IntPtr h,string name,out System.IntPtr key);
    [DllImport("offreg.dll")] static extern int ORCloseHive(System.IntPtr h);
    [DllImport("offreg.dll")] static extern int ORCloseKey(System.IntPtr key);
    [DllImport("offreg.dll")] static extern int ORSetKeySecurity(System.IntPtr key,uint parts,byte[] sd);
    [DllImport("offreg.dll")] static extern int ORGetKeySecurity(System.IntPtr key,uint parts,[Out] byte[] sd,ref int length);
    static void Check(int result) { if(result!=0) throw new System.ComponentModel.Win32Exception(result); }
    static string Descriptor(System.IntPtr key) {
        byte[] bytes = new byte[65536];
        int size = bytes.Length;
        Check(ORGetKeySecurity(key,15,bytes,ref size));
        return System.Convert.ToBase64String(bytes,0,size);
    }
    public static string Permissions(string file, string destination, byte[] acl) {
        Check(OROpenHive(file,out var hive));
        try {
            Check(OROpenKey(hive,"keep",out var child));
            try {
                if(acl!=null) {
                    Check(ORSetKeySecurity(child,4,acl));
                    Check(ORSaveHive(hive,destination,10,0));
                }
                var parent = Descriptor(hive);
                var sub = Descriptor(child);
                if(parent==sub) throw new System.Exception("Expected distinct key permissions");
                return parent+"."+sub;
            } finally { Check(ORCloseKey(child)); }
        } finally { Check(ORCloseHive(hive)); }
    }
    // Append one empty hive bin to a synthetic export. Update the base block length and XOR checksum.
    public static void AddFreeBin(string path) {
        var bytes = System.IO.File.ReadAllBytes(path);
        int start=bytes.Length;
        const int length=65536;
        System.Array.Resize(ref bytes,start+length);
        void Set(int pos,int value) => System.BitConverter.GetBytes(value).CopyTo(bytes,pos);
        Set(start,0x6e696268);
        Set(start+4,start-4096);
        Set(start+8,length);
        Set(start+32,length-32);
        Set(40,bytes.Length-4096);
        int checksum=0;
        for(int p=0;p<508;p+=4) checksum^=System.BitConverter.ToInt32(bytes,p);
        Set(508,checksum==0?1:checksum==-1?-2:checksum);
        System.IO.File.WriteAllBytes(path,bytes);
    }
}
'@
function Open-PrivateFixture([string]$File) {
    $handle = $null
    $code = [PrivateHiveFixture]::RegLoadAppKey($File,[ref]$handle,0xf003f,1,0)
    if ($code) { throw "Private hive load failed ($code)." }
    return [Microsoft.Win32.RegistryKey]::FromHandle($handle)
}
foreach ($count in 40,400,80) {
    $dir = [IO.Directory]::CreateTempSubdirectory('optimizer-hive-test-')
    try {
        $path = Join-Path $dir.FullName 'private.hiv'
        $backup = Join-Path $dir.FullName 'original.hiv'
        $key = Open-PrivateFixture $path
        try {
            $key.SetValue('marker','fixture')
            foreach ($j in 1..$count) { $key.SetValue("item$j",[byte[]]::new(32768)) }
            $child = $key.CreateSubKey('keep')
            try {
                $child.SetValue('',[byte[]](0,127,255))
                $child.SetValue('number',12345)
            } finally { $child.Dispose() }
            foreach ($j in 1..$count) { $key.DeleteValue("item$j") }
            $key.Flush()
        } finally { $key.Dispose() }
        if ($count -eq 80) {
            $mixed = Join-Path $dir.FullName 'mixed.hiv'
            $acl = [Security.AccessControl.RawSecurityDescriptor]::new('D:(A;;KA;;;SY)(A;;KR;;;BA)')
            $bytes = [byte[]]::new($acl.BinaryLength)
            $acl.GetBinaryForm($bytes,0)
            $expected = [PrivateHiveFixture]::Permissions($path,$mixed,$bytes)
            [PrivateHiveFixture]::AddFreeBin($mixed)
            $path = $mixed
            if ($expected -cne [PrivateHiveFixture]::Permissions($path,$null,$null)) { throw 'Fixture permissions changed.' }
        }
        $before = (Get-Item $path).Length
        $digest = (Get-FileHash $path).Hash
        $method.Invoke($null,@($path.psobject.BaseObject,'private',$backup.psobject.BaseObject,$operations.psobject.BaseObject,[Threading.CancellationToken]::None))
        if ((Get-FileHash $backup).Hash -ne $digest) { throw 'Original backup changed.' }
        if ($count -eq 80) {
            if ($expected -cne [PrivateHiveFixture]::Permissions($path,$null,$null)) { throw 'Distinct descriptors changed.' }
            $operations.VerifyExports($backup,$path,[Threading.CancellationToken]::None)
            $after = (Get-Item $path).Length
            if ($after -ge $before) { throw 'Mixed permissions hive did not shrink.' }
            "PASS: $before -> $after bytes. Distinct descriptors, data and backup verified."
            continue
        }
        $key = Open-PrivateFixture $path
        try {
            if ($key.GetValue('marker') -ne 'fixture' -or $key.ValueCount -ne 1 -or $key.SubKeyCount -ne 1) { throw 'Root changed.' }
            $child = $key.OpenSubKey('keep')
            try {
                if ($child.GetValue('number') -ne 12345 -or $child.GetValueKind('number') -ne 'DWord' -or
                    ($child.GetValue('') -join ',') -ne '0,127,255' -or $child.ValueCount -ne 2) { throw 'Subkey changed.' }
            } finally { $child.Dispose() }
        } finally { $key.Dispose() }
        $after = (Get-Item $path).Length
        if ($after -ge $before) { throw 'Hive did not shrink after reopening.' }
        "PASS: $before -> $after bytes after reopening. Data, types and backup verified."
    } finally {
        if ($dir.Parent.FullName -ne [IO.Path]::GetTempPath().TrimEnd('\') -or !$dir.Name.StartsWith('optimizer-hive-test-')) {
            throw 'Unexpected temporary directory.'
        }
        $dir.Delete($true)
    }
}

if ($SimulateRestart) {
    if (!([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run -SimulateRestart elevated to export a private application hive.'
    }
    # PowerShell can host the net10.0 application assemblies on a newer System.Runtime.
    Add-Type -CompilerOptions '/nowarn:1701' -ReferencedAssemblies @($a.Location, (Join-Path $BuildRoot 'WinOptimizer.Core.dll'), 'Microsoft.Win32.Registry') -TypeDefinition @'
using System;
using System.IO;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WinOptimizer.Infrastructure.Features.Cleaner;
using WinOptimizer.Core.Features.Cleaner.Models;
using System.Collections.Generic;
public sealed class PrivateRestart : IRegistryHiveOperations, ICleanerBackupVault, ICleanerRegistrySessions, ICleanerRegistrySession {
    public string UserPrefix => "HKEY_CURRENT_USER";
    public string UserClassesPath => @"HKEY_CURRENT_USER\Software\Classes";
    public string ProfileDirectory { get; set; }
    public bool IsInteractive => true;
    public CleanerRegistryHive GetUserHive() => new(UserPrefix,Path.Combine(ProfileDirectory,"NTUSER.DAT"));
    public CleanerRegistryHive GetUserClassesHive() => new(UserClassesPath,Path.Combine(ProfileDirectory,"UsrClass.dat"));
    public ICleanerRegistrySession Open(string sid) => sid == null ? this : throw new InvalidOperationException();
    public void Dispose() {}
    public ICleanerRegistryReader Reader => throw new NotSupportedException();
    public ICleanerRegistryEditor Editor => throw new NotSupportedException();
    public string GetFolderPath(Environment.SpecialFolder folder) => throw new NotSupportedException();
    public IReadOnlyList<CleanerRegistryAccount> GetAccounts() => throw new NotSupportedException();
    public string RootDirectory { get; set; }
    public SafeRegistryHandle Handle { get; set; }
    public string BootId { get; set; } = "before";
    public string Candidate, Previous;
    public void EnsureDirectory(string path) { ValidateDirectory(path); Directory.CreateDirectory(path); }
    public void ValidateDirectory(string path) {
        if(path!=RootDirectory && !Path.GetFullPath(path).StartsWith(RootDirectory+Path.DirectorySeparatorChar))
            throw new IOException("Unexpected fixture path.");
    }
    public byte[] Seal(byte[] data) => throw new NotSupportedException();
    public byte[] Unseal(byte[] data) => throw new NotSupportedException();
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegSaveKeyEx(SafeRegistryHandle key,string file,IntPtr security,uint flags);
    public void Save(string key,string file) {
        ValidateDirectory(file);
        int status = RegSaveKeyEx(Handle,file,IntPtr.Zero,2);
        if(status!=0) throw new IOException("Private export failed: "+status);
    }
    public void ExportAndVerify(string source,string destination,CancellationToken ct) => throw new NotSupportedException();
    public void VerifyExports(string left,string right,CancellationToken ct) =>
        new WindowsRegistryHiveOperations().VerifyExports(left,right,ct);
    public void ScheduleReplacement(string key,string candidate,string previous) {
        ValidateDirectory(candidate); ValidateDirectory(previous);
        Candidate = candidate; Previous = previous;
    }
}
'@
    $dir = [IO.Directory]::CreateTempSubdirectory('optimizer-restart-test-')
    try {
        $system = $dir.FullName
        $null = [IO.Directory]::CreateDirectory((Join-Path $system 'config'))
        $fake = [PrivateRestart]::new()
        $fake.RootDirectory = Join-Path $system 'vault'
        $type = $a.GetType('WinOptimizer.Infrastructure.Features.Cleaner.RegistryHiveCompactor')
        $ctor = $type.GetConstructors([Reflection.BindingFlags]'Instance,NonPublic') | Where-Object { $_.GetParameters().Length -eq 4 }
        $fake.ProfileDirectory = Join-Path $system 'config'
        $compactor = $ctor.Invoke(@($fake,$fake,$fake,$system))
        $restart = $a.GetType('WinOptimizer.Infrastructure.Features.Cleaner.RegistryRestart').GetMethod('Read',[Reflection.BindingFlags]'Static,NonPublic')
        foreach ($name in 'SYSTEM','SOFTWARE','DEFAULT','NTUSER.DAT','UsrClass.dat') {
            $fake.BootId = 'before'
            $fake.Candidate = $fake.Previous = $null
            $path = [IO.Path]::Combine($system,'config',$name)
            $key = Open-PrivateFixture $path
            try {
                $key.SetValue('marker','fixture')
                foreach ($j in 1..40) { $key.SetValue("item$j",[byte[]]::new(32768)) }
                $key.SetValue('last',56789)
                foreach ($j in 1..40) { $key.DeleteValue("item$j") }
                $key.Flush()
                $before = [long](Get-Item $path).Length
                $fake.Handle = $key.Handle
                $identity = switch ($name) {
                    'DEFAULT' { 'HKEY_USERS\.DEFAULT' }
                    'NTUSER.DAT' { $fake.UserPrefix }
                    'UsrClass.dat' { $fake.UserClassesPath }
                    default { "HKEY_LOCAL_MACHINE\$name" }
                }
                $target = [WinOptimizer.Core.Features.Cleaner.Models.CleanerHiveTarget]::new([string]$identity)
                $target.SourcePath = $path
                $target.RequiresRestart = $true
                $privilege = [Activator]::CreateInstance($a.GetType('WinOptimizer.Infrastructure.Features.Cleaner.RegistryPrivilegeScope'),@('SeBackupPrivilege'))
                try { $backup = $compactor.Compact($target,[Threading.CancellationToken]::None) }
                finally { $privilege.Dispose() }
                if (!$restart.Invoke($null,@($fake,$fake,$path,$before)).Pending) { throw 'Missing pending receipt.' }
                if ((Get-Item $path).Length -ne $before) { throw 'Live fixture was replaced before closing.' }
            } finally { $key.Dispose() }
            [IO.File]::Replace($fake.Candidate,$path,$fake.Previous)
            $fake.BootId = 'after'
            $key = Open-PrivateFixture $path
            try {
                if ($key.GetValue('last') -ne 56789 -or $key.GetValue('marker') -ne 'fixture') { throw 'Restart fixture changed.' }
            } finally { $key.Dispose() }
            $after = [long](Get-Item $path).Length
            $status = $restart.Invoke($null,@($fake,$fake,$path,$after))
            if ($status.Pending -or $after -ge $before -or !(Test-Path $fake.Previous) -or !(Test-Path $backup)) { throw 'Invalid simulated result.' }
            $compare = $restart.DeclaringType.GetMethod('CompareAfterBoot',[Reflection.BindingFlags]'Static,NonPublic')
            if ($compare.Invoke($null,@($status,$fake,$path,[Threading.CancellationToken]::None)) -notlike '*match the verified backup*') { throw 'Post-boot verification failed.' }
            "PASS: simulated $name restart $before -> $after bytes. Active export, pending receipt, backups and data verified."
        }
    } finally {
        if ($dir.Parent.FullName -ne [IO.Path]::GetTempPath().TrimEnd('\') -or !$dir.Name.StartsWith('optimizer-restart-test-')) { throw 'Unexpected directory.' }
        $dir.Delete($true)
    }
}
