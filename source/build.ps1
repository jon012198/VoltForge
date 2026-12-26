# Rebuilds VoltForge.exe in the folder above this one, with the compiler that ships with Windows.
$app = Split-Path $PSScriptRoot
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$fw\csc.exe" /nologo /warn:4 /target:winexe /platform:x64 /optimize+ /unsafe "/win32manifest:$PSScriptRoot\app.manifest" "/win32icon:$PSScriptRoot\app.ico" `
    "/out:$app\VoltForge.exe" /r:System.Management.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll `
    /r:Microsoft.CSharp.dll /r:System.Core.dll /r:System.Web.Extensions.dll "/r:$app\ZenStates-Core.dll" "$PSScriptRoot\*.cs"
exit $LASTEXITCODE
