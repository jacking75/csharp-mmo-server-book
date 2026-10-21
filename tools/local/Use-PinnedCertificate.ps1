param(
    [Parameter(Mandatory = $true)]
    [string]$Thumbprint
)

$ErrorActionPreference = "Stop"

# PowerShell 7(pwsh)의 Invoke-WebRequest는 ServicePointManager 콜백을 쓰지 않아 고정이 적용되지 않는다. 60초 뒤 타임아웃으로 실패하기 전에 원인을 바로 알린다.
if ($PSVersionTable.PSEdition -eq 'Core') {
    throw "이 스크립트는 Windows PowerShell 5.1(powershell.exe)에서만 동작한다. pwsh 대신 powershell.exe로 실행하라."
}

# Windows PowerShell 5.1의 인증서 콜백은 runspace 밖에서 실행된다. 스크립트 블록 대신 C# 정적 콜백을 쓴다.
if ($null -eq ("PinnedCertificate" -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
public static class PinnedCertificate {
    public static string Thumbprint;
    public static void Install() {
        ServicePointManager.ServerCertificateValidationCallback = (sender, certificate, chain, errors) =>
            certificate != null && string.Equals(new X509Certificate2(certificate).Thumbprint, Thumbprint, StringComparison.OrdinalIgnoreCase);
    }
}
"@
}

[PinnedCertificate]::Thumbprint = $Thumbprint
[PinnedCertificate]::Install()
