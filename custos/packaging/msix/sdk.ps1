# The path of a tool of the newest Windows SDK, for example makeappx.exe. Dot-source this file.
function Find-SdkTool([string] $name) {
    $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\$name" |
        Where-Object { $_.Directory.Parent.Name -match '^\d+(\.\d+)+$' } |
        Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
    if (-not $tool) {
        throw "The Windows SDK has no $name."
    }
    $tool.FullName
}
