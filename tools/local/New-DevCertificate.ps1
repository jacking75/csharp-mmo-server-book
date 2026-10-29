<#
.SYNOPSIS
    서버 간 TLS에 쓸 개발용 자체 서명 인증서를 만든다.

.DESCRIPTION
    Gateway <-> Field 링크는 지문(thumbprint)을 고정해 서로를 알아본다. 사설 CA를 세우거나
    신뢰 저장소에 인증서를 넣는 절차가 없으므로, 개발 머신에 파일 하나만 있으면 된다.

    이미 인증서가 있으면 그대로 쓰고 지문만 알려 준다. 지문이 바뀌면 Gateway가 Field를
    알아보지 못하므로, 다시 만들려면 -Force로 명시해야 한다.

    상용 배포에서는 이 방식을 쓰지 않는다. 사내 CA에서 발급한 인증서로 mTLS를 하고 회전 절차를
    둔다 — book/part7-operations/ch34-security-cheat.md 참고.
#>
param(
    [string]$Path = "",
    [string]$Password = "mmorpg-dev",
    [string]$Subject = "CN=mmorpg-internal-dev",
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
if ([string]::IsNullOrWhiteSpace($Path)) {
    $Path = Join-Path $repositoryRoot ".local-data\certs\internal-dev.pfx"
}

$directory = Split-Path -Parent $Path
New-Item -ItemType Directory -Force -Path $directory | Out-Null

if ((Test-Path -LiteralPath $Path) -and (-not $Force)) {
    # Windows PowerShell 5.1은 .NET Framework 위에서 돌아 X509CertificateLoader가 없다. 예전 생성자를 쓴다.
    $existing = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $Path, $Password
    Write-Output $existing.Thumbprint
    exit 0
}

# 서버 간 링크 전용이라 이름 검증을 하지 않는다(지문으로만 알아본다). 그래도 SAN을 넣어 두면
# 나중에 이름 검증으로 바꿀 때 인증서를 다시 만들지 않아도 된다.
$certificate = New-SelfSignedCertificate `
    -Subject $Subject `
    -DnsName "127.0.0.1", "localhost" `
    -KeyAlgorithm RSA `
    -KeyLength 2048 `
    -NotAfter (Get-Date).AddYears(2) `
    -CertStoreLocation "Cert:\CurrentUser\My" `
    -KeyExportPolicy Exportable

try {
    $securePassword = ConvertTo-SecureString -String $Password -Force -AsPlainText
    Export-PfxCertificate -Cert $certificate -FilePath $Path -Password $securePassword | Out-Null
}
finally {
    # 파일로 뽑았으므로 개인 저장소에는 남기지 않는다.
    Remove-Item -LiteralPath ("Cert:\CurrentUser\My\" + $certificate.Thumbprint) -Force
}

Write-Output $certificate.Thumbprint
