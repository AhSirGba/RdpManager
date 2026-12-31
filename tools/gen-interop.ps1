param([string]$Out = "$PSScriptRoot\..\src\RdpManager.App\Interop\Interop.MSTSCLib.dll")
$Out = [System.IO.Path]::GetFullPath($Out)
[System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($Out)) | Out-Null
$conv = New-Object System.Runtime.InteropServices.TypeLibConverter
$asm = $conv.ConvertTypeLibToAssembly(
    "C:\Windows\System32\mstscax.dll", $Out,
    [System.Runtime.InteropServices.TypeLibImporterFlags]::None,
    $null, $null, $null, "MSTSCLib", (New-Object System.Version(1,0,0,0)))
$asm.Save($Out)
Write-Host "Saved $Out"
$asm = [Reflection.Assembly]::LoadFrom($Out)
$types = $asm.GetTypes()
Write-Host "Type count: $($types.Length)"
$types | Where-Object { $_.Name -match 'MsRdpClient1[01]|IMsTscAx$|IMsTscAxEvents|IMsRdpClient$|IMsRdpClientAdvancedSettings$|MsRdpClientNotSafe|NonScriptable|IMsRdpClient10$|IMsRdpClientAdvancedSettings8$|IMsRdpClientSecuredSettings$|IMsTscAdvancedSettings$' } | ForEach-Object { "{0}  [{1}]" -f $_.FullName, $_.Attributes }
