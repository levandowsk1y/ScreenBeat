param([switch]$NoRestore)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $root = (Get-Location).Path
    $artifacts = Join-Path $root 'artifacts'
    $stage = Join-Path $artifacts ('stage-' + [guid]::NewGuid().ToString('N'))
    $sdk = Join-Path $artifacts 'sdk'
    $sdkVersion = '10.0.28000.2957'
    $makeappx = Join-Path $sdk "microsoft.windows.sdk.buildtools/$sdkVersion/bin/10.0.28000.0/x64/makeappx.exe"
    if (-not (Test-Path -LiteralPath $makeappx)) {
        dotnet package download Microsoft.Windows.SDK.BuildTools --version $sdkVersion --output $sdk
        if ($LASTEXITCODE -ne 0) { throw 'Windows SDK Build Tools download failed.' }
    }
    $restoreFlag = @()
    if ($NoRestore) { $restoreFlag += '--no-restore' }
    dotnet publish ScreenBeat.csproj -c Release -r win-x64 --self-contained -o $stage @restoreFlag
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

    Copy-Item -LiteralPath packaging/AppxManifest.xml -Destination $stage
    $assets = New-Item -ItemType Directory -Path (Join-Path $stage 'Assets')
    Add-Type -AssemblyName System.Drawing
    foreach ($asset in @{ StoreLogo = 50; Square150 = 150; Square44 = 44 }.GetEnumerator()) {
        $size = $asset.Value
        $bitmap = [System.Drawing.Bitmap]::new($size, $size)
        $canvas = [System.Drawing.Graphics]::FromImage($bitmap)
        $ink = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(151,221,193), $size * .075)
        $ink.StartCap = $ink.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $canvas.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $canvas.Clear([System.Drawing.Color]::FromArgb(25,26,35))
        $peaks = @(.2, .38, .52, .33, .18)
        for ($i = 0; $i -lt $peaks.Count; $i++) {
            $x = $size * (.25 + .125 * $i)
            $y = $size * $peaks[$i] / 2
            $canvas.DrawLine($ink, [single]$x, [single]($size / 2 - $y), [single]$x, [single]($size / 2 + $y))
        }
        $bitmap.Save((Join-Path $assets.FullName ($asset.Key + '.png')), [System.Drawing.Imaging.ImageFormat]::Png)
        $ink.Dispose()
        $canvas.Dispose()
        $bitmap.Dispose()
    }

    $output = Join-Path $artifacts 'ScreenBeat-0.2.9-win-x64.msix'
    $packLog = Join-Path $artifacts 'makeappx.log'
    & $makeappx pack /o /h SHA256 /d $stage /p $output > $packLog
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath $packLog -Tail 30
        throw 'MakeAppx failed.'
    }
    $key = [System.Security.Cryptography.RSA]::Create(2048)
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=ScreenBeat', $key, [System.Security.Cryptography.HashAlgorithmName]::SHA256,
        [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $eku = [System.Security.Cryptography.OidCollection]::new()
    [void]$eku.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($eku, $true))
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new('DigitalSignature', $true))
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false,$false,0,$true))
    $now = [DateTimeOffset]::UtcNow
    $certificate = $request.CreateSelfSigned($now.AddMinutes(-5), $now.AddYears(2))
    $signingBase = Join-Path ([IO.Path]::GetTempPath()) ('screenbeat-sign-' + [guid]::NewGuid().ToString('N'))
    $signingFile = $signingBase + '.pfx'
    $signingPackage = $signingBase + '.msix'
    Copy-Item -LiteralPath $output -Destination $signingPackage
    $password = [guid]::NewGuid().ToString('N')
    [IO.File]::WriteAllBytes($signingFile, $certificate.Export('Pfx', $password))
    $signTool = Join-Path (Split-Path -Parent $makeappx) 'signtool.exe'
    & $signTool sign /fd SHA256 /f $signingFile /p $password $signingPackage
    if ($LASTEXITCODE -ne 0) { throw 'SignTool failed.' }
    Copy-Item -LiteralPath $signingPackage -Destination $output -Force
    $cer = [IO.Path]::ChangeExtension($output, '.cer')
    [IO.File]::WriteAllBytes($cer, $certificate.Export('Cert'))
    $certificate.Dispose()
    $key.Dispose()
    Get-FileHash -LiteralPath $output -Algorithm SHA256
}
finally {
    if ($signingPackage -and (Test-Path -LiteralPath $signingPackage)) { Remove-Item -LiteralPath $signingPackage -Force }
    if ($signingFile -and (Test-Path -LiteralPath $signingFile)) { Remove-Item -LiteralPath $signingFile -Force }
    if ($stage -and (Test-Path -LiteralPath $stage)) {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).Path
        $resolvedRoot = (Resolve-Path -LiteralPath $artifacts).Path + [IO.Path]::DirectorySeparatorChar
        if ($resolvedStage.StartsWith($resolvedRoot, [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $resolvedStage -Recurse -Force
        }
    }
    Pop-Location
}





















