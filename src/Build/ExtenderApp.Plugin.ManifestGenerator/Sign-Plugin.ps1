#requires -Version 7.4
<#
.SYNOPSIS
    使用当前 Windows 用户证书存储中的 ECDSA P-256 密钥为单个桌面插件签名。
.DESCRIPTION
    仅处理完成组装且尚未签名的发行目录。输出供宿主构建嵌入的公开发布者配置。
    签名由系统密钥提供程序完成，私钥和证书口令不作为脚本参数。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $PluginDirectory,
    [Parameter(Mandatory)][ValidateNotNullOrWhiteSpace()][string] $PublisherId,
    [Parameter(Mandatory)][ValidateNotNullOrWhiteSpace()][string] $PublisherName,
    [Parameter(Mandatory)][ValidateNotNullOrWhiteSpace()][string] $KeyId,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{40}$')][string] $CertificateThumbprint
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw '插件签名需要 Windows 证书存储。' }

function Write-NewSignatureFile {
    param([string] $Path, [byte[]] $Bytes)
    $stream = [IO.File]::Open($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $stream.Write($Bytes, 0, $Bytes.Length)
        $stream.Flush($true)
    }
    finally {
        $stream.Dispose()
    }
}

$root = Get-Item -LiteralPath $PluginDirectory -Force
if ($root -isnot [IO.DirectoryInfo] -or $root.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
    throw '请选择实际的插件发行目录。'
}
$manifestPath = Join-Path $root.FullName 'signature.json'
$signaturePath = Join-Path $root.FullName 'signature.sig'
if ((Test-Path -LiteralPath $manifestPath) -or (Test-Path -LiteralPath $signaturePath)) {
    throw '发行目录中已有签名文件，请使用新组装的未签名目录。'
}

$entries = [ordered]@{}
foreach ($item in Get-ChildItem -LiteralPath $root.FullName -Force -Recurse) {
    if ($item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw "发行目录包含链接或重解析点：$($item.FullName)"
    }
    if ($item.PSIsContainer) { continue }
    if ($item.Extension -in '.pfx', '.p12', '.pem', '.key') {
        throw "发行目录中存在可能包含私钥的文件：$($item.FullName)"
    }
    $relative = [IO.Path]::GetRelativePath($root.FullName, $item.FullName).Replace('\', '/')
    $entries.Add($relative, (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash)
}

$init = Get-Content -LiteralPath (Join-Path $root.FullName 'init.json') -Encoding utf8 -Raw | ConvertFrom-Json -AsHashtable
if ($init.Id -cnotmatch '^[a-z]+(\.[a-z]+)+$' -or $init.Id -ceq 'extenderapp.host' -or
    $init.Ver -cnotmatch '^\d+(\.\d+){1,3}$' -or $init.Startup -notmatch '^[^/\\:]+\.dll$' -or
    -not $init.Contains('Capabilities') -or -not $entries.Contains($init.Startup) -or
    -not $entries.Contains([IO.Path]::ChangeExtension($init.Startup, '.deps.json'))) {
    throw '发行清单、入口 DLL 或依赖清单不完整。'
}
$manifest = [ordered]@{
    PublisherId = $PublisherId
    KeyId = $KeyId
    PluginId = $init.Id
    Version = $init.Ver
    Files = $entries
}
$bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $manifest -Depth 4 -Compress))
$certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$CertificateThumbprint"
$key = [Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPrivateKey($certificate)
try {
    if ($null -eq $key -or $key.ExportParameters($false).Curve.Oid.Value -ne '1.2.840.10045.3.1.7') {
        throw '所选证书缺少可用的 ECDSA P-256 签名密钥。'
    }
    $publicKey = [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo())
    $signature = $key.SignData($bytes, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
}
finally {
    if ($null -ne $key) { $key.Dispose() }
    $certificate.Dispose()
}

Write-NewSignatureFile -Path $manifestPath -Bytes $bytes
Write-NewSignatureFile -Path $signaturePath -Bytes $signature
$publisher = [ordered]@{
    PublisherId = $PublisherId
    Name = $PublisherName
    KeyId = $KeyId
    PublicKey = $publicKey
    AllowedPluginIds = @($init.Id)
    IsRevoked = $false
}
ConvertTo-Json -InputObject @($publisher) -Depth 4
