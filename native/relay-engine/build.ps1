param(
    [Parameter(Mandatory)][string]$CygwinRoot,
    [Parameter(Mandatory)][string]$Upstream,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot/../..").Path
$bin = (Resolve-Path "$CygwinRoot/bin").Path
$source = (Resolve-Path "$Upstream/nfq").Path
$outFile = [IO.Path]::GetFullPath($Output)
$work = [IO.Directory]::CreateTempSubdirectory('RelayNative-').FullName
$oldPath = $env:Path

function Replace-Once([string]$Code, [string]$Old, [string]$New) {
    $first = $Code.IndexOf($Old, [StringComparison]::Ordinal)
    if ($first -lt 0 -or $Code.IndexOf($Old, ($first + $Old.Length), [StringComparison]::Ordinal) -ge 0) {
        throw "Upstream source does not match: $Old"
    }
    return $Code.Replace($Old, $New)
}

try {
    Copy-Item -Path "$source/*" -Destination $work -Recurse
    Copy-Item -LiteralPath "$PSScriptRoot/relay_ipc.c", "$PSScriptRoot/relay_ipc.h", "$PSScriptRoot/relay.rc", "$repo/src/Relay/Relay.ico" -Destination $work
    Copy-Item -LiteralPath "$repo/src/Relay/app.manifest" -Destination "$work/relay.manifest"
    $core = "$work/nfqws.c"
    $code = [IO.File]::ReadAllText($core).Replace("`r`n", "`n")
    $code = Replace-Once $code 'int main(int argc, char **argv)' 'int relay_core_main(int argc, char **argv)'
    $ready = 'DLOG_CONDUP("windivert initialized. capture is started.\n");'
    $code = Replace-Once $code $ready ($ready + "`n`trelay_ready();")
    $code = Replace-Once $code "`tcleanup_params(&params);`n`texit(code);" "`tcleanup_params(&params);`n`trelay_report_exit(code);`n`texit(code);"
    [IO.File]::WriteAllText($core, "#include `"relay_ipc.h`"`n" + $code.Replace('if (bQuit)', 'if (bQuit || relay_should_stop())'))

    $divert = "$work/darkmagic.c"
    $code = [IO.File]::ReadAllText($divert).Replace('if (bQuit)', 'if (bQuit || relay_should_stop())')
    [IO.File]::WriteAllText($divert, "#include `"relay_ipc.h`"`n" + $code)

    $params = "$work/params.c"
    $code = [IO.File]::ReadAllText($params)
    $log = 'r = DLOG_VA(format, LOG_ERR, true, args);'
    $code = Replace-Once $code $log ("va_list copy;`n`tva_copy(copy, args);`n`trelay_remember_error(format, copy);`n`tva_end(copy);`n`t" + $log)
    [IO.File]::WriteAllText($params, "#include `"relay_ipc.h`"`n" + $code)

    $env:Path = "$bin;$oldPath"
    Push-Location -LiteralPath $work
    try {
        & "$bin/windres.exe" -i relay.rc -o relay-resource.o
        if ($LASTEXITCODE) { throw 'Relay resource compilation failed' }
        $sources = @((Get-ChildItem -File -Filter '*.c').Name) + @((Get-ChildItem -File crypto -Filter '*.c').Name | ForEach-Object { "crypto/$_" })
        # Cygwin supplies POSIX APIs while the packaged WinDivert runtime handles Windows capture.
        & "$bin/gcc.exe" -std=gnu99 -Os -Wno-address-of-packed-member -mwindows '-Wl,--no-insert-timestamp' -s -o $outFile @sources relay-resource.o -Iwindows -Lwindows/windivert -lwindivert64 '-Wl,-Bstatic' -lz '-Wl,-Bdynamic' -lwlanapi -lole32 -loleaut32
        if ($LASTEXITCODE) { throw 'Relay Engine compilation failed' }
    } finally { Pop-Location }
} finally {
    $env:Path = $oldPath
    $dir = Get-Item -LiteralPath $work
    if ($dir.Parent.FullName -eq (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName -and
        $dir.Name.StartsWith('RelayNative-') -and -not ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $dir.FullName -Recurse -Force
    }
}
