# pCheck-up kurulum dosyasini ve surum bilgisini uretir: kurulum\pCheck-up-Kurulum.exe, kurulum\guncelleme.json
# Yayinlamadan once Directory.Build.props icindeki Version artirilir; iki dosya birlikte UpdateUrl adresine konur.
# Kullanim: powershell -ExecutionPolicy Bypass -File kurulum\kurulum-olustur.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) ("ekspertiz-kurulum-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
try {
    $app = Join-Path $work 'app'
    $version = [Version]([xml](Get-Content -Raw "$root\Directory.Build.props")).Project.PropertyGroup.Version
    "[assembly: System.Reflection.AssemblyVersion(`"$($version.ToString(3)).0`")]" | Set-Content "$work\Surum.cs" -Encoding ASCII
    dotnet publish "$root\src\Ekspertiz.Desktop\Ekspertiz.Desktop.csproj" -c Release -r win-x64 --self-contained true -p:Platform=x64 -o $app -v minimal '-clp:ErrorsOnly;Summary'
    if ($LASTEXITCODE -ne 0) { throw 'Uygulama derlenemedi.' }
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $wpf = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\WPF'
    $refs = '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll', '/r:System.Xaml.dll', "/r:$wpf\WindowsBase.dll", "/r:$wpf\PresentationCore.dll", "/r:$wpf\PresentationFramework.dll",
        "/resource:$PSScriptRoot\Kurulum.xaml,Kurulum.xaml", "/win32icon:$root\src\Ekspertiz.Desktop\Assets\ekspertiz.ico"
    & $csc /nologo /codepage:65001 /target:winexe "/out:$app\EkspertizKaldir.exe" $refs "$PSScriptRoot\Kurulum.cs" "$work\Surum.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Kaldirma programi derlenemedi.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($app, "$work\paket.zip", 'Optimal', $false)
    & $csc /nologo /codepage:65001 /platform:x64 /target:winexe "/out:$PSScriptRoot\pCheck-up-Kurulum.exe" "/resource:$work\paket.zip,paket.zip" $refs "$PSScriptRoot\Kurulum.cs" "$work\Surum.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Kurulum programi derlenemedi.' }
    $setup = Get-Item "$PSScriptRoot\pCheck-up-Kurulum.exe"
    [ordered]@{ surum = $version.ToString(3); sha256 = (Get-FileHash $setup -Algorithm SHA256).Hash; boyut = $setup.Length } |
        ConvertTo-Json | Set-Content "$PSScriptRoot\guncelleme.json" -Encoding ASCII
    Get-Item "$PSScriptRoot\pCheck-up-Kurulum.exe" | Select-Object FullName, @{ n = 'MB'; e = { [Math]::Round($_.Length / 1MB) } }
}
finally { Remove-Item -Recurse -Force $work }
