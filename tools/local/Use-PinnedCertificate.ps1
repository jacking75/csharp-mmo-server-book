param(
    [Parameter(Mandatory = $true)]
    [string]$Thumbprint
)

$ErrorActionPreference = "Stop"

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
