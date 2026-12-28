# Run only the embedded script. Paths and hashes arrive as data, never as commands.
$ErrorActionPreference = 'Stop'
function Get-PayloadDigest([IO.Stream]$stream) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
    finally { $sha.Dispose(); $stream.Dispose() }
}
$stage = $env:RPC_UPDATE_STAGE
$target = [IO.Path]::GetDirectoryName($stage)
$parentId = [int]$env:RPC_UPDATE_PARENT
$undo = [Collections.Stack]::new()
$exitCode = 0
try {
    if ($parentId -gt 0) {
        $parent = Get-Process -Id $parentId -ErrorAction SilentlyContinue
        if ($parent -and !$parent.WaitForExit(30000)) { throw 'Application still running' }
    }
    $manifest = [IO.Path]::Combine($stage,'manifest.json')
    $bytes = [IO.File]::ReadAllBytes($manifest)
    if ((Get-PayloadDigest ([IO.MemoryStream]::new($bytes))) -ne $env:RPC_UPDATE_HASH) { throw 'Invalid manifest' }
    $files = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
    foreach ($item in $files) {
        $new = [IO.Path]::Combine($stage,$item.Id)
        $dest = [IO.Path]::Combine($target,$item.Path)
        $backup = "$new.bak"
        $dir = [IO.Path]::GetDirectoryName($dest)
        while ($dir -ne $target) {
            if (!$dir -or ([IO.Directory]::Exists($dir) -and
                ([IO.File]::GetAttributes($dir) -band [IO.FileAttributes]::ReparsePoint))) { throw 'Unsafe path' }
            $dir = [IO.Path]::GetDirectoryName($dir)
        }
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
        if ((Get-PayloadDigest ([IO.File]::OpenRead($new))) -ne $item.Hash) { throw 'Changed payload' }
        $exists = [IO.File]::Exists($dest)
        if ($exists) {
            if ([IO.File]::GetAttributes($dest) -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe file' }
            [IO.File]::Replace($new,$dest,$backup)
        } else {
            [IO.File]::Move($new,$dest)
        }
        $undo.Push(@{Path=$dest; Backup=$backup; Existed=$exists})
    }
    if ($parentId -gt 0) {
        $exe = [IO.Path]::Combine($target,'RemotePlayCino.exe')
        $info = [Diagnostics.ProcessStartInfo]::new($exe)
        $info.WorkingDirectory = $target
        $info.UseShellExecute = $false
        foreach ($name in @('RPC_UPDATE_PARENT','RPC_UPDATE_STAGE','RPC_UPDATE_HASH','RPC_UPDATE_TEST_FAILURE','PSModulePath')) {
            $info.EnvironmentVariables.Remove($name)
        }
        $app = [Diagnostics.Process]::Start($info)
        if ($app.WaitForExit(3000) -and $app.ExitCode -ne 0) { throw 'Startup failed' }
    } elseif ($env:RPC_UPDATE_TEST_FAILURE -eq '1') { throw 'Simulated failure' }
} catch {
    [Console]::Error.WriteLine($_.Exception.Message + $_.ScriptStackTrace)
    $exitCode = 1
    while ($undo.Count) {
        $change = $undo.Pop()
        try {
            if ($change.Existed) {
                [IO.File]::Replace($change.Backup,$change.Path,[IO.Path]::Combine($stage,[guid]::NewGuid().ToString()))
            } else {
                [IO.File]::Delete($change.Path)
            }
        } catch { $exitCode = 2 }
    }
    if ($parentId -gt 0) {
        Add-Type -AssemblyName System.Windows.Forms
        $message = if ($exitCode -eq 1) { 'No se pudo actualizar. Se conserva la version anterior.' }
                   else { "Restauracion incompleta. Conserva esta carpeta: $stage" }
        [void][Windows.Forms.MessageBox]::Show($message,'RemotePlayCino')
    }
}
if ($exitCode -ne 2 -and [IO.Path]::GetFileName($stage) -match '^\.rpc-update-[a-f0-9]{32}$') {
    [IO.Directory]::Delete($stage,$true)
}
exit $exitCode
